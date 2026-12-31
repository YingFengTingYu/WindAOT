#!/usr/bin/env python3
"""Continue a verified smoke export with a fresh native runtime when reuse is incompatible."""
import argparse, json, os, resource, shutil, subprocess, time
from pathlib import Path
from check_runtime112629 import digest

def main():
    a=argparse.ArgumentParser(description=__doc__);a.add_argument('--out',type=Path,required=True);a.add_argument('--jobs',type=int,default=2);a.add_argument('--minimum-free-mib',type=int,default=100);x=a.parse_args();out=x.out.resolve();p=out/'report.json';r=json.loads(p.read_text())
    assert r['classification']=='runtime-export-source-mismatch' and r['original_sources_unchanged'] and r['steps']['export']['exit']==0
    assert all(digest(out/'src'/f)==h for f,h in r['source_sha256'].items())
    native=out/'native';assert not native.exists();generated=out/'generated';m=json.loads((generated/'windaot.json').read_text());assert m['version']==r['implementation_version'] and m['assemblies'][0]['Sha256'].lower()==r['managed_sha256']
    if shutil.disk_usage(out).free < x.minimum_free_mib*1024*1024:raise RuntimeError('insufficient disk before standalone native build')
    r['resume_reason']='runtime export source mismatch; retained original verified managed/export artifacts, building target-specific runtime from generated source'
    r['initial_classification']=r['classification'];r['build_only_policy']['precompiled_headers']=False
    env=os.environ.copy();env.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1')
    def step(n,cmd,timeout=1800):
        start=time.monotonic();print(n,' '.join(map(str,cmd)),flush=True)
        with (out/(n+'.log')).open('wb') as stdout,(out/(n+'.err')).open('wb') as stderr:
            try:status=subprocess.run(list(map(str,cmd)),cwd=out,env=env,stdout=stdout,stderr=stderr,timeout=timeout).returncode
            except subprocess.TimeoutExpired:status=124
        r['steps'][n]={'exit':status,'seconds':round(time.monotonic()-start,2),'stdout_sha256':digest(out/(n+'.log')),'stderr_sha256':digest(out/(n+'.err'))};return status
    def finish(status):
        r['classification']=status;r['original_sources_unchanged']=all(digest(out/'src'/f)==h for f,h in r['source_sha256'].items())
        if 'native' in r['steps']:
            for e in ('log','err'):r['steps']['native'][e+'_tail']=(out/('native.'+e)).read_text(errors='replace')[-10000:].replace(str(Path.cwd().resolve()),'<workspace>')
        p.write_text(json.dumps(r,indent=2)+'\n');print(status,flush=True);return 0 if status=='pass' and r['original_sources_unchanged'] else 1
    if step('configure',['cmake','-S',generated,'-B',native,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release','-DDN2CPP_PCH=OFF'],900):return finish('native-configure-failed')
    if step('compile',['cmake','--build',native,'--target','app','--parallel',x.jobs],14400):return finish('native-compile-failed')
    exe=native/'bin'/r['properties']['AssemblyName'];r['native_sha256']=digest(exe);r['native_bytes']=exe.stat().st_size
    code=step('native',[exe],180);r['native_matches_expected']=code==r['expected_exit'];return finish('pass' if r['native_matches_expected'] else 'native-execution-failed')
if __name__=='__main__':resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
