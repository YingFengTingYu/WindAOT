#!/usr/bin/env python3
"""Run original official NativeAOT StartupHook without changing its environment or assertions."""
import argparse, hashlib, json, os, resource, subprocess, tarfile, time
from pathlib import Path
from check_runtime112629 import COMMIT, ARCHIVE_SHA, BASE, digest

TEST_PATH='src/tests/nativeaot/StartupHook/'
FILES=('StartupHook.csproj','StartupHook.cs')
EXPECTED=100

def main():
    a=argparse.ArgumentParser(description=__doc__)
    for n in ('archive','tool','runtime-pack','out'):
        a.add_argument('--'+n,type=Path,required=True)
    a.add_argument('--runtime-export',type=Path,help='Optional identical compiler-generated runtime CMake export')
    a.add_argument('--jobs',type=int,default=2)
    x=a.parse_args(); archive,tool,pack,out=[getattr(x,n).resolve() for n in ('archive','tool','runtime_pack','out')]
    if digest(archive)!=ARCHIVE_SHA: a.error('Pinned upstream archive SHA-256 mismatch')
    out.mkdir(parents=True,exist_ok=False);source=out/'src';source.mkdir()
    files={BASE+TEST_PATH+p:p for p in FILES};files.update({BASE+p:p for p in ('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')});provenance={}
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
    host=os.environ.copy();host.update(DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1', DOTNET_CLI_USE_MSBUILD_SERVER='0', MSBUILDDISABLENODEREUSE='1')
    host.pop('DOTNET_STARTUP_HOOKS',None);run_env=host.copy();run_env['DOTNET_STARTUP_HOOKS']='StartupHook'
    (out/'nuget').mkdir();(out/'empty-feed').mkdir();host['NUGET_PACKAGES']=str(out/'nuget');run_env['NUGET_PACKAGES']=host['NUGET_PACKAGES']
    r={'upstream_commit':COMMIT,'archive_sha256':ARCHIVE_SHA,'test':TEST_PATH+'StartupHook.csproj','original_source_sha256':provenance,'adapter_props_sha256':digest(out/'Directory.Build.props'),'tool_sha256':digest(tool),'target':'linux-x64','expected_exit':EXPECTED,'original_test_environment':{'DOTNET_STARTUP_HOOKS':'StartupHook'},'original_startup_hook_support_property':True,'steps':{}}
    def step(n,cmd,timeout=1800,env=host):
        start=time.monotonic();print(n,' '.join(map(str,cmd)),flush=True)
        with (out/(n+'.log')).open('wb') as stdout,(out/(n+'.err')).open('wb') as stderr:
            try:status=subprocess.run(list(map(str,cmd)),cwd=out,env=env,stdout=stdout,stderr=stderr,timeout=timeout).returncode
            except subprocess.TimeoutExpired:status=124
        r['steps'][n]={'exit':status,'seconds':round(time.monotonic()-start,2)};return status
    def finish(status):
        r['classification']=status;r['original_sources_unchanged']=all(digest(source/p)==h for p,h in provenance.items());(out/'report.json').write_text(json.dumps(r,indent=2)+'\n');print(status,flush=True);return 0 if status=='pass' and r['original_sources_unchanged'] else 1
    project=source/'StartupHook.csproj';managed=out/'managed';generated=out/'generated';native=out/'native'
    if step('restore',['dotnet','restore',project,'--disable-build-servers','--disable-parallel','--source',out/'empty-feed','-m:1'],300):return finish('managed-restore-failed')
    if step('managed-build',['dotnet','build',project,'--no-restore','--disable-build-servers','-m:1','-c','Release','-o',managed],600):return finish('managed-build-failed')
    dll=managed/'StartupHook.dll';r['managed_sha256']=digest(dll);r['runtimeconfig']=json.loads((managed/'StartupHook.runtimeconfig.json').read_text())
    r['coreclr_matches_expected']=step('coreclr-original-environment',['dotnet',dll],120,run_env)==EXPECTED
    if step('export',[tool,dll,'--platform','linux','--target','x64','--runtime-pack',pack,'--jobs',x.jobs,'-o',generated],3600):return finish('windaot-export-failed')
    manifest=json.loads((generated/'windaot.json').read_text());r['implementation_version']=manifest['version'];r['runtime_pack']=manifest['runtimePack'];r['target_profile']=manifest['targetProfile']
    flags=['-DCMAKE_BUILD_TYPE=Release']
    if x.runtime_export:
        runtime=x.runtime_export.resolve();reference=runtime.parent.parent/'generated'/'native';target=generated/'native'
        def tree(d):
            if not d.is_dir(): raise RuntimeError(f'Missing runtime source directory: {d}')
            return {str(p.relative_to(d)):digest(p) for p in d.rglob('*') if p.is_file()}
        if tree(reference)!=tree(target):return finish('runtime-export-source-mismatch')
        flags.append(f'-DDN2CPP_RUNTIME_EXPORT={runtime}');r['runtime_export_sha256']=digest(runtime)
    if step('configure',['cmake','-S',generated,'-B',native,'-G','Ninja',*flags],900):return finish('native-configure-failed')
    if step('compile',['cmake','--build',native,'--target','app','--parallel',x.jobs],7200):return finish('native-compile-failed')
    exe=native/'bin'/'StartupHook';r['native_sha256']=digest(exe);r['native_bytes']=exe.stat().st_size
    first=step('native-0',[exe],120,run_env);second=step('native-1',[exe],120,run_env);r['native_matches_expected']=first==second==EXPECTED
    # A runtime that cannot map the original host startup-hook contract did not pass.
    # Keep the observed native result, without presenting it as equivalent configuration.
    return finish('pass' if r['native_matches_expected'] else 'native-startup-hook-contract-not-satisfied')
if __name__=='__main__':
    resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
