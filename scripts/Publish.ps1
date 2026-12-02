param([string]$Runtime = 'win-x64')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
foreach ($name in @('goodbyedpi.exe','WinDivert.dll','WinDivert64.sys','LICENSE-GoodbyeDPI.txt','LICENSE-WinDivert.txt')) {
    if (!(Test-Path -LiteralPath (Join-Path $root "engine\$name"))) { throw "Eksik motor/lisans dosyası: $name (engine/README.md)" }
}
$manifest = Get-Content -LiteralPath (Join-Path $root 'engine\manifest.json') -Raw | ConvertFrom-Json
$engineText = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $root 'engine\goodbyedpi.exe')))
if (!$engineText.Contains('tcp.Payload[0] == 0x16 and tcp.Payload[1] == 0x03 and tcp.Payload[2] <= 0x03')) { throw 'Motor TLS istisnalı performans filtresini desteklemiyor.' }
foreach ($file in $manifest.files.PSObject.Properties) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $root "engine\$($file.Name)") -Algorithm SHA256).Hash
    if ($hash -ine $file.Value) { throw "Motor dosyası özeti uyuşmuyor: $($file.Name)" }
}
dotnet publish (Join-Path $root 'src\FullDPI\FullDPI.csproj') -c Release -r $Runtime --self-contained true -o (Join-Path $root 'artifacts\publish-v1.6.0')
if ($LASTEXITCODE -ne 0) { throw 'Publish başarısız.' }
Write-Host 'Hazır: artifacts/publish-v1.6.0. Inno Setup ile installer/FullDPI.iss dosyasını derleyin.'
