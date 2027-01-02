"""Recheck evidence from stock.py, exported projects and Activate.ps1, without retaining binaries."""
import argparse
import hashlib
import json
from pathlib import Path
import sys
from urllib.parse import unquote
from xml.etree import ElementTree as ET
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'src/WindAOT/templates/windows'))
from verify_windows import read_pe
from windows_tools import digest, require


def load(path):
    return json.loads(path.read_bytes())


def fingerprint(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def image_record(folder, stock):
    if stock:
        source = load(folder / 'stock.json')
        model, arch, sdk = (source[k] for k in ('model', 'arch', 'sdk'))
        exe, = (folder / 'layout').glob('*.exe')
        package, = folder.glob('*.xap' if model == 'phone80' else '*.appx')
        exe_hash, package_hash = source['executable'], source['package']
        detail = dict(template=next(s for s in source['sources'] if s.endswith('.vstemplate')),
                      sourcesSha256=fingerprint(source['sources']), winmd=source['metadata'])
        if source.get('framework'):
            detail['vclibs'] = source['framework']['Name'] + ' ' + source['framework']['Version']
    else:
        project = load(folder / 'windaot.json')
        source = load(folder / ('build-' + project['target']) / 'package.json')
        model, arch, sdk = (source[k] for k in ('model', 'arch', 'sdk'))
        target = project['targetProfile']
        require(target == source['target'] and target['appModel'] == model and target['windowsSdk'] == sdk and
                project['target'] == arch and project['runtimePack']['rid'] == source['framework'], 'Target mismatch')
        output = folder / ('build-' + arch)
        exe, package = output / 'bin' / (project['app'] + '.exe'), output / source['package']
        exe_hash, package_hash = source['image']['sha256'], source['sha256']
        pack = project['runtimePack']
        # Only source packs have an external manifest. Official runtime packs
        # are pinned by the digest of their managed assembly set instead.
        pack_digest = 'managedSha256' if pack['origin'] == 'official' else 'manifestSha256'
        require(len(bytes.fromhex(pack[pack_digest])) == 32, 'Missing runtime pack digest')
        detail = dict(minimum=target['minOS'], device=target['device'], family=target['deviceFamily'],
                      frontend=source['frontend'],
                      runtime={k: pack[k] for k in ('rid', 'origin', 'version', pack_digest, 'coreLibSha256')},
                      inputSha256=project['assemblies'][0]['Sha256'], winmd=source['winmd'],
                      bindingsSha256=fingerprint(project['windowsPackage'].get('bindings', [])),
                      importLibrariesSha256=fingerprint(source['image']['libraries']),
                      linker=source['linker'], crt=source['crt'])
        if structures := project['windowsPackage'].get('abiStructures'):
            require(digest(folder / 'WindowsBindings.cpp') == source['bindings'], 'Changed Windows ABI definitions')
            detail['abiStructures'] = structures
            detail['bindingsSourceSha256'] = source['bindings']
        if 'fxcSha256' in source:
            require(source['direct3d'], 'Unexpected shader compiler for a package without a Direct3D surface')
            detail['fxcSha256'] = source['fxcSha256']
        if 'vclibs' in source:
            detail['vclibsSha256'] = source['vclibs']['sha256']
        if 'apiListSha256' in source['image']:
            detail['apiList'] = source['image']['apiList']
            detail['apiListSha256'] = source['image']['apiListSha256']
        managed = project['windowsPackage'].get('project')
        if managed:
            require(managed['rid'] == pack['rid'] and model == 'uwp', 'Unexpected project target')
            if arch == 'arm32':
                require(managed.get('ilLinkRuntimePack') == 'WindAOT.Runtime.win-arm' and pack['rid'] == 'win-arm',
                        'The ARM32 project did not use the locked runtime pack for ILLink')
            detail['project'] = {k: v for k, v in managed.items() if k not in ('payload', 'resources')}
            detail['project'].update(payloadFiles=len(managed['payload']),
                                     payloadSha256=fingerprint(managed['payload']),
                                     reswFiles=len(managed.get('resources', {})),
                                     reswSha256=fingerprint(managed.get('resources', {})))
            detail['linkedImportsSha256'] = fingerprint(source['linkedImports'])
            detail['assemblies'] = len(project['assemblies'])
    require(digest(exe) == exe_hash and digest(package) == package_hash, f'Changed artifact in {folder}')
    with zipfile.ZipFile(package) as archive:
        require(archive.read(exe.name) == exe.read_bytes(), 'Wrong packaged executable')
        if not stock and managed:
            names = {unquote(n).replace('\\', '/'): n for n in archive.namelist()}
            require(len({n.casefold() for n in names}) == len(archive.namelist()), 'Duplicate AppX entries')
            require([n for n in names if n.lower().endswith(('.dll', '.sys', '.ocx', '.winmd', '.exe'))] == [exe.name],
                    'Unexpected binary in native UWP package')
            for relative, expected in managed['payload'].items():
                require(hashlib.sha256(archive.read(names[relative])).hexdigest() == expected,
                        f'Mismatched package payload: {relative}')
            for relative, expected in managed.get('resources', {}).items():
                require(digest(folder / 'uwp-resources' / relative) == expected, 'Changed .resw input')
            if 'resources.pri' in names:
                detail['project']['priSha256'] = hashlib.sha256(archive.read(names['resources.pri'])).hexdigest()
            if managed.get('resources') or managed['xaml']:
                require('priSha256' in detail['project'], 'Missing package index')
            if managed['xaml']:
                pages = sorted(n for n in names if n.lower().endswith('.xbf'))
                require(pages, 'Missing XAML binaries')
                detail['project']['xbf'] = pages
        manifest = archive.read('WMAppManifest.xml' if model == 'phone80' else 'AppxManifest.xml')
        xml = ET.fromstring(manifest)
        if model == 'phone80':
            require(xml.find('App').get('RuntimeType') == 'Modern Native' and
                    xml.find('App/Tasks/DefaultTask').get('ImagePath') == exe.name, 'Wrong native XAP')
        else:
            cpu = 'arm' if arch == 'arm32' else arch
            if not stock and managed:
                require(xml.find('{*}Applications/{*}Application').get('EntryPoint') ==
                        project['windowsPackage']['entryPoint'], 'Wrong project activation entry')
                detail['project']['manifestInPackageSha256'] = hashlib.sha256(manifest).hexdigest()
                detail['project']['capabilities'] = sorted(c.get('Name') for c in xml.findall('{*}Capabilities/*'))
                detail['project']['packageBytes'] = package.stat().st_size
            require(xml.find('{*}Identity').get('ProcessorArchitecture') == cpu and
                    xml.find('{*}Applications/{*}Application').get('Executable') == exe.name, 'Wrong AppX')
        detail['manifestSha256'] = hashlib.sha256(manifest).hexdigest()
    subsystem = {'8.0': '6.2', '8.1': '6.3'}.get(sdk, '10.0')
    ordinals = {} if stock else source['image'].get('ordinalNames', {})
    image = read_pe(exe, arch, subsystem, model != 'phone80', record_ordinals=stock or bool(ordinals))
    if not stock:
        require(source['image']['imports'] == image['imports'], 'Changed import audit')
        require({(dll, name) for dll, names in ordinals.items() for name in names} ==
                {(dll, name) for dll, names in image['imports'].items() for name in names if name.startswith('#')},
                'Missing ordinal audit')
        if ordinals:
            detail['ordinalNames'] = ordinals
    return dict(model=model, arch=arch, sdk=sdk, toolset=source['toolset'], compiler=source['compiler'],
                **detail, machine=image['machine'], subsystem=subsystem, dllCharacteristics=image['dllCharacteristics'],
                importsSha256=fingerprint(image['imports']), imports=sum(map(len, image['imports'].values())),
                exeSha256=exe_hash, packageSha256=package_hash, activation=None)


def verify_signed_copy(original, signed, expected):
    require(digest(signed) == expected.lower(), 'Signed file changed')
    with zipfile.ZipFile(original) as app, zipfile.ZipFile(signed) as copy:
        extras = {'AppxSignature.p7x', 'AppxMetadata/CodeIntegrity.cat'}
        for archive in (app, copy):
            require(len(archive.namelist()) == len({p.casefold() for p in archive.namelist()}), 'Duplicate entry')
        require(set(copy.namelist()) == set(app.namelist()) | extras and
                not extras.intersection(app.namelist()) and all(copy.read(n) for n in extras), 'Signature metadata')
        for entry in app.namelist():
            if entry != '[Content_Types].xml':
                require(app.read(entry) == copy.read(entry), 'Signed payload differs: ' + entry)


def summarize(folders, exports, activations):
    runs = {}
    for directory in activations:
        run = load(directory / 'activation.json')
        require(run['activated'] and run['passed'] and run['package'] == run['processIdentity'], 'Activation failed')
        require(run['appxSha256'].lower() not in runs, 'Duplicate activation evidence')
        runs[run['appxSha256'].lower()] = run, directory
    report = {}
    for group, paths in (('stock', folders), ('windaot', exports)):
        rows = report[group] = []
        for folder in paths:
            row = image_record(folder, group == 'stock')
            record = runs.pop(row['packageSha256'], None)
            if record:
                event, directory = record
                require(event['stock'] == (group == 'stock') and event['architecture'] == row['arch'] and
                        event['exeSha256'].lower() == row['exeSha256'], 'Mismatched activation evidence')
                run = row['activation'] = {k: event[k] for k in ('system', 'deployment', 'package', 'framework')}
                if event['deployment'] == 'signed-appx':
                    if group == 'stock':
                        original, = folder.glob('*.appx')
                    else:
                        build = folder / ('build-' + row['arch'])
                        original = build / load(build / 'package.json')['package']
                    verify_signed_copy(original, directory / 'test.appx', event['signedAppxSha256'])
                    require(len(bytes.fromhex(event['signerSha256'])) == 32 and event.get('packageRemoved'),
                            'Missing signer or cleanup evidence')
                    run.update(signedAppxSha256=event['signedAppxSha256'].lower(),
                               signerSha256=event['signerSha256'].lower(), packageIdentityChecked=True)
                    if 'tokenIsAppContainer' in event:
                        require(event['tokenIsAppContainer'] is True, 'Expected a sandboxed process')
                        run['tokenIsAppContainer'] = True
                if 'packageRemoved' in event:
                    require(event['packageRemoved'], 'Test registration remained installed')
                    run['packageRemoved'] = True
                if 'exitCode' in event:
                    run['exitCode'] = event['exitCode']
                if event.get('view'):
                    require(event['window']['class'] == 'Windows.UI.Core.CoreWindow' and event['visibleForMs'] >= 4000
                            and event.get('closePosted') and event.get('packageRemoved'), 'Incomplete window lifecycle')
                    run.update(window={k: v for k, v in event['window'].items() if k != 'hwnd'})
                    if event.get('stdout'):
                        lines = (directory / 'windaot-stdout.txt').read_text(encoding='utf8').splitlines()
                        require([line for line in lines if line in event['stdout']] == event['stdout'],
                                'Mismatched view test output')
                        run['stdout'] = event['stdout']
                    for key in ('visibleForMs', 'closeTarget', 'beforeRemoval', 'cleanExit',
                                'exitedOnRemoval', 'capture', 'captureAfter', 'receipt'):
                        if key in event:
                            run[key] = event[key]
                    frames = [run[k] for k in ('capture', 'captureAfter') if k in run]
                    frames.extend((run.get('receipt') or {}).get('frames', []))
                    for frame in frames:
                        path = directory / frame['file']
                        require(path.resolve().parent == directory.resolve() and path.is_file(), 'Missing window capture')
                        frame['pngSha256'] = digest(path)
                elif event['stock']:
                    run['aliveAfterMs'] = event['aliveAfterMs']
                else:
                    require(event['mainResult'] == '0', 'Managed entry failed')
                    require(event.get('exitCode') in (0, 1), 'Missing or unexpected process exit after Main')
                    run.update(mainResult=0, stdout=event.get('stdout', []))
                    if event['deployment'] == 'signed-appx':
                        require((directory / 'windaot-result.txt').read_bytes().strip() == b'0',
                                'Missing signed application result')
                        run['cleanExit'] = event['exitCode'] == 0
                        for stream in ('stdout', 'stderr'):
                            path = directory / ('windaot-' + stream + '.txt')
                            if path.is_file():
                                run[stream + 'Sha256'] = digest(path)
                                if stream == 'stderr':
                                    run['stderrPassCount'] = sum(line.startswith(b'PASS ')
                                                                 for line in path.read_bytes().splitlines())
                    if not run['stdout'] and (directory / 'windaot-stdout.txt').exists():
                        run['stdout'] = (directory / 'windaot-stdout.txt').read_text(encoding='utf8').splitlines()
            rows.append(row)
        rows.sort(key=lambda r: (r['model'], r['sdk'], r['arch'], r.get('family') or ''))
    require(not runs, 'Activation evidence has no matching package')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('stock', 'export', 'activation'):
        parser.add_argument('--' + name, type=Path, nargs='+', default=[])
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    report = summarize(args.stock, args.export, args.activation)
    args.output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8', newline='\n')
    for name, rows in report.items():
        print(name, len(rows), 'packaged,', sum(bool(r['activation']) for r in rows), 'activated')
