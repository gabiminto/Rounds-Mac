# ROUNDS Unlimited Continue - Windows 1-Click Installer (Steam 1.1.2)
# Auto-detects Steam ROUNDS, installs BepInEx 5.4.23.6 + RoundsUnlimitedContinue.dll,
# preserves vanilla game files, and supports 1-click uninstall.

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.Windows.Forms.Application]::EnableVisualStyles()

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$PayloadDir = Join-Path $ScriptDir "payload"
$BepInExZip = Join-Path $PayloadDir "BepInEx_win_x64.zip"
$ModDll = Join-Path $PayloadDir "RoundsUnlimitedContinue.dll"
$DefaultCfg = Join-Path $PayloadDir "com.keatonlyons.rounds.unlimitedcontinue.cfg"

function Find-SteamRoundsPath {
    $candidates = New-Object System.Collections.Generic.List[string]

    $steamPaths = @()
    foreach ($regPath in @(
        "HKCU:\Software\Valve\Steam",
        "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam",
        "HKLM:\SOFTWARE\Valve\Steam"
    )) {
        try {
            $props = Get-ItemProperty -Path $regPath -ErrorAction Stop
            if ($props.SteamPath) { $steamPaths += $props.SteamPath }
            if ($props.InstallPath) { $steamPaths += $props.InstallPath }
        } catch {}
    }

    $steamPaths += @(
        "C:\Program Files (x86)\Steam",
        "C:\Program Files\Steam"
    )

    foreach ($sp in ($steamPaths | Select-Object -Unique)) {
        if (-not $sp) { continue }
        $norm = $sp -replace '/', '\'
        $direct = Join-Path $norm "steamapps\common\ROUNDS"
        if (Test-Path (Join-Path $direct "ROUNDS.exe")) {
            $candidates.Add($direct)
        }

        $vdf = Join-Path $norm "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf) {
            try {
                $content = Get-Content -LiteralPath $vdf -Raw -ErrorAction Stop
                $libMatches = [regex]::Matches($content, '"path"\s+"([^"]+)"')
                foreach ($m in $libMatches) {
                    $libPath = ($m.Groups[1].Value) -replace '\\\\', '\'
                    $roundsDir = Join-Path $libPath "steamapps\common\ROUNDS"
                    if (Test-Path -LiteralPath (Join-Path $roundsDir "ROUNDS.exe")) {
                        $candidates.Add($roundsDir)
                    }
                }
            } catch {}
        }
    }

    if ($candidates.Count -gt 0) {
        return $candidates[0]
    }
    return ""
}

function Get-InstallState([string]$GameDir) {
    if (-not $GameDir -or -not (Test-Path (Join-Path $GameDir "ROUNDS.exe"))) {
        return "NotFound"
    }
    $hasDoorstop = Test-Path (Join-Path $GameDir "winhttp.dll")
    $hasMod = Test-Path (Join-Path $GameDir "BepInEx\plugins\RoundsUnlimitedContinue.dll")
    if ($hasDoorstop -and $hasMod) { return "Installed" }
    if ($hasDoorstop) { return "BepInExOnly" }
    return "Vanilla"
}

# Read defaults from bundled config if present
$defaultInitial = 5
$defaultExtra = 5
$defaultOfferRematch = "true"
$defaultSyncTimeout = 20
$defaultMaxPips = 15
$defaultCardBarThreshold = 8
if (Test-Path -LiteralPath $DefaultCfg) {
    try {
        $rawCfg = Get-Content -LiteralPath $DefaultCfg -Raw
        if ($rawCfg -match 'InitialRoundsToWin\s*=\s*(\d+)') { $defaultInitial = [int]$Matches[1] }
        if ($rawCfg -match 'ExtraRoundsPerContinue\s*=\s*(\d+)') { $defaultExtra = [int]$Matches[1] }
        if ($rawCfg -match 'OfferRematchOnDecline\s*=\s*(true|false)') { $defaultOfferRematch = $Matches[1].ToLower() }
        elseif ($rawCfg -match 'OfferRematchOnOfflineDecline\s*=\s*(true|false)') { $defaultOfferRematch = $Matches[1].ToLower() }
        if ($rawCfg -match 'OnlineSyncTimeoutSeconds\s*=\s*(\d+)') { $defaultSyncTimeout = [int]$Matches[1] }
        if ($rawCfg -match 'MaxVisibleRoundPips\s*=\s*(\d+)') { $defaultMaxPips = [int]$Matches[1] }
        if ($rawCfg -match 'CompactCardBarThreshold\s*=\s*(\d+)') { $defaultCardBarThreshold = [int]$Matches[1] }
    } catch {}
}

