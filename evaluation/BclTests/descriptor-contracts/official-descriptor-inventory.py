#!/usr/bin/env python3
"""Evaluate the actual Linux x64 test project trimming/root contracts, without restore or build."""
import pathlib, json, subprocess, hashlib
from concurrent.futures import ThreadPoolExecutor
root=pathlib.Path(__file__).resolve().parent
out=root/'descriptor-inventory'; out.mkdir(exist_ok=True)
upstream=root/'official-runtime'
rows=[r for r in json.loads((root/'official-project-evaluation.json').read_text())['projects'] if r['status']=='linux_candidate']
def item(r):
 p=r['project']; tfm=next((f for f in r['linux_tfms'] if f=='net11.0-unix'),r['linux_tfms'][0])
 dest=out/(hashlib.sha256(p.encode()).hexdigest()[:12]+'.json')
 if dest.exists():return
 d={'project':p,'assembly':r['properties']['AssemblyName'],'tfm':tfm,'descriptors':[]}
 try:
  proc=subprocess.run(['bash',str(root/'upstream-build.sh'),p,'-p:TargetFramework='+tfm,'-getItem:TrimmerRootDescriptor,RdXmlFile'],cwd=root,capture_output=True,text=True,timeout=90)
  if proc.returncode:
   d['state']='evaluation_failed';d['exit']=proc.returncode;d['error']=(proc.stderr+proc.stdout)[-1500:]
  else:
   payload=json.loads(proc.stdout)
   for k,opt in [('TrimmerRootDescriptor','--descriptor'),('RdXmlFile','--rdxml')]:
    for entry in payload.get('Items',{}).get(k,[]):
     path=pathlib.Path(entry['FullPath']).resolve()
     try:relative=str(path.relative_to(upstream.resolve()))
     except ValueError:
      d['descriptors'].append({'item':k,'path':str(path),'state':'outside_upstream_review_required'});continue
     d['descriptors'].append({'item':k,'option':opt,'path':relative,'sha256':hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else None,'state':'available' if path.is_file() else 'missing'})
   d['state']='evaluated'
 except Exception as ex:
  d['state']='evaluation_failed';d['error']=str(ex)
 dest.write_text(json.dumps(d,indent=2)+'\n')
 print(d['state'],p,len(d['descriptors']),flush=True)
with ThreadPoolExecutor(max_workers=1) as executor:
 list(executor.map(item,rows))
