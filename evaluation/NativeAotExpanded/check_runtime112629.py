#!/usr/bin/env python3
"""Run the unchanged official Runtime112629 NativeAOT regression with its pinned Xunit fork."""
import argparse, hashlib, json, os, resource, subprocess, tarfile, time, zipfile
from pathlib import Path

COMMIT = 'ee358105ac01d75539f3b08a5afd8230664af4ff'
ARCHIVE_SHA = 'ff91e86727a1ce1cf744b25797ef7ae2046dc4c652ff8211647022d1e254fa86'
ASSERT_VERSION = '3.2.2-beta.26257.113'
ASSERT_SHA = 'ed5e94b5fd726cf3a737e393ce46453cf479003ad46b13fecc4c4c19a892b699'
ASSERT_URL = 'https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-eng/nuget/v3/flat2/microsoft.dotnet.xunitassert/3.2.2-beta.26257.113/microsoft.dotnet.xunitassert.3.2.2-beta.26257.113.nupkg'
BASE = f'runtime-{COMMIT}/'
TEST_PATH = 'src/tests/nativeaot/Regressions/Runtime112629/'
FILES = ('AssemblyWithDot/AssemblyWithDot.csproj', 'AssemblyWithDot/TestType.cs',
         'AssemblyWithUnderscore/AssemblyWithUnderscore.csproj', 'AssemblyWithUnderscore/TestType.cs',
         'Runtime112629.csproj', 'Runtime112629.cs')
EXPECTED = 100

def digest(p):
    with p.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()

def main():
    a = argparse.ArgumentParser(description=__doc__)
    for n in ('archive', 'assert-package', 'tool', 'runtime-pack', 'out'):
        a.add_argument('--'+n, type=Path, required=True)
    a.add_argument('--jobs', type=int, default=2)
    x = a.parse_args()
    archive, package, tool, pack, out = [getattr(x, n).resolve() for n in ('archive','assert_package','tool','runtime_pack','out')]
    if digest(archive) != ARCHIVE_SHA or digest(package) != ASSERT_SHA:
        a.error('Archive or exact upstream Xunit package SHA-256 mismatch')
    out.mkdir(parents=True, exist_ok=False)
    source = out/'src'; source.mkdir()
    files = {BASE+TEST_PATH+p:p for p in FILES}
    files.update({BASE+p:p for p in ('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')})
    provenance = {}
    with tarfile.open(archive, 'r|gz') as t:
        for m in t:
            relative = files.pop(m.name, None)
            if relative is None: continue
            assert m.isfile()
            p = source/relative; p.parent.mkdir(parents=True, exist_ok=True)
            p.write_bytes(t.extractfile(m).read()); provenance[relative] = digest(p)
            if not files: break
    if files: raise RuntimeError(f'Missing source files: {files}')
    # The original runtime repository supplies these SDK and Xunit settings globally.
    # Supply only those prerequisites here, in a separate adapter file, not a replacement project.
    (out/'Directory.Build.props').write_text('''<Project>
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <EnableAggressiveTrimming>true</EnableAggressiveTrimming>
    <PublishAot>false</PublishAot>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup Condition="'$(MSBuildProjectName)' == 'Runtime112629'">
    <PackageReference Include="Microsoft.DotNet.XUnitAssert" Version="3.2.2-beta.26257.113" />
  </ItemGroup>
</Project>
''')
    host = os.environ.copy(); host.update(DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1', DOTNET_CLI_USE_MSBUILD_SERVER='0', MSBUILDDISABLENODEREUSE='1')
    (out/'nuget').mkdir(); host['NUGET_PACKAGES'] = str(out/'nuget')
    report = {'upstream_commit': COMMIT, 'archive_sha256': ARCHIVE_SHA, 'test':TEST_PATH+'Runtime112629.csproj',
              'original_source_sha256':provenance,'adapter_props_sha256':digest(out/'Directory.Build.props'),
              'assert_package':{'version':ASSERT_VERSION,'sha256':ASSERT_SHA,'source':ASSERT_URL},
              'tool_sha256':digest(tool),'target':'linux-x64','expected_exit':EXPECTED,'steps':{}}
    def step(name, command, timeout=1800):
        started=time.monotonic(); print(name, ' '.join(map(str,command)),flush=True)
        with (out/(name+'.log')).open('wb') as stdout, (out/(name+'.err')).open('wb') as stderr:
            try: status=subprocess.run(list(map(str,command)),cwd=out,env=host,stdout=stdout,stderr=stderr,timeout=timeout).returncode
            except subprocess.TimeoutExpired: status=124
        report['steps'][name]={'exit':status,'seconds':round(time.monotonic()-started,2)}; return status
    def finish(status):
        report['classification']=status
        report['original_sources_unchanged']=all(digest(source/p)==h for p,h in provenance.items())
        (out/'report.json').write_text(json.dumps(report,indent=2)+'\n')
        print(status,flush=True); return 0 if status=='pass' and report['original_sources_unchanged'] else 1
    project=source/'Runtime112629.csproj'; managed=out/'managed'; generated=out/'generated'; native=out/'native'
    if step('restore',['dotnet','restore',project,'--disable-build-servers','--disable-parallel','--source',package.parent,'-m:1'],300): return finish('managed-restore-failed')
    if step('managed-build',['dotnet','build',project,'--no-restore','--disable-build-servers','-m:1','-c','Release','-o',managed],600): return finish('managed-build-failed')
    dll=managed/'Runtime112629.dll'; report['managed_hashes']={p.name:digest(p) for p in managed.glob('*.dll')}
    assert all(n in report['managed_hashes'] for n in ('Runtime112629.dll','A.B.dll','A_B.dll','xunit.assert.dll'))
    with zipfile.ZipFile(package) as z: assert hashlib.sha256(z.read('lib/net10.0/xunit.assert.dll')).hexdigest()==report['managed_hashes']['xunit.assert.dll']
    report['coreclr_matches_expected']=step('coreclr',['dotnet',dll],120)==EXPECTED
    if step('export',[tool,dll,'--platform','linux','--target','x64','--runtime-pack',pack,'--jobs',x.jobs,'-o',generated],3600): return finish('windaot-export-failed')
    manifest=json.loads((generated/'windaot.json').read_text()); report['implementation_version']=manifest['version'];report['runtime_pack']=manifest['runtimePack'];report['target_profile']=manifest['targetProfile']
    if step('configure',['cmake','-S',generated,'-B',native,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release'],900): return finish('native-configure-failed')
    if step('compile',['cmake','--build',native,'--target','app','--parallel',x.jobs],7200): return finish('native-compile-failed')
    exe=native/'bin'/'Runtime112629'; report['native_sha256']=digest(exe); report['native_bytes']=exe.stat().st_size
    first=step('native-0',[exe],120);second=step('native-1',[exe],120)
    report['native_matches_expected']=first==second==EXPECTED; return finish('pass' if report['native_matches_expected'] else 'native-execution-failed')
if __name__=='__main__':
    resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
