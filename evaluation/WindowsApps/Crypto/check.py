"""Run the 8.x adapters in a normal Windows x64 process, without activating a package."""
from pathlib import Path
import argparse
import ctypes as ct
import hashlib
import hmac
import multiprocessing
import os
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[3]
WINDOWS = ROOT / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(WINDOWS))
from windows_tools import WindowsTools


def build(folder, options):
    args = argparse.Namespace(kits=Path(os.environ['ProgramFiles(x86)']), vc_tools=None, sdk_root=None,
                              sdk_lib_root=None, vclibs=None)
    t = WindowsTools(args, 'x64', 'uwp', options.sdk, None)
    # Ordinary test DLLs use the host CRT and runtimeobject.lib.
    t.env['LIB'] = os.pathsep.join(map(str, (t.vc / 'lib/x64', t.ucrt, t.um)))

    def run(*cmd):
        proc = subprocess.run(cmd, env=t.env, cwd=folder, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if proc.returncode:
            sys.stderr.buffer.write(proc.stdout)
            raise RuntimeError(cmd[0])

    tls = ROOT / 'third_party/mbedtls'
    sources = [WINDOWS / name for name in ('LegacyHash.cpp', 'LegacyCipher.h', 'LegacyRandom.cpp')]
    export = sorted(set(name for p in sources for name in re.findall(r'WINAPI (windaot_BCrypt\w+)\(', p.read_text())))
    flags = ['/nologo', '/O1', '/MT', '/Gy', '/Gw', '/DNOMINMAX', '/I' + str(tls / 'include')]
    run(t.tool('cl'), *flags, '/c', '/MP2', *sorted((tls / 'library').glob('*.c')))
    run(t.tool('lib'), '/nologo', '/out:crypto.lib', *folder.glob('*.obj'))
    # The unmodified host Mbed TLS config needs bcrypt.lib for its own entropy hook.
    # The adapter under test still calls the chosen WinRT/CRT implementation.
    for mode, defines, libs in [('winrt80', ['/DWIND_CRT_VERSION=1700'], []),
                                ('winrt81', ['/DWIND_CRT_VERSION=1800'], []),
                                ('portable', ['/DWIND_PHONE80', '/D_CRT_RAND_S', '/DWIND_APP_PORTABLE_CRYPTO'],
                                 ['crypto.lib', 'bcrypt.lib'])]:
        run(t.tool('cl'), *flags, '/EHsc', '/LD', *defines, sources[0], sources[2],
            '/Fe:' + mode + '.dll', '/link', '/OPT:REF', 'runtimeobject.lib', *libs,
            *['/EXPORT:' + name for name in export])
        print(mode, 'compiled', flush=True)


P, I = ct.c_void_p, ct.c_int32
buf, ref = ct.create_string_buffer, ct.byref


class AuthInfo(ct.Structure):
    _fields_ = [('size', I), ('version', I), ('nonce', P), ('nonce_size', I), ('aad', P), ('aad_size', I),
                ('tag', P), ('tag_size', I), ('mac', P), ('mac_size', I), ('aad_count', I),
                ('data_count', ct.c_uint64), ('flags', I)]


class Buffer(ct.Structure):
    _fields_ = [('size', I), ('kind', I), ('data', P)]


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def check(path):
    lib = ct.WinDLL(str(path))
    portable = path.stem == 'portable'

    def call(name, *args, expect=0):
        entry = getattr(lib, 'windaot_BCrypt' + name)
        entry.restype = ct.c_uint32
        status = entry(*args)
        require(status == expect, f'{path.stem} {name}: status {status:#x}, expected {expect:#x}')

    def provider(name, flags=0):
        result = P()
        call('OpenAlgorithmProvider', ref(result), name, None, flags)
        require(result.value, 'missing provider')
        return result

    random = buf(39)
    call('GenRandom', None, ref(random, 1), 37, 2)
    require(random[0] == random[-1] == b'\0' and any(random.raw), 'random output length')
    call('GenRandom', None, None, 0, 2)
    call('GenRandom', None, random, -1, 2, expect=0xc000000d)
    call('GenRandom', None, random, 1, 0, expect=0xc00000bb)
    written = I()
    digests = ['MD5', 'SHA1', 'SHA256', 'SHA384', 'SHA512']
    if portable:
        digests.extend(['SHA3-256', 'SHA3-384', 'SHA3-512'])
    for name in digests:
        for secret in (None, b'test HMAC key', bytes(range(200)), b''):
            algorithm = provider(name, 0x20 if secret is None else 8 | 0x20)
            state, clone, size = P(), P(), I()
            call('GetProperty', algorithm, 'HashDigestLength', ref(size), 4, ref(written), 0)
            expected = hashlib.new(name, b'abc').digest() if secret is None else hmac.digest(secret, b'abc', name)
            require(written.value == 4 and size.value == len(expected), 'digest length')
            out = buf(len(expected))
            call('CreateHash', algorithm, ref(state), None, 0, secret, len(secret or b''), 0x20)
            call('CloseAlgorithmProvider', algorithm, 0)
            call('HashData', state, b'a', 1, 0)
            call('DuplicateHash', state, ref(clone), None, 0, 0, expect=0 if portable else 0xc00000bb)
            for handle in ([state, clone] if portable else [state]):
                call('HashData', handle, b'bc', 2, 0)
                call('FinishHash', handle, out, len(out) - 1, 0, expect=0xc000000d)
                call('FinishHash', handle, out, len(out), 0)
                require(out.raw == expected, name + ' finish')
                call('FinishHash', handle, out, len(out), 0)
                empty = hashlib.new(name).digest() if secret is None else hmac.digest(secret, b'', name)
                require(out.raw == empty, name + ' empty after reset')
                call('HashData', handle, b'abc', 3, 0)
                call('FinishHash', handle, out, len(out), 0)
                require(out.raw == expected, name + ' reset')
                call('DestroyHash', handle)

    def aes(mode, key, feedback=0):
        alg = provider('AES')
        mode = 'ChainingMode' + mode
        call('SetProperty', alg, 'ChainingMode', mode, (len(mode) + 1) * 2, 0)
        if feedback:
            call('SetProperty', alg, 'MessageBlockLength', ref(I(feedback)), 4, 0)
        blob = bytes.fromhex('4B44424D01000000') + len(key).to_bytes(4, 'little') + key
        handle = P()
        call('ImportKey', alg, None, 'KeyDataBlob', ref(handle), None, 0, blob, len(blob), 0)
        call('CloseAlgorithmProvider', alg, 0)
        return handle

    plain = bytes.fromhex('6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51')
    vectors = {'ECB': '3AD77BB40D7A3660A89ECAF32466EF97F5D3D58503B9699DE785895A96FDBAAF',
               'CBC': '7649ABAC8119B246CEE98E9B12E9197D5086CB9B507219EE95DB113A917678B2'}
    if portable:
        vectors.update(CFB8='3B79424C9C0DD436BACE9E0ED4586A4F32B9DED50AE3BA69D472E88267FB5052',
                       CFB128='3B3FD92EB72DAD20333449F8E83CFB4AC8A64537A0B3A93FCDE3CDAD9F1CE58B')
    for mode, cipher in vectors.items():
        key = aes(mode[:3], bytes.fromhex('2B7E151628AED2A6ABF7158809CF4F3C'), 16 if mode == 'CFB128' else 0)
        data = buf(plain, len(plain))
        for op, expected in (('Encrypt', bytes.fromhex(cipher)), ('Decrypt', plain)):
            iv = None if mode == 'ECB' else buf(bytes(range(16)), 16)
            call(op, key, data, 16, None, iv, 16 if iv else 0, data, 15, ref(written), 0, expect=0xc0000023)
            require(not written.value, 'short cipher destination')
            for pos in (0, 16):
                call(op, key, ref(data, pos), 16, None, iv, 16 if iv else 0, ref(data, pos), 16, ref(written), 0)
                require(written.value == 16, 'cipher length')
            require(data.raw == expected, mode + ' ' + op)
        call('DestroyKey', key)

    for mode in ('GCM', 'CCM'):
        key = aes(mode, bytes(16))
        for n in (0, 16, 17):
            data, nonce, tag = buf(max(n, 1)), buf(12), buf(12 if n == 17 and portable else 16)
            nonce[0] = 0 if n == 16 else n + 1
            aad = buf(b'abc') if n != 16 else None
            info = AuthInfo(ct.sizeof(AuthInfo), 1, ct.addressof(nonce), 12, ct.addressof(aad) if aad else None,
                            3 if aad else 0, ct.addressof(tag), len(tag))
            args = (key, data, n, ref(info), None, 0, data, n, ref(written), 0)
            call('Encrypt', *args)
            require(written.value == n, 'AEAD length')
            if mode == 'GCM' and n == 16:
                require(data.raw.hex() == '0388dace60b6a392f328c2b971b2fe78' and
                        tag.raw.hex() == 'ab6e47d42cec13bdf53a67b21257bddf', 'GCM vector')
            cipher = data.raw
            call('Decrypt', *args)
            require(not any(data.raw), 'authenticated decryption')
            data.raw = cipher
            tag[0] = tag[0][0] ^ 1
            call('Decrypt', *args, expect=0xc000a002)
            require(not written.value and not any(data.raw), 'AEAD failure output')
        call('DestroyKey', key)
    alg, key = provider('PBKDF2'), P()
    call('GenerateSymmetricKey', alg, ref(key), None, 0, b'password', 8, 0)
    call('CloseAlgorithmProvider', alg, 0)
    salt, name, count = buf(b'salt'), ct.create_unicode_buffer('SHA256'), ct.c_uint64(2)
    params = (Buffer * 3)(Buffer(8, 16, ct.addressof(count)), Buffer(4, 15, ct.addressof(salt)),
                          Buffer(ct.sizeof(name), 0, ct.addressof(name)))
    desc, out = Buffer(0, 3, ct.addressof(params)), buf(32)
    call('KeyDerivation', key, ref(desc), out, len(out), ref(written), 0)
    require(written.value == 32 and out.raw == hashlib.pbkdf2_hmac('sha256', b'password', b'salt', 2),
            'PBKDF2-SHA256')
    count.value = 0
    call('KeyDerivation', key, ref(desc), out, len(out), ref(written), 0, expect=0xc000000d)
    require(not written.value, 'zero PBKDF2 iterations')
    call('DestroyKey', key)
    print(path.stem, 'passed', flush=True)


def run_tests(folder):
    # Match the host's process MTA for the lifetime of all WinRT providers.
    com = ct.WinDLL('combase.dll')
    require(com.RoInitialize(1) >= 0, 'RoInitialize')
    try:
        for dll in ('winrt80', 'winrt81', 'portable'):
            check(folder / (dll + '.dll'))
    finally:
        com.RoUninitialize()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    options = parser.parse_args()
    require(sys.platform == 'win32' and ct.sizeof(P) == 8, 'Use the Windows x64 Python interpreter')
    with tempfile.TemporaryDirectory(prefix='windaot-crypto-') as temp:
        build(Path(temp), options)
        # Release the loaded test images before removing their build directory.
        process = multiprocessing.get_context('spawn').Process(target=run_tests, args=(Path(temp),))
        process.start()
        process.join()
        require(process.exitcode == 0, 'Adapter checks failed')
