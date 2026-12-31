"""Instantiate a local VS .NET UWP project template without redistributing it."""
from argparse import ArgumentParser
from hashlib import sha256
import json
from pathlib import Path
import re
from uuid import uuid4
from xml.etree import ElementTree as ET


def child(base, relative):
    path = (base / relative).resolve()
    if not path.is_relative_to(base) or path == base:
        raise ValueError(f'Invalid template path {relative}')
    return path


def instantiate(template, destination, name, sdk, minimum, framework):
    project = ET.parse(template).find('./{*}TemplateContent/{*}Project')
    if project is None or not re.fullmatch('[A-Za-z][A-Za-z0-9_]*', name):
        raise ValueError('Supply a VS project template and a simple project identifier')
    destination.mkdir(parents=True, exist_ok=False)
    values = {'safeprojectname': name, 'targetplatformversion': sdk, 'targetplatformminversion': minimum,
              'currentuiculturename': 'en-US', 'guid9': str(uuid4()),
              'XmlEscapedPublisherDistinguishedName': 'CN=WindAOT', 'XmlEscapedPublisher': 'WindAOT'}
    files = {}

    def expand(s):
        for key, value in values.items():
            s = s.replace('$' + key + '$', value)
        return s

    def visit(element, folder):
        if element.tag.endswith('Folder'):
            folder = child(folder, expand(element.get('TargetFolderName') or element.get('Name')))
        else:
            source = child(template.parent, element.get('File') or element.text.strip())
            path = child(folder, expand(element.get('TargetFileName') or source.name))
            raw = source.read_bytes()
            result = raw
            if element.get('ReplaceParameters') == 'true':
                result = expand(raw.decode('utf8')).encode('utf8')
                if framework and element is project:
                    result = re.sub(b'net[0-9]+[.]0-windows', (framework + '-windows').encode('ascii'), result)
            path.parent.mkdir(parents=True, exist_ok=True)
            with path.open('xb') as handle:
                handle.write(result)
            files[path.relative_to(destination).as_posix()] = {
                'template': sha256(raw).hexdigest(), 'output': sha256(result).hexdigest()}
        for item in element:
            visit(item, folder)

    visit(project, destination)
    record = dict(template=template.name, sha256=sha256(template.read_bytes()).hexdigest(),
                  parameters=values, overrideFramework=framework, files=files)
    destination.with_suffix('.template.json').write_text(json.dumps(record, indent=2), encoding='utf8')
    print(destination / (name + '.csproj'))


if __name__ == '__main__':
    p = ArgumentParser(description=__doc__)
    p.add_argument('--template', required=True, type=Path)
    p.add_argument('--output', required=True, type=Path)
    p.add_argument('--name', default='ModernCore')
    p.add_argument('--sdk', default='10.0.26100.0')
    p.add_argument('--minimum', default='10.0.19041.0')
    p.add_argument('--framework', choices=['net11.0'], help='Explicitly retarget the template (recorded in report)')
    args = p.parse_args()
    instantiate(args.template.resolve(), args.output.resolve(), args.name, args.sdk, args.minimum, args.framework)
