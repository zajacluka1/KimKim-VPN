# Публикация KimKim VPN (ТЗ §18.2):
# проверка SDK → restore → build → test → publish (self-contained win-x64, single-file)
# → движок (sing-box + libcronet + wintun) → контрольные суммы → (опц.) MSIX makeappx
# → (опц. -Sign) подпись self-signed сертификатом + .cer рядом с пакетом
# → (опц. -Store) пакет для сабмишена в Microsoft Store: идентичность Store, без подписи.
param(
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    [switch]$Msix,
    [switch]$Sign,                        # подписать MSIX self-signed сертификатом (тестовые VM)
    [switch]$Store,                       # пакет для сабмишена в Microsoft Store (подразумевает -Msix; без подписи)
    [string]$EngineSource = "",           # каталог с sing-box.exe/libcronet.dll; по умолчанию spike/singbox
    [string]$WintunSource = ""            # каталог с wintun.dll; по умолчанию spike/wintun/wintun/bin/amd64
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot | Split-Path
Set-Location $root

function Fail([string]$message) {
    Write-Host "PUBLISH FAILED: $message" -ForegroundColor Red
    exit 1
}

if ($Store) { $Msix = $true }
if ($Store -and $Sign) { Fail "-Store and -Sign are mutually exclusive: the Store signs the package itself" }

# 1. SDK .NET 10.
$sdk10 = dotnet --list-sdks 2>$null | Where-Object { $_ -match "^10\." }
if (-not $sdk10) { Fail ".NET 10 SDK not found" }
Write-Host "SDK: $($sdk10[0])"

# 2. Restore + build.
dotnet restore VpnClient.slnx --nologo -v quiet
if ($LASTEXITCODE -ne 0) { Fail "restore" }

dotnet build VpnClient.slnx -c $Configuration --no-restore --nologo
if ($LASTEXITCODE -ne 0) { Fail "build" }

# 3. Тесты.
if (-not $SkipTests) {
    foreach ($project in @("Core", "Infrastructure", "Vpn", "App")) {
        dotnet test "tests/VpnClient.$project.Tests/VpnClient.$project.Tests.csproj" -c $Configuration --no-build --nologo
        if ($LASTEXITCODE -ne 0) { Fail "tests: $project" }
    }
}

# 4. Публикация приложений (self-contained, single-file: нативных зависимостей у сборок нет).
$publishRoot = "build/publish"
if (Test-Path $publishRoot) { Remove-Item $publishRoot -Recurse -Force }

dotnet publish src/VpnClient.App/VpnClient.App.csproj -c $Configuration -r win-x64 `
    --self-contained true -p:PublishSingleFile=true --nologo -o "$publishRoot/VpnClient.App"
if ($LASTEXITCODE -ne 0) { Fail "publish App" }

dotnet publish src/VpnClient.Service/VpnClient.Service.csproj -c $Configuration -r win-x64 `
    --self-contained true -p:PublishSingleFile=true --nologo -o "$publishRoot/VpnClient.Service"
if ($LASTEXITCODE -ne 0) { Fail "publish Service" }

# 5. Движок: sing-box + libcronet рядом с GUI (EngineExecutablePath ищет их у exe), wintun туда же.
if (-not $EngineSource) { $EngineSource = "spike/singbox" }
if (-not $WintunSource) { $WintunSource = "spike/wintun/wintun/bin/amd64" }

foreach ($file in @("sing-box.exe", "libcronet.dll")) {
    $src = Join-Path $EngineSource $file
    if (-not (Test-Path $src)) { Fail "engine file not found: $src" }
    Copy-Item $src "$publishRoot/VpnClient.App/"
    Copy-Item $src "$publishRoot/VpnClient.Service/"
}
if (-not (Test-Path "$WintunSource/wintun.dll")) { Fail "wintun.dll not found in $WintunSource" }
Copy-Item "$WintunSource/wintun.dll" "$publishRoot/VpnClient.App/"
Copy-Item "$WintunSource/wintun.dll" "$publishRoot/VpnClient.Service/"

# 6. Обязательные компоненты + контрольные суммы.
$required = @(
    "VpnClient.App/VpnClient.App.exe",
    "VpnClient.App/sing-box.exe",
    "VpnClient.App/libcronet.dll",
    "VpnClient.App/wintun.dll",
    "VpnClient.Service/VpnClient.Service.exe",
    "VpnClient.Service/sing-box.exe",
    "VpnClient.Service/libcronet.dll",
    "VpnClient.Service/wintun.dll"
)
foreach ($item in $required) {
    if (-not (Test-Path "$publishRoot/$item")) { Fail "missing mandatory component: $item" }
}

$hashes = Get-ChildItem $publishRoot -Recurse -File |
    Get-FileHash -Algorithm SHA256 |
    ForEach-Object { "{0}  {1}" -f $_.Hash, $_.Path.Substring((Resolve-Path $publishRoot).Path.Length + 1) }
$hashes | Set-Content "$publishRoot/SHA256SUMS.txt"

$totalMb = [math]::Round(((Get-ChildItem $publishRoot -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host "Publish OK" -ForegroundColor Green
Write-Host "Total size: $totalMb MB; layout: $publishRoot"

# 7. MSIX (без подписи; подпись — Store либо сертификатом стенда).
if ($Msix) {
    $makeappx = Get-ChildItem "C:/Program Files (x86)/Windows Kits/10/bin" -Recurse -Filter makeappx.exe `
        -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "x64" } |
        Sort-Object { try { [version]$_.Directory.Parent.Name } catch { [version]"0.0" } } -Descending |
        Select-Object -First 1
    if (-not $makeappx) { Fail "makeappx.exe not found (Windows SDK required)" }
    Write-Host "Windows SDK MakeAppx: $($makeappx.FullName)"

    $msixLayout = "build/msix-layout"
    if (Test-Path $msixLayout) { Remove-Item $msixLayout -Recurse -Force }
    New-Item -ItemType Directory -Path "$msixLayout/VpnClient.App", "$msixLayout/VpnClient.Service" | Out-Null
    Copy-Item "$publishRoot/VpnClient.App/*" "$msixLayout/VpnClient.App/" -Recurse
    Copy-Item "$publishRoot/VpnClient.Service/*" "$msixLayout/VpnClient.Service/" -Recurse
    if ($Store) {
        # Store-дистрибутив — без отладочных символов (ТЗ §18.3).
        Get-ChildItem $msixLayout -Recurse -Filter "*.pdb" | Remove-Item -Force
    }

    # Манифест: Store — со своей идентичностью как есть; иначе — дев-манифест.
    $manifest = "spike/msix/Package.appxmanifest.draft.xml"
    if ($Store) { $manifest = "spike/msix/Package.appxmanifest.store.xml" }
    Copy-Item $manifest "$msixLayout/AppxManifest.xml"

    # -Sign: Publisher манифеста обязан совпадать с subject сертификата подписи.
    $devCertSubject = "CN=KimKim VPN Dev"
    $packagePath = "build/KimKimVPN-unsigned.msix"
    if ($Sign) {
        $packagePath = "build/KimKimVPN-dev.msix"
        (Get-Content "$msixLayout/AppxManifest.xml") `
            -replace 'Publisher="[^"]*"', ('Publisher="' + $devCertSubject + '"') |
            Set-Content "$msixLayout/AppxManifest.xml"
    }
    if ($Store) {
        # Store подписывает пакет сам; имя файла — идентичность и версия из манифеста.
        [xml]$manifestXml = Get-Content $manifest -Raw
        New-Item -ItemType Directory -Path "build/store" -Force | Out-Null
        $packagePath = "build/store/{0}_{1}_x64.msix" -f $manifestXml.Package.Identity.Name, $manifestXml.Package.Identity.Version
    }

    # MSIX artwork is version-controlled; no GDI+ placeholders are generated at build time.
    $assetSource = Join-Path $root "spike/msix/assets"
    $assetTarget = Join-Path $msixLayout "assets"
    New-Item -ItemType Directory -Path $assetTarget -Force | Out-Null

    $logos = @(
        @{ Name = "Square300x300Logo.png"; Size = 300 },
        @{ Name = "Square150x150Logo.png"; Size = 150 },
        @{ Name = "Square44x44Logo.png"; Size = 44 },
        @{ Name = "StoreLogo.png"; Size = 100 }
    )

    foreach ($logo in $logos) {
        $sourcePng = Join-Path $assetSource $logo.Name
        if (-not (Test-Path -LiteralPath $sourcePng -PathType Leaf)) {
            Fail "required MSIX logo not found: $sourcePng"
        }

        $stream = $null
        try {
            $stream = [System.IO.File]::OpenRead($sourcePng)
            $header = New-Object byte[] 24
            $read = $stream.Read($header, 0, $header.Length)
            if ($read -ne $header.Length) {
                Fail "invalid PNG (header too short): $sourcePng"
            }

            $signature = [byte[]](137, 80, 78, 71, 13, 10, 26, 10)
            for ($i = 0; $i -lt $signature.Length; $i++) {
                if ($header[$i] -ne $signature[$i]) {
                    Fail "asset is not a PNG: $sourcePng"
                }
            }

            if ([System.Text.Encoding]::ASCII.GetString($header, 12, 4) -ne "IHDR") {
                Fail "invalid PNG IHDR: $sourcePng"
            }

            $width = [int]($header[16] * 16777216 + $header[17] * 65536 + $header[18] * 256 + $header[19])
            $height = [int]($header[20] * 16777216 + $header[21] * 65536 + $header[22] * 256 + $header[23])
        }
        catch {
            Fail "cannot validate MSIX logo '$sourcePng': $($_.Exception.Message)"
        }
        finally {
            if ($stream) { $stream.Dispose() }
        }

        if ($width -ne $logo.Size -or $height -ne $logo.Size) {
            Fail "wrong MSIX logo size for $sourcePng : expected $($logo.Size)x$($logo.Size), got ${width}x${height}"
        }

        $destinationPng = Join-Path $assetTarget $logo.Name
        Copy-Item -LiteralPath $sourcePng -Destination $destinationPng -Force
        Write-Host "MSIX asset: $($logo.Name) ($width x $height)" -ForegroundColor Green
    }

    & $makeappx.FullName pack /d $msixLayout /p $packagePath /o
    if ($LASTEXITCODE -ne 0) { Fail "makeappx" }
    $msixMb = [math]::Round((Get-Item $packagePath).Length / 1MB, 1)
    Write-Host "MSIX: $packagePath ($msixMb MB)" -ForegroundColor Green

    if ($Store) {
        Write-Host "SHA256: $((Get-FileHash -Algorithm SHA256 $packagePath).Hash)" -ForegroundColor Green
        Write-Host "Manifest DisplayName: '$($manifestXml.Package.Properties.DisplayName)' (must be a name reserved in Partner Center > Manage app names)" -ForegroundColor Green
        Write-Host "Store package is unsigned: upload the .msix to Partner Center; the Store signs it" -ForegroundColor Green
    }

    if ($Sign) {
        $signtool = Get-ChildItem "C:/Program Files (x86)/Windows Kits/10/bin" -Recurse -Filter signtool.exe `
            -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "x64" } |
            Sort-Object { try { [version]$_.Directory.Parent.Name } catch { [version]"0.0" } } -Descending |
            Select-Object -First 1
        if (-not $signtool) { Fail "signtool.exe not found (Windows SDK required)" }
        Write-Host "Windows SDK SignTool: $($signtool.FullName)"

        # Переиспользуем существующий дев-сертификат, чтобы прошлые установки не отваливались.
        $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
            Where-Object { $_.Subject -eq $devCertSubject -and $_.NotAfter -gt (Get-Date) } |
            Select-Object -First 1
        if (-not $cert) {
            $cert = New-SelfSignedCertificate -Type CodeSigningCert `
                -Subject $devCertSubject `
                -CertStoreLocation "Cert:\CurrentUser\My" `
                -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 `
                -NotAfter (Get-Date).AddYears(3) `
                -FriendlyName "KimKim VPN Dev Code Signing"
            Write-Host "Created self-signed code signing cert: $($cert.Thumbprint)"
        }
        else {
            Write-Host "Reusing dev cert: $($cert.Thumbprint) (expires $($cert.NotAfter.ToString('yyyy-MM-dd')))"
        }

        & $signtool.FullName sign /fd SHA256 /sha1 $cert.Thumbprint $packagePath
        if ($LASTEXITCODE -ne 0) { Fail "signtool sign" }

        $cerPath = "build/KimKimVPN-dev.cer"
        Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
        Write-Host "Signed: $packagePath" -ForegroundColor Green
        Write-Host "Certificate: $cerPath (import into Trusted People on the test VM)" -ForegroundColor Green

        # Инструкция для тестовой VM — рядом с пакетом.
        # Латиница: PowerShell 5.1 читает скрипт без BOM как ANSI, кириллица ломается.
        @'
KimKim VPN — installing the self-signed package on a test VM
=============================================================

Files: KimKimVPN-dev.msix + KimKimVPN-dev.cer (copy both to the VM).

1. Allow sideloading on the VM:
   Settings -> Privacy & security -> For developers (Windows 10:
   "Update & Security -> For developers") -> enable "Developer mode"
   OR "Sideload apps".

2. Install the certificate KimKimVPN-dev.cer:
   - double-click it -> "Install Certificate...";
   - store location: "Local Machine" (admin rights required);
   - select "Place all certificates in the following store" ->
     "Trusted People" -> Finish.

3. Double-click KimKimVPN-dev.msix -> "Install".

The package registers the KimKimVpnService (desktop6:Service, SYSTEM);
the app detects it via named pipe and switches to service-backed mode
automatically.
'@ | Set-Content build/INSTALL-ON-VM.txt -Encoding ASCII
        Write-Host "Instructions: build/INSTALL-ON-VM.txt"
    }
}

exit 0
