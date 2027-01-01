#!/usr/bin/env python3
# Optional offline source-build staging adapter. Does not alter test sources or assertions.
from pathlib import Path
p=Path(__file__).resolve().parent/'official-runtime/eng/intellisense.targets'
s=p.read_text();old='<PackageDownload Include="Microsoft.Private.Intellisense" Version="[$(MicrosoftPrivateIntellisenseVersion)]" />';new='<PackageDownload Include="Microsoft.Private.Intellisense" Version="[$(MicrosoftPrivateIntellisenseVersion)]" Condition="\'$(WindAotOfflineTestBuild)\' != \'true\'" />'
if new not in s:
 assert s.count(old)==1
 p.write_text(s.replace(old,new))
