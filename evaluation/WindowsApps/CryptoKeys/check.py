"""Cross-check the private key adapter with the Windows .NET provider, without package activation."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(ROOT / 'src/WindAOT/templates/windows'))
from windows_tools import WindowsTools


def check(folder, sdk):
    subprocess.run(['dotnet', 'build', HERE / 'CryptoKeys.csproj', '-c', 'Release', '-p:AdapterTest=true',
                    '--artifacts-path', folder, '-m:1'], check=True)
    probe = folder / 'bin/CryptoKeys/release/CryptoKeys.dll'
    args = argparse.Namespace(kits=Path(os.environ['ProgramFiles(x86)']), vc_tools=None, sdk_root=None,
                              sdk_lib_root=None, vclibs=None)
    tools = WindowsTools(args, 'x64', 'uwp', sdk, None)
    # Ordinary x64 test DLL. The stock Mbed TLS host entropy source needs bcrypt.lib.
    tools.env['LIB'] = os.pathsep.join(map(str, (tools.vc / 'lib/x64', tools.ucrt, tools.um)))

    def run(*cmd):
        proc = subprocess.run(cmd, env=tools.env, cwd=folder, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if proc.returncode:
            sys.stderr.buffer.write(proc.stdout)
            raise RuntimeError(cmd[0])

    tls = ROOT / 'third_party/mbedtls'
    pal = ROOT / 'runtime/core/security/mbedtls'
    flags = ['/nologo', '/O1', '/MT', '/Gy', '/Gw', '/DNOMINMAX', '/I' + str(tls / 'include'),
             '/I' + str(pal), '/DMBEDTLS_USER_CONFIG_FILE="windaot_mbed_config.h"']
    run(tools.tool('cl'), *flags, '/c', '/MP2', *sorted((tls / 'library').glob('*.c')))
    # Keep the alternate mutex callbacks in a separate archive member. A
    # key-only program should pull them in without using the certificate clock.
    run(tools.tool('cl'), *flags, '/EHsc', '/c', pal / 'policy.cpp')
    run(tools.tool('lib'), '/nologo', '/out:crypto.lib', *folder.glob('*.obj'))
    run(tools.tool('cl'), *flags, '/EHsc', '/LD', '/DWINDAOT_SECURITY_SHARED', pal / 'app_keys.cpp',
        '/Fe:' + str(probe.with_name('dn2cpp_security.dll')), '/link', '/OPT:REF',
        'crypto.lib', 'bcrypt.lib', 'ws2_32.lib')
    subprocess.run(['dotnet', probe], cwd=folder, check=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='windaot-app-keys-') as temp:
        check(Path(temp), options.sdk)
