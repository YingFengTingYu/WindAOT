"""Recheck evidence from stock.py, exported projects and Activate.ps1, without retaining binaries."""
import argparse
import hashlib
import json
from pathlib import Path
import sys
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
        detail = dict(minimum=target['minOS'], device=target['device'], family=target['deviceFamily'],
                      frontend=source['frontend'],
                      runtime={k: pack[k] for k in ('rid', 'origin', 'manifestSha256', 'coreLibSha256')},
                      inputSha256=project['assemblies'][0]['Sha256'], winmd=source['winmd'],
                      bindingsSha256=fingerprint(project['windowsPackage'].get('bindings', [])),
                      importLibrariesSha256=fingerprint(source['image']['libraries']),
                      linker=source['linker'], crt=source['crt'])
        if 'vclibs' in source:
            detail['vclibsSha256'] = source['vclibs']['sha256']
        if 'apiListSha256' in source['image']:
            detail['apiList'] = source['image']['apiList']
            detail['apiListSha256'] = source['image']['apiListSha256']
    require(digest(exe) == exe_hash and digest(package) == package_hash, f'Changed artifact in {folder}')
    with zipfile.ZipFile(package) as archive:
        require(archive.read(exe.name) == exe.read_bytes(), 'Wrong packaged executable')
        manifest = archive.read('WMAppManifest.xml' if model == 'phone80' else 'AppxManifest.xml')
        xml = ET.fromstring(manifest)
        if model == 'phone80':
            require(xml.find('App').get('RuntimeType') == 'Modern Native' and
                    xml.find('App/Tasks/DefaultTask').get('ImagePath') == exe.name, 'Wrong native XAP')
        else:
            cpu = 'arm' if arch == 'arm32' else arch
            require(xml.find('{*}Identity').get('ProcessorArchitecture') == cpu and
                    xml.find('{*}Applications/{*}Application').get('Executable') == exe.name, 'Wrong AppX')
        detail['manifestSha256'] = hashlib.sha256(manifest).hexdigest()
    subsystem = {'8.0': '6.2', '8.1': '6.3'}.get(sdk, '10.0')
    image = read_pe(exe, arch, subsystem, model != 'phone80', record_ordinals=stock)
    if not stock:
        require(source['image']['imports'] == image['imports'], 'Changed import audit')
    return dict(model=model, arch=arch, sdk=sdk, toolset=source['toolset'], compiler=source['compiler'],
                **detail, machine=image['machine'], subsystem=subsystem, dllCharacteristics=image['dllCharacteristics'],
                importsSha256=fingerprint(image['imports']), imports=sum(map(len, image['imports'].values())),
                exeSha256=exe_hash, packageSha256=package_hash, activation=None)


def summarize(folders, exports, activations):
    runs = {}
    for directory in activations:
        run = load(directory / 'activation.json')
        require(run['activated'] and run['passed'] and run['package'] == run['processIdentity'], 'Activation failed')
        require(run['appxSha256'].lower() not in runs, 'Duplicate activation evidence')
        runs[run['appxSha256'].lower()] = run
    report = {}
    for group, paths in (('stock', folders), ('windaot', exports)):
        rows = report[group] = []
        for folder in paths:
            row = image_record(folder, group == 'stock')
            event = runs.pop(row['packageSha256'], None)
            if event:
                require(event['stock'] == (group == 'stock') and event['architecture'] == row['arch'] and
                        event['exeSha256'].lower() == row['exeSha256'], 'Mismatched activation evidence')
                run = row['activation'] = {k: event[k] for k in ('system', 'deployment', 'package', 'framework')}
                if event['stock']:
                    run['aliveAfterMs'] = event['aliveAfterMs']
                else:
                    require(event['mainResult'] == '0', 'Managed entry failed')
                    run.update(mainResult=0, stdout=event.get('stdout', []))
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
