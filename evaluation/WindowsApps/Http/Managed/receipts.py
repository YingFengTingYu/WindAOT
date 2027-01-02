"""Recheck signed HttpProbe requests, including timeouts, without saving URLs or response data."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import sys
from xml.etree import ElementTree as ET
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from evidence import digest, image_record, load, require, verify_signed_copy


def package(folder):
    project = load(folder / 'windaot.json')
    require(project['app'] == 'HttpProbe' and project['windowsPackage']['internetClient'] is True,
            'Expected an HttpProbe export with the Internet capability')
    image = image_record(folder, False)
    build = folder / ('build-' + image['arch'])
    original = build / load(build / 'package.json')['package']
    phone = image['model'] == 'phone80'
    with zipfile.ZipFile(original) as archive:
        xml = ET.fromstring(archive.read('WMAppManifest.xml' if phone else 'AppxManifest.xml'))
        caps = xml.findall('App/Capabilities/*' if phone else '{*}Capabilities/*')
        require([c.get('Name') for c in caps] == ['ID_CAP_NETWORKING' if phone else 'internetClient'],
                'Unexpected package capability')
        name = None if phone else xml.find('{*}Identity').get('Name')
    return image, original, name


def check_output(lines, errors, result):
    # Reject unexpected diagnostics. All retained fields come from a small
    # vocabulary, including the server header name but never its value.
    timeout = 15
    if lines and (m := re.fullmatch(r'(60|120) second request timeout', lines[0])):
        timeout = int(m[1])
        lines.pop(0)
    higher = lines[:1] == ['Request HTTP/1.1 or higher']
    if higher:
        lines.pop(0)
    require(lines and lines.pop(0) == 'Pre-cancellation OK', 'Missing pre-cancellation check')
    info = dict(policy='OrHigher' if higher else 'OrLower', timeoutSeconds=timeout)
    for method in ('GET', 'HEAD'):
        if result == 1 and not lines and errors[:1] == ['FAIL ' + method]:
            if errors[1:] and all(e == 'TaskCanceledException 0x8013153B' for e in errors[1:]):
                info['canceled'] = method
            elif errors[1:] == ['HttpRequestException 0x80131500', 'Truncated HTTP response.']:
                info['truncated'] = method
            else:
                raise ValueError('Unexpected error, inspect locally')
            return info
        row = info[method] = {}
        if timeout != 15:
            version = re.fullmatch(method + r' HTTP/(\d+)\.(\d+) headers after (\d+) ms', lines.pop(0))
            require(version, 'Missing HTTP version')
            major, minor, elapsed = map(int, version.groups())
            require((major, minor) >= (1, 1) if higher else (major, minor) <= (1, 1),
                    'Response violates version policy')
            row.update(version=f'{major}.{minor}', headersMs=elapsed)
        response = re.fullmatch(method + r' (2\d\d) header=(Date|Content-Type|ETag) bytes=(\d+)', lines.pop(0))
        require(response and (int(response[3]) > 0) == (method == 'GET'), 'Missing or unexpected response body')
        row.update(status=int(response[1]), header=response[2], bytes=int(response[3]))
    require(result == 0 and lines == ['PASS HttpProbe'] and not errors, 'Incomplete request evidence')
    return info


def request(packages, endpoint, directory):
    event = load(directory / 'activation.json')
    key = event['appxSha256'].lower()
    image, original, name = packages[key]
    require(name and event['deployment'] == 'signed-appx' and event['activated'] and
            event['tokenIsAppContainer'] is True and event['packageRemoved'] and
            event['package'] == event['processIdentity'] and event['package'].startswith(name + '_') and
            event['architecture'] == image['arch'] and event['exeSha256'].lower() == image['exeSha256'] and
            len(bytes.fromhex(event['signerSha256'])) == 32, 'Missing identity, signature or cleanup evidence')
    verify_signed_copy(original, directory / 'test.appx', event['signedAppxSha256'])
    result = int(event['mainResult'])
    require(result in (0, 1) and event.get('exitCode') in (0, 1) and event['passed'] == (result == 0) and
            (directory / 'windaot-result.txt').read_bytes().strip() == str(result).encode(), 'Result mismatch')
    streams = [directory / ('windaot-' + n + '.txt') for n in ('stdout', 'stderr')]
    checked = check_output(*(p.read_text(encoding='utf-8-sig').splitlines() for p in streams), result)
    duration = datetime.fromisoformat(event['removalStartedUtc']) - datetime.fromisoformat(event['activatedUtc'])
    require(duration.total_seconds() >= 0, 'Invalid timestamps')
    return dict(endpoint=endpoint, system=event['system'], package=event['package'], packageSha256=key,
                signedAppxSha256=event['signedAppxSha256'].lower(), signerSha256=event['signerSha256'].lower(),
                tokenIsAppContainer=True, packageRemoved=True, activationMs=int(duration.total_seconds() * 1000),
                mainResult=result, exitCode=event['exitCode'], cleanExit=event['exitCode'] == 0,
                stdoutSha256=digest(streams[0]), stderrSha256=digest(streams[1]), **checked)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--export', type=Path, nargs='+', required=True)
    parser.add_argument('--run', nargs=2, action='append', required=True, metavar=('ENDPOINT_LABEL', 'RECEIPT'))
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    packages = {}
    for folder in args.export:
        image, original, name = package(folder)
        require(image['packageSha256'] not in packages, 'Duplicate export')
        packages[image['packageSha256']] = image, original, name
    rows = []
    seen = set()
    for label, path in args.run:
        require(re.fullmatch(r'[a-z0-9-]{1,30}', label), 'Provide a short endpoint label, never a URL')
        require(Path(path).resolve() not in seen, 'Duplicate activation receipt')
        seen.add(Path(path).resolve())
        rows.append(request(packages, label, Path(path)))
    report = dict(images=[{k: v for k, v in image.items() if k != 'activation'}
                          for image, _, _ in packages.values()], requests=rows)
    args.output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(len(packages), 'packages,', len(rows), 'signed activations,',
          sum(row['mainResult'] == 0 for row in rows), 'successful Main results')


if __name__ == '__main__':
    main()
