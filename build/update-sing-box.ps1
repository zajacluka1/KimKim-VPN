$ErrorActionPreference = "Stop"
$version = $env:VERSION.Trim()
$expectedArchiveHash = $env:EXPECTED_ARCHIVE_SHA256.Trim().ToLowerInvariant()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be a stable x.y.z release." }
if ($expectedArchiveHash -notmatch '^[0-9a-f]{64}$') { throw "Expected archive SHA-256 must contain exactly 64 hexadecimal characters." }

$headers = @{
  Accept = "application/vnd.github+json"
  Authorization = "Bearer $env:GH_TOKEN"
  "X-GitHub-Api-Version" = "2022-11-28"
  "User-Agent" = "KimKim-VPN-sing-box-updater"
}
$releaseUrl = "https://api.github.com/repos/SagerNet/sing-box/releases/tags/v$version"
$release = Invoke-RestMethod -Uri $releaseUrl -Headers $headers -Method Get
if ($release.draft -or $release.prerelease -or $release.tag_name -ne "v$version") {
  throw "The requested tag is not a published stable sing-box release."
}

$assetName = "sing-box-$version-windows-amd64.zip"
$asset = @($release.assets | Where-Object { $_.name -eq $assetName })
if ($asset.Count -ne 1) { throw "Expected exactly one official asset named $assetName." }
$apiDigest = [string]$asset[0].digest
if ($apiDigest -ne "sha256:$expectedArchiveHash") {
  throw "GitHub release API digest mismatch. Expected sha256:$expectedArchiveHash, got $apiDigest."
}

$tempRoot = Join-Path $env:RUNNER_TEMP "kimkim-sing-box-update"
$archivePath = Join-Path $tempRoot $assetName
$extractPath = Join-Path $tempRoot "extracted"
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
Invoke-WebRequest -Uri $asset[0].browser_download_url -OutFile $archivePath
$archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($archiveHash -ne $expectedArchiveHash) {
  throw "Downloaded archive SHA-256 mismatch. Expected $expectedArchiveHash, got $archiveHash."
}

Expand-Archive -LiteralPath $archivePath -DestinationPath $extractPath -Force
$engine = @(Get-ChildItem -LiteralPath $extractPath -Filter "sing-box.exe" -File -Recurse)
if ($engine.Count -ne 1) { throw "Expected exactly one sing-box.exe in the official archive; found $($engine.Count)." }
$expectedEnginePath = Join-Path $extractPath "sing-box-$version-windows-amd64/sing-box.exe"
if ([IO.Path]::GetFullPath($engine[0].FullName) -ne [IO.Path]::GetFullPath($expectedEnginePath)) {
  throw "Unexpected executable path in official release archive: $($engine[0].FullName)"
}
$cronetPath = "spike/singbox/libcronet.dll"
if (-not (Test-Path -LiteralPath $cronetPath -PathType Leaf)) { throw "The separately bundled libcronet.dll is missing." }
Copy-Item -LiteralPath $cronetPath -Destination $engine[0].Directory.FullName -Force
$engineOutput = (& $engine[0].FullName version 2>&1 | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $engineOutput -notmatch "(?m)^sing-box version $([regex]::Escape($version))\b") {
  throw "Downloaded engine reports an unexpected version: $engineOutput"
}
$engineHash = (Get-FileHash -LiteralPath $engine[0].FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$signature = Get-AuthenticodeSignature -LiteralPath $engine[0].FullName
if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::NotSigned) {
  throw "Expected the upstream sing-box executable to be unsigned; got $($signature.Status)."
}

