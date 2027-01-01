#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tool,
    [string]$Source = (Split-Path $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'
$entryPoint = Get-Item -LiteralPath $Tool
if ($entryPoint.PSIsContainer -or !$entryPoint.Length -or $entryPoint.Name -notin 'windaot.dll','windaot.exe','windaot') {
    throw "Expected windaot.dll or a standalone windaot executable at $Tool"
}
$folder = $entryPoint.DirectoryName
$standalone = $entryPoint.Name -ne 'windaot.dll'
$Source = (Resolve-Path -LiteralPath $Source).ProviderPath
$expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($name in 'runtime/CMakeLists.txt','runtime/core','runtime/cmake','third_party','LICENSE','src/WindAOT/notices') {
    $item = Get-Item -LiteralPath (Join-Path $Source $name)
    $files = if ($item.PSIsContainer) { Get-ChildItem -LiteralPath $item.FullName -File -Recurse -Force } else { $item }
    foreach ($file in $files) {
        $key = [IO.Path]::GetRelativePath($Source,$file.FullName).Replace('\','/')
        if ($key.StartsWith('runtime/core/dn2cpp_interp',[StringComparison]::Ordinal)) { continue }
        $key = $key.Replace('src/WindAOT/notices/', 'notices/')
        $expected.Add($key, $file.FullName)
    }
}
foreach ($component in 'DnZlib','DnZstd') {
    $expected.Add("notices/$component.NOTICES.txt", "$Source/internal/$component/THIRD-PARTY-NOTICES.txt")
}
$payload = Join-Path $folder 'windaot-runtime.zip'
$archive = [IO.Compression.ZipFile]::OpenRead($payload)
try {
    $checked = 0
    foreach ($entry in $archive.Entries) {
        if (!$entry.Name) { continue }
        $path = $entry.FullName.Replace('\','/')
        if (!$expected.ContainsKey($path)) { throw "Extra or duplicate native file $path" }
        $sourceFile = $expected[$path]
        $fileStream = [IO.File]::OpenRead($sourceFile)
        try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($fileStream)) }
        finally { $fileStream.Dispose() }
        $packed = $entry.Open()
        try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($packed)) }
        finally { $packed.Dispose() }
        if ($actual -ne $digest) { throw "Native source mismatch at $path" }
        $null = $expected.Remove($path)
        ++$checked
    }
} finally { $archive.Dispose() }
if ($expected.Count -gt 0) { throw "Missing native sources including $($expected.Keys | Select-Object -First 1)" }
$templates = "$Source/src/WindAOT/templates"
foreach ($file in Get-ChildItem -LiteralPath $templates -File -Recurse) {
    $name = [IO.Path]::GetRelativePath($templates, $file.FullName)
    $target = Join-Path $folder "templates/$name"
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
        throw "Template mismatch at $name"
    }
}
if ((Get-FileHash -LiteralPath "$Source/src/WindAOT/WindAOT.targets").Hash -ne
    (Get-FileHash -LiteralPath "$folder/WindAOT.targets").Hash) { throw 'WindAOT.targets missing or stale.' }
# Inspect metadata without loading the compiler or its target framework into PowerShell.
function Assert-PackageAssembly([string]$File) {
    try { $name = [Reflection.AssemblyName]::GetAssemblyName($File).Name }
    catch { throw "Missing or invalid managed assembly $File" }
    if ($name -cne [IO.Path]::GetFileNameWithoutExtension($File)) {
        throw "Assembly identity '$name' does not match $File"
    }
}

foreach ($file in 'Dn2Cpp.Runtime.dll','DnBrotli.dll','DnHttp.dll','DnZlib.dll','DnZstd.dll') {
    Assert-PackageAssembly "$folder/$file"
}
if ((Get-FileHash -LiteralPath "$Source/src/ILDiet.Core/Mono.Cecil.LICENSE.txt").Hash -ne
    (Get-FileHash -LiteralPath "$folder/Mono.Cecil.LICENSE.txt").Hash) { throw 'Mono.Cecil license mismatch.' }
