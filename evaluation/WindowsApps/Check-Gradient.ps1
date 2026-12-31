# Run as the interactive developer. Hold the final MTA frame for a
# package-verified CoreWindow capture, then request normal shell close.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Appx,
    [Parameter(Mandatory)][string] $Out,
    [string] $Framework
)
$ErrorActionPreference = 'Stop'
$check = {
    param($Window)
    $frame = $Window.CaptureFrame('gradient')
    $bitmap = [Drawing.Bitmap]::new((Join-Path $Window.Out $frame.file))
    try {
        $colors = foreach ($i in 1,2,3) {
            $x = [int][Math]::Floor($bitmap.Width * $i / 4)
            $y = [int][Math]::Floor($bitmap.Height / 2)
            $pixel = $bitmap.GetPixel($x, $y)
            $blue = [int][Math]::Floor(255 * $i / 4)
            # Small deviations are possible after DPI scaling/composition.
            if ([Math]::Abs($pixel.B - $blue) -gt 4 -or
                [Math]::Abs($pixel.R - (255 - $blue)) -gt 4 -or
                [Math]::Abs([int]$pixel.G - 230) -gt 2) {
                throw "Wrong final gradient at ($x,$y): $pixel."
            }
            [ordered]@{ x = $x; y = $y; rgb = @($pixel.R, $pixel.G, $pixel.B) }
        }
        [ordered]@{ frames = @($frame); samples = @($colors) }
    } finally {
        $bitmap.Dispose()
    }
}
& (Join-Path $PSScriptRoot 'Activate.ps1') -Appx $Appx -Out $Out -Framework $Framework `
    -View -Arguments 'hold' -ExpectedOutput 'PASS 24 Direct3D frames' -ViewAction $check
