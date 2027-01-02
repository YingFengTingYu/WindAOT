#!/usr/bin/env python3
import pathlib, subprocess, json, time, os, hashlib, xml.etree.ElementTree as ET, re, shutil, sys, collections
root=pathlib.Path(__file__).resolve().parent
out=root/'official-batches-v13'; out.mkdir(exist_ok=True)
previous=root/'official-batches'
descriptor_catalog=root/'descriptor-inventory'
inventory=json.loads((root/'official-project-evaluation.json').read_text())
rows=[r for r in inventory['projects'] if r['status']=='linux_candidate']
# Prioritize common cross-platform libraries, then retain the full inventory.
priority=['System.Runtime.CompilerServices.Unsafe.Tests','System.Collections.Tests','System.Memory.Tests','System.Collections.Immutable.Tests','System.Runtime.Extensions.Tests','System.Threading.Tests','System.IO.MemoryMappedFiles.Tests']
def rank(r):
 n=r['properties']['AssemblyName']
 return (priority.index(n) if n in priority else len(priority),r['project'])
rows.sort(key=rank)
opts=['-p:RestoreUseStaticGraphEvaluation=false','-p:_RequiresLiveILLink=false','-p:EnableAotAnalyzer=false','-p:EnableTrimAnalyzer=false','-p:RestoreRecursive=false']
compiler=root/'compiler-integer-log10/windaot.dll'
assert compiler.is_file(), 'validated compiler is missing'
def run(cmd,log,cwd=root,timeout=240):
 start=time.monotonic()
 with log.open('wb') as f:
  try:
   r=subprocess.run([str(x) for x in cmd],cwd=cwd,stdout=f,stderr=subprocess.STDOUT,timeout=timeout)
   return {'exit':r.returncode,'elapsed':round(time.monotonic()-start,2),'log':log.name}
  except subprocess.TimeoutExpired:
   return {'exit':None,'outcome':'timeout','elapsed':round(time.monotonic()-start,2),'log':log.name}
def stats(path):
 if not path.is_file(): return None
 r=ET.parse(path).getroot()
 a=r.attrib
 counts=collections.defaultdict(collections.Counter)
 for t in r.findall('.//test'): counts[t.get('type')+'.'+t.get('method')][t.get('result')]+=1
 return {'assembly':a,'by_method':{k:dict(v) for k,v in counts.items()}}
