# Verify call sites even when the native compiler happens to extend its return register.
param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
$main = foreach ($file in Get-ChildItem -LiteralPath "$Project/generated" -Filter 'generated*.cpp') {
    if (Select-String -LiteralPath $file.FullName -SimpleMatch '// Program::Main' -Quiet) {
        $match = [regex]::Match([IO.File]::ReadAllText($file.FullName), '(?ms)^// Program::Main\r?\n.*?^}')
        if ($match.Success) { $match.Value }
    }
}
if (@($main).Count -ne 1) { throw 'Expected one generated Program::Main' }
$signatures = @(
    'uint8_t (DN2CPP_WIN32_CDECL *)(uint8_t, uint8_t)'
    'int8_t (DN2CPP_WIN32_CDECL *)(int8_t)'
    'uint16_t (DN2CPP_WIN32_STDCALL *)(uint16_t, uint16_t)'
    'int16_t (DN2CPP_WIN32_STDCALL *)(int16_t)'
    'uint8_t (DN2CPP_WIN32_CDECL *)(uint8_t, int16_t)'
    'int16_t (DN2CPP_WIN32_CDECL *)(int16_t, uint8_t)'
    'int64_t (DN2CPP_WIN32_CDECL *)(int64_t, uint64_t)'
    'int32_t (*)(int32_t, int32_t)'
)
foreach ($signature in $signatures) {
    if (!$main.Contains($signature)) { throw "Missing calli signature $signature" }
}
Write-Output 'Verified 7 unmanaged signatures and the managed stack convention.'