$securityWorkflowPath = ".github/workflows/security-hardening.yml"
$securityWorkflow = Get-Content -LiteralPath $securityWorkflowPath -Raw
$singBoxPin = [regex]::Match($securityWorkflow, '(?s)"sing-box"\s*=\s*@\{(?<block>.*?)\n\s*\}')
if (-not $singBoxPin.Success) { throw "Could not locate the current sing-box provenance pin." }
$pinBlock = $singBoxPin.Groups["block"].Value
$oldVersion = [regex]::Match($pinBlock, 'ExpectedVersion = "([0-9]+\.[0-9]+\.[0-9]+)"').Groups[1].Value
$oldArchiveHash = [regex]::Match($pinBlock, 'ArchiveSha256 = "([A-Fa-f0-9]{64})"').Groups[1].Value
$oldEngineHash = [regex]::Match($securityWorkflow, 'Name = "sing-box"; Path = "spike/singbox/sing-box.exe"; ExpectedSha256 = "([A-Fa-f0-9]{64})"').Groups[1].Value
if (-not $oldVersion -or -not $oldArchiveHash -or -not $oldEngineHash) { throw "The current sing-box provenance pin is incomplete." }
if ($oldVersion -eq $version) { Write-Host "sing-box $version is already pinned; no update is needed."; exit 0 }

$oldArchive = "spike/sing-box-$oldVersion-windows-amd64.zip"
if (-not (Test-Path -LiteralPath $oldArchive -PathType Leaf)) {
  throw "Expected current pinned archive is missing: $oldArchive"
}

Copy-Item -LiteralPath $engine[0].FullName -Destination "spike/singbox/sing-box.exe" -Force
$newArchive = "spike/sing-box-$version-windows-amd64.zip"
Copy-Item -LiteralPath $archivePath -Destination $newArchive -Force
git rm -- $oldArchive
if ($LASTEXITCODE -ne 0) { throw "Could not remove the superseded sing-box archive." }

$securityWorkflow = $securityWorkflow.Replace(
  "https://github.com/SagerNet/sing-box/releases/download/v$oldVersion/sing-box-$oldVersion-windows-amd64.zip",
  "https://github.com/SagerNet/sing-box/releases/download/v$version/sing-box-$version-windows-amd64.zip")
$securityWorkflow = $securityWorkflow.Replace($oldArchiveHash, $archiveHash.ToUpperInvariant())
$securityWorkflow = $securityWorkflow.Replace(
  "sing-box-$oldVersion-windows-amd64/sing-box.exe",
  "sing-box-$version-windows-amd64/sing-box.exe")
$securityWorkflow = $securityWorkflow.Replace(
  ('ExpectedVersion = "{0}"' -f $oldVersion),
  ('ExpectedVersion = "{0}"' -f $version))
$securityWorkflow = $securityWorkflow.Replace($oldEngineHash, $engineHash.ToUpperInvariant())

$testStepPattern = '(?m)^      - name: Test VPN, IPC protocol and peer validation\r?\n        run:'
$testStepReplacement = '      - name: Test VPN, IPC protocol and peer validation' + [Environment]::NewLine +
  '        env:' + [Environment]::NewLine +
  '          KIMKIM_SINGBOX: ' + '${{ github.workspace }}/spike/singbox/sing-box.exe' + [Environment]::NewLine +
  '        run:'
if ($securityWorkflow -notmatch $testStepPattern) { throw "Could not find the VPN/IPC integration test step." }
$securityWorkflow = [regex]::Replace($securityWorkflow, $testStepPattern, [System.Text.RegularExpressions.MatchEvaluator]{ param($m) $testStepReplacement }, 1)
if (-not $securityWorkflow.Contains('KIMKIM_SINGBOX: ${{ github.workspace }}/spike/singbox/sing-box.exe')) {
  throw "The security workflow does not enable real sing-box integration tests."
}
if ($securityWorkflow.Contains($oldArchiveHash) -or $securityWorkflow.Contains($oldEngineHash) -or $securityWorkflow.Contains("v$oldVersion") -or $securityWorkflow.Contains("$oldVersion-windows-amd64")) {
  throw "Not all old sing-box pins were replaced in security-hardening.yml."
}
Set-Content -LiteralPath $securityWorkflowPath -Value $securityWorkflow -NoNewline -Encoding utf8

