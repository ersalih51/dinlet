# Dinlet'in kurulum dosyasını üretir: powershell -ExecutionPolicy Bypass -File kurulum\paketle.ps1
# Sürüm numarası tek yerden, Directory.Build.props dosyasından okunur: yıl.ay, aynı ay içindeki sonraki sürümlerde yıl.ay.sıra.
param([switch]$Deneme) # ayrı kimlikli deneme kurulumu
$ErrorActionPreference = 'Stop'
$kok = Split-Path $PSScriptRoot -Parent
$yayin = Join-Path $PSScriptRoot 'yayin'
$cikti = Join-Path $PSScriptRoot 'Cikti'
$iscc = "$env:LocalAppData\Programs\Inno Setup 6\ISCC.exe"
$surum = ([xml](Get-Content (Join-Path $kok 'Directory.Build.props') -Raw -Encoding UTF8)).Project.PropertyGroup.Version
$parca = @($surum.Split('.')) + '0', '0' | Select-Object -First 4
$dosyaSurumu = $parca -join '.'
Set-Location $kok

if (-not $Deneme) {
    Write-Host "1/4 Testler ($surum)"
    dotnet test tests\Dinlet.Tests --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Testler başarısız.' }
}

Write-Host '2/4 Yayımlama (.NET içinde)'
if (Test-Path $yayin) { Remove-Item $yayin -Recurse -Force }
# Tek dosya yapılmaz: klasör hali daha hızlı açılır ve SoundTouch.Net'in lisansı (LGPL) kitaplığın ayrı durmasını ister.
dotnet publish src\Dinlet -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=none -o $yayin --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Yayımlama başarısız.' }

Write-Host '3/4 Lisanslar'
$lisanslar = New-Item -ItemType Directory (Join-Path $yayin 'Lisanslar')
Copy-Item (Join-Path $kok 'LICENSE') (Join-Path $lisanslar 'Dinlet.txt')
Copy-Item (Join-Path $PSScriptRoot 'lisanslar\*') $lisanslar
$net = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.netcore.app.runtime.win-x64" | Sort-Object { [version]$_.Name } | Select-Object -Last 1
Copy-Item (Join-Path $net.FullName 'LICENSE.TXT') (Join-Path $lisanslar 'NET.txt')
Copy-Item (Join-Path $net.FullName 'THIRD-PARTY-NOTICES.TXT') (Join-Path $lisanslar 'NET-ucuncu-taraf.txt')

Write-Host '4/4 Kurulum dosyası'
if (Test-Path $cikti) { Remove-Item $cikti -Recurse -Force }
$tanim = @("/DSurum=$surum", "/DDosyaSurumu=$dosyaSurumu")
if ($Deneme) { $tanim += '/DDeneme' }
& $iscc /Qp @tanim (Join-Path $PSScriptRoot 'Dinlet.iss')
if ($LASTEXITCODE -ne 0) { throw 'Kurulum dosyası derlenemedi.' }
# İndiren kişi dosyanın bozulmadığını bu özetle doğrulayabilir.
Get-ChildItem $cikti -Filter *.exe | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash, $_.Name | Set-Content (Join-Path $cikti "Dinlet-$surum-Ozet.txt") -Encoding ascii
    '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB)
}
