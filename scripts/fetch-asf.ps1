$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'runtime/asf'
if ((Test-Path $dest) -and (Get-ChildItem -Force $dest | Select-Object -First 1)) { throw 'Refusing to overwrite existing runtime/asf.' }
$version = '6.3.9.6'
$expected = '5FD371E56A94F162222837E2880F7C62B53734DBF6EE58504DF0E9A7331D62C4'
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('asf-' + [guid]::NewGuid())
New-Item -ItemType Directory $tmp | Out-Null
try {
    $zip = Join-Path $tmp 'ASF-generic.zip'
    Invoke-WebRequest -Uri "https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/$version/ASF-generic.zip" -OutFile $zip
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $expected) { throw 'ASF checksum mismatch; refusing to extract.' }
    $unpacked = Join-Path $tmp 'unpacked'
    Expand-Archive -LiteralPath $zip -DestinationPath $unpacked
    foreach ($dll in 'ArchiSteamFarm.dll','SteamKit2.dll','System.Composition.AttributedModel.dll') {
        if (-not (Test-Path (Join-Path $unpacked $dll))) { throw "Expected assembly absent: $dll" }
    }
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    if (Test-Path $dest) { Remove-Item -LiteralPath $dest }
    Move-Item -LiteralPath $unpacked -Destination $dest
    Write-Host 'Pinned ASF runtime prepared.'
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }
