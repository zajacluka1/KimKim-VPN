[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][string]$CertificatePath,
    [string]$ReportDirectory = "build/vm-validation"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$ReportDirectory = [IO.Path]::GetFullPath($ReportDirectory)
New-Item -ItemType Directory -Path $ReportDirectory -Force | Out-Null
$transcriptPath = Join-Path $ReportDirectory "transcript.txt"
$reportPath = Join-Path $ReportDirectory "report.json"
$results = [ordered]@{
    startedUtc = [DateTime]::UtcNow.ToString("o")
    computer = $env:COMPUTERNAME
    os = $null
    package = $null
    certificateThumbprint = $null
    packageInstall = "not-run"
    packageIdentity = $null
    service = "not-run"
    serviceAccount = $null
    serviceStartStop = "not-run"
    packageRemoval = "not-run"
    cleanup = "not-run"
    errors = @()
}
$installedPackage = $null
$cert = $null
$certStoresAdded = @()
$failed = $false

function Add-Error([string]$Message) {
    $script:results.errors += $Message
    $script:failed = $true
    Write-Error $Message -ErrorAction Continue
}

function Get-SystemSnapshot {
    $snapshot = [ordered]@{}
    $snapshot.adapters = @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
        Select-Object Name, InterfaceDescription, Status, MacAddress, LinkSpeed, ifIndex)
    $snapshot.ipv4Routes = @(Get-NetRoute -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Select-Object DestinationPrefix, NextHop, InterfaceAlias, RouteMetric)
    $snapshot.ipv6Routes = @(Get-NetRoute -AddressFamily IPv6 -ErrorAction SilentlyContinue |
        Select-Object DestinationPrefix, NextHop, InterfaceAlias, RouteMetric)
    $snapshot.dns = @(Get-DnsClientServerAddress -ErrorAction SilentlyContinue |
        Select-Object InterfaceAlias, AddressFamily, ServerAddresses)
    $snapshot.wintunDrivers = @(Get-CimInstance Win32_PnPSignedDriver -ErrorAction SilentlyContinue |
        Where-Object { $_.DeviceName -match "Wintun" -or $_.Manufacturer -match "WireGuard" } |
        Select-Object DeviceName, DriverVersion, Manufacturer, InfName, DriverDate)
    $snapshot.kimkimServices = @(Get-CimInstance Win32_Service -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "KimKim" -or $_.DisplayName -match "KimKim" } |
        Select-Object Name, State, StartMode, StartName, PathName)
    return $snapshot
}

try {
    Start-Transcript -Path $transcriptPath -Force | Out-Null
    $os = Get-CimInstance Win32_OperatingSystem
    $results.os = "$($os.Caption) ($($os.Version), build $($os.BuildNumber))"
    $results.package = [ordered]@{
        path = [IO.Path]::GetFullPath($PackagePath)
        sha256 = (Get-FileHash -LiteralPath $PackagePath -Algorithm SHA256).Hash
        bytes = (Get-Item -LiteralPath $PackagePath).Length
    }
    if (-not (Test-Path -LiteralPath $CertificatePath -PathType Leaf)) {
        throw "Signing certificate not found: $CertificatePath"
    }

    $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($CertificatePath)
    $results.certificateThumbprint = $cert.Thumbprint
    Write-Host "MSIX signature is verified by SignTool after temporarily trusting the development certificate."
    foreach ($storeName in @(
        [System.Security.Cryptography.X509Certificates.StoreName]::Root,
        [System.Security.Cryptography.X509Certificates.StoreName]::TrustedPeople
    )) {
        $store = New-Object System.Security.Cryptography.X509Certificates.X509Store(
            $storeName,
            [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        try {
            $store.Add($cert)
            $certStoresAdded += $storeName
        } finally { $store.Close() }
    }

    $signtool = Get-ChildItem "C:/Program Files (x86)/Windows Kits/10/bin" -Recurse -Filter signtool.exe |
        Where-Object { $_.FullName -match "x64" } |
        Sort-Object { try { [version]$_.Directory.Parent.Name } catch { [version]"0.0" } } -Descending |
        Select-Object -First 1
    if (-not $signtool) { throw "signtool.exe not found" }
    Write-Host "Verifying MSIX signature with $($signtool.FullName)"
    & $signtool.FullName verify /pa /v $PackagePath
    if ($LASTEXITCODE -ne 0) { throw "SignTool rejected the MSIX signature after trusting the temporary certificate." }

    $results.before = Get-SystemSnapshot
    try {
        Add-AppxPackage -Path ([IO.Path]::GetFullPath($PackagePath)) -ForceApplicationShutdown -ErrorAction Stop
        $results.packageInstall = "passed"
    } catch {
        $activityId = [regex]::Match($_.ToString(), "[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}").Value
        if ($activityId) {
            "AppX deployment activity: $activityId" | Add-Content -Path $transcriptPath
            Get-AppPackageLog -ActivityID $activityId -ErrorAction SilentlyContinue |
                Format-List * | Out-String | Add-Content -Path $transcriptPath
        }
        throw
    }

    $installedPackage = Get-AppxPackage -Name "KimKimVPN" | Select-Object -First 1
    if (-not $installedPackage) { throw "Get-AppxPackage did not find KimKimVPN after installation." }
    $results.packageIdentity = [ordered]@{
        name = $installedPackage.Name
        packageFullName = $installedPackage.PackageFullName
        packageFamilyName = $installedPackage.PackageFamilyName
        version = $installedPackage.Version.ToString()
        installLocation = $installedPackage.InstallLocation
        status = $installedPackage.Status.ToString()
    }
    if ($installedPackage.Status -ne "Ok") { throw "Package status is not Ok: $($installedPackage.Status)" }

    $manifest = Get-AppxPackageManifest -Package $installedPackage
    $serviceNode = $manifest.SelectSingleNode("//*[local-name()='Service' and @Name='KimKimVpnService']")
    if (-not $serviceNode) { throw "Installed package manifest does not declare KimKimVpnService." }
    if ($serviceNode.GetAttribute("StartAccount") -ne "localSystem") {
        throw "Unexpected packaged service account in manifest: $($serviceNode.GetAttribute('StartAccount'))"
    }
    $service = Get-Service -Name "KimKimVpnService" -ErrorAction Stop
    $cimService = Get-CimInstance Win32_Service -Filter "Name='KimKimVpnService'"
    if (-not $cimService) { throw "SCM does not expose KimKimVpnService." }
    $results.service = [ordered]@{
        name = $service.Name
        displayName = $service.DisplayName
        initialStatus = $service.Status.ToString()
        startType = (Get-CimInstance Win32_Service -Filter "Name='KimKimVpnService'").StartMode
    }
    $results.serviceAccount = $cimService.StartName
    if ($cimService.StartName -notin @("LocalSystem", "NT AUTHORITY\SYSTEM")) {
        throw "Unexpected SCM service account: $($cimService.StartName)"
    }

    if ($service.Status -ne "Running") {
        Start-Service -Name "KimKimVpnService"
        (Get-Service -Name "KimKimVpnService").WaitForStatus(
            [System.ServiceProcess.ServiceControllerStatus]::Running, [TimeSpan]::FromSeconds(30))
    }
    if ((Get-Service -Name "KimKimVpnService").Status -ne "Running") {
        throw "KimKimVpnService did not reach Running state."
    }
    Stop-Service -Name "KimKimVpnService" -Force
    (Get-Service -Name "KimKimVpnService").WaitForStatus(
        [System.ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
    $results.serviceStartStop = "passed"
    $results.afterInstall = Get-SystemSnapshot
}
catch {
    Add-Error $_.Exception.ToString()
    try {
        $results.appxDeploymentEvents = @(Get-WinEvent -LogName "Microsoft-Windows-AppXDeploymentServer/Operational" -MaxEvents 40 -ErrorAction SilentlyContinue |
            Select-Object TimeCreated, Id, LevelDisplayName, Message)
    } catch {}
}
finally {
    try {
        $current = Get-AppxPackage -Name "KimKimVPN" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($current) {
            $svc = Get-Service -Name "KimKimVpnService" -ErrorAction SilentlyContinue
            if ($svc -and $svc.Status -ne "Stopped") {
                Stop-Service -Name "KimKimVpnService" -Force -ErrorAction SilentlyContinue
            }
            Remove-AppxPackage -Package $current.PackageFullName -ErrorAction Stop
        }
        $remaining = Get-AppxPackage -Name "KimKimVPN" -ErrorAction SilentlyContinue
        if ($remaining) { throw "KimKimVPN package remains registered after removal." }
        if ($results.packageInstall -eq "passed") {
            $results.packageRemoval = "passed"
            $results.cleanup = "passed"
        } else {
            $results.packageRemoval = "not-applicable-install-failed"
            $results.cleanup = "passed"
        }
    } catch {
        $results.packageRemoval = "failed"
        $results.cleanup = "failed"
        $results.errors += "Package cleanup failed: $($_.Exception.ToString())"
        $failed = $true
    }

    if ($cert -and $certStoresAdded.Count -gt 0) {
        foreach ($storeName in $certStoresAdded) {
            try {
                $store = New-Object System.Security.Cryptography.X509Certificates.X509Store(
                    $storeName,
                    [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
                $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
                try { $store.Remove($cert) } finally { $store.Close() }
            } catch {
                $results.errors += "Temporary certificate cleanup failed for $storeName - $($_.Exception.Message)"
                $failed = $true
            }
        }
    }
    try { $results.after = Get-SystemSnapshot } catch {}
    $results.completedUtc = [DateTime]::UtcNow.ToString("o")
    $results.conclusion = if ($failed) { "failed" } else { "passed" }
    $results | ConvertTo-Json -Depth 12 | Set-Content -Path $reportPath -Encoding utf8
    try { Stop-Transcript | Out-Null } catch {}
}

Write-Host "VM validation report: $reportPath"
if ($failed) { exit 1 }
exit 0
