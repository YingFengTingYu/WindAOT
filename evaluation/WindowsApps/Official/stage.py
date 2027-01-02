"""Stage selected dotnet/runtime Facts and the BclTests pilot's pinned xUnit packages."""
import argparse
from io import BytesIO
import json
from pathlib import Path
import sys
from urllib.request import urlopen
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / 'BclTests'))
from pilot import MANIFEST as PILOT, checked

MANIFEST = json.loads((HERE / 'manifest.json').read_bytes())


def obtain(root, name, url, sha):
    if root:
        return checked((root / name).read_bytes(), sha, name)
    with urlopen(url, timeout=60) as response:
        return checked(response.read(), sha, name)


def stage(work, source, packages, crypto_only=False):
    revision = MANIFEST['revision']
    if revision != PILOT['revision']:
        raise ValueError('Mismatched BclTests revision')
    src = work / 'src'
    deps = work / 'deps'
    src.mkdir(parents=True)
    deps.mkdir()
    (work / 'empty-feed').mkdir()
    for entry in MANIFEST['sources']:
        path = entry['path']
        if crypto_only and not path.startswith('src/libraries/System.Security.Cryptography/'):
            continue
        data = obtain(source, path, f'https://raw.githubusercontent.com/dotnet/runtime/{revision}/{path}',
                      entry['sha256'])
        lines = data.splitlines(keepends=True)
        # 1-based inclusive ranges preserve the exact Fact and helper bytes.
        parts = [b''.join(lines[start-1:end]) for start, end in entry['ranges']]
        (src / Path(path).name).write_bytes(b''.join(parts) + b'    }\n}\n')

    references = []
    for package in PILOT['packages']:
        data = obtain(packages, package['name'], package['url'], package['sha256'])
        name = Path(package['entry']).name
        with ZipFile(BytesIO(data)) as archive:
            (deps / name).write_bytes(archive.read(package['entry']))
        references.append(f'<Reference Include="{Path(name).stem}"><HintPath>../deps/{name}</HintPath></Reference>')
    project = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <InvariantGlobalization>true</InvariantGlobalization>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    """ + '\n    '.join(references) + """
  </ItemGroup>
</Project>
"""
    (src / 'OfficialFacts.csproj').write_text(project, encoding='utf-8')
    calls = []
    for case in MANIFEST['cases']:
        target = case['type']
        if crypto_only and not target.startswith('System.Security.Cryptography.'):
            continue
        if case.get('instance'):
            target = f'new {target}()'
        awaiter = '.GetAwaiter().GetResult()' if case.get('async') else ''
        name = case['id']
        calls.append(f'''try {{ {target}.{name}(){awaiter}; Console.WriteLine("PASS {name}"); }}
catch (Exception ex) {{ Console.WriteLine("FAIL {name} " + ex.GetType().FullName + " " + ex.Message); failed++; }}''')
    runner = 'int failed = 0;\n' + '\n'.join(calls) + '\nreturn failed;\n'
    (src / 'Program.cs').write_text(runner, encoding='utf-8')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--work', type=Path, required=True)
    parser.add_argument('--source', type=Path, help='Local runtime checkout with original LF line endings')
    parser.add_argument('--packages', type=Path, help='Local directory of pinned nupkg files')
    parser.add_argument('--crypto-only', action='store_true', help='Stage the eight offline cryptography Facts')
    args = parser.parse_args()
    stage(args.work, args.source, args.packages, args.crypto_only)
