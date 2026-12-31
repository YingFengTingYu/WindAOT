"""Build the vendor's Direct3D .vstemplate using the matching SDK without an IDE."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
from uuid import uuid4
from xml.etree import ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/WindAOT/templates/windows"))
from windows_tools import WindowsTools, digest, require, tool_arguments
from package_windows import pack


def instantiate(template, output, name, sdk, toolset):
    xml = ET.parse(template)
    project = xml.find('.//{*}Project')
    tokens = dict(projectname=name, safeprojectname=name, ext_projectname=name, ext_safeprojectname=name,
                  XmlEscapedPublisher='WindAOT Development', XmlEscapedPublisherDistinguishedName='CN=WindAOT Development',
                  currentuiculturename='en-US', targetnametoken=name, targetplatformversion=sdk,
                  targetplatformminversion=sdk, platformtoolset=toolset,
                  guid1=str(uuid4()), guid3=str(uuid4()), guid9=str(uuid4()))
    sources = {}

    def expand(text):
        return re.sub(r'\$([A-Za-z0-9_]+)\$', lambda m: tokens[m[1]], text)

    def copy(folder, dest):
        for item in folder:
            if item.tag.endswith('Folder'):
                copy(item, dest / item.get('TargetFolderName', item.get('Name')))
            elif item.tag.endswith('ProjectItem'):
                src = template.parent / item.text
                if src.suffix.lower() in ('.pfx', '.cache', '.filters'):
                    continue
                path = dest / expand(item.get('TargetFileName', item.text))
                require(path.resolve().is_relative_to(output), 'Invalid template path')
                path.parent.mkdir(parents=True, exist_ok=True)
                if item.get('ReplaceParameters', '').lower() == 'true':
                    text = src.read_bytes().decode('utf-8')
                    path.write_bytes(expand(text).encode('utf-8'))
                else:
                    shutil.copyfile(src, path)
                sources[src.name] = digest(src)
    copy(project, output)
    return {**sources, template.name: digest(template)}


def build(args):
    tools = WindowsTools(args, args.arch, args.model, args.sdk, None)
    if args.platform_winmd:
        tools.platform = args.platform_winmd.resolve()
    require(tools.platform.is_file(), 'Supply --platform-winmd from the matching VC Store tools.')
    name = 'WindStock' + args.model + args.sdk.split('.')[-2] + args.arch
    out = args.output.resolve()
    out.mkdir(parents=True)
    src = out / 'source'
    stage = out / 'layout'
    hashes = instantiate(args.template.resolve(), src, name, args.sdk, tools.toolset)
    commands = []

    def run(*cmd):
        commands.append(list(map(str, cmd)))
        (out / 'commands.json').write_text(json.dumps(commands, indent=2))
        subprocess.run(cmd, cwd=src, env=tools.env, check=True)

    shutil.copytree(src / 'Assets', stage / 'Assets')
    for shader in sorted(src.rglob('*.hlsl')):
        profile = 'vs' if 'Vertex' in shader.name else 'ps'
        run(tools.kit_bin / 'fxc.exe', '/nologo', '/T', profile + '_4_0_level_9_3', '/E', 'main',
            '/Fo', stage / (shader.stem + '.cso'), shader.relative_to(src))
    defines = ['/DNDEBUG', '/D_UNICODE', '/DUNICODE', '/DWINAPI_FAMILY=' + tools.family]
    if tools.phone:
        defines += ['/DPSAPI_VERSION=2', '/D_UITHREADCTXT_SUPPORT=0']
    run(tools.bin / 'cl.exe', '/nologo', '/c', '/MD', '/ZW', '/EHsc', '/bigobj', '/O1', '/I.', *defines,
        '/AI' + str(tools.winmd.parent), '/AI' + str(tools.platform.parent), '/FU' + str(tools.winmd),
        *[p.relative_to(src) for p in sorted(src.rglob('*.cpp'))])
    libs = ['d3d11.lib', 'dxgi.lib']
    if args.model != 'phone80':
        libs += ['d2d1.lib', 'dwrite.lib']
        if not tools.phone:
            libs += ['windowscodecs.lib']
    exe = stage / (name + '.exe')
    # v110_wp80 sets AppContainer=false. The native project suppresses
    # ole32, and WindowsPhone.Common.props for 8.1 also suppresses kernel32.
    flags = [] if tools.model == 'phone80' else ['/APPCONTAINER']
    if tools.phone:
        flags += ['/NODEFAULTLIB:ole32.lib']
    if tools.model == 'phone81':
        flags += ['/NODEFAULTLIB:kernel32.lib']
    run(tools.bin / 'link.exe', '/nologo', *flags, '/DYNAMICBASE', '/NXCOMPAT', '/MANIFEST:NO',
        '/SUBSYSTEM:WINDOWS,' + tools.subsystem, '/OUT:' + str(exe), '/MAP:' + str(out / 'app.map'),
        *sorted(src.glob('*.obj')), *tools.link, *libs)
    # These are the manifest substitutions normally performed by the AppX targets.
    # Preserve template files, including all application and shader sources.
    if args.model == 'phone80':
        shutil.copyfile(src / 'WMAppManifest.xml', stage / 'WMAppManifest.xml')
    else:
        manifest = (src / 'Package.appxmanifest').read_text(encoding='utf-8-sig')
        manifest = manifest.replace('<Identity', f'<Identity ProcessorArchitecture="{tools.cpu}"', 1)
        manifest = manifest.replace('x-generate', 'en-US').replace('10.0.0.0', args.sdk)
        crt = tools.framework_identity()
        dependency = ('<PackageDependency Name="{Name}" Publisher="{Publisher}" MinVersion="{Version}"/>'
                      .format(**crt))
        if '</Dependencies>' in manifest:
            manifest = manifest.replace('</Dependencies>', dependency + '</Dependencies>')
        else:
            manifest = manifest.replace('<Resources>', '<Dependencies>' + dependency + '</Dependencies><Resources>')
        (stage / 'AppxManifest.xml').write_text(manifest, encoding='utf-8')
    artifact = pack(tools, stage, out / name)
    result = dict(model=tools.model, arch=tools.arch, sdk=tools.sdk, toolset=tools.toolset, sources=hashes,
                  compiler=digest(tools.bin / 'cl.exe'), metadata=digest(tools.winmd),
                  executable=digest(exe), package=digest(artifact), framework=tools.framework_identity())
    (out / 'stock.json').write_text(json.dumps(result, indent=2) + '\n', encoding='utf8')
    print('Packaged', artifact)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    tool_arguments(parser)
    parser.add_argument('--template', type=Path, required=True)
    parser.add_argument('--platform-winmd', type=Path, help='Matching C++/CX platform.winmd for the vendor template')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--arch', choices=['x86', 'x64', 'arm32', 'arm64'], required=True)
    parser.add_argument('--model', choices=['uwp', 'store', 'phone80', 'phone81'], required=True)
    parser.add_argument('--sdk', required=True)
    build(parser.parse_args())