$securityDocPath = "docs/security-hardening.md"
$securityDoc = Get-Content -LiteralPath $securityDocPath -Raw
$securityDoc = $securityDoc.Replace("sing-box $oldVersion", "sing-box $version")
$oldArchiveDoc = "$oldVersion Windows x64 release archive SHA-256 " + [char]96 + $oldArchiveHash + [char]96
$newArchiveDoc = "$version Windows x64 release archive SHA-256 " + [char]96 + $archiveHash.ToUpperInvariant() + [char]96
$securityDoc = $securityDoc.Replace($oldArchiveDoc, $newArchiveDoc)
$oldEngineDoc = [char]96 + $oldEngineHash + [char]96
$newEngineDoc = [char]96 + $engineHash.ToUpperInvariant() + [char]96
$securityDoc = $securityDoc.Replace($oldEngineDoc, $newEngineDoc)
$maintenancePattern = '(?s)### Engine maintenance note\r?\n.*?(?=\r?\n## Outstanding items)'
$maintenanceText = "### Engine maintenance note" + [Environment]::NewLine + [Environment]::NewLine +
  "The bundled engine is pinned to stable $version. The updater verifies the official release asset digest, the downloaded archive, the executable runtime version and the extracted binary hash before proposing a change. The Windows security workflow runs the real sing-box integration tests against the bundled engine. Rerun the configuration, TUN and Windows VM regression suite before adopting a newer stable release." + [Environment]::NewLine
if ($securityDoc -notmatch $maintenancePattern) { throw "Could not find the engine maintenance note." }
$securityDoc = [regex]::Replace($securityDoc, $maintenancePattern, [System.Text.RegularExpressions.MatchEvaluator]{ param($m) $maintenanceText }, 1)
if ($securityDoc.Contains("sing-box $oldVersion") -or $securityDoc.Contains("$oldVersion Windows x64 release archive") -or $securityDoc.Contains($oldEngineHash) -or $securityDoc.Contains($oldArchiveHash)) {
  throw "Not all old sing-box references were replaced in security-hardening.md."
}
Set-Content -LiteralPath $securityDocPath -Value $securityDoc -NoNewline -Encoding utf8

$noticesPath = "THIRD-PARTY-NOTICES.txt"
$notices = Get-Content -LiteralPath $noticesPath -Raw
$notices = $notices.Replace(
  "В поставке: sing-box.exe, libcronet.dll — неизменённые официальные",
  "В поставке: sing-box.exe $version и libcronet.dll — неизменённые официальные")
Set-Content -LiteralPath $noticesPath -Value $notices -NoNewline -Encoding utf8

$versionOutput = & "spike/singbox/sing-box.exe" version 2>&1 | Out-String
if ($LASTEXITCODE -ne 0 -or $versionOutput -notmatch "(?m)^sing-box version $([regex]::Escape($version))\b") {
  throw "The repository engine does not report the requested version after replacement."
}
$bundledHash = (Get-FileHash -LiteralPath "spike/singbox/sing-box.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
if ($bundledHash -ne $engineHash) { throw "Bundled executable differs from the verified release archive." }

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
$branch = "maintenance/sing-box-$version-$env:GITHUB_RUN_ID"
git switch -c $branch
git add -- "spike/singbox/sing-box.exe" $newArchive $securityWorkflowPath $securityDocPath $noticesPath
git status --short
git commit -m "Update bundled sing-box to $version"
if ($LASTEXITCODE -ne 0) { throw "Could not create update commit." }

git push origin "HEAD:refs/heads/$branch"
if ($LASTEXITCODE -ne 0) { throw "Could not push the verified update branch." }

Write-Host "Pushed verified update branch: $branch"
Write-Host "Upstream release: v$version"
Write-Host "Official archive SHA-256: $archiveHash"
Write-Host "Bundled executable SHA-256: $engineHash"
Write-Host "Create a pull request from this branch after the workflow completes; CI is intentionally triggered by the repository GitHub App, not this GITHUB_TOKEN push."
