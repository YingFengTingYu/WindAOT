#!/usr/bin/env python3
"""Evaluate untouched remaining upstream projects and record specific unavailable contracts."""
import argparse,json,os,resource,subprocess,tarfile,time
from pathlib import Path
from check_runtime112629 import COMMIT, ARCHIVE_SHA, BASE, digest

PREFIX='src/tests/nativeaot/'
CASES={
 'SmokeTests/ControlFlowGuard/ControlFlowGuard.csproj':('upstream-target-excluded','Original CFG test requires Windows and a non-x86 target.'),
 'SmokeTests/MultiModule/MultiModule.csproj':('framework-native-object-prerequisite','Original test requires BuildNativeAotFrameworkObjects=true, IlcMultiModule and separately compiled framework/reference objects.'),
 'SmokeTests/DwarfDump/DwarfDump.csproj':('ilc-debug-info-contract-unmapped','Original test requires SuperFileCheck llvm-dwarfdump and a DWARF unit named il.cpp, then expects 15 to 150 warnings/errors specifically in that ILC unit. WindAOT emits multiple generated C++ units, so renaming units or changing counts would not test the original contract.'),
 'SmokeTests/SharedLibrary/SharedLibrary.csproj':('desktop-shared-native-library-contract-unmapped','Original NativeLib=Shared library has no managed Main; native C++ driver requires exported functions and exact shared-library layout, StackTraceSupport=false. WindAOT CLI exposes Android library mode but no equivalent Linux desktop native-library host mode.'),
 'SmokeTests/TrimmingBehaviors/TrimmingBehaviors.csproj':('external-trimmer-descriptor-substitution-contract-unmapped','Original TestLibrary and shim project references, embedded resource descriptors, external TrimmerRootDescriptor and two --substitution XML files must all be honored; default WindAOT desktop export has no equivalent explicit external substitution interface.'),
 'GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints.csproj':('generated-xunit-runner-and-export-list-contract-unmapped','Original Xunit Fact methods need generated upstream runner and exactly UnmanagedEntryPointsAssembly=ReferencedAssembly1. WindAOT internal compiler/ILDiet support an export assembly list but desktop CLI does not expose it.'),
 'AggregateExecutableLibrary/AggregateLibrary.csproj':('aggregate-executable-library-contract-unmapped','Original IncludeInAggregateExecutable references create a shared native aggregate and executable shims; ordinary separate applications do not test this.'),
 'MobileSmokeTest/MobileSmokeTest.csproj':('upstream-target-excluded','Original project requires Apple mobile target and merged runner; Linux excluded.'),
}
PROPS=('TargetFramework','TargetArchitecture','TargetOS','TargetsWindows','CLRTestTargetUnsupported','BuildNativeAotFrameworkObjects','IlcMultiModule','NativeLib','UseNativeLibPrefix','BuildAsStandalone','StackTraceSupport','StripSymbols','ControlFlowGuard','ReferenceXUnitWrapperGenerator','IlcExportUnmanagedEntrypoints','HasMergedInTests','IlcOrderFile')
ITEMS=('Compile','ProjectReference','TrimmerRootDescriptor','EmbeddedResource','IlcArg','UnmanagedEntryPointsAssembly','CMakeProjectReference')
def main():
    a=argparse.ArgumentParser(description=__doc__);a.add_argument('--archive',type=Path,required=True);a.add_argument('--out',type=Path,required=True);x=a.parse_args();archive=x.archive.resolve();out=x.out.resolve()
    if digest(archive)!=ARCHIVE_SHA:a.error('Pinned archive mismatch')
    out.mkdir(parents=True,exist_ok=False);src=out/'src';src.mkdir();selected={BASE+PREFIX+n:n for n in CASES};selected.update({BASE+PREFIX+n:n for n in ('SmokeTests/DwarfDump/Program.cs','SmokeTests/MultiModule/Library.csproj','SmokeTests/SharedLibrary/SharedLibrary.cs','SmokeTests/SharedLibrary/SharedLibrary.cpp','SmokeTests/SharedLibrary/CMakeLists.txt','SmokeTests/TrimmingBehaviors/Library.csproj','SmokeTests/TrimmingBehaviors/ShimLibrary.csproj','GenerateUnmanagedEntryPoints/ReferencedAssembly1/ReferencedAssembly1.csproj','GenerateUnmanagedEntryPoints/ReferencedAssembly2/ReferencedAssembly2.csproj','GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints.cs','AggregateExecutableLibrary/HelloExe/HelloExe.csproj','AggregateExecutableLibrary/ValidatorExe/ValidatorExe.csproj')});source_hash={}
    with tarfile.open(archive,'r|gz') as t:
        for m in t:
            rel=selected.pop(m.name,None)
            if rel is None:continue
            assert m.isfile();p=src/rel;p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(t.extractfile(m).read());source_hash[rel]=digest(p)
            if not selected:break
    if selected:raise RuntimeError(f'Missing original inputs: {selected}')
    host=os.environ.copy();host.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_CLI_USE_MSBUILD_SERVER='0',MSBUILDDISABLENODEREUSE='1')
    common=['-p:TargetFramework=net11.0','-p:EnableDefaultCompileItems=false','-p:Configuration=Release','-p:TargetArchitecture=x64','-p:TargetsWindows=false','-p:TargetsLinux=true','-p:TargetOS=linux','-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false','-p:PublishAot=false']
    r={'upstream_commit':COMMIT,'archive_sha256':ARCHIVE_SHA,'target':'linux-x64','original_file_hashes':source_hash,'cases':[],'note':'This audit evaluates project contracts only; no execution, failure or pass is claimed.'}
    for n,(classification,reason) in CASES.items():
        p=src/n;label=p.stem;evaluated=out/(label+'-evaluated.json');started=time.monotonic()
        command=['dotnet','msbuild',str(p),*common,'-getProperty:'+','.join(PROPS),'-getItem:'+','.join(ITEMS),'-getResultOutputFile:'+str(evaluated),'-m:1','-nr:false']
        with (out/(label+'.log')).open('wb') as stdout,(out/(label+'.err')).open('wb') as stderr:
            try:code=subprocess.run(command,cwd=out,env=host,stdout=stdout,stderr=stderr,timeout=180).returncode
            except subprocess.TimeoutExpired:code=124
        item={'project':n,'classification':classification,'reason':reason,'native_executed':False,'original_project_evaluation_exit':code,'evaluation_seconds':round(time.monotonic()-started,2)}
        if code==0:
            data=json.loads(evaluated.read_text());item['properties']=data['Properties'];item['items']={k:[v['Identity'].replace(str(src),'<upstream-source>') for v in data['Items'][k]] for k in ITEMS}
            if item['properties']['CLRTestTargetUnsupported'].lower()=='true':item['classification']='upstream-target-excluded' if classification=='upstream-target-excluded' else classification
        else:item['diagnostic']=(out/(label+'.err')).read_text(errors='replace')[-4000:].replace(str(out),'<output>').replace(str(Path.cwd().resolve()),'<workspace>')
        r['cases'].append(item);print(n,item['classification'],code,flush=True)
    r['original_files_unchanged']=all(digest(src/n)==h for n,h in source_hash.items());(out/'report.json').write_text(json.dumps(r,indent=2)+'\n');return 0
if __name__=='__main__':resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
