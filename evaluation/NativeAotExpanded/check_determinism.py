#!/usr/bin/env python3
"""Run the original Determinism comparator against WindAOT's actual single/parallel C++ object sets."""
import argparse,json,os,resource,subprocess,tarfile,time,shutil
from pathlib import Path
from check_runtime112629 import COMMIT,ARCHIVE_SHA,BASE,digest

PREFIX='src/tests/nativeaot/SmokeTests/'
FILES=('Determinism/Determinism.csproj','Determinism/Determinism.cs','UnitTests/Delegates.cs','UnitTests/Devirtualization.cs','UnitTests/Generics.cs','UnitTests/Interfaces.cs')
EXPECTED=100

def main():
    a=argparse.ArgumentParser(description=__doc__)
    for n in ('archive','tool','runtime-pack','runtime-export','out'):a.add_argument('--'+n,type=Path,required=True)
    a.add_argument('--parallel-jobs',type=int,default=3);a.add_argument('--minimum-free-mib',type=int,default=100);x=a.parse_args()
    archive,tool,pack,reference,out=[getattr(x,n).resolve() for n in ('archive','tool','runtime_pack','runtime_export','out')]
    if digest(archive)!=ARCHIVE_SHA:a.error('Pinned archive mismatch')
    out.mkdir(parents=True,exist_ok=False);source=out/'src';source.mkdir();files={BASE+PREFIX+n:n for n in FILES};files.update({BASE+n:n for n in ('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')});provenance={}
    with tarfile.open(archive,'r|gz') as t:
        for m in t:
            rel=files.pop(m.name,None)
            if rel is None:continue
            assert m.isfile();p=source/rel;p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(t.extractfile(m).read());provenance[rel]=digest(p)
            if not files:break
    if files:raise RuntimeError(f'Missing original sources: {files}')
    host=os.environ.copy();host.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_CLI_USE_MSBUILD_SERVER='0',MSBUILDDISABLENODEREUSE='1');(out/'nuget').mkdir();(out/'empty-feed').mkdir();host['NUGET_PACKAGES']=str(out/'nuget')
    r={'upstream_commit':COMMIT,'archive_sha256':ARCHIVE_SHA,'project':PREFIX+'Determinism/Determinism.csproj','original_sources_sha256':provenance,'tool_sha256':digest(tool),'implementation_version':subprocess.check_output([str(tool),'--version'],env=host,text=True).strip(),'expected_exit':EXPECTED,'steps':{},'contract':'Original unchanged comparator checks actual application object bytes; WindAOT emits multiple C++ translation units, so combine each actual object set in stable sorted relative-path order with the same ld -r command. This is a WindAOT object determinism adapter, not an ILC single-object binary equivalence claim.','build_policy':{'parallel_jobs':x.parallel_jobs,'sequential_jobs':1,'PCH':False,'runtime_export_sha256':digest(reference),'path_mapping':'same virtual generated/build root for both object sets'}}
    def step(n,cmd,timeout=1800):
        st=time.monotonic();print(n,' '.join(map(str,cmd)),flush=True)
        with (out/(n+'.log')).open('wb') as stdout,(out/(n+'.err')).open('wb') as stderr:
            try:status=subprocess.run(list(map(str,cmd)),cwd=out,env=host,stdout=stdout,stderr=stderr,timeout=timeout).returncode
            except subprocess.TimeoutExpired:status=124
        r['steps'][n]={'exit':status,'seconds':round(time.monotonic()-st,2),'stdout_sha256':digest(out/(n+'.log')),'stderr_sha256':digest(out/(n+'.err'))};return status
    def finish(status):
        r['original_sources_unchanged']=all(digest(source/p)==h for p,h in provenance.items());r['classification']=status if r['original_sources_unchanged'] else 'upstream-input-changed'
        for n in ('coreclr','native'):
            if n in r['steps']:
                for e in ('log','err'):r['steps'][n][e+'_tail']=(out/(n+'.'+e)).read_text(errors='replace')[-4000:].replace(str(Path.cwd().resolve()),'<workspace>')
        (out/'report.json').write_text(json.dumps(r,indent=2)+'\n');print(status,flush=True);return 0 if status=='adapted-object-determinism-pass' and r['original_sources_unchanged'] else 1
    project=source/'Determinism/Determinism.csproj';managed=out/'managed'
    props=['-p:TargetFramework=net11.0','-p:EnableDefaultCompileItems=false','-p:EmbedUntrackedSources=false',f'-p:PathMap={source}=/_/SmokeTests','-p:EnableAggressiveTrimming=true','-p:NuGetAudit=false','-p:Configuration=Release','-p:TargetArchitecture=x64','-p:TargetsWindows=false','-p:TargetsLinux=true','-p:TargetOS=linux','-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false','-p:PublishAot=false']
    if step('restore',['dotnet','restore',project,*props,'--disable-build-servers','--disable-parallel','--source',out/'empty-feed','-m:1'],300):return finish('managed-restore-failed')
    if step('build',['dotnet','build',project,*props,'--no-restore','--disable-build-servers','-m:1','-o',managed],900):return finish('managed-build-failed')
    dll=managed/'Determinism.dll';r['managed_sha256']=digest(dll)
    def tree(p):
        if not p.is_dir():raise RuntimeError(p)
        return {str(f.relative_to(p)):digest(f) for f in p.rglob('*') if f.is_file()}
    reference_tree=tree(reference.parent.parent/'generated/native');r['object_runs']={}
    for label,jobs,name in [('parallel',x.parallel_jobs,'baseline.object'),('serial',1,'compare.object')]:
        run=out/label;gen=run/'generated';native=run/'native';run.mkdir()
        if step(label+'-export',[tool,dll,'--platform','linux','--target','x64','--runtime-pack',pack,'--reflection-discovery','retained','--reflection-members','roots','--jobs',jobs,'-o',gen],7200):return finish(label+'-export-failed')
        m=json.loads((gen/'windaot.json').read_text());assert m['assemblies'][0]['Sha256'].lower()==r['managed_sha256'] and m['runtimePack']['manifestSha256'].lower()==digest(pack/'windaot-runtime.json')
        if tree(gen/'native')!=reference_tree:return finish(label+'-runtime-export-source-mismatch')
        if shutil.disk_usage(out).free<x.minimum_free_mib*1024*1024:return finish(label+'-native-build-not-started-insufficient-disk')
        flags=f'-ffile-prefix-map={run}=/_/determinism -fdebug-prefix-map={run}=/_/determinism -fmacro-prefix-map={run}=/_/determinism'
        if step(label+'-configure',['cmake','-S',gen,'-B',native,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release','-DDN2CPP_PCH=OFF','-DDN2CPP_RUNTIME_EXPORT='+str(reference),'-DCMAKE_CXX_FLAGS='+flags],900):return finish(label+'-configure-failed')
        if step(label+'-compile',['cmake','--build',native,'--target','app','--parallel',jobs],14400):return finish(label+'-compile-failed')
        objects=native/'native/runtime/CMakeFiles/program.dir';members=sorted(objects.rglob('*.o'),key=lambda f:f.relative_to(objects).as_posix());assert members
        if step(label+'-combine-actual-objects',['ld','-r','--build-id=none','-o',out/name,*members],600):return finish(label+'-combine-failed')
        report={'jobs':jobs,'manifest_sha256':digest(gen/'SHA256SUMS'),'generated_files':tree(gen/'generated'),'object_hashes':{f.relative_to(objects).as_posix():digest(f) for f in members},'combined_sha256':digest(out/name),'combined_bytes':(out/name).stat().st_size,'native_sha256':digest(native/'bin'/'Determinism')}
        r['object_runs'][label]=report
        (out/'progress.json').write_text(json.dumps(r,indent=2)+'\n')
    r['combined_objects_identical']=r['object_runs']['parallel']['combined_sha256']==r['object_runs']['serial']['combined_sha256'];r['generated_files_identical']=r['object_runs']['parallel']['generated_files']==r['object_runs']['serial']['generated_files'];r['individual_objects_identical']=r['object_runs']['parallel']['object_hashes']==r['object_runs']['serial']['object_hashes']
    r['coreclr_matches_expected']=step('coreclr',['dotnet',dll],180)==EXPECTED;r['native_matches_expected']=step('native',[out/'parallel/native/bin/Determinism'],180)==EXPECTED
    return finish('adapted-object-determinism-pass' if r['native_matches_expected'] and r['combined_objects_identical'] else 'adapted-object-determinism-failed')
if __name__=='__main__':resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
