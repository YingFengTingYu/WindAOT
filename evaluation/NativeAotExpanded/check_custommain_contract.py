#!/usr/bin/env python3
"""Stage original CustomMain native companions; distinguish unsupported host contracts from runtime failures."""
import argparse, json, os, re, resource, subprocess, tarfile, time
from pathlib import Path
from check_runtime112629 import COMMIT, ARCHIVE_SHA, BASE, digest

CASES=('CustomMain','CustomMainWithStubExe')
def main():
    a=argparse.ArgumentParser(description=__doc__)
    for n in ('archive','tool','runtime-pack','out'):
        a.add_argument('--'+n,type=Path,required=True)
    a.add_argument('--case',choices=CASES,required=True);a.add_argument('--jobs',type=int,default=2)
    x=a.parse_args();archive,tool,pack,out=[getattr(x,n).resolve() for n in ('archive','tool','runtime_pack','out')];case=x.case
    if digest(archive)!=ARCHIVE_SHA:a.error('Pinned upstream archive SHA-256 mismatch')
    out.mkdir(parents=True,exist_ok=False);source=out/'src';source.mkdir();prefix=f'src/tests/nativeaot/{case}/';source_files=(f'{case}.csproj',f'{case}.cs',f'{case}Native.cpp','CMakeLists.txt')
    files={BASE+prefix+p:p for p in source_files};files.update({BASE+p:p for p in ('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')});provenance={}
    with tarfile.open(archive,'r|gz') as t:
        for m in t:
            rel=files.pop(m.name,None)
            if rel is None:continue
            assert m.isfile();p=source/rel;p.write_bytes(t.extractfile(m).read());provenance[rel]=digest(p)
            if not files:break
    if files:raise RuntimeError(f'Missing source files: {files}')
    (out/'Directory.Build.props').write_text('''<Project><PropertyGroup>
  <TargetFramework>net11.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  <EnableAggressiveTrimming>true</EnableAggressiveTrimming><PublishAot>false</PublishAot><NuGetAudit>false</NuGetAudit>
</PropertyGroup></Project>\n''')
    host=os.environ.copy();host.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_CLI_USE_MSBUILD_SERVER='0',MSBUILDDISABLENODEREUSE='1');(out/'nuget').mkdir();(out/'empty-feed').mkdir();host['NUGET_PACKAGES']=str(out/'nuget')
    report={'upstream_commit':COMMIT,'archive_sha256':ARCHIVE_SHA,'test':prefix+case+'.csproj','original_source_sha256':provenance,'adapter_props_sha256':digest(out/'Directory.Build.props'),'tool_sha256':digest(tool),'target':'linux-x64','expected_exit':100,'original_required_contract':{'CustomNativeMain':True,'NativeLib':'Shared' if case=='CustomMainWithStubExe' else 'static companion','managedEntrypoint':'__managed__Main','nativeExport':'IncrementExitCode'},'steps':{}}
    def step(n,cmd,timeout=1800):
        start=time.monotonic(); print(n,' '.join(map(str,cmd)),flush=True)
        with (out/(n+'.log')).open('wb') as stdout,(out/(n+'.err')).open('wb') as stderr:
            try:status=subprocess.run(list(map(str,cmd)),cwd=out,env=host,stdout=stdout,stderr=stderr,timeout=timeout).returncode
            except subprocess.TimeoutExpired:status=124
        report['steps'][n]={'exit':status,'seconds':round(time.monotonic()-start,2)};return status
    def finish(status):
        report['classification']=status;report['original_sources_unchanged']=all(digest(source/p)==h for p,h in provenance.items());(out/'report.json').write_text(json.dumps(report,indent=2)+'\n');print(status,flush=True);return 1
    project=source/(case+'.csproj');managed=out/'managed';generated=out/'generated';companion=out/'companion'
    if step('restore',['dotnet','restore',project,'--disable-build-servers','--disable-parallel','--source',out/'empty-feed','-m:1'],300):return finish('managed-restore-failed')
    if step('managed-build',['dotnet','build',project,'--no-restore','--disable-build-servers','-m:1','-c','Release','-o',managed],600):return finish('managed-build-failed')
    dll=managed/(case+'.dll');report['managed_sha256']=digest(dll)
    # Build the unchanged CMake child with upstream Linux runner's parent configuration.
    wrapper=out/'companion-wrapper';wrapper.mkdir();(wrapper/'CMakeLists.txt').write_text('cmake_minimum_required(VERSION 3.16)\nproject(OfficialNativeCompanion LANGUAGES CXX)\nset(CLR_CMAKE_TARGET_UNIX ON)\nadd_subdirectory("../src" native)\n')
    if step('companion-configure',['cmake','-S',wrapper,'-B',companion,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release'],300):return finish('native-companion-configure-failed')
    if step('companion-build',['cmake','--build',companion,'--target',case+'Native','--parallel',x.jobs],300):return finish('native-companion-build-failed')
    image=companion/'native'/('libCustomMainNative.a' if case=='CustomMain' else 'CustomMainWithStubExeNative');report['original_native_companion_sha256']=digest(image)
    if step('companion-symbols',['nm','-u',image],60)==0: report['original_native_companion_undefined_symbols']=(out/'companion-symbols.log').read_text().splitlines()
    if step('export-default-contract',[tool,dll,'--platform','linux','--target','x64','--runtime-pack',pack,'--jobs',x.jobs,'-o',generated],3600):return finish('windaot-export-failed')
    manifest=json.loads((generated/'windaot.json').read_text());report['implementation_version']=manifest['version'];report['runtime_pack']=manifest['runtimePack'];report['target_profile']=manifest['targetProfile']
    emitted='\n'.join(p.read_text(errors='replace') for p in (generated/'generated').glob('*.cpp'))
    report['default_generated_contract']={'has_managed_entrypoint_symbol':'__managed__Main' in emitted,'has_increment_export':bool(re.search(r'(?:extern\s+"C"|DN2CPP_UCO_EXPORT)[^;\n]*\bIncrementExitCode\s*\(',emitted)),'has_default_main':bool(re.search(r'\bint\s+main\s*\(',emitted))}
    report['default_generated_contract']['generated_main_source_sha256']=digest(generated/'generated/generated.cpp')
    # An ordinary managed-main executable is not the original test. Do not substitute one,
    # or generate a fake ABI shim. This is an actual export diagnostic, not native execution.
    report['native_executed']=False
    return finish('custom-native-main-contract-not-mapped' if not report['default_generated_contract']['has_managed_entrypoint_symbol'] else 'custom-native-main-linkage-review-required')
if __name__=='__main__':
    resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
