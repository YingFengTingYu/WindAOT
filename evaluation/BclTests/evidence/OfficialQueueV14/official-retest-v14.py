#!/usr/bin/env python3
"""Retest only previously compiled, hash-matched official projects unblocked by known fixes.
Reuse unchanged managed baseline and fixtures; preserve native output/receipts separately.
"""
from pathlib import Path
import collections,hashlib,json,shutil,subprocess,time,xml.etree.ElementTree as ET
root=Path(__file__).resolve().parent
out=root/'official-batches-v14';out.mkdir(exist_ok=True)
compiler=root/'compiler-valtuple/windaot.dll'
cache=root/'valuetuple-candidate/build/dn2cpp-targets.cmake'
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def stats(p):
 a=ET.parse(p).getroot();counts=collections.Counter((t.get('type'),t.get('method'),t.get('result')) for t in a.iter('test'))
 return a.attrib,counts
def item(old):
 baseline=json.loads((old/'report.json').read_text())
 if baseline.get('state')!='export_failed':return
 log=old/'wind-export.log'
 if not log.is_file() or 'ParameterInfo::get_IsIn' not in log.read_text(errors='replace'):return
 w=out/old.name; w.mkdir(exist_ok=True);report=w/'report.json'
 if report.exists() and json.loads(report.read_text()).get('state') not in ('started','exported','deferred_disk'):return
 d={'project':baseline['project'],'assembly':baseline['assembly'],'target':'linux-x64','source':'original unchanged managed baseline','state':'started','phases':{},'compiler_main_includes':'3d56158c8f3dc77df8f59a3273cd238ff96b4544'}
 def save(st=None):
  if st:d['state']=st
  report.write_text(json.dumps(d,indent=2)+'\n')
 def run(label,cmd,timeout,cwd=root):
  start=time.monotonic()
  with (w/(label+'.log')).open('wb') as f:
   try:rc=subprocess.run([str(x) for x in cmd],cwd=cwd,stdout=f,stderr=subprocess.STDOUT,timeout=timeout).returncode
   except subprocess.TimeoutExpired:rc=None
  d['phases'][label]={'exit':rc,'elapsed':round(time.monotonic()-start,2)};save();return rc
 save()
 if shutil.disk_usage(root).free<1800*1024*1024:save('deferred_disk');return
 dll=root/baseline['input_path']
 if not dll.is_file() or sha(dll)!=baseline['input_sha256'] or not (old/'reference.xml').is_file():
  save('baseline_not_verified');return
 d['input_sha256']=sha(dll);d['input_path']=baseline['input_path']
 for rel,h in baseline.get('test_fixture_sha256',{}).items():
  src=dll.parent/rel;dst=w/rel
  if not src.is_file() or sha(src)!=h:save('fixture_not_verified');return
  dst.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(src,dst)
 shutil.copy2(old/'reference.xml',w/'reference.xml');shutil.copy2(old/'testroots.xml',w/'testroots.xml')
 catalog=json.loads((root/'descriptor-inventory'/(old.name.split('-')[0]+'.json')).read_text())
 if catalog.get('state')!='evaluated':save('descriptor_not_verified');return
 descriptors=['--descriptor',w/'testroots.xml']
 for row in catalog['descriptors']:
  p=root/'official-runtime'/row['path']
  if row.get('state')!='available' or not p.is_file() or sha(p)!=row['sha256']:save('descriptor_not_verified');return
  descriptors.extend([row['option'],p])
 d['upstream_descriptors']=catalog['descriptors'];save()
 if run('wind-export',[root/'dotnet/dotnet',compiler,dll,'-o',w/'export','--platform','linux','--target','x64','--runtime-pack',root/'packs/linux-x64','--invariant-globalization','false','--jobs','2',*descriptors],720)!=0:save('export_failed');return
 save('exported')
 if run('configure',['cmake','-S',w/'export','-B',w/'build','-G','Ninja','-DCMAKE_BUILD_TYPE=Release','-DDN2CPP_RUNTIME_EXPORT='+str(cache)],300)!=0:
  save('configure_failed');return
 if run('native-build',['cmake','--build',w/'build','--parallel','2'],1800)!=0:save('native_build_failed');return
 exe=w/'build/bin'/d['assembly']
 d['elf_sha256']=sha(exe);save()
 run('native',[exe,'-parallel','none','-notrait','category=failing','-xml',w/'native.xml'],300,w)
 if not (w/'native.xml').exists():save('native_no_xml');return
 ref,r=stats(w/'reference.xml');native,n=stats(w/'native.xml');d['reference']=ref;d['native']=native;d['method_multiplicity_status_match']=r==n
 d['missing']=[{'type':k[0],'method':k[1],'result':k[2],'count':v} for k,v in (r-n).items()]
 d['extra']=[{'type':k[0],'method':k[1],'result':k[2],'count':v} for k,v in (n-r).items()]
 save('native_match' if r==n and d['phases']['native']['exit']==0 else 'native_differences')
 # Only generated build objects; preserve executable, metadata, original source and XML.
 obj=w/'build/native/runtime/CMakeFiles/program.dir'
 if obj.is_dir():shutil.rmtree(obj)
for old in sorted((root/'official-batches').glob('*-Microsoft.Extensions.Configuration.*.Tests')):
 try:item(old)
 except Exception as e:print(old.name,type(e).__name__,str(e),flush=True)
 print('CHECKPOINT',old.name,flush=True)
