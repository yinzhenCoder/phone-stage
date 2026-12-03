$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework compiler was not found.'
}
$outputDir = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$brand = Join-Path $outputDir 'brand'
& (Join-Path $PSScriptRoot 'installer\build-brand.ps1') -OutputDirectory $brand
$icon = Join-Path $brand 'PhoneStage.ico'
$output = Join-Path $outputDir 'PhoneStage.exe'
$sources = @('Program.cs', 'WindowSources.cs', 'StageForm.cs', 'ScreenStreamFeed.cs', 'AndroidPairing.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler /nologo /target:winexe /optimize+ /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/win32icon:$icon" "/out:$output" @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output $output