def item(row):
 name=row['properties']['AssemblyName']; project=row['project']
 tfm=next((f for f in row['linux_tfms'] if f=='net11.0-unix'),row['linux_tfms'][0])
 key=hashlib.sha256(project.encode()).hexdigest()[:12]+'-'+re.sub(r'[^A-Za-z0-9_.-]','_',name)
 w=out/key;w.mkdir(exist_ok=True)
 report=w/'report.json'
 catalog_path=descriptor_catalog/(hashlib.sha256(project.encode()).hexdigest()[:12]+'.json')
 if not catalog_path.exists(): print('DEFERRED descriptor inventory pending',project,flush=True);return
 catalog=json.loads(catalog_path.read_text())
 if catalog.get('state')!='evaluated':print('DEFERRED descriptor evaluation',project,flush=True);return
 old_path=previous/key/'report.json'
 if '--retest-only' in sys.argv and not old_path.exists():return
 if old_path.exists():
  baseline=json.loads(old_path.read_text())
  # The first pass remains evidence; only rerun genuine missing descriptor
  # cases here. Never retry externally denied requests.
  if baseline.get('state') not in ('native_differences','native_no_xml','export_failed','configure_failed','native_build_failed'):return
  known={'eng/testing/ILLink.Descriptor.xunit.xml','eng/testing/default.rd.xml',str(pathlib.Path(project).parent/'default.rd.xml')}
  if not any(e['path'] not in known for e in catalog['descriptors']): return

 if report.exists():
  old=json.loads(report.read_text())
  if old.get('state') not in ('started','managed_built','exported') and ('--retry-incomplete' not in sys.argv or old.get('state') not in ('managed_restore_failed','managed_build_failed','managed_reference_no_xml','native_reference_missing')): return
  if '--retry-incomplete' in sys.argv:
   (w/'previous-report.json').write_text(report.read_text())
 d={'project':project,'assembly':name,'tfm':tfm,'target':'linux-x64','state':'started','phases':{}}
 def save(state=None):
  if state:d['state']=state
  report.write_text(json.dumps(d,indent=2)+'\n')
 def phase(label,cmd,cwd=root,timeout=240):
  v=run(cmd,w/(label+'.log'),cwd,timeout)
  d['phases'][label]=v;save()
  return v['exit']
 save()
 cmd=['bash',root/'upstream-build.sh',project,f'-p:TargetFramework={tfm}',*opts]
 for i in range(3):
  e=phase(f'restore-{i}',cmd+['-t:Restore'],timeout=180)
  if e==0:break
  log=w/f'restore-{i}.log'
  if 'Unable to find package' not in log.read_text(errors='replace'):break
  # The current sandbox denies external NuGet access. Use cached packages only.
  break
 if e!=0:save('managed_restore_failed');return
 if phase('managed-build',cmd+['-p:BuildProjectReferences=false','-t:Build'],timeout=300)!=0:
  if phase('build-support-projects',['python3',root/'support-projects.py',project,tfm],timeout=1200)!=0:save('managed_build_failed');return
  if phase('managed-build-retry',cmd+['-p:BuildProjectReferences=false','-t:Build'],timeout=300)!=0:save('managed_build_failed');return
 # Official runner is compiled through the upstream project file.
 dirs=[p for p in (root/'official-runtime/artifacts/bin').glob('**/publish') if p.parent.name==tfm and (p/(name+'.dll')).exists()]
 if not dirs:save('managed_output_missing');return
 dll=max(dirs,key=lambda p:p.stat().st_mtime)/(name+'.dll')
 d['input_sha256']=hashlib.sha256(dll.read_bytes()).hexdigest()
 d['input_path']=str(dll.relative_to(root));save('managed_built')
 args=['-parallel','none','-notrait','category=failing']
 # Preserve the official publish directory's test data without loading host DLLs
 # as target code. Both baseline and native execution use the same fixtures.
 data_manifest={}
 for src in dll.parent.rglob('*'):
  if not src.is_file() or src.suffix.lower() in ('.dll','.pdb','.so','.dylib','.exe','.a','.lib'): continue
  if src.name.endswith(('.deps.json','.runtimeconfig.json')):continue
  rel=src.relative_to(dll.parent)
  dst=w/rel
  if dst.exists() and dst.read_bytes()!=src.read_bytes():
   raise RuntimeError('test data would overwrite existing file: '+str(rel))
  dst.parent.mkdir(parents=True,exist_ok=True)
  shutil.copy2(src,dst)
  data_manifest[str(rel)]=hashlib.sha256(src.read_bytes()).hexdigest()
 d['test_fixture_sha256']=data_manifest;save()
 # Isolate test working directory. Preserve original runner/filters and all assertions.
 e=phase('reference',[root/'dotnet/dotnet',dll,*args,'-xml',w/'reference.xml'],cwd=w,timeout=300)
 try:d['reference']=stats(w/'reference.xml')
 except Exception as ex:d['reference_parse_error']=str(ex)
 save()
 # Keep native export independent of reference timeout. Missing reference is an incomplete comparison, not a pass.
 if not d.get('reference'): d['reference_incomplete']=True;save()
 descriptor=ET.Element('linker')
 ET.SubElement(descriptor,'assembly',fullname=name,preserve='all')
 ass=ET.SubElement(descriptor,'assembly',fullname='xunit.execution.dotnet')
 ET.SubElement(ass,'type',fullname='Xunit.Sdk.TheoryDiscoverer',preserve='all')
 ET.SubElement(descriptor,'assembly',fullname='Microsoft.DotNet.XUnitExtensions',preserve='all')
 # Conditional attributes name PlatformDetection members by string. Keep test infrastructure metadata.
 if (dll.parent/'TestUtilities.dll').exists():
  testutil=ET.SubElement(descriptor,'assembly',fullname='TestUtilities')
  ET.SubElement(testutil,'type',fullname='System.PlatformDetection',preserve='all')
 ET.indent(descriptor);ET.ElementTree(descriptor).write(w/'testroots.xml',encoding='utf-8',xml_declaration=True)
 descriptors=['--descriptor',w/'testroots.xml']
 for entry in catalog['descriptors']:
  if entry['state']!='available':
   d['blocker']='Missing or unverified upstream descriptor: '+entry['path'];save('descriptor_unavailable');return
  p=root/'official-runtime'/entry['path']
  if hashlib.sha256(p.read_bytes()).hexdigest()!=entry['sha256']:
   d['blocker']='Upstream descriptor hash changed: '+entry['path'];save('descriptor_changed');return
  descriptors += [entry['option'],p]
 d['upstream_descriptors']=catalog['descriptors'];save()
 if phase('wind-export',[root/'dotnet/dotnet',compiler,dll,'-o',w/'export','--platform','linux','--target','x64','--runtime-pack',root/'packs/linux-x64','--invariant-globalization','false','--jobs','3',*descriptors],timeout=600)!=0:save('export_failed');return
 save('exported')
 runtime=root/'serializable-probe/build2/dn2cpp-targets.cmake'
 cfg=['cmake','-S',w/'export','-B',w/'build','-G','Ninja','-DCMAKE_BUILD_TYPE=Release']
 configured=False
 # Runtime export validates the canonical PAL path. An identical PAL copied into
 # every test's generated project is not a different provider. Reuse its cache
 # only after a byte-level SHA-256 comparison; preserve all native ABI checks.
 pal=w/'export/pal/libSystem.Security.Cryptography.Native.OpenSsl.a'
 backup=pal.with_name(pal.name+'.original')
 if backup.exists():
  if pal.is_symlink():pal.unlink()
  backup.replace(pal)
 pal_hash=hashlib.sha256(pal.read_bytes()).hexdigest() if pal.is_file() else None
 def restore_pal():
  if backup.exists():
   if pal.is_symlink():pal.unlink()
   backup.replace(pal)
 caches=(root/'schema-integer-log10-retest/build/dn2cpp-targets.cmake',root/'reflection-extensions-contract/build/dn2cpp-targets.cmake')
 for ix,cache in enumerate(caches):
  if not cache.exists():continue
  restore_pal()
  match=re.search(r'^  DN2CPP_OPENSSL_PAL "([^"]+)"',cache.read_text(),re.M)
  shared=pathlib.Path(match.group(1)) if match else None
  shared_hash=None
  if pal_hash and shared and shared.is_file():
   shared_hash=hashlib.sha256(shared.read_bytes()).hexdigest()
   if shared_hash==pal_hash:
    pal.replace(backup)
    pal.symlink_to(shared.resolve())
  if phase(f'configure-shared-runtime-{ix}',cfg+['-DDN2CPP_RUNTIME_EXPORT='+str(cache)],timeout=300)==0:
   configured=True
   d['runtime_cache']={'export':str(cache.relative_to(root)), 'original_pal_sha256':pal_hash,
                       'shared_pal_sha256':shared_hash if pal.is_symlink() else None}
   save()
   break
 if not configured:restore_pal()
 if not configured and phase('configure',cfg+['-DDN2CPP_RUNTIME_EXPORT='],timeout=300)!=0:
  save('configure_failed');return
 if phase('native-build',['cmake','--build',w/'build','-j','2'],timeout=1800)!=0:save('native_build_failed');return
 exe=w/'build/bin'/name
 d['elf_sha256']=hashlib.sha256(exe.read_bytes()).hexdigest() if exe.exists() else None
 phase('elf',['readelf','-h',exe],timeout=30)
 phase('native',[exe,*args,'-xml',w/'native.xml'],cwd=w,timeout=300)
 try:d['native']=stats(w/'native.xml')
 except Exception as ex:d['native_parse_error']=str(ex)
 if d.get('native'):
  d['method_multiplicity_status_match']=bool(d.get('reference')) and d['native']['by_method']==d['reference']['by_method']
  save('native_match' if d['method_multiplicity_status_match'] and d['phases']['native']['exit']==0 else ('native_reference_missing' if not d.get('reference') else 'native_differences'))
 else:save('native_no_xml')
 # Retain raw XML and receipts, remove only this generated build and source.
 for child in ('export','build'):
  p=w/child
  if p.exists():shutil.rmtree(p)
def main():
 for row in rows:
  name=row['properties']['AssemblyName']
  if name in ('System.IO.MemoryMappedFiles.Tests','System.Runtime.CompilerServices.Unsafe.Tests','System.Collections.Immutable.Tests','System.Runtime.Serialization.Schema.Tests'):continue # underway in dedicated paths
  if name in ('System.Net.WebSockets.Client.Tests', 'System.Private.Xml.Tests'):
   project=row['project']
   w=out/(hashlib.sha256(project.encode()).hexdigest()[:12]+'-'+re.sub(r'[^A-Za-z0-9_.-]','_',name))
   w.mkdir(exist_ok=True)
   report=w/'report.json'
   if not report.exists():
    report.write_text(json.dumps({'project':project,'assembly':name,'target':'linux-x64','state':'environment_network_blocked','blocker':'Original suite can use external network endpoints; full suite deferred in restricted environment.'},indent=2)+'\n')
   print('DEFERRED external network policy',project,flush=True)
   continue
  try: item(row)
  except Exception as ex: print(row['project'],type(ex).__name__,str(ex),flush=True)
  print('CHECKPOINT',row['project'],flush=True)
if __name__=='__main__':main()
