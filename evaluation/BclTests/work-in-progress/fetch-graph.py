import pathlib,json,subprocess,concurrent.futures,re,sys,zipfile,xml.etree.ElementTree as ET
root=pathlib.Path('official-runtime/artifacts/obj'); packages=pathlib.Path('packages')
deps=set()
for p in root.rglob('*.nuget.dgspec.json'):
 try: d=json.loads(p.read_text())
 except: continue
 for name,settings in d.get('projects',{}).items():
  for fw,f in settings.get('frameworks',{}).items():
   for k,v in f.get('dependencies',{}).items():
    if v.get('target')=='Package': deps.add((k,v.get('version')))
   for v in f.get('downloadDependencies',[]):deps.add((v['name'],v['version']))
# Optionally inspect nuspecs for a named dependency missing in the latest NuGet restore.
if len(sys.argv)>1:
 s=pathlib.Path(sys.argv[1]).read_text()
 missing=set(re.findall(r'Unable to find package ([\w.\-]+)\. No packages',s))
 missing.update(re.findall(r'depends on ([\w.\-]+) \(>=[^)]+\) but .*? was not found',s))
 missing.update(re.findall(r'Unable to find package ([\w.\-]+) with version',s))
 deps={d for d in deps if d[0].lower() in {m.lower() for m in missing}}
 deps.update((n,v) for n,v in re.findall(r'Unable to find package ([\w.\-]+) with version \(>= ([^)]+)\)',s))
 for p in packages.glob('*.nupkg'):
  try:
   with zipfile.ZipFile(p) as z:
    r=ET.fromstring(z.read(next(n for n in z.namelist() if n.endswith('.nuspec'))))
    for el in r.iter():
     if el.tag.rsplit('}',1)[-1]=='dependency' and el.get('id','').lower() in {m.lower() for m in missing}:
      deps.add((el.get('id'),el.get('version')))
  except Exception: continue
feeds=['https://api.nuget.org/v3-flatcontainer','https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-eng/nuget/v3/flat2','https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet11/nuget/v3/flat2','https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-tools/nuget/v3/flat2','https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-public/nuget/v3/flat2']
feeds += [f"https://pkgs.dev.azure.com/dnceng/public/_packaging/{n}/nuget/v3/flat2" for n in ("dotnet-libraries","dotnet-libraries-transport","dotnet10","dotnet10-transport","dotnet11-transport","darc-pub-dotnet-dotnet-2900cad7")]
def get(pair):
 n,v=pair
 if not v:return
 v=v.lstrip('[(').split(',')[0].rstrip('])').strip().lower();n=n.lower()
 if not v or '*' in v: return
 f=packages/f'{n}.{v}.nupkg'
 if f.exists():return
 order=list(feeds)
 if '-' in v and ('microsoft.dotnet.' in n or 'microsoft.net.compilers.' in n or 'microsoft.codeanalysis.' in n): order=[feeds[1],feeds[2],feeds[3],feeds[0],feeds[4]]
 for feed in order:
  u=f'{feed}/{n}/{v}/{f.name}'
  r=subprocess.run(['curl','-fsSL','--max-time','60','-o',str(f)+'.part',u],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
  if not r.returncode:
   try:
    with zipfile.ZipFile(str(f)+'.part') as z: assert any(x.endswith('.nuspec') for x in z.namelist())
    pathlib.Path(str(f)+'.part').rename(f); print('GET',n,v,flush=True); return
   except: pass
 pathlib.Path(str(f)+'.part').unlink(missing_ok=True)
 print('MISSING',n,v,flush=True)
with concurrent.futures.ThreadPoolExecutor(8) as ex:list(ex.map(get,sorted(deps)))
