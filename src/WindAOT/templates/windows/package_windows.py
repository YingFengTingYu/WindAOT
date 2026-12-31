"""Build a development package using SDK tools. Never install a certificate."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile
from xml.etree import ElementTree as ET
from windows_tools import require


def pack(tools, layout, base, *, indexed=False, resources=None):
    def run(*cmd):
        subprocess.run(cmd, env=tools.env, cwd=base.parent, check=True)

    if tools.model == 'phone80':
        # The SDK's native targets use the same container writer as other
        # Phone projects. Keep it outside the native application's payload.
        tasks = tools.kits / 'MSBuild/Microsoft/WindowsPhone/v8.0'
        msbuild = Path(os.environ['SystemRoot']) / 'Microsoft.NET/Framework/v4.0.30319/MSBuild.exe'
        require((tasks / 'Microsoft.Phone.Build.Tasks.dll').is_file(), f'Missing Phone 8.0 tools: {tasks}')
        # Without the SDK's registry entry the task resolves Tools/Marketplace
        # next to the project. Keep the official validator outside the XAP.
        marketplace = tools.kits / 'Microsoft SDKs/Windows Phone/v8.0/Tools/Marketplace'
        with tempfile.TemporaryDirectory(dir=base.parent) as staging:
            project = Path(staging) / 'PhoneNative.proj'
            shutil.copyfile(Path(__file__).with_name(project.name), project)
            shutil.copytree(marketplace, project.parent / 'Tools/Marketplace')
            run(msbuild, project, '/nologo', '/v:m', f'/p:PhoneTasks={tasks}', f'/p:Layout={layout}',
                f'/p:PackageDir={base.parent}', f'/p:Name={base.name}')
        path = Path(str(base) + '.xap')
    else:
        qualified = any('.scale-' in p.name for p in layout.rglob('*.png'))
        # A project can already contain the SDK's index (including embedded
        # XBF resources). Re-indexing it can overwrite or duplicate entries.
        if indexed:
            require(tools.modern and not resources and (layout / 'resources.pri').is_file(),
                    'Missing or conflicting project resource index')
        if (resources or qualified) and not indexed:
            pri = tools.kit_bin / 'makepri.exe'
            config = base.parent / 'priconfig.xml'
            run(pri, 'createconfig', '/cf', config, '/dq', 'und' if resources else 'en-US', '/o')
            # Single AppX. Otherwise MakePRI partitions scale-200 into a
            # satellite PRI that is only resolved in an AppX bundle.
            index = ET.parse(config)
            for packaging in index.findall('packaging'):
                index.getroot().remove(packaging)
            index.write(config, encoding='utf-8', xml_declaration=True)
            name = []
            if resources:
                # Keep the source .resw files out of the AppX. Qualifiers
                # (language and scale) are relative to the same index root.
                if qualified:
                    for asset in layout.rglob('*.png'):
                        if '.scale-' in asset.name:
                            dest = resources / asset.relative_to(layout)
                            dest.parent.mkdir(parents=True, exist_ok=True)
                            shutil.copyfile(asset, dest)
                identity = ET.parse(layout / 'AppxManifest.xml').find('{*}Identity')
                name = ['/in', identity.get('Name')]
            run(pri, 'new', '/pr', resources or layout, '/cf', config, *name, '/of', layout / 'resources.pri', '/o')
        path = Path(str(base) + '.appx')
        # 8.1 MakeAppx only checks literal paths. For localized templates the
        # PRI contains the mapping to the supplied scale-qualified assets.
        flags = ['/l'] if qualified and not tools.modern else []
        run(tools.kit_bin / 'makeappx.exe', 'pack', '/o', *flags, '/d', layout, '/p', path)

    with zipfile.ZipFile(path) as package:
        from urllib.parse import unquote
        names = {unquote(p).replace('\\', '/'): p for p in package.namelist()}
        require(len(names) == len(package.namelist()), 'Duplicate package paths')
        for file in layout.rglob('*'):
            if file.is_file():
                key = file.relative_to(layout).as_posix()
                require(key in names and package.read(names[key]) == file.read_bytes(), f'Package mismatch: {key}')
    return path