function Write-ModConfig([string]$GameDir, [int]$InitialRounds, [int]$ExtraRounds) {
    $cfgDir = Join-Path $GameDir "BepInEx\config"
    if (-not (Test-Path -LiteralPath $cfgDir)) {
        New-Item -ItemType Directory -Path $cfgDir -Force | Out-Null
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)

    # Unity 2022 destroys BepInEx_Manager on scene load unless HideManagerGameObject = true!
    $bepCfgPath = Join-Path $cfgDir "BepInEx.cfg"
    if (Test-Path -LiteralPath $bepCfgPath) {
        $bepText = Get-Content -LiteralPath $bepCfgPath -Raw
        if ($bepText -match 'HideManagerGameObject\s*=\s*false') {
            $bepText = $bepText -replace 'HideManagerGameObject\s*=\s*false', 'HideManagerGameObject = true'
            [System.IO.File]::WriteAllText($bepCfgPath, $bepText, $utf8NoBom)
        }
    } else {
        [System.IO.File]::WriteAllText($bepCfgPath, "[Chainloader]`r`nHideManagerGameObject = true`r`n", $utf8NoBom)
    }

    $cfgPath = Join-Path $cfgDir "com.keatonlyons.rounds.unlimitedcontinue.cfg"
    $cfgText = @"
## Settings file created by ROUNDS Unlimited Continue Windows Installer
[Continue]
Enabled = true
InitialRoundsToWin = $InitialRounds
ExtraRoundsPerContinue = $ExtraRounds
OfferRematchOnDecline = $defaultOfferRematch
OnlineSyncTimeoutSeconds = $defaultSyncTimeout

[UI]
MaxVisibleRoundPips = $defaultMaxPips
CompactCardBarThreshold = $defaultCardBarThreshold
"@
    [System.IO.File]::WriteAllText($cfgPath, $cfgText, $utf8NoBom)
}

# Build clean WinForms window
$form = New-Object System.Windows.Forms.Form
$form.Text = "ROUNDS Unlimited Continue - Windows Installer (1.1.2)"
$form.Size = New-Object System.Drawing.Size(580, 440)
$form.StartPosition = "CenterScreen"
$form.FormBorderStyle = "FixedDialog"
$form.MaximizeBox = $false
$form.BackColor = [System.Drawing.Color]::FromArgb(248, 245, 238)
$form.Font = New-Object System.Drawing.Font("Segoe UI", 9.5)

$title = New-Object System.Windows.Forms.Label
$title.Text = "ROUNDS Unlimited Continue"
$title.Font = New-Object System.Drawing.Font("Segoe UI Semibold", 15)
$title.ForeColor = [System.Drawing.Color]::FromArgb(22, 24, 26)
$title.Location = New-Object System.Drawing.Point(20, 16)
$title.AutoSize = $true
$form.Controls.Add($title)

$subtitle = New-Object System.Windows.Forms.Label
$subtitle.Text = "Steam 1.1.2 Crossplay Installer (Mac + Windows) - Keep all cards stacked past 5 rounds"
$subtitle.ForeColor = [System.Drawing.Color]::FromArgb(95, 95, 95)
$subtitle.Location = New-Object System.Drawing.Point(22, 46)
$subtitle.AutoSize = $true
$form.Controls.Add($subtitle)

$lblPath = New-Object System.Windows.Forms.Label
$lblPath.Text = "ROUNDS Game Folder (Steam 1.1.2):"
$lblPath.Location = New-Object System.Drawing.Point(22, 82)
$lblPath.AutoSize = $true
$form.Controls.Add($lblPath)

$txtPath = New-Object System.Windows.Forms.TextBox
$txtPath.Location = New-Object System.Drawing.Point(22, 104)
$txtPath.Size = New-Object System.Drawing.Size(435, 25)
$txtPath.Text = Find-SteamRoundsPath
$form.Controls.Add($txtPath)

$btnBrowse = New-Object System.Windows.Forms.Button
$btnBrowse.Text = "Browse..."
$btnBrowse.Location = New-Object System.Drawing.Point(465, 103)
$btnBrowse.Size = New-Object System.Drawing.Size(80, 26)
$form.Controls.Add($btnBrowse)

