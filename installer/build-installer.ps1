param(
    [Parameter(Mandatory = $true)][string]$Apk,
    [Parameter(Mandatory = $true)][string]$WixDirectory,
    [Parameter(Mandatory = $true)][string]$AdbDirectory,
    [Parameter(Mandatory = $true)][string]$NsisCompiler
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $project 'bin'
$payload = Join-Path $bin 'installer-payload'
$release = Join-Path $bin 'PhoneStage-v1.0.4-Admin-Setup.msi'
$desktopSetup = Join-Path $bin 'PhoneStage-v1.0.4-Desktop-Setup.exe'
$brand = Join-Path $bin 'brand'
$wixObject = Join-Path $bin 'PhoneStage.wixobj'
$expectedApk = '430ed12567b2c331401fc83712b9855043e089ae733a24a33936f925472a0a2f'
if ((Get-FileHash -LiteralPath $Apk -Algorithm SHA256).Hash -ne $expectedApk) {
    throw 'Expected the original F-Droid ScreenStream 4.5.2 APK.'
}

& (Join-Path $project 'build.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
New-Item -ItemType Directory -Path $payload -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $bin 'PhoneStage.exe') -Destination $payload
Copy-Item -LiteralPath $Apk -Destination (Join-Path $payload 'ScreenStream-4.5.2.apk')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ScreenStream-LICENSE.txt') -Destination $payload
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '开始使用.txt') -Destination $payload
if ((Get-Content -LiteralPath (Join-Path $AdbDirectory 'source.properties') -Raw) -notmatch '(?m)^Pkg.Revision=37\.0\.1\s*$') {
    throw 'Expected Android Platform-Tools 37.0.1.'
}
foreach ($file in @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt')) {
    Copy-Item -LiteralPath (Join-Path $AdbDirectory $file) -Destination $payload
}

& $NsisCompiler /INPUTCHARSET UTF8 "/DPAYLOAD=$payload" "/DBRAND=$brand" "/DOUTPUT=$desktopSetup" (Join-Path $PSScriptRoot 'PhoneStage.nsi')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& (Join-Path $WixDirectory 'candle.exe') -nologo "-dPayload=$payload" "-dBrand=$brand" -out $wixObject (Join-Path $PSScriptRoot 'PhoneStage.wxs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# ICE57 classifies DesktopFolder and ProgramMenuFolder as per-user even though this
# package requires ALLUSERS=1, which redirects them and HKMU to machine scope.
& (Join-Path $WixDirectory 'light.exe') -nologo -sice:ICE57 -ext (Join-Path $WixDirectory 'WixUIExtension.dll') -loc (Join-Path $PSScriptRoot 'PhoneStage.zh-cn.wxl') -cultures:zh-cn -out $release $wixObject
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $bin 'PhoneStage-v1.0.4-Portable.zip'
$entries = [ordered]@{
    'PhoneStage.exe' = 'PhoneStage.exe'
    '开始使用.txt' = '开始使用.txt'
    '安装包/ScreenStream-4.5.2.apk' = 'ScreenStream-4.5.2.apk'
    '安装包/ScreenStream-LICENSE.txt' = 'ScreenStream-LICENSE.txt'
    'adb/adb.exe' = 'adb.exe'
    'adb/AdbWinApi.dll' = 'AdbWinApi.dll'
    'adb/AdbWinUsbApi.dll' = 'AdbWinUsbApi.dll'
    'adb/NOTICE.txt' = 'NOTICE.txt'
}
$archive = [IO.Compression.ZipArchive]::new([IO.File]::Create($zip), [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $entries.Keys) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $payload $entries[$name]), $name, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $archive.Dispose() }
Get-Item -LiteralPath @($desktopSetup, $release, $zip) | Select-Object FullName, Length
