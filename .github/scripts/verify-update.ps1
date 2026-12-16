param(
    [Parameter(Mandatory = $true)][string]$Repository,
    [Parameter(Mandatory = $true)][string]$Tag
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$apiHeaders = @{
    'User-Agent' = 'CoboltStream-Release-Verify'
    'Accept' = 'application/vnd.github+json'
}
if (-not [string]::IsNullOrWhiteSpace($env:GH_TOKEN)) {
    $apiHeaders['Authorization'] = "Bearer $($env:GH_TOKEN)"
}
$apiBase = "https://api.github.com/repos/$Repository"

function Get-ApiJson([string]$Url) {
    $result = Invoke-RestMethod -Uri $Url -Headers $apiHeaders -Method Get
    if ($result -is [System.Array]) {
        foreach ($item in $result) { Write-Output $item }
    } else {
        Write-Output $result
    }
}

function Convert-TagToVersion([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value)) { return $null }
    try { return [Version]($Value.Trim().TrimStart('v', 'V')) } catch { return $null }
}

function Get-NormalizedVersion([Version]$Value) {
    return [Version]::new($Value.Major, $Value.Minor, [Math]::Max(0, $Value.Build))
}

function Get-ExecutableVersion([string]$Path) {
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    return Get-NormalizedVersion ([Version]$info.FileVersion)
}

function Assert-ExecutableVersion([string]$Path, [string]$ExpectedTag, [string]$Label) {
    $expected = Get-NormalizedVersion (Convert-TagToVersion $ExpectedTag)
    $actual = Get-ExecutableVersion $Path
    if ($actual -ne $expected) {
        throw "$Label version is $actual, expected $expected."
    }
}

function Find-UiaWindow([int]$ProcessId, [int]$TimeoutSeconds) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue)) {
            throw "Process $ProcessId exited before its window appeared."
        }
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children, $condition)
        foreach ($window in $windows) {
            try {
                if ($window.Current.Name -like '*Cobolt*') { return $window }
            } catch { }
        }
        Start-Sleep -Milliseconds 500
    }
    throw "The app window for process $ProcessId did not appear."
}

function Find-Descendant([System.Windows.Automation.AutomationElement]$Root, [string]$AutomationId) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

$currentVersion = Convert-TagToVersion $Tag
if ($null -eq $currentVersion) { throw "Tag '$Tag' is not a numeric version." }
# v1.10.0 and older can fail to move the app folder because the updater keeps it as its current folder.
$firstFixedUpdaterVersion = [Version]'1.10.1'
$current = Get-ApiJson "$apiBase/releases/tags/$Tag"
if ($current.draft) { throw "Release $Tag is a draft." }

# Find the newest earlier release that has an installer and checksum support.
$releases = @(Get-ApiJson "$apiBase/releases?per_page=100")
$previous = $null
foreach ($release in $releases) {
    if ($release.draft -or $release.prerelease -or $release.tag_name -eq $Tag) { continue }
    $version = Convert-TagToVersion $release.tag_name
    if ($null -eq $version -or $version -ge $currentVersion) { continue }
    $assets = @($release.assets)
    $hasSetup = @($assets | Where-Object { $_.name -match 'win-x64-setup\.exe$' }).Count -gt 0
    $hasChecksums = @($assets | Where-Object { $_.name -eq 'SHA256SUMS.txt' }).Count -gt 0
    if (-not ($hasSetup -and $hasChecksums)) { continue }
    if ($null -eq $previous -or $version -gt (Convert-TagToVersion $previous.tag_name)) { $previous = $release }
}
$updateFromPrevious = $true
if ($null -eq $previous) {
    Write-Host 'No earlier release with checksum support was found; skipping the in-app update step.'
    $updateFromPrevious = $false
} elseif ((Convert-TagToVersion $previous.tag_name) -lt $firstFixedUpdaterVersion) {
    Write-Host "Release $($previous.tag_name) has the known updater folder lock; skipping the in-app update step."
    $updateFromPrevious = $false
} else {
    Write-Host "Testing update from $($previous.tag_name) to $Tag."
}