$lblStatus = New-Object System.Windows.Forms.Label
$lblStatus.Location = New-Object System.Drawing.Point(22, 136)
$lblStatus.Size = New-Object System.Drawing.Size(520, 22)
$lblStatus.Font = New-Object System.Drawing.Font("Segoe UI Semibold", 9.5)
$form.Controls.Add($lblStatus)

# Settings row
$lblInit = New-Object System.Windows.Forms.Label
$lblInit.Text = "Initial rounds:"
$lblInit.Location = New-Object System.Drawing.Point(22, 172)
$lblInit.AutoSize = $true
$form.Controls.Add($lblInit)

$numInit = New-Object System.Windows.Forms.NumericUpDown
$numInit.Location = New-Object System.Drawing.Point(112, 169)
$numInit.Size = New-Object System.Drawing.Size(65, 24)
$numInit.Minimum = 1
$numInit.Maximum = 50
$numInit.Value = [Math]::Min(50, [Math]::Max(1, $defaultInitial))
$form.Controls.Add($numInit)

$lblExtra = New-Object System.Windows.Forms.Label
$lblExtra.Text = "Extra rounds per Continue:"
$lblExtra.Location = New-Object System.Drawing.Point(205, 172)
$lblExtra.AutoSize = $true
$form.Controls.Add($lblExtra)

$numExtra = New-Object System.Windows.Forms.NumericUpDown
$numExtra.Location = New-Object System.Drawing.Point(375, 169)
$numExtra.Size = New-Object System.Drawing.Size(65, 24)
$numExtra.Minimum = 1
$numExtra.Maximum = 50
$numExtra.Value = [Math]::Min(50, [Math]::Max(1, $defaultExtra))
$form.Controls.Add($numExtra)

# Action buttons
$btnInstall = New-Object System.Windows.Forms.Button
$btnInstall.Text = "Install / Update Mod"
$btnInstall.Location = New-Object System.Drawing.Point(22, 208)
$btnInstall.Size = New-Object System.Drawing.Size(175, 34)
$btnInstall.BackColor = [System.Drawing.Color]::FromArgb(22, 24, 26)
$btnInstall.ForeColor = [System.Drawing.Color]::FromArgb(248, 245, 238)
$btnInstall.FlatStyle = "Flat"
$form.Controls.Add($btnInstall)

$btnUninstall = New-Object System.Windows.Forms.Button
$btnUninstall.Text = "Uninstall / Restore Vanilla"
$btnUninstall.Location = New-Object System.Drawing.Point(207, 208)
$btnUninstall.Size = New-Object System.Drawing.Size(175, 34)
$form.Controls.Add($btnUninstall)

$btnLaunch = New-Object System.Windows.Forms.Button
$btnLaunch.Text = "Launch via Steam"
$btnLaunch.Location = New-Object System.Drawing.Point(392, 208)
$btnLaunch.Size = New-Object System.Drawing.Size(153, 34)
$form.Controls.Add($btnLaunch)

$txtLog = New-Object System.Windows.Forms.TextBox
$txtLog.Location = New-Object System.Drawing.Point(22, 255)
$txtLog.Size = New-Object System.Drawing.Size(523, 130)
$txtLog.Multiline = $true
$txtLog.ReadOnly = $true
$txtLog.ScrollBars = "Vertical"
$txtLog.Font = New-Object System.Drawing.Font("Consolas", 8.5)
$txtLog.BackColor = [System.Drawing.Color]::White
$form.Controls.Add($txtLog)

function Append-Log([string]$msg) {
    $ts = (Get-Date).ToString("HH:mm:ss")
    $txtLog.AppendText("[$ts] $msg`r`n")
}

function Refresh-Status {
    $state = Get-InstallState $txtPath.Text
    switch ($state) {
        "Installed" {
            $lblStatus.Text = "Status: Patched (BepInEx 5 + Unlimited Continue installed)"
            $lblStatus.ForeColor = [System.Drawing.Color]::FromArgb(20, 125, 60)
            $btnInstall.Enabled = $true
            $btnUninstall.Enabled = $true
        }
        "BepInExOnly" {
            $lblStatus.Text = "Status: BepInEx detected (click Install to add Unlimited Continue)"
            $lblStatus.ForeColor = [System.Drawing.Color]::FromArgb(165, 105, 10)
            $btnInstall.Enabled = $true
            $btnUninstall.Enabled = $true
        }
        "Vanilla" {
            $lblStatus.Text = "Status: Vanilla ROUNDS detected (ready to install)"
            $lblStatus.ForeColor = [System.Drawing.Color]::FromArgb(30, 90, 160)
            $btnInstall.Enabled = $true
            $btnUninstall.Enabled = $false
        }
        default {
            $lblStatus.Text = "Status: ROUNDS.exe not found - click Browse to locate your Steam ROUNDS folder"
            $lblStatus.ForeColor = [System.Drawing.Color]::FromArgb(180, 45, 45)
            $btnInstall.Enabled = $false
            $btnUninstall.Enabled = $false
        }
    }
}

