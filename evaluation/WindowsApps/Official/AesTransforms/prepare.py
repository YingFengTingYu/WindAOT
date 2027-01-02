"""Build inputs for all eight upstream AesCornerTests Facts on .NET 11."""
import argparse
from io import BytesIO
from pathlib import Path
import re
import sys
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from stage import PILOT, obtain

REVISION = 'ee358105ac01d75539f3b08a5afd8230664af4ff'
COMMON = 'src/libraries/Common/tests/System/Security/Cryptography/'
# Inclusive 1-based ranges. Omit the class-level browser exclusion and
# unrelated utility methods. Take all Fact bodies and Collect verbatim.
SOURCES = [
    ('AlgorithmImplementations/AES/AesCornerTests.cs',
     '467d679c711eb0a6758c33c36c9562f6c0a42a8f3a6cd8a9a3b95ae37461423b',
     [(1, 14), (16, 326)]),
    ('ByteUtils.cs', '9d07205c19c31e1ecd02a4ab0c76a2759a778a4fbac9ffc2dbb0700077faf9b2',
     [(1, 12), (25, 40)]),
    ('CryptoUtils.cs', '8bf904c699582f73109c559a2f74f644c182d3583f0ddf72205bdcad58d01df3',
     [(1, 12), (29, 52)]),
]


def prepare(work, source, packages):
    if PILOT['revision'] != REVISION:
        raise ValueError('Mismatched BclTests revision')
    src = work / 'src'
    deps = work / 'deps'
    src.mkdir(parents=True)
    deps.mkdir()
    (work / 'empty-feed').mkdir()
    cases = []
    for name, digest, spans in SOURCES:
        path = COMMON + name
        data = obtain(source, path, f'https://raw.githubusercontent.com/dotnet/runtime/{REVISION}/{path}', digest)
        lines = data.splitlines(keepends=True)
        body = b''.join(b''.join(lines[first-1:last]) for first, last in spans)
        (src / Path(name).name).write_bytes(body + b'    }\n}\n')
        cases.extend(re.findall(r'\[Fact\]\s+public static void (\w+)\(\)', body.decode('utf-8')))
    if len(cases) != 8 or len(set(cases)) != 8:
        raise ValueError('Expected eight distinct upstream Facts')

    refs = []
    for package in PILOT['packages']:
        data = obtain(packages, package['name'], package['url'], package['sha256'])
        name = Path(package['entry']).name
        with ZipFile(BytesIO(data)) as archive:
            (deps / name).write_bytes(archive.read(package['entry']))
        refs.append(f'<Reference Include="{Path(name).stem}"><HintPath>../deps/{name}</HintPath></Reference>')
    project = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    """ + '\n    '.join(refs) + """
  </ItemGroup>
</Project>
"""
    (src / 'AesTransforms.csproj').write_text(project, encoding='utf-8')
    calls = [f'''try {{ AesCornerTests.{name}(); Console.WriteLine("PASS {name}"); passed++; }}
catch (Exception ex) {{ Console.WriteLine("FAIL {name} " + ex); }}''' for name in cases]
    runner = """using System;
using System.Security.Cryptography.Encryption.Aes.Tests;

bool proof = args.Length == 1 && args[0] == "proof";
if (args.Length != 0 && !proof) return 2;
int passed = 0;
""" + '\n'.join(calls) + """
if (passed != 8) return 1;
return proof ? 100 + passed : 0;
"""
    (src / 'Program.cs').write_text(runner, encoding='utf-8')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--work', type=Path, required=True)
    parser.add_argument('--source', type=Path, help='Local dotnet/runtime checkout with original LF endings')
    parser.add_argument('--packages', type=Path, help='Local directory of pinned nupkg files')
    args = parser.parse_args()
    prepare(args.work, args.source, args.packages)
