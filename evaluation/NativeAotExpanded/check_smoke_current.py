#!/usr/bin/env python3
"""Recheck unchanged official Linux, macOS or iOS smoke projects on a fixed WindAOT version."""
import argparse, hashlib, json, os, resource, subprocess, sys, tarfile, time, shutil
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'NativeAotSmokeTests'))
from check import COMMIT, ARCHIVE_SHA256, PREFIX, PROJECTS, EXPECTED_EXIT, sha

PROJECTS={**PROJECTS,'Win32Resources/Win32Resources':['Win32Resources/'+n for n in ('Win32Resources.csproj','Win32Resources.cs','test.res')]}
PROJECTS.update({f'HardwareIntrinsics/{n}':[f'HardwareIntrinsics/{n}.csproj','HardwareIntrinsics/Program.cs'] for n in ('X64Avx','X64Avx_NoAvx2','X64Avx2','X64Avx512','X64Avx512_VectorT512','X64Avx10v2')})
PROPS=('AssemblyName','TargetFramework','TargetArchitecture','TargetsWindows','CLRTestTargetUnsupported','DefineConstants','AllowUnsafeBlocks','Features','ServerGarbageCollection','UseSystemResourceKeys','InvariantGlobalization','IlcTrimMetadata','StackTraceSupport','StackTraceLineNumberSupport','IlcOrderFile','Win32Resource','EnableAggressiveTrimming','Optimize','EmbedUntrackedSources','DebugType')
ITEMS=('Compile','CMakeProjectReference','RdXmlFile','IlcArg')