$currentAssets = @($current.assets)
$zipAsset = @($currentAssets | Where-Object { $_.name -match 'win-x64\.zip$' }) | Select-Object -First 1
$setupAsset = @($currentAssets | Where-Object { $_.name -match 'win-x64-setup\.exe$' }) | Select-Object -First 1
$checksumAsset = @($currentAssets | Where-Object { $_.name -eq 'SHA256SUMS.txt' }) | Select-Object -First 1
if ($null -eq $zipAsset -or $null -eq $setupAsset -or $null -eq $checksumAsset) {
    throw "Release $Tag is missing the zip, installer, or SHA256SUMS.txt asset."
}

$tempParent = [System.IO.Path]::GetTempPath()
if (-not [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) { $tempParent = $env:RUNNER_TEMP }
$tempRoot = Join-Path $tempParent ('coboltstream-update-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

$appDir = Join-Path $env:LOCALAPPDATA 'Programs\CoboltStream'
$exePath = Join-Path $appDir 'CoboltStreamWinUI.exe'
$uninstallerPath = Join-Path $appDir 'unins000.exe'
$uninstallDataPath = Join-Path $appDir 'unins000.dat'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E9709D6-6F2B-411B-B2C8-FAB66A48B406}_is1'
$startMenuFolder = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\CoboltStream'
$dataDir = Join-Path $env:LOCALAPPDATA 'CoboltStreamWinUI'
$updateDir = Join-Path $dataDir 'update'
$updateLogPath = Join-Path $dataDir 'update.log'
$dataExisted = Test-Path -LiteralPath $dataDir
$installed = $false
$capturedLog = ''
$updateTested = $false

try {
    if (Test-Path -LiteralPath $appDir) { throw "An existing install was found at $appDir." }
    if (Test-Path -LiteralPath $uninstallKey) { throw 'An existing uninstall registry entry was found.' }
    if (Get-Process -Name CoboltStreamWinUI -ErrorAction SilentlyContinue) {
        throw 'A CoboltStreamWinUI process is already running.'
    }

    # Check that SHA256SUMS.txt matches GitHub's stored asset hashes.
    $checksumPath = Join-Path $tempRoot 'SHA256SUMS.txt'
    Invoke-WebRequest -Uri $checksumAsset.browser_download_url -OutFile $checksumPath -UseBasicParsing
    $checksumLines = @(Get-Content -LiteralPath $checksumPath)
    foreach ($asset in @($zipAsset, $setupAsset)) {
        $pattern = '^([0-9a-fA-F]{64})\s+\*?' + [regex]::Escape($asset.name) + '\s*$'
        $matchedLines = @($checksumLines | Where-Object { $_ -match $pattern })
        if ($matchedLines.Count -ne 1) {
            throw "SHA256SUMS.txt does not list $($asset.name) exactly once."
        }
        $expectedHash = ([regex]::Match($matchedLines[0], $pattern)).Groups[1].Value.ToLowerInvariant()
        if ($asset.digest -and $asset.digest -ne "sha256:$expectedHash") {
            throw "SHA256SUMS.txt hash for $($asset.name) does not match GitHub's stored hash."
        }
    }
    Write-Host 'SHA256SUMS.txt matches the release assets.'

    # Install the previous release, or the current release when only install and uninstall can be tested.
    if ($updateFromPrevious) {
        $baseTag = $previous.tag_name
        $baseSetup = @($previous.assets | Where-Object { $_.name -match 'win-x64-setup\.exe$' }) | Select-Object -First 1
    } else {
        $baseTag = $Tag
        $baseSetup = $setupAsset
    }
    $setupPath = Join-Path $tempRoot $baseSetup.name
    Write-Host "Downloading the $baseTag installer..."
    Invoke-WebRequest -Uri $baseSetup.browser_download_url -OutFile $setupPath -UseBasicParsing
    Write-Host "Installing $baseTag silently..."
    $installProc = Start-Process -FilePath $setupPath -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-' -Wait -PassThru
    if ($installProc.ExitCode -ne 0) {
        throw "The $baseTag installer exited with code $($installProc.ExitCode)."
    }
    $installed = $true
    foreach ($path in @($exePath, $uninstallerPath, $uninstallDataPath)) {
        if (-not (Test-Path -LiteralPath $path)) { throw "The installer did not create $path." }
    }
    if (-not (Test-Path -LiteralPath $uninstallKey)) { throw 'The installer did not create the uninstall registry entry.' }
    Assert-ExecutableVersion $exePath $baseTag 'Installed app'

    if ($updateFromPrevious) {
    # Wait until the new release is the latest release that the app can see.
    $deadline = (Get-Date).AddSeconds(90)
    do {
        $latest = Get-ApiJson "$apiBase/releases/latest"
        if ($latest.tag_name -eq $Tag) { break }
        Start-Sleep -Seconds 3
    } while ((Get-Date) -lt $deadline)
    if ($latest.tag_name -ne $Tag) {
        throw "GitHub latest release is $($latest.tag_name), expected $Tag."
    }

    # Launch the previous version and use its built-in update button.
    Write-Host "Launching $($previous.tag_name)..."
    $oldProc = Start-Process -FilePath $exePath -WorkingDirectory $appDir -PassThru
    $window = Find-UiaWindow -ProcessId $oldProc.Id -TimeoutSeconds 30
    $notice = $null
    $button = $null
    $expectedVersionText = (Get-NormalizedVersion $currentVersion).ToString()
    $deadline = (Get-Date).AddSeconds(120)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Process -Id $oldProc.Id -ErrorAction SilentlyContinue)) {
            throw 'The previous app exited before offering the update.'
        }
        $notice = Find-Descendant $window 'UpdateNoticeText'
        $button = Find-Descendant $window 'UpdateDownloadButton'
        if ($null -ne $notice -and $null -ne $button) {
            $noticeText = ''
            try { $noticeText = $notice.Current.Name } catch { }
            if ($noticeText -like "*$expectedVersionText*" -and $button.Current.IsEnabled) { break }
        }
        Start-Sleep -Milliseconds 500
    }
    if ($null -eq $notice -or $null -eq $button -or
        ($notice.Current.Name -notlike "*$expectedVersionText*") -or (-not $button.Current.IsEnabled)) {
        $seen = ''
        if ($null -ne $notice) { try { $seen = $notice.Current.Name } catch { } }
        throw "The update notice for $Tag did not appear. Seen: '$seen'."
    }
    Write-Host "Update notice: $($notice.Current.Name)"
    Write-Host 'Clicking Update now...'
    $invoke = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $invoke.Invoke()

    # Wait for download, checksum check, unpack, and app exit.
    $deadline = (Get-Date).AddSeconds(240)
    while (Get-Process -Id $oldProc.Id -ErrorAction SilentlyContinue) {
        $seen = ''
        try {
            $notice = Find-Descendant $window 'UpdateNoticeText'
            if ($null -ne $notice) { $seen = $notice.Current.Name }
        } catch { }
        if ($seen -like 'Could not install the update*') {
            throw "The app rejected the update: $seen"
        }
        if ((Get-Date) -ge $deadline) {
            throw "The app did not exit after starting the update. Update notice: '$seen'."
        }
        Start-Sleep -Milliseconds 1000
    }
    Write-Host 'The previous app exited. Waiting for the updated app...'

    # Wait for the updated app to start, keeping any updater log we see.
    $newProc = $null
    $deadline = (Get-Date).AddSeconds(180)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path -LiteralPath $updateLogPath) {
            $log = Get-Content -LiteralPath $updateLogPath -Raw
            if (-not [string]::IsNullOrWhiteSpace($log)) { $capturedLog = $log.Trim() }
        }
        $candidates = @(Get-Process -Name CoboltStreamWinUI -ErrorAction SilentlyContinue | Where-Object {
            $_.Id -ne $oldProc.Id -and $_.MainWindowHandle -ne [IntPtr]::Zero -and -not [string]::IsNullOrWhiteSpace($_.MainWindowTitle)
        })
        if ($candidates.Count -gt 0) { $newProc = $candidates[0]; break }
        Start-Sleep -Milliseconds 250
    }
    if ($null -eq $newProc) { throw 'The updated app did not start.' }

    # Wait for the new version to appear, or report a rollback from the app notice.
    $newWindow = $null
    try { $newWindow = Find-UiaWindow -ProcessId $newProc.Id -TimeoutSeconds 15 } catch { }
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        if ((Get-ExecutableVersion $exePath) -eq (Get-NormalizedVersion $currentVersion)) { break }
        if (Test-Path -LiteralPath $updateLogPath) {
            $log = Get-Content -LiteralPath $updateLogPath -Raw
            if (-not [string]::IsNullOrWhiteSpace($log)) { $capturedLog = $log.Trim() }
        }
        $rollbackNotice = ''
        if ($null -ne $newWindow) {
            try {
                $rollbackElement = Find-Descendant $newWindow 'UpdateNoticeText'
                if ($null -ne $rollbackElement) { $rollbackNotice = $rollbackElement.Current.Name }
            } catch { }
        }
        if ($rollbackNotice -like 'Could not install the update*') {
            throw "The update rolled back: $rollbackNotice"
        }
        Start-Sleep -Milliseconds 500
    }

    # Check the installed result.
    Assert-ExecutableVersion $exePath $Tag 'Updated app'
    if (-not (Test-Path -LiteralPath $uninstallerPath)) { throw 'The update removed the uninstaller.' }
    if (-not (Test-Path -LiteralPath $uninstallDataPath)) { throw 'The update removed the uninstaller data file.' }
    $deadline = (Get-Date).AddSeconds(30)
    while ((Test-Path -LiteralPath $updateDir) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 500 }
    if (Test-Path -LiteralPath $updateDir) { throw 'The update folder was not cleaned up.' }
    if (Test-Path -LiteralPath $updateLogPath) {
        $log = Get-Content -LiteralPath $updateLogPath -Raw
        if (-not [string]::IsNullOrWhiteSpace($log)) { $capturedLog = $log.Trim() }
        if ($log -like 'Update failed:*') { throw $log.Trim() }
    }
    $proc = Get-Process -Id $newProc.Id -ErrorAction SilentlyContinue
    if ($null -ne $proc) {
        $procPath = ''
        try { $procPath = $proc.Path } catch { }
        if ($procPath -and -not [string]::Equals($procPath, $exePath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "The updated app is running from $procPath, expected $exePath."
        }
    }
    Write-Host "Updated to $Tag successfully. The uninstaller files are intact."
    $updateTested = $true
    }

    # Stop the app and run the silent uninstaller.
    Write-Host 'Uninstalling silently...'
    Get-Process -Name CoboltStreamWinUI -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    $uninstallProc = Start-Process -FilePath $uninstallerPath -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru
    if (-not $uninstallProc.WaitForExit(60000)) { throw 'The uninstaller did not finish in time.' }
    if ($uninstallProc.ExitCode -ne 0) { throw "The uninstaller exited with code $($uninstallProc.ExitCode)." }
    $installed = $false

    $deadline = (Get-Date).AddSeconds(60)
    while (((Test-Path -LiteralPath $appDir) -or (Test-Path -LiteralPath $uninstallKey)) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 500
    }
    if (Test-Path -LiteralPath $appDir) { throw "The app folder still exists after uninstall: $appDir" }
    if (Test-Path -LiteralPath $uninstallKey) { throw 'The uninstall registry entry still exists after uninstall.' }
    $shortcutPath = Join-Path $startMenuFolder 'CoboltStream.lnk'
    if (Test-Path -LiteralPath $shortcutPath) { throw 'The Start menu shortcut still exists after uninstall.' }
    if ($updateTested) {
        Write-Host 'Silent install, update, and uninstall passed.'
    } else {
        Write-Host 'Silent install and uninstall passed. The update step was skipped.'
    }
}
catch {
    Write-Host "Update verification failed: $($_.Exception.Message)"
    if ($capturedLog) { Write-Host "Captured updater log: $capturedLog" }
    if (Test-Path -LiteralPath $updateLogPath) {
        Write-Host "Current updater log: $((Get-Content -LiteralPath $updateLogPath -Raw).Trim())"
    }
    if (Test-Path -LiteralPath $exePath) {
        Write-Host "Installed executable version now: $(Get-ExecutableVersion $exePath)"
    }
    throw
}
finally {
    Get-Process -Name CoboltStreamWinUI -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    if ($installed -and (Test-Path -LiteralPath $uninstallerPath)) {
        try {
            Start-Process -FilePath $uninstallerPath -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru | Out-Null
            Start-Sleep -Seconds 2
        } catch { }
    }
    if (-not $dataExisted -and (Test-Path -LiteralPath $dataDir)) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
