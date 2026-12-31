"""Run trusted, local WP8 ARM XAP builds with Windows Phone Runtime 0.2.25.

The runner is an optional Windows x64 compatibility layer. This does not install
a XAP, start a Phone OS, or run the x86 emulator or a Phone 8.1 WinRT package.
"""
import argparse
import json
import os
from pathlib import Path, PureWindowsPath
import re
import subprocess
import sys
from xml.etree import ElementTree as ET
import zipfile

from evidence import digest, fingerprint, image_record, load, require


def check_storage(data):
    root = data / 'storage'
    expected = {'root.txt': b'root'}
    expected.update({f'风🌿/nested/sample-{i}.bin': bytes([i]) for i in range(80)})
    files = {path.relative_to(root).as_posix(): path for path in root.rglob('*') if path.is_file()}
    require(files.keys() == expected.keys(), 'Missing or unexpected files after the guest deleted its save')
    for name, path in files.items():
        require(path.read_bytes() == expected[name], f'Guest content mismatch for {name}')
    return dict(verifiedFiles=len(files), contentSha256=fingerprint({k: digest(p) for k, p in files.items()}))


def run_host(driver, directory, source, kind):
    stock = kind == 'stock'
    if kind in ('storage', 'finalizers'):
        # WPR 0.2.25 does not execute VC11's _Call_onceEx callback.
        # Keep these two experiments separate from production XAP tests.
        gc = source / 'native/runtime/core/dn2cpp_gc.cpp'
        require(digest(gc) == '854e9af41c53bab3e70154a0acd6aa902a4e3d17bf1ee61f98ac362688dbb4d7',
                'Expected the isolated WPR diagnostic build. See PhoneRunner.md.')
    record = image_record(source, stock)
    require((record['model'], record['arch'], record['sdk']) == ('phone80', 'arm32', '8.0'),
            'Expected a WP8 ARM package')
    if not stock:
        report = load(source / 'build-arm32/package.json')
        require(report['diagnostics'] and report['direct3d'], 'Build the probe with --diagnostics')
        if kind in ('mta', 'sta'):
            generated = (source / 'generated/generated.cpp').read_text(encoding='utf8')
            value = 'true' if kind == 'sta' else 'false'
            require('bool windaot_windows_sta() { return ' + value + '; }' in generated,
                    f'Expected the {kind.upper()} FrameProbe export')
    xap, = (source if stock else source / 'build-arm32').glob('*.xap')
    directory.mkdir()
    layout = directory / 'package'
    with zipfile.ZipFile(xap) as archive:
        for item in archive.namelist():
            path = PureWindowsPath(item)
            require(not path.anchor and '..' not in path.parts and ':' not in item, 'Invalid XAP path')
        archive.extractall(layout)
    manifest = ET.parse(layout / 'WMAppManifest.xml').getroot()
    entry = manifest.find('App/Tasks/DefaultTask').get('ImagePath')
    require(manifest.get('AppPlatformVersion') == '8.0' and Path(entry).name == entry,
            'Expected a native WP8 executable in the package root')
    exe = layout / entry
    require(digest(exe) == record['exeSha256'], 'Unpacked executable differs from the audit')

    # The unmodified Microsoft template normally loops until closed. Give
    # the probes headroom so hitting the frame limit cannot pass as Main.
    limit = 60 if stock else 40
    env = dict(os.environ, WPR_TEST_WP8_STOP_AFTER_FRAMES=str(limit),
               WPR_ARGS='WindAOT activation', WPR_WP8_GPU_TRACE='1')
    log = directory / 'runner.log'
    with log.open('wb') as output:
        result = subprocess.run(['dotnet', driver, exe, directory / 'data'], env=env, cwd=directory,
                                stdout=output, stderr=subprocess.STDOUT)
    lines = log.read_text(encoding='utf8', errors='replace').splitlines()
    require(result.returncode == 0 and 'Guest failure False' in lines, f'Runner failed. See {log}')
    summary, = [s for s in lines if s.startswith('[wpr-wp8] summary:')]
    outcome, = [s.removeprefix('Outcome ') for s in lines if s.startswith('Outcome ')]
    frames = int(re.search(r'frames=(\d+)', summary)[1])
    require(' trap=none ' in summary and ' slottrap=none ' in summary, f'Unexpected trap. See {log}')
    pixels = [tuple(map(int, m.groups())) for line in lines if
              (m := re.fullmatch(r'Readback (\d+)x(\d+) unique=(\d+) center=(\d+)/(\d+)/(\d+)/(\d+)', line))]
    defaults = re.search(r'defaulted=\[(.*?)\]', summary)[1]
    details = dict(packageSha256=record['packageSha256'], exeSha256=record['exeSha256'],
                   outcome=outcome, guestFrames=frames,
                   defaulted=defaults.split(', ') if defaults else [],
                   raised=sorted(set(re.findall(r'(\w+Exception) from 0x', summary))))
    if kind not in ('abi', 'storage', 'finalizers'):
        require(pixels, 'No host back-buffer readback')
        w, h, colors, *center = max(pixels, key=lambda p: p[2])
        details.update(hostSamples=len(pixels), backBuffer=[w, h], maxDistinctColors=colors, centerAtMaxColors=center)
    if stock:
        require(outcome == f'test hook WPR_TEST_WP8_STOP_AFTER_FRAMES={limit}' and frames == limit,
                f'Unexpected control outcome. See {log}')
        details['centerColors'] = sorted({p[3:] for p in pixels})[:8]
        details['observedClearSamples'] = sum(p[3:] == (25, 25, 112, 255) for p in pixels)
        return details

    require(set(details['defaulted']) <= {'__wgetmainargs x1', '_wfreopen_s x2'} and
            'defaultedslots=[]' in summary and 'guessedslots=[]' in summary, f'Unexpected fallback. See {log}')
    marker = directory / 'data/windaot-result.txt'
    require(marker.read_text(encoding='ascii').strip() == '0' and
            outcome == 'the image called CoreApplication.Exit()' and not details['raised'],
            f'Guest did not return normally. See {log}')
    details.update(mainResult=0, inputSha256=record['inputSha256'], fxcSha256=report['fxcSha256'])
    if kind in ('abi', 'storage', 'finalizers'):
        require(frames == 0, 'Nonvisual probes have no guest draws')
        details['bindingsSha256'] = record['bindingsSha256']
        details['activations'] = sorted({m[1] for line in lines if
                                         (m := re.search(r'activated: (Windows\.[.\w]+) ', line))})
        if kind == 'abi':
            require('Windows.Foundation.PropertyValue' in details['activations'], 'Missing WinRT factory activation')
        else:
            name = 'WindowsStorage' if kind == 'storage' else 'WindowsFinalizers'
            require(load(source / 'windaot.json')['app'] == name, f'Expected the {name} export')
            details.update(production=False, gcSourceSha256=digest(gc),
                           variant='WPR diagnostic only, local static finalizer ring initialization')
        if kind == 'storage':
            require('Windows.Storage.ApplicationData' in details['activations'], 'Missing application data activation')
            details.update(check_storage(directory / 'data'))
    elif kind == 'probe':
        require(frames == 1 and colors >= 256 and center[0] == 48 and center[3] == 255 and
                all(120 <= c <= 136 for c in center[1:3]), f'Missing WindowsProbe pixels. See {log}')
    else:
        # Sample the horizontal gradient and its time-varying green channel.
        # The host need not read back every guest frame.
        greens = sorted({g for _, _, n, r, g, b, a in pixels
                         if n >= 32 and r + b == 255 and 120 <= r <= 136 and a == 255})
        require(frames == 24 and len(greens) >= 3 and set(greens) <= set(range(0, 240, 10)),
                f'Expected a changing 24-frame gradient. See {log}')
        details['observedGreens'] = greens
    return details


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ('wpr', 'out'):
        parser.add_argument('--' + option, required=True, type=Path)
    for option in ('stock', 'probe', 'mta', 'sta'):
        parser.add_argument('--' + option, type=Path)
    parser.add_argument('--abi', type=Path, nargs='+', help='Run the nonvisual PropertyValue probes')
    parser.add_argument('--storage', type=Path, help='Diagnostic variant only. Check guest storage on the host')
    parser.add_argument('--finalizers', type=Path, help='Diagnostic variant only. Check concurrent finalizers')
    args = parser.parse_args()
    views = (args.stock, args.probe, args.mta, args.sta)
    nonvisual = args.abi or args.storage or args.finalizers
    if (nonvisual and any(views)) or (not nonvisual and not all(views)):
        parser.error('Supply nonvisual probes or all four of --stock, --probe, --mta and --sta')
    require(sys.platform == 'win32', 'Use a Windows x64 development machine')
    engine = args.wpr.resolve()
    runner = digest(engine / 'WPR.Engine.Wp8Native.dll')
    cpu = digest(engine / 'wprcpu.dll')
    require(runner == '77244d9d0d4900d7a0dc51cc55e23da5d112c146249e5f70b9aaa51e9ee3ac76' and
            cpu == '4118ef66818860b0e98f613468362591d55821d3233160871defa08575aec268',
            'This test uses the local Windows x64 release of WPR 0.2.25')
    dest = args.out.resolve()
    dest.mkdir(parents=True)
    project = Path(__file__).resolve().parent / 'PhoneRunner/ProbeHost.csproj'
    subprocess.run(['dotnet', 'build', project, '-c', 'Release', '-p:WPR=' + str(engine),
                    '--artifacts-path', dest / 'obj', '-o', dest / 'host', '-v:q'], check=True)
    report = dict(compatibilityLayer='WPR 0.2.25', engineSha256=runner, cpuSha256=cpu,
                  host=str(sys.getwindowsversion().build), guest='WP8 ARM Modern Native', deviceTest=False)
    host = dest / 'host/ProbeHost.dll'
    for kind in ('storage', 'finalizers'):
        source = getattr(args, kind)
        if source:
            run = run_host(host, dest / kind, source.resolve(), kind)
            report[kind] = run
            print(kind, run['outcome'], 'Main', run['mainResult'])
    if args.abi:
        report['abi'] = {}
        for i, export in enumerate(args.abi):
            name = load(export / 'windaot.json')['app']
            require(name not in report['abi'], 'Duplicate ABI probe')
            run = run_host(host, dest / f'abi-{i}', export.resolve(), 'abi')
            print(name, run['outcome'], 'Main', run['mainResult'])
            report['abi'][name] = run
    if not nonvisual:
        for kind in ('stock', 'probe', 'mta', 'sta'):
            run = run_host(host, dest / kind, getattr(args, kind).resolve(), kind)
            print(kind, run['guestFrames'], 'guest frames,', run['outcome'])
            report[kind] = run
        require(report['mta']['inputSha256'] != report['sta']['inputSha256'], 'Expected distinct Main variants')
    (dest / 'phone-runner.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf8', newline='\n')


if __name__ == '__main__':
    main()
