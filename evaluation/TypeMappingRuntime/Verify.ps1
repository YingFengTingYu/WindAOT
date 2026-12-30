param([Parameter(Mandatory)][string]$Output, [switch]$CompareNativeAot)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).ProviderPath
$work = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $work) {
    throw "Choose a fresh output directory. Already exists at $work"
}
[IO.Directory]::CreateDirectory($work) | Out-Null
$artifacts = Join-Path $work 'artifacts'
$generated = Join-Path $work 'generated'
$build = Join-Path $work 'build'
foreach ($project in @('TypeMappingRuntime.csproj', 'Driver/Driver.csproj')) {
    dotnet build (Join-Path $PSScriptRoot $project) -c Release --artifacts-path $artifacts -m:1
    if ($LASTEXITCODE) { throw "Failed to build $project" }
}
$probe = Join-Path $artifacts 'bin/TypeMappingRuntime/release/TypeMappingRuntime.dll'
$driver = Join-Path $artifacts 'bin/Driver/release/Driver.dll'
$expected = dotnet $probe
if ($LASTEXITCODE -or $expected[-1] -cne 'PASS') { throw 'CoreCLR probe failed' }
$expected | Set-Content -LiteralPath (Join-Path $work 'coreclr.log')
dotnet $driver $probe $generated
if ($LASTEXITCODE) { throw 'WindAOT transpilation failed' }

# Check the actual table as well as user-visible calls. CoreCLR can ask for
# unloaded keys, whereas the AOT table deliberately excludes those rows.
$rows = Get-ChildItem -LiteralPath $generated -Filter 'generated*.cpp' |
    Select-String -Pattern '^\s*\{ &ti_(Group_Int32|Group_String|ProxyOnly), .* \},$'
if ($rows.Count -ne 11 -or $rows.Line -match 'UnallocatedProxy' -or
    !($rows.Line -match 'ti_CaughtProxy') -or
    !($rows.Line -match 'ti_Deferred, &ti_DeferredProxy')) {
    throw 'Unexpected type map entries'
}

cmake -S (Join-Path $root 'runtime') -B $build -G Ninja "-DDN2CPP_APP_DIR=$generated" `
    -DDN2CPP_APP_NAME=MapTest -DCMAKE_BUILD_TYPE=Release -DCMAKE_CXX_STANDARD=11 `
    -DDN2CPP_INVARIANT_GLOBALIZATION=ON -DDN2CPP_PCH=OFF
if ($LASTEXITCODE) { throw 'Native configure failed' }
cmake --build $build --target MapTest --parallel 1
if ($LASTEXITCODE) { throw 'Native build failed' }
$exe = Join-Path $build $(if ($IsWindows) { 'MapTest.exe' } else { 'MapTest' })
$actual = & $exe
if ($LASTEXITCODE) { throw "Native probe exited with $LASTEXITCODE" }
$actual | Set-Content -LiteralPath (Join-Path $work 'native.log')
if (($actual -join "`n") -cne ($expected -join "`n")) {
    throw "CoreCLR and native results differ. See $work"
}
Get-FileHash -LiteralPath $probe, $exe
Write-Output 'PASS CoreCLR and WindAOT type maps'

if ($CompareNativeAot) {
    & (Join-Path $PSScriptRoot 'CompareCatch.ps1') -Output $work
}
