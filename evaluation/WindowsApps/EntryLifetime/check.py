"""Check the desktop CoreCLR reference, without building or deploying a package."""
from pathlib import Path
import subprocess
import tempfile


def check(dll, arguments, code, lines):
    result = subprocess.run(['dotnet', str(dll), *arguments], timeout=30,
                            capture_output=True, encoding='utf-8', errors='replace')
    if result.returncode != code or result.stdout.splitlines() != lines or result.stderr:
        raise RuntimeError(f'{arguments!r}: expected {code} and {lines!r}, got '
                           f'{result.returncode}, {result.stdout!r}, {result.stderr!r}')


def main():
    project = Path(__file__).with_name('EntryLifetime.csproj')
    with tempfile.TemporaryDirectory(prefix='EntryLifetime-') as work:
        for mode in ('MTA', 'STA'):
            target = Path(work) / mode
            subprocess.run(['dotnet', 'build', str(project), '-c', 'Release', '-m:2',
                            '-p:WindowSta=' + ('true' if mode == 'STA' else 'false'),
                            '--artifacts-path', str(target / 'obj'), '-o', str(target / 'il')],
                           check=True)
            dll = target / 'il' / 'EntryLifetime.dll'
            check(dll, [], 11, [])
            check(dll, ['entry', '17'], 11, [])
            check(dll, ['entry 1'], 12, [])
            for code in (0, 17):
                lines = [f'PASS {mode}', 'PASS background waiting', f'PASS returning {code}',
                         'PASS foreground after Main', 'PASS ProcessExit']
                for _ in range(3):
                    check(dll, [f'entry {code}'], code, lines)
                print(f'PASS CoreCLR {mode}, return {code}, 3 runs')


if __name__ == '__main__':
    main()