$txtPath.Add_TextChanged({ Refresh-Status })

$btnBrowse.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = "Select your Steam ROUNDS folder (containing ROUNDS.exe)"
    if ($txtPath.Text -and (Test-Path $txtPath.Text)) {
        $dlg.SelectedPath = $txtPath.Text
    }
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $txtPath.Text = $dlg.SelectedPath
        Refresh-Status
    }
})

$btnInstall.Add_Click({
    $dir = $txtPath.Text.Trim()
    if (-not (Test-Path (Join-Path $dir "ROUNDS.exe"))) {
        [System.Windows.Forms.MessageBox]::Show("ROUNDS.exe not found in selected folder.", "Error", "OK", "Error") | Out-Null
        return
    }
    if (-not (Test-Path $BepInExZip) -or -not (Test-Path $ModDll)) {
        [System.Windows.Forms.MessageBox]::Show("Installer payload files are missing. Make sure you extracted the entire zip before running.", "Missing Payload", "OK", "Error") | Out-Null
        return
    }

    try {
        Append-Log "Installing BepInEx 5.4.23.6 into $dir ..."
        $zip = [System.IO.Compression.ZipFile]::OpenRead($BepInExZip)
        try {
            foreach ($entry in $zip.Entries) {
                $dest = Join-Path $dir $entry.FullName
                if ([string]::IsNullOrEmpty($entry.Name)) {
                    New-Item -ItemType Directory -Path $dest -Force | Out-Null
                } else {
                    $parent = Split-Path -Parent $dest
                    if (-not (Test-Path $parent)) {
                        New-Item -ItemType Directory -Path $parent -Force | Out-Null
                    }
                    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true)
                }
            }
        } finally {
            $zip.Dispose()
        }

        $pluginsDir = Join-Path $dir "BepInEx\plugins"
        New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
        Copy-Item -LiteralPath $ModDll -Destination (Join-Path $pluginsDir "RoundsUnlimitedContinue.dll") -Force

        Write-ModConfig $dir ([int]$numInit.Value) ([int]$numExtra.Value)
        Append-Log "Installed RoundsUnlimitedContinue.dll (Initial=$($numInit.Value), +$($numExtra.Value)/continue)."
        Append-Log "Done! Launch ROUNDS through Steam (stay on normal public branch 1.1.2)."
        Refresh-Status
        [System.Windows.Forms.MessageBox]::Show("Installed successfully! Launch ROUNDS normally through Steam (stay on the default branch, no beta downgrade needed).", "Installed", "OK", "Information") | Out-Null
    } catch {
        Append-Log "ERROR: $($_.Exception.Message)"
        [System.Windows.Forms.MessageBox]::Show("Install failed: $($_.Exception.Message)", "Error", "OK", "Error") | Out-Null
    }
})

$btnUninstall.Add_Click({
    $dir = $txtPath.Text.Trim()
    try {
        foreach ($rel in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version", "changelog.txt")) {
            $p = Join-Path $dir $rel
            if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
        }
        $bepDir = Join-Path $dir "BepInEx"
        if (Test-Path -LiteralPath $bepDir) { Remove-Item -LiteralPath $bepDir -Recurse -Force }
        Append-Log "Removed BepInEx and mod files. Vanilla ROUNDS restored."
        Refresh-Status
    } catch {
        Append-Log "ERROR: $($_.Exception.Message)"
        [System.Windows.Forms.MessageBox]::Show("Uninstall failed: $($_.Exception.Message)", "Error", "OK", "Error") | Out-Null
    }
})

$btnLaunch.Add_Click({
    Append-Log "Launching ROUNDS via Steam..."
    Start-Process "steam://rungameid/1557740"
})

if ($txtPath.Text) {
    Append-Log "Auto-detected Steam ROUNDS at: $($txtPath.Text)"
} else {
    Append-Log "Could not auto-detect Steam ROUNDS. Click Browse to locate ROUNDS.exe."
}
Refresh-Status
[void]$form.ShowDialog()
