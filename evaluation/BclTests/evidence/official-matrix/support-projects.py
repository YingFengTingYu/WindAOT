#!/usr/bin/env python3
# Resolve actual evaluated ProjectReference graph without propagating root TFM to child builds.
import json,pathlib,subprocess,re,sys,hashlib,os
root=pathlib.Path(__file__).resolve().parent; upstream=root/'official-runtime'; out=root/'support-builds';out.mkdir(exist_ok=True)
base=['bash',str(root/'upstream-build.sh')]
opts=['-p:RestoreUseStaticGraphEvaluation=false','-p:_RequiresLiveILLink=false','-p:EnableAotAnalyzer=false','-p:EnableTrimAnalyzer=false','-p:RestoreRecursive=false','-p:WindAotOfflineTestBuild=true','-p:UseCompilerGeneratedDocXmlFile=true','-p:GenerateDocumentationFile=false','-p:EnablePackageValidation=false']
seen=set()
def cmd(project,tfm,*extra):return [*base,project,*([f'-p:TargetFramework={tfm}'] if tfm else []),*opts,*extra]
def eval_project(project,tfm=None,extra=()):
 r=subprocess.run(cmd(project,tfm,*extra,'-getProperty:TargetFramework,TargetFrameworks,AssemblyName,TargetPath','-getItem:ProjectReference'),cwd=root,capture_output=True,text=True,timeout=100)
 if r.returncode:raise RuntimeError(r.stdout[-1500:]+r.stderr[-1500:])
 return json.loads(r.stdout[r.stdout.find('{'):])
def choose(project,parent_tfm,explicit=None):
 if explicit:return explicit
 d=eval_project(project)['Properties']; f=d.get('TargetFrameworks') or d.get('TargetFramework') or ''; fs=[x for x in f.split(';') if x];
 if parent_tfm in fs:return parent_tfm
 plain=re.sub(r'-(unix|linux|windows|osx|freebsd).*','',parent_tfm)
 if plain in fs:return plain
 for p in [plain+'-unix',plain+'-linux','net11.0','net11.0-unix','net10.0','netstandard2.1','netstandard2.0']:
  if p in fs:return p
 if len(fs)==1:return fs[0]
 raise RuntimeError(f'no target match {project}: {parent_tfm} / {f}')
def run(c,log,seconds):
 with log.open('wb') as f:
  return subprocess.run(c,cwd=root,stdout=f,stderr=subprocess.STDOUT,timeout=seconds).returncode

def build(project,tfm,root_only=False):
 key=(project,tfm)
 if key in seen:return True
 seen.add(key)
 d=eval_project(project,tfm); p=d['Properties']; path=p.get('TargetPath')
 if not root_only and path and pathlib.Path(path).is_file():return True
 ok=True
 for ref in d['Items'].get('ProjectReference',[]):
  path=pathlib.Path(ref['FullPath']);
  if not path.is_relative_to(upstream) or not path.is_file():continue
  q=str(path.relative_to(upstream)); target=ref.get('SetTargetFramework',''); explicit=next((s.split('=',1)[1] for s in target.split(';') if s.startswith('TargetFramework=')),None)
  try: t=choose(q,tfm,explicit); ok=build(q,t) and ok
  except Exception as e:print('REFERENCE BLOCKED',q,str(e),flush=True);ok=False
 if root_only:return ok
 w=out/(hashlib.sha256((project+'|'+tfm).encode()).hexdigest()[:12]+'-'+p.get('AssemblyName','unknown'));w.mkdir(exist_ok=True)
 print('SUPPORT',project,tfm,flush=True)
 try:
  for i in range(3):
   log=w/f'restore-{i}.log'; e=run(cmd(project,tfm,'-t:Restore'),log,180)
   if e==0:break
   if 'Unable to find package' not in log.read_text(errors='replace') and 'NU1603' not in log.read_text(errors='replace'):break
   # NuGet egress is unavailable in this execution environment. Record missing cached dependencies.
   break
  if e!=0:print('SUPPORT RESTORE FAILED',project,tfm,flush=True);return False
  e=run(cmd(project,tfm,'-p:BuildProjectReferences=false','-t:Build'),w/'build.log',300)
  print('SUPPORT BUILD',e,project,tfm,flush=True);return e==0
 except Exception as e:print('SUPPORT FAILED',project,tfm,str(e),flush=True);return False
if __name__=='__main__':sys.exit(0 if build(sys.argv[1],sys.argv[2],root_only=True) else 1)
