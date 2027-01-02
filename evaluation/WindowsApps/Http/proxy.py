"""Check both UWP proxy modes without sending any requests or changing system settings."""
from argparse import ArgumentParser
import ctypes
from pathlib import Path
import subprocess
import sys
import tempfile

from check import WindowsTools, build_probe, require, tool_arguments


def inspect_filter():
    probe = ctypes.CDLL(str(Path('probe.dll').resolve()))
    proxy_enabled = probe.proxy_enabled
    proxy_enabled.argtypes, proxy_enabled.restype = [ctypes.c_int32], ctypes.c_int32
    # Revisit the default after a direct call to detect accidentally shared state.
    for options, expected in [(0, 1), (2, 0), (0, 1), (1, 1), (3, 0)]:
        result = proxy_enabled(options)
        require(result == expected, f'Options {options}: expected {expected}, got {result:#x}')


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    tool_arguments(parser)
    args = parser.parse_args()
    tools = WindowsTools(args, 'x64', 'uwp', args.sdk, None)
    require(ctypes.sizeof(ctypes.c_void_p) == 8, 'Use x64 Python')
    project = Path(__file__).resolve().parents[1] / 'Network/HttpReadCancellation'
    with tempfile.TemporaryDirectory(prefix='wind-http-options-') as temp:
        work = Path(temp)
        subprocess.run(['dotnet', 'build', project, '-c', 'Release', '--artifacts-path', work / 'obj',
                        '-p:NuGetAudit=false', '-o', work / 'bin'], check=True)
        subprocess.run(['dotnet', work / 'bin/HttpReadCancellation.dll', '--proxy-options'],
                       check=True, timeout=30)
    for name, defines in [('Windows.Web.Http', ['TEST_WINDOWS_WEB_HTTP']), ('WinHTTP', [])]:
        with tempfile.TemporaryDirectory(prefix='wind-http-proxy-') as work:
            desktop = build_probe(tools, work, Path(__file__).resolve().with_suffix('.cpp'), defines=defines)
            subprocess.run([sys.executable, '-B', Path(__file__).resolve(), '--probe'],
                           cwd=work, env=desktop, check=True, timeout=30)
        print('PASS', name, 'default and disabled proxy selection')


if __name__ == '__main__':
    inspect_filter() if sys.argv[1:] == ['--probe'] else main()
