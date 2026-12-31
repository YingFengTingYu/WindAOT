import hashlib,json,os,pathlib,re,subprocess,sys
b=pathlib.Path(__file__).resolve().parent
name=sys.argv[1]; target=b/'probes'/name; build=b/'probes'/(name+'-build')
elf=build/'bin'/name; s=b/'x86_64-conda-linux-gnu/sysroot'; k=b/'cxx-kit'
repo=b.parent
expected=repo/'regression/x64-retry'/name/'expected.out'
assert expected.is_file()
sha=lambda f:hashlib.sha256(f.read_bytes()).hexdigest()
orig=repo/'recovered/frozen'/name/'input'/(name+'.dll')
old=json.loads((repo/'regression/x64-retry'/name/'result.json').read_text())
assert old['input']==sha(orig)
cmd=[str(s/'lib64/ld-linux-x86-64.so.2'),'--library-path',str(k/'lib')+':'+str(s/'lib64'),str(elf)]
env={k:v for k,v in os.environ.items() if k not in ('LD_LIBRARY_PATH','DOTNET_ROOT')}
env['PATH']='/nonexistent'
env['DOTNET_SYSTEM_GLOBALIZATION_INVARIANT']='1'
qemu=len(sys.argv)>2 and sys.argv[2]=='qemu'
if qemu: cmd.insert(0,str(repo/'recovered/toolchains/qemu/usr/bin/qemu-x86_64'))
logs=b/'probes'/(name+('-qemu-results' if qemu else '-results'));logs.mkdir(exist_ok=True)
results=[]
for mode,extra in [('default-0',{}),('default-1',{})]+([('stop-the-world',{'DN2CPP_GC_STATS':'1','DN2CPP_GC_INCREMENTAL':'0'}),('incremental',{'DN2CPP_GC_STATS':'1','DN2CPP_GC_INCREMENTAL':'1'})] if name=='Portability' else []):
 p=subprocess.run(cmd,cwd=logs,env={**env,**extra},input=b'',capture_output=True,timeout=120)
 (logs/(mode+'.out')).write_bytes(p.stdout);(logs/(mode+'.err')).write_bytes(p.stderr)
 r={'mode':mode,'exit':p.returncode,'sha256':sha(logs/(mode+'.out')),'matches':p.stdout==expected.read_bytes()}
 if extra:
  stats=p.stderr.decode(errors='replace')
  version=re.search(r'^\[dn2cpp\] GC version: ([0-9.]+)$',stats,re.M)
  active=re.findall(r'^\[dn2cpp\] GC mode: ([a-z-]+)\b',stats,re.M)
  count=re.search(r'^collections \(GC_no\): (\d+)$',stats,re.M)
  r['gc_stats']={'version':version[1] if version else None,'active':active,'collections':int(count[1]) if count else None,'valid':bool(version and active==[mode] and count and int(count[1])>=5)}
 results.append(r)
lo=subprocess.run(cmd[:-1]+['--list',str(elf)],env=env,capture_output=True,text=True,check=True)
(logs/'loader.log').write_text(lo.stdout)
vers=subprocess.check_output(['readelf','-W','--version-info',str(elf)],text=True).partition('Version needs section')[2]
v=re.findall(r'Name: GLIBC_([\d.]+)',vers)
manifest=json.loads((target/'windaot.json').read_text())
result={'name':name,'implementation':manifest['version'],'target':manifest['targetProfile'],'runtime_pack':manifest['runtimePack'],'input_sha256':sha(orig),'expected_sha256':sha(expected),'image_sha256':sha(elf),'bytes':elf.stat().st_size,'glibc':max(v,key=lambda x:tuple(map(int,x.split('.')))),'glibc_target':'2.12','execution_environment':'qemu x86-64 user' if qemu else 'native host kernel','loader':lo.stdout,'results':results,'pass':all(r['exit']==0 and r['matches'] and r.get('gc_stats',{}).get('valid',True) for r in results)}
(logs/'result.json').write_text(json.dumps(result,indent=2)+'\n')
print(json.dumps(result,indent=2));sys.exit(0 if result['pass'] else 1)
