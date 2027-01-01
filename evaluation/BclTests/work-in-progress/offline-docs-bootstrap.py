#!/usr/bin/env python3
# Optional offline source-build staging adapter. Does not alter test sources or assertions.
from pathlib import Path
p=Path(__file__).resolve().parent/'official-runtime/eng/intellisense.targets'
s=p.read_text();old='<PackageDownload Include="Microsoft.Private.Intellisense" Version="[$(MicrosoftPrivateIntellisenseVersion)]" />';new='<PackageDownload Include="Microsoft.Private.Intellisense" Version="[$(MicrosoftPrivateIntellisenseVersion)]" Condition="\'$(WindAotOfflineTestBuild)\' != \'true\'" />'
if new not in s:
 assert s.count(old)==1
 p.write_text(s.replace(old,new))
# Same pinned ILLink task assembly, in-process for environments where the
# out-of-process MSBuild task host cannot establish its IPC channel.
p=p.parent/'illink.targets';s=p.read_text()
for task in ('CombineLinkerXmlFiles','ILLink'):
 old=f'''  <UsingTask TaskName="{task}"
             AssemblyFile="$(ILLinkTasksAssembly)"
             TaskFactory="TaskHostFactory"
             Condition="'$(ILLinkTasksAssembly)' != ''" />'''
 new=f'''  <UsingTask TaskName="{task}"
             AssemblyFile="$(ILLinkTasksAssembly)"
             TaskFactory="TaskHostFactory"
             Condition="'$(ILLinkTasksAssembly)' != '' and '$(WindAotOfflineTestBuild)' != 'true'" />
  <UsingTask TaskName="{task}"
             AssemblyFile="$(ILLinkTasksAssembly)"
             Condition="'$(ILLinkTasksAssembly)' != '' and '$(WindAotOfflineTestBuild)' == 'true'" />'''
 if new not in s:
  assert s.count(old)==1
  s=s.replace(old,new)
p.write_text(s)