foreach ($component in 'DnZlib','DnZstd') {
    if ((Get-FileHash -LiteralPath "$Source/internal/$component/THIRD-PARTY-NOTICES.txt").Hash -ne
        (Get-FileHash -LiteralPath "$folder/$component.NOTICES.txt").Hash) { throw "$component notices mismatch." }
}

$compiler = 'windaot.dll','Dn2Cpp.Transpiler.dll','ILCompiler.DependencyAnalysisFramework.dll',
    'ILDiet.Core.dll','WindAOT.IL.dll','Mono.Cecil.dll'
$bundled = Test-Path -LiteralPath "$folder/packs"
if ($bundled) {
    # The example exercises one RID. Verify every packaged layer and PAL,
    # including targets that cannot execute on this host.
    $python = Get-Command -Name python3,python -CommandType Application -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (!$python) { throw 'Checking a bundled runtime pack requires Python 3.9 or newer.' }
    & $python.Source -B "$Source/tools/Bcl/pack.py" verify "$folder/packs"
    if ($LASTEXITCODE) { throw 'Invalid bundled runtime pack.' }
}
if ($standalone) {
    try {
        $null = [Reflection.AssemblyName]::GetAssemblyName($entryPoint.FullName)
        throw "Expected a native executable at $Tool"
    } catch [BadImageFormatException] { }

    $managedOnly = $compiler + 'windaot.deps.json','windaot.runtimeconfig.json','ildiet','ildiet.exe','ildiet.dll'
    foreach ($item in Get-ChildItem -LiteralPath $folder -Recurse -Force) {
        if ($item.Name -in $managedOnly -or $item.Name -like 'Mono.Cecil.*.dll') {
            throw "Standalone package includes a managed compiler component $($item.FullName)"
        }
    }
    $framework = Join-Path $folder 'framework'
    $notices = 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'
    foreach ($name in $notices + 'System.Private.CoreLib.dll','System.Runtime.dll') {
        if (!(Test-Path -LiteralPath "$framework/$name" -PathType Leaf) -or
            !(Get-Item -LiteralPath "$framework/$name").Length) { throw "Missing framework file $name" }
    }
    $lock = Get-Content -LiteralPath "$Source/src/WindAOT/Targets/net11.0.lock.json" -Raw | ConvertFrom-Json -AsHashtable
    $rid = [IO.File]::ReadAllText("$framework/windaot-rid.txt").Trim()
    if (!$lock.packages[$rid].coreLib -or
        (Get-FileHash -LiteralPath "$framework/System.Private.CoreLib.dll").Hash -ne $lock.packages[$rid].coreLib) {
        throw "The framework CoreLib does not match the locked RID '$rid'."
    }
    $apple = !$bundled -and $rid -cin 'osx-arm64','osx-x64'
    foreach ($item in Get-ChildItem -LiteralPath $framework -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $($item.Name)" }
        if (!$item.PSIsContainer -and $item.Name -cin ($notices + 'windaot-rid.txt')) { continue }
        if ($apple -and $item.PSIsContainer -and $item.Name -ceq 'native') { continue }
        if ($item.PSIsContainer -or $item.Extension -ne '.dll') { throw "Unexpected framework file $($item.Name)" }
        Assert-PackageAssembly $item.FullName
    }
    if ($apple) {
        $pal = $lock.packages["nativeaot.$rid"].native
        $archives = @(Get-ChildItem -LiteralPath "$framework/native" -Force)
        if (!$pal.Count -or $archives.Count -ne $pal.Count) { throw "Incomplete Apple PAL for $rid." }
        foreach ($item in $archives) {
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (Get-FileHash -LiteralPath $item.FullName).Hash -ne $pal[$item.Name]) {
                throw "Invalid Apple PAL for $rid at $($item.Name)."
            }
        }
    }
} else {
    foreach ($name in $compiler) { Assert-PackageAssembly "$folder/$name" }
}
Write-Host "PASS $checked native files, project templates, runtime assemblies, licenses and MSBuild target"
