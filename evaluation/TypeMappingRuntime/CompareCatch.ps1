param([Parameter(Mandatory)][string]$Output)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).ProviderPath
$work = (Resolve-Path -LiteralPath $Output).ProviderPath
$probe = Join-Path $work 'artifacts/bin/TypeMappingRuntime/release/TypeMappingRuntime.dll'
$driver = Join-Path $work 'artifacts/bin/Driver/release/Driver.dll'
$build = Join-Path $work 'build'
if (!(Test-Path -LiteralPath $driver) -or !(Test-Path -LiteralPath (Join-Path $work 'native.log'))) {
    throw 'Run Verify.ps1 first to build the probe, driver and native runtime.'
}

# Use a closed group here. The general probe deliberately also exercises
# lookups through generic helpers, which ILC diagnoses with IL2124.
$rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$oracle = Join-Path $work 'oracle'
$project = Join-Path $PSScriptRoot 'CatchOracle/CatchOracle.csproj'
$tools = @(if ($IsWindows) { '-p:IlcUseEnvironmentalTools=true' })
dotnet publish $project -c Release -r $rid -p:PublishAot=true --artifacts-path $oracle -m:1 @tools
if ($LASTEXITCODE) { throw 'NativeAOT publish failed' }

$rsp = @(Get-ChildItem (Join-Path $oracle 'obj') -Filter 'CatchOracle.ilc.rsp' -File -Recurse)
$exeName = if ($IsWindows) { 'CatchOracle.exe' } else { 'CatchOracle' }
$official = @(Get-ChildItem (Join-Path $oracle 'publish') -Filter $exeName -File -Recurse)
if ($rsp.Count -ne 1 -or $official.Count -ne 1) { throw 'Expected one NativeAOT build' }
$inputAssembly = (Get-Content -LiteralPath $rsp[0].FullName -First 1).Trim('"')
if ([IO.Path]::GetFileName($inputAssembly) -cne 'CatchOracle.dll' -or
    !(Select-String -LiteralPath $rsp[0].FullName -SimpleMatch '--typemap-entry-assembly:CatchOracle')) {
    throw 'Unexpected NativeAOT inputs'
}
Get-FileHash -LiteralPath $inputAssembly, $official[0].FullName
$reference = & $official[0].FullName
if ($LASTEXITCODE -or $reference -cne 'PASS catch-only external map') { throw 'NativeAOT lookup failed' }
$core = dotnet exec --runtimeconfig ([IO.Path]::ChangeExtension($probe, 'runtimeconfig.json')) $inputAssembly
if ($LASTEXITCODE -or $core -cne $reference) { throw 'CoreCLR and NativeAOT results differ' }

foreach ($mode in 'trimmed', 'untrimmed') {
    $directory = Join-Path $work $mode
    $extra = @(if ($mode -eq 'untrimmed') { '--no-ildiet' })
    dotnet $driver $inputAssembly $directory @extra
    if ($LASTEXITCODE) { throw "Catch lookup transpilation failed in $mode" }
    $rows = @(Get-ChildItem -LiteralPath $directory -Filter 'generated*.cpp' |
        Select-String -Pattern '^\s*\{ &ti_Group, .* \},$')
    if ($rows.Count -ne 1 -or $rows[0].Line -notmatch 'ti_HandlerTarget') {
        throw "Expected only the catch-dependent external row in $mode"
    }
    # Reuse the same C++ runtime build with a new generated program.
    cmake -S (Join-Path $root 'runtime') -B $build "-DDN2CPP_APP_DIR=$directory" -DDN2CPP_APP_NAME=Oracle
    if ($LASTEXITCODE) { throw 'Oracle configure failed' }
    cmake --build $build --target Oracle --parallel 1
    if ($LASTEXITCODE) { throw 'Oracle native build failed' }
    $nativeExe = Join-Path $build $(if ($IsWindows) { 'Oracle.exe' } else { 'Oracle' })
    $value = & $nativeExe
    if ($LASTEXITCODE -or $value -cne $reference) { throw "NativeAOT and WindAOT results differ in $mode" }
    Get-FileHash -LiteralPath $nativeExe
}
Write-Output 'PASS NativeAOT, CoreCLR and both WindAOT catch lookups'