def main():
    a=argparse.ArgumentParser(description=__doc__)
    for n in ('archive','tool','out'):a.add_argument('--'+n,type=Path,required=True)
    packs=a.add_mutually_exclusive_group(required=True)
    packs.add_argument('--runtime-pack',type=Path)
    packs.add_argument('--external-runtime-pack',type=Path,help='Sealed implementation pack for the selected RID')
    a.add_argument('--min-os',help='Apple deployment version for the WindAOT image')
    a.add_argument('--apple-sdk',help='Apple SDK version for the WindAOT image')
    a.add_argument('--project',choices=PROJECTS,required=True);a.add_argument('--runtime-export',type=Path);a.add_argument('--jobs',type=int,default=2);a.add_argument('--gc-both',action='store_true');a.add_argument('--minimum-free-mib',type=int,default=100)
    a.add_argument('--rid',choices=('linux-x64','osx-arm64','osx-x64','ios-arm64','iossimulator-arm64','iossimulator-x64'),default='linux-x64')
    mode=a.add_mutually_exclusive_group()
    mode.add_argument('--build-only',action='store_true',help='Inspect an Apple Mach-O without executing it')
    mode.add_argument('--simulator',metavar='UDID',help='Use simctl spawn on the only booted iOS simulator')
    a.add_argument('--coreclr-host',type=Path,help='Use this dotnet executable for the desktop CoreCLR control only')
    a.add_argument('--nativeaot-control',action='store_true',help='Run the matching .NET 11.0.1 SDK NativeAOT control using the local NuGet cache')
    x=a.parse_args()
    platform,cpu=x.rid.split('-')
    mobile=platform in ('ios','iossimulator')
    apple=platform=='osx' or mobile
    if not apple and (x.min_os or x.apple_sdk):
        a.error('Apple deployment options require an Apple RID')
    if x.simulator and platform!='iossimulator':a.error('--simulator requires an iossimulator RID')
    if mobile and not (x.build_only or x.simulator):a.error('Use --build-only or specify --simulator UDID')
    if x.build_only and (not apple or x.gc_both or x.nativeaot_control):
        a.error('--build-only is for Apple targets without execution options')
    if x.nativeaot_control and mobile:a.error('The .NET NativeAOT SDK control requires a desktop RID')
    if x.coreclr_host and (x.build_only or mobile or not x.coreclr_host.is_file()):
        a.error('--coreclr-host requires an existing dotnet executable and a desktop run')
    arch='x86_64' if cpu=='x64' else cpu
    def apple_arch(image):
        return subprocess.check_output(['xcrun','lipo','-archs',image],text=True).strip()

    def check_simulator():
        if x.simulator:
            inventory=json.loads(subprocess.check_output(['xcrun','simctl','list','devices','booted','-j']))
            active=[(runtime,d['udid']) for runtime,rows in inventory['devices'].items()
                    for d in rows if d['state']=='Booted']
            if len(active)!=1 or '.iOS-' not in active[0][0] or active[0][1]!=x.simulator:
                a.error('Specify the UDID of the only booted iOS simulator')
    check_simulator()
    archive,tool,out=[getattr(x,n).resolve() for n in ('archive','tool','out')]
    pack=(x.runtime_pack or x.external_runtime_pack).resolve()
    pack_flag='--runtime-pack' if x.runtime_pack else '--external-runtime-pack'
    if sha(archive)!=ARCHIVE_SHA256:a.error('Pinned archive mismatch')
    out.mkdir(parents=True,exist_ok=False);source=out/'src';source.mkdir()
    files={PREFIX+n:n for n in PROJECTS[x.project]};files.update({f'runtime-{COMMIT}/'+n:n for n in ('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')});provenance={}
    with tarfile.open(archive,'r|gz') as t:
        for m in t:
            rel=files.pop(m.name,None)
            if rel is None:continue
            if not m.isfile():raise RuntimeError(m.name)
            p=source/rel;p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(t.extractfile(m).read());provenance[rel]=sha(p)
            if not files:break
    if files:raise RuntimeError(f'Missing archived inputs: {files}')
    host=os.environ.copy();host.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_CLI_USE_MSBUILD_SERVER='0',MSBUILDDISABLENODEREUSE='1')
    for n in ('nuget','empty-feed','empty-home','empty-packages'):(out/n).mkdir()
    host['NUGET_PACKAGES']=str(out/'nuget');wind=dict(host,DOTNET_CLI_HOME=str(out/'empty-home'),NUGET_PACKAGES=str(out/'empty-packages'))
    r={'upstream_commit':COMMIT,'archive_sha256':ARCHIVE_SHA256,'project':x.project,'source_sha256':provenance,'tool_sha256':sha(tool),'target':x.rid,'expected_exit':EXPECTED_EXIT,'steps':{},'official_nativeaot_linux_control':'not attempted on this constrained host; use separate verified Windows NativeAOT control only as cross-platform context, not Linux oracle','build_only_policy':{'precompiled_headers':False,'reason':'conserve disk; code and assertion configuration unchanged'}}
    if apple:
        del r['official_nativeaot_linux_control']
        r['build_only_policy']={'precompiled_headers':True}
        r['execution']='build-only' if x.build_only else 'simctl spawn' if mobile else 'macOS host'
        r['dotnet_processor_count_override']=host.get('DOTNET_PROCESSOR_COUNT')
    if tool.with_suffix('.dll').is_file():r['compiler_assembly_sha256']=sha(tool.with_suffix('.dll'))
    r['implementation_version']=subprocess.check_output([str(tool),'--version'],env=host,text=True).strip()
    def step(n,cmd,timeout=1800,env=host):
        start=time.monotonic();print(n,' '.join(map(str,cmd)),flush=True)
        with(root_log:=out/(n+'.log')).open('wb') as stdout,(out/(n+'.err')).open('wb') as stderr:
            try:status=subprocess.run(list(map(str,cmd)),cwd=out,env=env,stdout=stdout,stderr=stderr,timeout=timeout).returncode
            except subprocess.TimeoutExpired:status=124
            except OSError as error:
                stderr.write((str(error)+'\n').encode());status=126
        r['steps'][n]={'exit':status,'seconds':round(time.monotonic()-start,2),'stdout_sha256':sha(root_log),'stderr_sha256':sha(out/(n+'.err'))};return status
    def finish(status):
        r['original_sources_unchanged']=all((source/p).is_file() and sha(source/p)==h for p,h in provenance.items());r['classification']=status if r['original_sources_unchanged'] else 'upstream-input-changed'
        for n in ('coreclr','nativeaot','native','native-gc-stw','native-gc-incremental','export'):
            if n in r['steps']:
                for e in ('log','err'):
                    p=out/(n+'.'+e);text=p.read_text(errors='replace');r['steps'][n][e+'_tail']=text[-10000:].replace(str(Path.cwd().resolve()),'<workspace>').replace(str(out),'<output>').replace(str(tool.parent),'<compiler>').replace(str(pack),'<runtime-pack>')
        (out/'report.json').write_text(json.dumps(r,indent=2)+'\n');print(r['classification'],flush=True)
        return 0 if r['classification'] in ('pass','linked-only') else 1
    project=source/(x.project+'.csproj');managed=out/'managed';generated=out/'generated';native=out/'native';evaluated=out/'evaluated.json'
    common=['-p:TargetFramework=net11.0','-p:EnableDefaultCompileItems=false','-p:EmbedUntrackedSources=false',f'-p:PathMap={source}=/_/SmokeTests','-p:EnableAggressiveTrimming=true','-p:NuGetAudit=false','-p:Configuration=Release',f'-p:TargetArchitecture={cpu}','-p:TargetsWindows=false',f'-p:TargetsLinux={str(not apple).lower()}','-p:TargetOS='+('ios' if mobile else platform),'-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false','-p:PublishAot=false']
    if mobile:
        common+=['-p:TargetsOSX=false','-p:TargetsAppleMobile=true','-p:TargetsIOS=true']
    elif apple:common+=['-p:TargetsOSX=true','-p:TargetsAppleMobile=false']
    get=['-getProperty:'+','.join(PROPS),'-getItem:'+','.join(ITEMS),'-getResultOutputFile:'+str(evaluated)]
    if step('evaluate',['dotnet','msbuild',project,*common,*get,'-m:1','-nr:false'],300):return finish('project-evaluation-failed')
    data=json.loads(evaluated.read_bytes());cfg=r['properties']=data['Properties'];items=r['items']={k:[j['Identity'] for j in data['Items'][k]] for k in ITEMS}
    if cfg['CLRTestTargetUnsupported'].lower()=='true':return finish('unsupported-upstream-target')
    if x.project.startswith('HardwareIntrinsics/') and x.project!='HardwareIntrinsics/X64Baseline':
        # Original Bash precommands use the host compiler's -march=native preprocessor macros.
        macros=subprocess.run(['cc','-dM','-E','-march=native','-'],input=b'',stdout=subprocess.PIPE,stderr=subprocess.PIPE,check=False)
        needed=b'__AVX512' if 'Avx512' in x.project else b'__AVX2__' if x.project.endswith('Avx2') and not x.project.endswith('NoAvx2') else b'__AVX__'
        r['original_isa_host_precondition']={'macro':needed.decode(),'supported':macros.returncode==0 and needed in macros.stdout}
        if not r['original_isa_host_precondition']['supported']:return finish('unsupported-upstream-host-isa')
        r['configuration_warning']='Original ILC instruction-set/vector-width/size policy is not equivalent to WindAOT default portable x64; any actual execution is policy-contrast diagnostics only.'
    if step('restore',['dotnet','restore',project,*common,'--disable-build-servers','--disable-parallel','--source',out/'empty-feed','-m:1'],300):return finish('managed-restore-failed')
    if step('build',['dotnet','build',project,*common,'--no-restore','--disable-build-servers','-m:1','-o',managed],900):return finish('managed-build-failed')
    name=cfg['AssemblyName'];dll=managed/(name+'.dll');r['managed_sha256']=sha(dll);r['runtime_config']=json.loads((managed/(name+'.runtimeconfig.json')).read_text())['runtimeOptions']
    if items['CMakeProjectReference']:
        if mobile:return finish('unsupported-mobile-companion')
        if len(items['CMakeProjectReference'])!=1 or items['CMakeProjectReference'][0]!='CMakeLists.txt':return finish('unsupported-native-companion')
        wrapper=out/'companion-wrapper';wrapper.mkdir();dep=out/'companion';(wrapper/'CMakeLists.txt').write_text('cmake_minimum_required(VERSION 3.16)\nproject(SmokeCompanion LANGUAGES CXX)\nset(CLR_CMAKE_TARGET_UNIX ON)\nadd_subdirectory("../src/'+project.parent.name+'" native)\n')
        native_options=['-DCMAKE_OSX_ARCHITECTURES='+('arm64' if cpu=='arm64' else 'x86_64')] if apple else []
        # CMake otherwise uses the build host's OS version for the dylib,
        # even if the consumer targets a much earlier macOS release.
        if apple and x.min_os:
            native_options.append('-DCMAKE_OSX_DEPLOYMENT_TARGET='+x.min_os)
        if apple and x.apple_sdk:
            native_options.append('-DCMAKE_OSX_SYSROOT=macosx'+x.apple_sdk)
        if step('companion-configure',['cmake','-S',wrapper,'-B',dep,'-G','Ninja','-DCMAKE_BUILD_TYPE=Release',*native_options],300):return finish('native-companion-configure-failed')
        if step('companion-build',['cmake','--build',dep,'--parallel',x.jobs],300):return finish('native-companion-build-failed')
        libs=sorted((dep/'native').glob('*.dylib' if apple else '*.so'))
        if not libs:return finish('native-companion-missing')
        r['companion']={p.name:sha(p) for p in libs}
        search='DYLD_LIBRARY_PATH' if apple else 'LD_LIBRARY_PATH'
        for env in (host,wind):env[search]=str(dep/'native')+os.pathsep+env.get(search,'')
    if not x.build_only:
        # An ARM64 SDK can cross-compile x64. The same SDK host cannot
        # load the x64 native companion for the managed control.
        coreclr='dotnet'
        if x.coreclr_host:
            coreclr=x.coreclr_host.resolve()
            r['coreclr_host_sha256']=sha(coreclr)
            if apple:
                # Invoke the RID-specific host directly. A system launcher
                # strips DYLD_LIBRARY_PATH used by CMakeProjectReference.
                r['coreclr_host_architectures']=apple_arch(coreclr).split()
                if r['coreclr_host_architectures']!=[arch]:return finish('wrong-coreclr-host-architecture')
        r['coreclr_matches_expected']=step('coreclr',[coreclr,dll],180)==EXPECTED_EXIT
        if mobile:r['coreclr_control_platform']='macOS host (diagnostic only)'
    if x.nativeaot_control:
        # Restore the SDK compiler from the user's pre-populated cache in
        # an isolated build tree. The converter still gets an empty cache.
        control=host.copy()
        control.pop('NUGET_PACKAGES')
        if 'NUGET_PACKAGES' in os.environ:control['NUGET_PACKAGES']=os.environ['NUGET_PACKAGES']
        output=out/'nativeaot-control'
        args=[p for p in common if p!='-p:PublishAot=false']
        args+=['-p:PublishAot=true','-p:RuntimeFrameworkVersion=11.0.1','-p:RuntimeIdentifier='+x.rid,
               '-p:ArtifactsPath='+str(out/'control-build'),'-p:RestoreSources='+str(out/'empty-feed'),
               '-p:PublishDir='+str(output)+'/', '-m:1','-nr:false']
        if x.jobs==1:args.append('-p:IlcSingleThreaded=true')
        if step('nativeaot-publish',['dotnet','msbuild',project,'-restore','-t:Publish',*args],1800,control):
            return finish('nativeaot-control-build-failed')
        r['nativeaot_control_sha256']=sha(output/name)
        if apple and apple_arch(output/name)!=arch:return finish('wrong-nativeaot-control-architecture')
        if step('nativeaot',[output/name],180,control)!=EXPECTED_EXIT:return finish('nativeaot-control-failed')
        r.pop('official_nativeaot_linux_control',None)
    # Use the same policy mapping as Windows official controls; no project-specific exception to assertions.
    members='usage' if cfg['IlcTrimMetadata'].lower()=='false' else 'roots'
    options=['--reflection-discovery','retained','--reflection-members',members];directives=[]
    unmapped={'IlcOrderFile':cfg['IlcOrderFile'],'IlcArg':items['IlcArg'].copy()}
    if apple:
        if x.min_os:options+=['--min-os',x.min_os]
        if x.apple_sdk:options+=['--apple-sdk',x.apple_sdk]
        if mobile:options+=['--apple-entry','managed']
        if '--preinitstatics' in items['IlcArg']:
            options+=['--preinitstatics'];unmapped['IlcArg'].remove('--preinitstatics')
        if cfg['StackTraceLineNumberSupport'].lower()=='true':options+=['--stack-trace-line-numbers']
        if cfg['IlcOrderFile']:
            p=(project.parent/cfg['IlcOrderFile']).resolve()
            if not p.is_relative_to(source) or provenance.get(p.relative_to(source).as_posix())!=sha(p):return finish('order-input-mismatch')
            options+=['--order',str(p)];r['order_sha256']=sha(p);unmapped['IlcOrderFile']=''
    for item in items['RdXmlFile']:
        p=(project.parent/item.replace('\\','/')).resolve()
        if not p.is_relative_to(source) or provenance.get(p.relative_to(source).as_posix())!=sha(p):return finish('rdxml-input-mismatch')
        options+=['--rdxml',str(p)];directives.append(sha(p))
    r['converter_options_policy']={'reflectionDiscovery':'retained','reflectionMembers':members,'rdXmlSha256':directives};r['unmapped_optimization_contracts']=unmapped
    if step('export',[tool,dll,'--platform',platform,'--target',cpu,pack_flag,pack,'--jobs',x.jobs,*options,'-o',generated],7200,wind):return finish('windaot-export-failed')
    m=json.loads((generated/'windaot.json').read_text());r['implementation_version']=m['version'];r['runtime_pack']=m['runtimePack'];r['target_profile']=m['targetProfile'];r['translation_units']=m['translationUnits'];r['runtime_directives']=m.get('runtimeDirectives',[])
    if [f['sha256'].lower() for f in r['runtime_directives']]!=[v.lower() for v in directives]:return finish('rdxml-input-mismatch')
    if 'order_sha256' in r and m.get('methodOrder',{}).get('sha256')!=r['order_sha256']:return finish('order-input-mismatch')
    if m.get('reflectionDiscovery')!='retained' or m.get('reflectionMembers')!=members:return finish('reflection-policy-mismatch')
    if bool(x.external_runtime_pack)!=(r['runtime_pack'].get('origin')=='external'):
        return finish('runtime-pack-origin-mismatch')
    if m['assemblies'][0]['Sha256'].lower()!=r['managed_sha256'] or r['runtime_pack']['manifestSha256'].lower()!=sha(pack/'windaot-runtime.json') or r['runtime_pack']['rid']!=x.rid:return finish('windaot-input-mismatch')
    if cfg['UseSystemResourceKeys'].lower()=='true' and (r['runtime_config'].get('configProperties',{}).get('System.Resources.UseSystemResourceKeys') is not True or m.get('useSystemResourceKeys') is not True):return finish('nativeaot-resource-key-policy-mismatch')
    if cfg['StackTraceSupport'].lower()=='false' and (r['runtime_config'].get('configProperties',{}).get('System.Diagnostics.StackTrace.IsSupported') is not False or m.get('stackTraceSupport') is not False):return finish('nativeaot-stacktrace-stripping-contract-not-mapped')
    if shutil.disk_usage(out).free < x.minimum_free_mib*1024*1024:return finish('native-build-not-started-insufficient-disk')
    flags=['-DCMAKE_BUILD_TYPE=Release']
    if not apple:flags+=['-DDN2CPP_PCH=OFF']
    if x.runtime_export:
        ref=x.runtime_export.resolve();a=ref.parent.parent/'generated/native';b=generated/'native'
        def tree(d):
            if not d.is_dir():raise RuntimeError(d)
            return {str(p.relative_to(d)):sha(p) for p in d.rglob('*') if p.is_file()}
        if tree(a)!=tree(b):return finish('runtime-export-source-mismatch')
        flags.append('-DDN2CPP_RUNTIME_EXPORT='+str(ref));r['runtime_export_sha256']=sha(ref)
    if step('configure',['cmake','-S',generated,'-B',native,'-G','Ninja',*flags],900,wind):return finish('native-configure-failed')
    if step('compile',['cmake','--build',native,'--target','app','--parallel',x.jobs],14400,wind):return finish('native-compile-failed')
    exe=native/'bin'/(name+'.app')/name if mobile else native/'bin'/name
    r['native_sha256']=sha(exe);r['native_bytes']=exe.stat().st_size
    if apple:
        if step('mach-o',['xcrun','vtool','-show-build',exe],60,wind):return finish('mach-o-inspection-failed')
        r['mach_o']=(out/'mach-o.log').read_text().replace(str(out),'<output>')
        expected={'osx':'MACOS','ios':'IOS','iossimulator':'IOSSIMULATOR'}[platform]
        if not any(line.split()==['platform',expected] for line in r['mach_o'].splitlines()):
            return finish('wrong-mach-o-platform')
        versions={parts[0]:parts[1] for line in r['mach_o'].splitlines()
                  if len(parts:=line.split())==2 and parts[0] in ('minos','sdk')}
        def normalized(version):
            fields=list(map(int,version.split('.')))
            return fields+[0]*(3-len(fields))
        for key,requested,field in [('minos',x.min_os,'minOS'),('sdk',x.apple_sdk,'sdkVersion')]:
            selected=r['target_profile'].get(field)
            if requested and (not selected or normalized(selected)!=normalized(requested)):
                return finish('wrong-export-'+key)
            if selected and (key not in versions or normalized(versions[key])!=normalized(selected)):
                return finish('wrong-mach-o-'+key)
        if apple_arch(exe)!=arch:
            return finish('wrong-mach-o-architecture')
        if x.build_only:return finish('linked-only')

    def execute(label,env):
        check_simulator()
        if x.simulator:
            # simctl does not copy arbitrary host environment variables to the child.
            child=dict(env)
            for key in ('DOTNET_PROCESSOR_COUNT','DN2CPP_GC_STATS','DN2CPP_GC_INCREMENTAL'):
                if key in env:child['SIMCTL_CHILD_'+key]=env[key]
            return step(label,['xcrun','simctl','spawn',x.simulator,exe],180,child)
        return step(label,[exe],180,env)
    code=execute('native',wind);r['native_matches_expected']=code==EXPECTED_EXIT
    if x.gc_both:
        for mode,v in [('stw','0'),('incremental','1')]:
            result=execute('native-gc-'+mode,dict(wind,DN2CPP_GC_INCREMENTAL=v,DN2CPP_GC_STATS='1'))
            if code==EXPECTED_EXIT and result!=EXPECTED_EXIT:return finish('native-gc-'+mode+'-failed')
    if x.project=='Exceptions/Exceptions' and code==42:return finish('native-server-gc-prerequisite-unavailable')
    if '--preinitstatics' in items['IlcArg'] and code!=EXPECTED_EXIT:return finish('native-preinitialization-contract-not-satisfied')
    if x.project.startswith('HardwareIntrinsics/'):
        text=(out/'native.log').read_text(errors='replace')
        return finish('native-size-policy-contrast' if 'File size is not in the expected range' in text else 'native-isa-policy-contrast-not-equivalent')
    return finish('pass' if code==EXPECTED_EXIT else 'native-execution-failed')
if __name__=='__main__':
    resource.setrlimit(resource.RLIMIT_CORE,(0,0));raise SystemExit(main())
