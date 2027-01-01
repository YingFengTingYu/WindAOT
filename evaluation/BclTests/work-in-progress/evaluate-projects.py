import pathlib,json,subprocess,concurrent.futures,os,re,sys
p=pathlib.Path('.').resolve(); inv=json.loads((p/'repo/evaluation/BclTests/upstream-inventory.json').read_text())
out=p/'official-evaluation';out.mkdir(exist_ok=True)
projects=[x for paths in inv['libraries'].values() for x in paths]
def job(path):
 import hashlib
 f=out/(hashlib.sha256(path.encode()).hexdigest()[:16]+'.json')
 if f.exists(): return
 cmd=['bash',str(p/'upstream-build.sh'),path,'-p:_RequiresLiveILLink=false','-p:EnableAotAnalyzer=false','-p:EnableTrimAnalyzer=false','-getProperty:IsTestProject,IsTestSupportProject,IsFunctionalTest,TargetFrameworks,TargetFramework,TargetOS,TargetArchitecture,AssemblyName,TestNativeAot']
 try:
  r=subprocess.run(cmd,cwd=p,text=True,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,timeout=120)
  try: props=json.loads(r.stdout[r.stdout.index('{'):])['Properties']
  except: props=None
  d={'project':path,'exit':r.returncode,'properties':props}
  if props is None:d['error']=r.stdout[-2500:]
 except subprocess.TimeoutExpired:d={'project':path,'exit':None,'properties':None,'error':'evaluation timeout'}
 f.write_text(json.dumps(d,indent=2))
 print(path,d['exit'],flush=True)
with concurrent.futures.ThreadPoolExecutor(2) as ex:list(ex.map(job,projects))
