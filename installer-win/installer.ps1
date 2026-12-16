# ROUNDS Unlimited Continue - Windows 1-Click Installer & Mod Manager (Steam 1.1.2)
# Modern dark-mode WPF UI styled to match RoundsMacPatcher.app (StudioTheme).
# Auto-detects Steam ROUNDS, installs BepInEx 5.4.23.6 + RoundsUnlimitedContinue.dll,
# preserves existing .cfg settings on update, supports GitHub Releases update checking,
# and supports 1-click uninstall / restore vanilla.

param(
    [string]$TestRenderPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.IO.Compression.FileSystem

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
} catch {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}

$AppVersion  = "1.1.0"
$GitHubRepo  = "gabiminto/Rounds-Mac"
$ScriptDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$PayloadDir  = Join-Path $ScriptDir "payload"
$BepInExZip  = Join-Path $PayloadDir "BepInEx_win_x64.zip"
$ModDll       = Join-Path $PayloadDir "RoundsUnlimitedContinue.dll"
$NeuralBotDll     = Join-Path $PayloadDir "RoundsNeuralBot.dll"
$NeuralBestJson   = Join-Path $PayloadDir "best.json"
$NeuralSynJson    = Join-Path $PayloadDir "card-synergies.json"
$TraceRecorderDll = Join-Path $PayloadDir "RoundsTraceRecorder.dll"
$DefaultCfg  = Join-Path $PayloadDir "com.roundsmac.rounds.unlimitedcontinue.cfg"

#region Core Helpers (Steam Detection, Config Read/Write, Version Compare, GitHub Update)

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
            if ($props.PSObject.Properties['SteamPath'] -and $props.SteamPath) { $steamPaths += $props.SteamPath }
            if ($props.PSObject.Properties['InstallPath'] -and $props.InstallPath) { $steamPaths += $props.InstallPath }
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
        if (Test-Path -LiteralPath (Join-Path $direct "ROUNDS.exe")) {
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
    if (-not $GameDir -or -not (Test-Path -LiteralPath (Join-Path $GameDir "ROUNDS.exe"))) {
        return "NotFound"
    }
    $hasDoorstop = Test-Path -LiteralPath (Join-Path $GameDir "winhttp.dll")
    $hasMod = Test-Path -LiteralPath (Join-Path $GameDir "BepInEx\plugins\RoundsUnlimitedContinue.dll")
    if ($hasDoorstop -and $hasMod) { return "Installed" }
    if ($hasDoorstop) { return "BepInExOnly" }
    return "Vanilla"
}

function Read-ModConfigFile([string]$CfgPath) {
    $cfg = @{
        Enabled                    = $true
        InitialRoundsToWin         = 5
        ExtraRoundsPerContinue     = 5
        OfferRematchOnDecline      = $true
        OnlineSyncTimeoutSeconds   = 20
        MaxVisibleRoundPips        = 15
        CompactCardBarThreshold    = 8
        FixClientLevelPhaseThrough = $true
        FixMovingPlatformHitboxes  = $true
        FixFirstSlotCardFilter     = $false
        InstallNeuralBot           = $false
        InstallTraceRecorder       = $false
    }

    if (-not $CfgPath -or -not (Test-Path -LiteralPath $CfgPath)) {
        return $cfg
    }

    try {
        $raw = Get-Content -LiteralPath $CfgPath -Raw -ErrorAction Stop
        if ($raw -match '(?m)^\s*Enabled\s*=\s*(true|false)') { $cfg.Enabled = ($Matches[1].ToLower() -eq 'true') }
        if ($raw -match '(?m)^\s*InitialRoundsToWin\s*=\s*(\d+)') { $cfg.InitialRoundsToWin = [Math]::Max(1, [Math]::Min(50, [int]$Matches[1])) }
        if ($raw -match '(?m)^\s*ExtraRoundsPerContinue\s*=\s*(\d+)') { $cfg.ExtraRoundsPerContinue = [Math]::Max(1, [Math]::Min(50, [int]$Matches[1])) }
        if ($raw -match '(?m)^\s*OfferRematchOnDecline\s*=\s*(true|false)') { $cfg.OfferRematchOnDecline = ($Matches[1].ToLower() -eq 'true') }
        elseif ($raw -match '(?m)^\s*OfferRematchOnOfflineDecline\s*=\s*(true|false)') { $cfg.OfferRematchOnDecline = ($Matches[1].ToLower() -eq 'true') }
        if ($raw -match '(?m)^\s*OnlineSyncTimeoutSeconds\s*=\s*(\d+)') { $cfg.OnlineSyncTimeoutSeconds = [int]$Matches[1] }
        if ($raw -match '(?m)^\s*MaxVisibleRoundPips\s*=\s*(\d+)') { $cfg.MaxVisibleRoundPips = [int]$Matches[1] }
        if ($raw -match '(?m)^\s*CompactCardBarThreshold\s*=\s*(\d+)') { $cfg.CompactCardBarThreshold = [int]$Matches[1] }
        if ($raw -match '(?m)^\s*FixClientLevelPhaseThrough\s*=\s*(true|false)') { $cfg.FixClientLevelPhaseThrough = ($Matches[1].ToLower() -eq 'true') }
        if ($raw -match '(?m)^\s*FixMovingPlatformHitboxes\s*=\s*(true|false)') { $cfg.FixMovingPlatformHitboxes = ($Matches[1].ToLower() -eq 'true') }
        if ($raw -match '(?m)^\s*FixFirstSlotCardFilter\s*=\s*(true|false)') { $cfg.FixFirstSlotCardFilter = ($Matches[1].ToLower() -eq 'true') }
    } catch {}

    return $cfg
}

function Write-ModConfig([string]$GameDir, [hashtable]$Settings) {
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

    $cfgPath = Join-Path $cfgDir "com.roundsmac.rounds.unlimitedcontinue.cfg"
    $bEnabled = if ($Settings.Enabled) { "true" } else { "false" }
    $bRematch = if ($Settings.OfferRematchOnDecline) { "true" } else { "false" }
    $bPhase   = if ($Settings.FixClientLevelPhaseThrough) { "true" } else { "false" }
    $bPlat    = if ($Settings.FixMovingPlatformHitboxes) { "true" } else { "false" }
    $bSlot1   = if ($Settings.FixFirstSlotCardFilter) { "true" } else { "false" }

    $cfgText = @"
## Settings file created by ROUNDS Unlimited Continue Windows Installer
[Continue]
Enabled = $bEnabled
InitialRoundsToWin = $($Settings.InitialRoundsToWin)
ExtraRoundsPerContinue = $($Settings.ExtraRoundsPerContinue)
OfferRematchOnDecline = $bRematch
OnlineSyncTimeoutSeconds = $($Settings.OnlineSyncTimeoutSeconds)

[UI]
MaxVisibleRoundPips = $($Settings.MaxVisibleRoundPips)
CompactCardBarThreshold = $($Settings.CompactCardBarThreshold)

[Stability]
FixClientLevelPhaseThrough = $bPhase
FixMovingPlatformHitboxes = $bPlat
FixFirstSlotCardFilter = $bSlot1
"@
    [System.IO.File]::WriteAllText($cfgPath, $cfgText, $utf8NoBom)
}

function Compare-SemVer([string]$LatestRaw, [string]$CurrentRaw) {
    $l = ($LatestRaw.Trim() -replace '^[vV]', '')
    $c = ($CurrentRaw.Trim() -replace '^[vV]', '')
    $lp = $l.Split('.') | ForEach-Object { if ($_ -match '^(\d+)') { [int]$Matches[1] } else { 0 } }
    $cp = $c.Split('.') | ForEach-Object { if ($_ -match '^(\d+)') { [int]$Matches[1] } else { 0 } }
    $n = [Math]::Max($lp.Count, $cp.Count)
    for ($i = 0; $i -lt $n; $i++) {
        $lv = if ($i -lt $lp.Count) { $lp[$i] } else { 0 }
        $cv = if ($i -lt $cp.Count) { $cp[$i] } else { 0 }
        if ($lv -gt $cv) { return 1 }
        if ($lv -lt $cv) { return -1 }
    }
    return 0
}

function Invoke-GitHubReleaseCheck([string]$Repo, [string]$CurrentVer) {
    $uri = "https://api.github.com/repos/$Repo/releases/latest"
    $headers = @{
        "Accept"     = "application/vnd.github+json"
        "User-Agent" = "RoundsWinInstaller/$CurrentVer"
    }
    $rel = Invoke-RestMethod -Uri $uri -Headers $headers -TimeoutSec 15 -ErrorAction Stop
    $latestVer = ($rel.tag_name -replace '^[vV]', '')
    $isNewer = (Compare-SemVer $latestVer $CurrentVer) -gt 0

    $winAssetUrl = ""
    if ($rel.assets) {
        foreach ($a in $rel.assets) {
            if ($a.name -match '(?i)windows.*\.zip$' -or $a.name -match '(?i)win.*\.zip$') {
                $winAssetUrl = $a.browser_download_url
                break
            }
        }
    }

    $notes = ""
    if ($rel.body) {
        $firstLine = ($rel.body -split "`r?`n" | Where-Object { $_.Trim() -ne "" } | Select-Object -First 1)
        if ($firstLine) { $notes = $firstLine.Trim() }
    }

    return [PSCustomObject]@{
        CurrentVersion = $CurrentVer
        LatestVersion  = $latestVer
        IsUpdateAvail  = $isNewer
        DownloadUrl    = $winAssetUrl
        ReleasePageUrl = $rel.html_url
        Notes          = $notes
    }
}

#endregion

#region WPF XAML UI (StudioTheme Dark Palette)

[xml]$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="ROUNDS Unlimited Continue — Windows Installer"
        Width="720" Height="800"
        MinWidth="660" MinHeight="660"
        WindowStartupLocation="CenterScreen"
        Background="#14161A"
        Foreground="#ECE7DC"
        FontFamily="Segoe UI"
        UseLayoutRounding="True"
        SnapsToDevicePixels="True">
    <Window.Resources>
        <SolidColorBrush x:Key="SurfaceBg" Color="#14161A"/>
        <SolidColorBrush x:Key="CardBg" Color="#1C1F26"/>
        <SolidColorBrush x:Key="WellBg" Color="#111317"/>
        <SolidColorBrush x:Key="BorderHairline" Color="#2A2F3A"/>
        <SolidColorBrush x:Key="InkBrush" Color="#ECE7DC"/>
        <SolidColorBrush x:Key="MutedInkBrush" Color="#9A9892"/>
        <SolidColorBrush x:Key="GoodBrush" Color="#5CC98A"/>
        <SolidColorBrush x:Key="WarnBrush" Color="#E5B55C"/>
        <SolidColorBrush x:Key="DangerBrush" Color="#E57373"/>

        <!-- Primary Bone Button -->
        <Style x:Key="PrimaryButton" TargetType="Button">
            <Setter Property="Background" Value="#ECE7DC"/>
            <Setter Property="Foreground" Value="#101214"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="FontSize" Value="13"/>
            <Setter Property="Padding" Value="16,0"/>
            <Setter Property="Height" Value="34"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#FAF7F0"/>
                            </Trigger>
                            <Trigger Property="IsPressed" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#D6D1C6"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter TargetName="Bd" Property="Opacity" Value="0.4"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Secondary Studio Button -->
        <Style x:Key="SecondaryButton" TargetType="Button">
            <Setter Property="Background" Value="#232730"/>
            <Setter Property="Foreground" Value="#ECE7DC"/>
            <Setter Property="FontWeight" Value="Medium"/>
            <Setter Property="FontSize" Value="12.5"/>
            <Setter Property="Padding" Value="14,0"/>
            <Setter Property="Height" Value="34"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderBrush" Value="#343A46"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#2C313C"/>
                                <Setter TargetName="Bd" Property="BorderBrush" Value="#464E5E"/>
                            </Trigger>
                            <Trigger Property="IsPressed" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#1B1E25"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter TargetName="Bd" Property="Opacity" Value="0.4"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Danger Secondary Button -->
        <Style x:Key="DangerButton" TargetType="Button" BasedOn="{StaticResource SecondaryButton}">
            <Setter Property="Foreground" Value="#E57373"/>
            <Setter Property="BorderBrush" Value="#4A2B2F"/>
            <Setter Property="Background" Value="#261A1D"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#382226"/>
                                <Setter TargetName="Bd" Property="BorderBrush" Value="#7A3A40"/>
                            </Trigger>
                            <Trigger Property="IsPressed" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#221417"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter TargetName="Bd" Property="Opacity" Value="0.38"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Stepper Small Button -->
        <Style x:Key="StepperBtn" TargetType="Button">
            <Setter Property="Background" Value="#232730"/>
            <Setter Property="Foreground" Value="#ECE7DC"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="FontSize" Value="13"/>
            <Setter Property="Width" Value="28"/>
            <Setter Property="Height" Value="28"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderBrush" Value="#343A46"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="6">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#2E3440"/>
                            </Trigger>
                            <Trigger Property="IsPressed" Value="True">
                                <Setter TargetName="Bd" Property="Background" Value="#1B1E25"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Custom Pill ToggleSwitch CheckBox -->
        <Style x:Key="PillToggle" TargetType="CheckBox">
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="VerticalAlignment" Value="Center"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="CheckBox">
                        <Grid Width="42" Height="22">
                            <Border x:Name="Track" CornerRadius="11" Background="#2B303B" BorderBrush="#3B4252" BorderThickness="1"/>
                            <Ellipse x:Name="Thumb" Width="16" Height="16" Fill="#9A9892" HorizontalAlignment="Left" Margin="3,0,0,0"/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsChecked" Value="True">
                                <Setter TargetName="Track" Property="Background" Value="#244A37"/>
                                <Setter TargetName="Track" Property="BorderBrush" Value="#5CC98A"/>
                                <Setter TargetName="Thumb" Property="Fill" Value="#5CC98A"/>
                                <Setter TargetName="Thumb" Property="HorizontalAlignment" Value="Right"/>
                                <Setter TargetName="Thumb" Property="Margin" Value="0,0,3,0"/>
                            </Trigger>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="Track" Property="Opacity" Value="0.92"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Dark ScrollBar -->
        <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="8"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ScrollBar">
                        <Grid Background="Transparent" Margin="2,0,0,0">
                            <Track x:Name="PART_Track" IsDirectionReversed="True">
                                <Track.Thumb>
                                    <Thumb>
                                        <Thumb.Template>
                                            <ControlTemplate TargetType="Thumb">
                                                <Border Background="#3A404D" CornerRadius="4"/>
                                            </ControlTemplate>
                                        </Thumb.Template>
                                    </Thumb>
                                </Track.Thumb>
                            </Track>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Dark TextBox -->
        <Style x:Key="DarkTextBox" TargetType="TextBox">
            <Setter Property="Background" Value="#111317"/>
            <Setter Property="Foreground" Value="#ECE7DC"/>
            <Setter Property="CaretBrush" Value="#ECE7DC"/>
            <Setter Property="BorderBrush" Value="#2A2F3A"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Padding" Value="10,6"/>
            <Setter Property="FontSize" Value="12.5"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="TextBox">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="7">
                            <ScrollViewer x:Name="PART_ContentHost" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsKeyboardFocused" Value="True">
                                <Setter TargetName="Bd" Property="BorderBrush" Value="#5A6375"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <Grid Margin="22,20,22,18">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="112"/>
        </Grid.RowDefinitions>

        <!-- Row 0: Header -->
        <Grid Grid.Row="0" Margin="0,0,0,16">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>

            <!-- Twin-Ring ROUNDS Emblem matching Mac AppIcon -->
            <Border Grid.Column="0" Width="44" Height="44" CornerRadius="10" Background="#1C1F26" BorderBrush="#2E3440" BorderThickness="1" Margin="0,0,14,0" VerticalAlignment="Center">
                <Canvas Width="42" Height="42">
                    <Ellipse Width="16" Height="16" Stroke="#ECE7DC" StrokeThickness="2.4" Canvas.Left="7" Canvas.Top="13"/>
                    <Ellipse Width="16" Height="16" Stroke="#ECE7DC" StrokeThickness="2.4" Canvas.Left="19" Canvas.Top="13"/>
                    <Ellipse Width="5.5" Height="5.5" Fill="#E5B55C" Canvas.Left="18.2" Canvas.Top="18.2"/>
                </Canvas>
            </Border>

            <StackPanel Grid.Column="1" VerticalAlignment="Center">
                <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                    <TextBlock Text="ROUNDS Unlimited Continue" FontSize="20" FontWeight="SemiBold" Foreground="#ECE7DC"/>
                    <Border Background="#232730" BorderBrush="#343A46" BorderThickness="1" CornerRadius="5" Padding="7,2" Margin="10,2,0,0" VerticalAlignment="Center">
                        <TextBlock x:Name="TxtVersionPill" Text="v1.1.0" FontFamily="Consolas" FontSize="11" Foreground="#9A9892"/>
                    </Border>
                </StackPanel>
                <TextBlock Text="Windows Steam 1.1.2 Mod Installer &amp; Config Studio" FontSize="12.5" Foreground="#9A9892" Margin="0,2,0,0"/>
            </StackPanel>

            <Button x:Name="BtnCheckUpdates" Grid.Column="2" Content="Check for Updates" Style="{StaticResource SecondaryButton}" Height="32" VerticalAlignment="Center"/>
        </Grid>

        <!-- Row 1: Update Available Banner (Collapsed until update found) -->
        <Border x:Name="UpdateBanner" Grid.Row="1" Visibility="Collapsed" Background="#272116" BorderBrush="#6B5327" BorderThickness="1" CornerRadius="9" Padding="14,10" Margin="0,0,0,14">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <StackPanel Grid.Column="0" VerticalAlignment="Center" Margin="0,0,12,0">
                    <TextBlock x:Name="TxtUpdateTitle" Text="Update Available" FontSize="13" FontWeight="SemiBold" Foreground="#E5B55C"/>
                    <TextBlock x:Name="TxtUpdateNotes" Text="A newer release is available. Existing BepInEx .cfg settings are preserved." FontSize="11.5" Foreground="#D4CFC4" TextTrimming="CharacterEllipsis" Margin="0,2,0,0"/>
                </StackPanel>
                <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
                    <Button x:Name="BtnReleaseNotes" Content="Release Notes" Style="{StaticResource SecondaryButton}" Height="30" Margin="0,0,8,0"/>
                    <Button x:Name="BtnApplyUpdate" Content="Download &amp; Update" Style="{StaticResource PrimaryButton}" Height="30"/>
                </StackPanel>
            </Grid>
        </Border>

        <!-- Row 2: Steam Game Location & Status Card -->
        <Border Grid.Row="2" Background="#1C1F26" BorderBrush="#2A2F3A" BorderThickness="1" CornerRadius="10" Padding="16,14" Margin="0,0,0,14">
            <StackPanel>
                <Grid Margin="0,0,0,10">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <TextBlock Grid.Column="0" Text="Steam ROUNDS Folder" FontSize="13.5" FontWeight="SemiBold" Foreground="#ECE7DC" VerticalAlignment="Center"/>
                    <Border x:Name="StatusPill" Grid.Column="1" Background="#1D2736" BorderBrush="#354A68" BorderThickness="1" CornerRadius="11" Padding="10,3">
                        <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                            <Ellipse x:Name="StatusDot" Width="7" Height="7" Fill="#8AB4F8" Margin="0,0,7,0" VerticalAlignment="Center"/>
                            <TextBlock x:Name="TxtStatus" Text="Scanning..." FontSize="11.5" FontWeight="SemiBold" Foreground="#8AB4F8"/>
                        </StackPanel>
                    </Border>
                </Grid>

                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <TextBox x:Name="TxtGamePath" Grid.Column="0" Style="{StaticResource DarkTextBox}" FontFamily="Consolas" Height="34" Margin="0,0,10,0"/>
                    <Button x:Name="BtnBrowse" Grid.Column="1" Content="Browse..." Style="{StaticResource SecondaryButton}" Height="34" Width="92"/>
                </Grid>
            </StackPanel>
        </Border>

        <!-- Row 3: Scrollable Mod Settings Card -->
        <Border Grid.Row="3" Background="#1C1F26" BorderBrush="#2A2F3A" BorderThickness="1" CornerRadius="10" Padding="16,14" Margin="0,0,0,14">
            <Grid>
                <Grid.RowDefinitions>
                    <RowDefinition Height="Auto"/>
                    <RowDefinition Height="*"/>
                </Grid.RowDefinitions>

                <Grid Grid.Row="0" Margin="0,0,0,10">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <StackPanel Grid.Column="0">
                        <TextBlock Text="Mod Settings" FontSize="13.5" FontWeight="SemiBold" Foreground="#ECE7DC"/>
                        <TextBlock Text="Saved to BepInEx\config\com.roundsmac.rounds.unlimitedcontinue.cfg (host values sync online)." FontSize="11.5" Foreground="#9A9892" Margin="0,2,0,0"/>
                    </StackPanel>
                    <Button x:Name="BtnSaveConfig" Grid.Column="1" Content="Save Settings" Style="{StaticResource SecondaryButton}" Height="30" VerticalAlignment="Center"/>
                </Grid>

                <ScrollViewer Grid.Row="1" VerticalScrollBarVisibility="Auto" Padding="0,0,6,0">
                    <StackPanel>
                        <!-- Setting 1: Enable Unlimited Continue -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="Enable Unlimited Continue" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Offers Continue after match victory so both players keep all stacked cards indefinitely." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <CheckBox x:Name="ChkEnabled" Grid.Column="1" Style="{StaticResource PillToggle}" IsChecked="True"/>
                            </Grid>
                        </Border>

                        <!-- Setting 2: Initial Rounds to Win -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="Initial Rounds to Win" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Host setting: rounds required before the first Continue prompt (1–50)." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
                                    <Button x:Name="BtnInitMinus" Content="−" Style="{StaticResource StepperBtn}"/>
                                    <TextBox x:Name="TxtInitRounds" Text="5" Style="{StaticResource DarkTextBox}" Width="46" Height="28" Padding="4,0" FontFamily="Consolas" TextAlignment="Center" Margin="6,0"/>
                                    <Button x:Name="BtnInitPlus" Content="+" Style="{StaticResource StepperBtn}"/>
                                </StackPanel>
                            </Grid>
                        </Border>

                        <!-- Setting 3: Extra Rounds per Continue -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="Extra Rounds per Continue" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Host setting: additional rounds added each time both players choose Continue (1–50)." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
                                    <Button x:Name="BtnExtraMinus" Content="−" Style="{StaticResource StepperBtn}"/>
                                    <TextBox x:Name="TxtExtraRounds" Text="5" Style="{StaticResource DarkTextBox}" Width="46" Height="28" Padding="4,0" FontFamily="Consolas" TextAlignment="Center" Margin="6,0"/>
                                    <Button x:Name="BtnExtraPlus" Content="+" Style="{StaticResource StepperBtn}"/>
                                </StackPanel>
                            </Grid>
                        </Border>

                        <!-- Setting 4: Offer Rematch on Decline -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="Offer Rematch on Decline" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Choosing No on Continue falls through cleanly to the Rematch prompt (fresh cards)." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <CheckBox x:Name="ChkOfferRematch" Grid.Column="1" Style="{StaticResource PillToggle}" IsChecked="True"/>
                            </Grid>
                        </Border>

                        <!-- Setting 5: Fix Slot-1 Card Filter Bug (Off by default) -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8,0,2">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="Fix Slot-1 Card Filter Bug" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Fixes vanilla skipping allowMultiple, blacklistedCategories, and lockGunToDefault checks on the 1st card slot of every hand, with a retry cap to prevent stack overflow. Synced from host." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <CheckBox x:Name="ChkFixSlot1" Grid.Column="1" Style="{StaticResource PillToggle}" IsChecked="False"/>
                            </Grid>
                        </Border>

                        <!-- RoundsNeuralBot (1v1 AI Bot) optional toggle -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8,0,2">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="RoundsNeuralBot (1v1 AI Bot)" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Optional Local 1v1 bot powered by our trained PPO v2 neural policy (press F8 in-game to toggle, adjust reaction time, or update weights). Automatically disabled online." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <CheckBox x:Name="ChkNeuralBot" Grid.Column="1" Style="{StaticResource PillToggle}" IsChecked="False"/>
                            </Grid>
                        </Border>

                        <!-- RoundsTraceRecorder (60 Hz Trace Recorder) optional toggle -->
                        <Border BorderBrush="#262B35" BorderThickness="0,1,0,0" Padding="0,8,0,2">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width="*"/>
                                    <ColumnDefinition Width="Auto"/>
                                </Grid.ColumnDefinitions>
                                <StackPanel Grid.Column="0" Margin="0,0,14,0">
                                    <TextBlock Text="RoundsTraceRecorder (60 Hz Trace Recorder)" FontSize="13" FontWeight="Medium" Foreground="#ECE7DC"/>
                                    <TextBlock Text="Optional zero-overhead 60 Hz Golden Trace recorder for simulator validation (press F9 in-game to toggle; flushes JSONL asynchronously at round end)." FontSize="11.5" Foreground="#9A9892" TextWrapping="Wrap" Margin="0,2,0,0"/>
                                </StackPanel>
                                <CheckBox x:Name="ChkTraceRecorder" Grid.Column="1" Style="{StaticResource PillToggle}" IsChecked="False"/>
                            </Grid>
                        </Border>
                    </StackPanel>
                </ScrollViewer>
            </Grid>
        </Border>

        <!-- Row 4: Action Bar -->
        <Grid Grid.Row="4" Margin="0,0,0,14">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>

            <Button x:Name="BtnInstall" Grid.Column="0" Content="Install / Update Mod" Style="{StaticResource PrimaryButton}" Width="180" Height="38" Margin="0,0,10,0"/>
            <Button x:Name="BtnLaunch" Grid.Column="1" Content="Launch via Steam" Style="{StaticResource SecondaryButton}" Width="148" Height="38"/>
            <Button x:Name="BtnUninstall" Grid.Column="3" Content="Uninstall / Restore Vanilla" Style="{StaticResource DangerButton}" Width="188" Height="38"/>
        </Grid>

        <!-- Row 5: Activity Log Well -->
        <Border Grid.Row="5" Background="#111317" BorderBrush="#262B35" BorderThickness="1" CornerRadius="10" Padding="12,10">
            <Grid>
                <Grid.RowDefinitions>
                    <RowDefinition Height="Auto"/>
                    <RowDefinition Height="*"/>
                </Grid.RowDefinitions>
                <TextBlock Grid.Row="0" Text="ACTIVITY LOG" FontFamily="Consolas" FontSize="10.5" FontWeight="SemiBold" Foreground="#7A7B80" Margin="0,0,0,6"/>
                <TextBox x:Name="TxtLog" Grid.Row="1"
                         Background="Transparent" Foreground="#CFCBC2" BorderThickness="0"
                         FontFamily="Consolas" FontSize="11.5"
                         IsReadOnly="True" TextWrapping="Wrap"
                         VerticalScrollBarVisibility="Auto"/>
            </Grid>
        </Border>
    </Grid>
</Window>
"@

$reader = New-Object System.Xml.XmlNodeReader $xaml
$window = [Windows.Markup.XamlReader]::Load($reader)

# Wire controls
$txtVersionPill  = $window.FindName("TxtVersionPill")
$btnCheckUpdates = $window.FindName("BtnCheckUpdates")
$updateBanner    = $window.FindName("UpdateBanner")
$txtUpdateTitle  = $window.FindName("TxtUpdateTitle")
$txtUpdateNotes  = $window.FindName("TxtUpdateNotes")
$btnReleaseNotes = $window.FindName("BtnReleaseNotes")
$btnApplyUpdate  = $window.FindName("BtnApplyUpdate")
$statusPill      = $window.FindName("StatusPill")
$statusDot       = $window.FindName("StatusDot")
$txtStatus       = $window.FindName("TxtStatus")
$txtGamePath     = $window.FindName("TxtGamePath")
$btnBrowse       = $window.FindName("BtnBrowse")
$btnSaveConfig   = $window.FindName("BtnSaveConfig")
$chkEnabled      = $window.FindName("ChkEnabled")
$btnInitMinus    = $window.FindName("BtnInitMinus")
$txtInitRounds   = $window.FindName("TxtInitRounds")
$btnInitPlus     = $window.FindName("BtnInitPlus")
$btnExtraMinus   = $window.FindName("BtnExtraMinus")
$txtExtraRounds  = $window.FindName("TxtExtraRounds")
$btnExtraPlus    = $window.FindName("BtnExtraPlus")
$chkOfferRematch = $window.FindName("ChkOfferRematch")
$chkFixSlot1     = $window.FindName("ChkFixSlot1")
$chkNeuralBot     = $window.FindName("ChkNeuralBot")
$chkTraceRecorder = $window.FindName("ChkTraceRecorder")
$btnInstall      = $window.FindName("BtnInstall")
$btnLaunch       = $window.FindName("BtnLaunch")
$btnUninstall    = $window.FindName("BtnUninstall")
$txtLog          = $window.FindName("TxtLog")

$txtVersionPill.Text = "v$AppVersion"

# Script state
$script:CurrentSettings = Read-ModConfigFile $DefaultCfg
$script:PendingUpdate   = $null
$script:LastLoadedGameDir = ""

function New-Brush([string]$Hex) {
    return (New-Object System.Windows.Media.BrushConverter).ConvertFromString($Hex)
}

function Append-Log([string]$Message) {
    $ts = (Get-Date).ToString("HH:mm:ss")
    $txtLog.AppendText("[$ts] $Message`r`n")
    $txtLog.ScrollToEnd()
}

function Apply-SettingsToUI([hashtable]$Cfg) {
    $chkEnabled.IsChecked      = [bool]$Cfg.Enabled
    $txtInitRounds.Text        = [string]$Cfg.InitialRoundsToWin
    $txtExtraRounds.Text       = [string]$Cfg.ExtraRoundsPerContinue
    $chkOfferRematch.IsChecked = [bool]$Cfg.OfferRematchOnDecline
    $chkFixSlot1.IsChecked     = [bool]$Cfg.FixFirstSlotCardFilter
    $chkNeuralBot.IsChecked     = [bool]$Cfg.InstallNeuralBot
    $chkTraceRecorder.IsChecked = [bool]$Cfg.InstallTraceRecorder
}

function Read-SettingsFromUI {
    $initVal = 5
    if (-not [int]::TryParse($txtInitRounds.Text.Trim(), [ref]$initVal)) { $initVal = 5 }
    $initVal = [Math]::Max(1, [Math]::Min(50, $initVal))
    $txtInitRounds.Text = [string]$initVal

    $extraVal = 5
    if (-not [int]::TryParse($txtExtraRounds.Text.Trim(), [ref]$extraVal)) { $extraVal = 5 }
    $extraVal = [Math]::Max(1, [Math]::Min(50, $extraVal))
    $txtExtraRounds.Text = [string]$extraVal

    $script:CurrentSettings.Enabled                = [bool]$chkEnabled.IsChecked
    $script:CurrentSettings.InitialRoundsToWin     = $initVal
    $script:CurrentSettings.ExtraRoundsPerContinue = $extraVal
    $script:CurrentSettings.OfferRematchOnDecline  = [bool]$chkOfferRematch.IsChecked
    $script:CurrentSettings.FixFirstSlotCardFilter = [bool]$chkFixSlot1.IsChecked
    $script:CurrentSettings.InstallNeuralBot       = [bool]$chkNeuralBot.IsChecked
    $script:CurrentSettings.InstallTraceRecorder   = [bool]$chkTraceRecorder.IsChecked
    return $script:CurrentSettings
}

function Install-NeuralBotAssets([string]$gameDir) {
    $cfgRoot = Join-Path $gameDir "BepInEx\config"
    $botCfgDir = Join-Path $cfgRoot "RoundsNeuralBot"
    New-Item -ItemType Directory -Path $botCfgDir -Force | Out-Null
    if (Test-Path -LiteralPath $NeuralBestJson) {
        Copy-Item -LiteralPath $NeuralBestJson -Destination (Join-Path $botCfgDir "best.json") -Force
    }
    if (Test-Path -LiteralPath $NeuralSynJson) {
        Copy-Item -LiteralPath $NeuralSynJson -Destination (Join-Path $botCfgDir "card-synergies.json") -Force
    }
    $neuralCfg = Join-Path $cfgRoot "com.rounds.neuralbot.cfg"
    if (Test-Path -LiteralPath $neuralCfg) {
        $raw = Get-Content -LiteralPath $neuralCfg -Raw -Encoding UTF8
        if ($raw -match "(?m)^AutoUpdateOnStartup\s*=") {
            $raw = [System.Text.RegularExpressions.Regex]::Replace($raw, "(?m)^AutoUpdateOnStartup\s*=.*$", "AutoUpdateOnStartup = false")
        } else {
            $raw += "`r`nAutoUpdateOnStartup = false`r`n"
        }
        Set-Content -LiteralPath $neuralCfg -Value $raw -Encoding UTF8
    } else {
        $defaultNeuralCfg = @"
[Bot]
Enabled = true
Difficulty = Competitive
DraftMode = SmartSynergy

[Sync]
UpdateBaseUrl = http://100.107.122.66:8765
AutoUpdateOnStartup = false
"@
        Set-Content -LiteralPath $neuralCfg -Value $defaultNeuralCfg -Encoding UTF8
    }
}

function Refresh-Status {
    $dir = $txtGamePath.Text.Trim()
    $state = Get-InstallState $dir

    switch ($state) {
        "Installed" {
            $txtStatus.Text = "Mod Installed & Ready"
            $txtStatus.Foreground = New-Brush "#5CC98A"
            $statusDot.Fill = New-Brush "#5CC98A"
            $statusPill.Background = New-Brush "#183024"
            $statusPill.BorderBrush = New-Brush "#2F6649"
            $btnInstall.IsEnabled = $true
            $btnInstall.Content = "Update / Reinstall Mod"
            $btnUninstall.IsEnabled = $true
            $btnSaveConfig.IsEnabled = $true
        }
        "BepInExOnly" {
            $txtStatus.Text = "BepInEx Only (Needs Mod)"
            $txtStatus.Foreground = New-Brush "#E5B55C"
            $statusDot.Fill = New-Brush "#E5B55C"
            $statusPill.Background = New-Brush "#332815"
            $statusPill.BorderBrush = New-Brush "#6B5327"
            $btnInstall.IsEnabled = $true
            $btnInstall.Content = "Install Mod"
            $btnUninstall.IsEnabled = $true
            $btnSaveConfig.IsEnabled = $true
        }
        "Vanilla" {
            $txtStatus.Text = "Vanilla ROUNDS 1.1.2"
            $txtStatus.Foreground = New-Brush "#8AB4F8"
            $statusDot.Fill = New-Brush "#8AB4F8"
            $statusPill.Background = New-Brush "#1D2736"
            $statusPill.BorderBrush = New-Brush "#354A68"
            $btnInstall.IsEnabled = $true
            $btnInstall.Content = "Install / Update Mod"
            $btnUninstall.IsEnabled = $false
            $btnSaveConfig.IsEnabled = $false
        }
        default {
            $txtStatus.Text = "ROUNDS.exe Not Found"
            $txtStatus.Foreground = New-Brush "#E57373"
            $statusDot.Fill = New-Brush "#E57373"
            $statusPill.Background = New-Brush "#331C1E"
            $statusPill.BorderBrush = New-Brush "#6E3338"
            $btnInstall.IsEnabled = $false
            $btnInstall.Content = "Install / Update Mod"
            $btnUninstall.IsEnabled = $false
            $btnSaveConfig.IsEnabled = $false
        }
    }

    if ($dir -and $dir -ne $script:LastLoadedGameDir -and ($state -eq "Installed" -or $state -eq "BepInExOnly")) {
        $existingCfg = Join-Path $dir "BepInEx\config\com.roundsmac.rounds.unlimitedcontinue.cfg"
        if (Test-Path -LiteralPath $existingCfg) {
            $script:CurrentSettings = Read-ModConfigFile $existingCfg
        }
        $script:CurrentSettings.InstallNeuralBot = Test-Path -LiteralPath (Join-Path $dir "BepInEx\plugins\RoundsNeuralBot.dll")
        $script:CurrentSettings.InstallTraceRecorder = Test-Path -LiteralPath (Join-Path $dir "BepInEx\plugins\RoundsTraceRecorder.dll")
        Apply-SettingsToUI $script:CurrentSettings
        $script:LastLoadedGameDir = $dir
        if (Test-Path -LiteralPath $existingCfg) {
            Append-Log "Loaded existing config from BepInEx\config\com.roundsmac.rounds.unlimitedcontinue.cfg."
        }
    }
}

# Stepper handlers
$btnInitMinus.Add_Click({
    $v = 5; [void][int]::TryParse($txtInitRounds.Text, [ref]$v)
    $txtInitRounds.Text = [string][Math]::Max(1, $v - 1)
})
$btnInitPlus.Add_Click({
    $v = 5; [void][int]::TryParse($txtInitRounds.Text, [ref]$v)
    $txtInitRounds.Text = [string][Math]::Min(50, $v + 1)
})
$btnExtraMinus.Add_Click({
    $v = 5; [void][int]::TryParse($txtExtraRounds.Text, [ref]$v)
    $txtExtraRounds.Text = [string][Math]::Max(1, $v - 1)
})
$btnExtraPlus.Add_Click({
    $v = 5; [void][int]::TryParse($txtExtraRounds.Text, [ref]$v)
    $txtExtraRounds.Text = [string][Math]::Min(50, $v + 1)
})

$txtGamePath.Add_TextChanged({ Refresh-Status })

$btnBrowse.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = "Select your Steam ROUNDS folder (containing ROUNDS.exe)"
    if ($txtGamePath.Text -and (Test-Path -LiteralPath $txtGamePath.Text)) {
        $dlg.SelectedPath = $txtGamePath.Text
    }
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $txtGamePath.Text = $dlg.SelectedPath
        Refresh-Status
    }
})

$btnSaveConfig.Add_Click({
    $dir = $txtGamePath.Text.Trim()
    if (-not (Test-Path -LiteralPath (Join-Path $dir "ROUNDS.exe"))) {
        [System.Windows.MessageBox]::Show("Select a valid ROUNDS folder first.", "Error", "OK", "Error") | Out-Null
        return
    }
    try {
        $cfg = Read-SettingsFromUI
        Write-ModConfig $dir $cfg
        $pluginsDir = Join-Path $dir "BepInEx\plugins"
        $botDest = Join-Path $pluginsDir "RoundsNeuralBot.dll"
        if ($cfg.InstallNeuralBot) {
            if (Test-Path -LiteralPath $NeuralBotDll) {
                New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
                Copy-Item -LiteralPath $NeuralBotDll -Destination $botDest -Force
                Install-NeuralBotAssets $dir
            }
        } elseif (Test-Path -LiteralPath $botDest) {
            Remove-Item -LiteralPath $botDest -Force
        }
        $traceDest = Join-Path $pluginsDir "RoundsTraceRecorder.dll"
        if ($cfg.InstallTraceRecorder) {
            if (Test-Path -LiteralPath $TraceRecorderDll) {
                New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
                Copy-Item -LiteralPath $TraceRecorderDll -Destination $traceDest -Force
            }
        } elseif (Test-Path -LiteralPath $traceDest) {
            Remove-Item -LiteralPath $traceDest -Force
        }
        Append-Log "Saved settings (Initial=$($cfg.InitialRoundsToWin), +$($cfg.ExtraRoundsPerContinue)/continue, FixSlot1=$($cfg.FixFirstSlotCardFilter), NeuralBot=$($cfg.InstallNeuralBot), TraceRecorder=$($cfg.InstallTraceRecorder))."
    } catch {
        Append-Log "ERROR saving config: $($_.Exception.Message)"
        [System.Windows.MessageBox]::Show("Failed saving settings: $($_.Exception.Message)", "Error", "OK", "Error") | Out-Null
    }
})

$btnInstall.Add_Click({
    $dir = $txtGamePath.Text.Trim()
    if (-not (Test-Path -LiteralPath (Join-Path $dir "ROUNDS.exe"))) {
        [System.Windows.MessageBox]::Show("ROUNDS.exe not found in selected folder.", "Error", "OK", "Error") | Out-Null
        return
    }
    if (-not (Test-Path -LiteralPath $BepInExZip) -or -not (Test-Path -LiteralPath $ModDll)) {
        [System.Windows.MessageBox]::Show("Installer payload files are missing. Make sure you extracted the entire zip before running.", "Missing Payload", "OK", "Error") | Out-Null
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
                    if (-not (Test-Path -LiteralPath $parent)) {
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

        $cfg = Read-SettingsFromUI
        $botDest = Join-Path $pluginsDir "RoundsNeuralBot.dll"
        if ($cfg.InstallNeuralBot -and (Test-Path -LiteralPath $NeuralBotDll)) {
            Copy-Item -LiteralPath $NeuralBotDll -Destination $botDest -Force
            Install-NeuralBotAssets $dir
        } elseif ((-not $cfg.InstallNeuralBot) -and (Test-Path -LiteralPath $botDest)) {
            Remove-Item -LiteralPath $botDest -Force
        }
        $traceDest = Join-Path $pluginsDir "RoundsTraceRecorder.dll"
        if ($cfg.InstallTraceRecorder -and (Test-Path -LiteralPath $TraceRecorderDll)) {
            Copy-Item -LiteralPath $TraceRecorderDll -Destination $traceDest -Force
        } elseif ((-not $cfg.InstallTraceRecorder) -and (Test-Path -LiteralPath $traceDest)) {
            Remove-Item -LiteralPath $traceDest -Force
        }
        Write-ModConfig $dir $cfg
        Append-Log "Installed RoundsUnlimitedContinue.dll (Initial=$($cfg.InitialRoundsToWin), +$($cfg.ExtraRoundsPerContinue)/continue, FixSlot1=$($cfg.FixFirstSlotCardFilter), NeuralBot=$($cfg.InstallNeuralBot), TraceRecorder=$($cfg.InstallTraceRecorder))."
        Append-Log "Done! Launch ROUNDS through Steam (stay on normal public branch 1.1.2)."
        Refresh-Status
        [System.Windows.MessageBox]::Show("Installed successfully! Launch ROUNDS normally through Steam (stay on the default branch, no beta downgrade needed).", "Installed", "OK", "Information") | Out-Null
    } catch {
        Append-Log "ERROR: $($_.Exception.Message)"
        [System.Windows.MessageBox]::Show("Install failed: $($_.Exception.Message)", "Error", "OK", "Error") | Out-Null
    }
})

$btnUninstall.Add_Click({
    $dir = $txtGamePath.Text.Trim()
    try {
        foreach ($rel in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version", "changelog.txt")) {
            $p = Join-Path $dir $rel
            if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
        }
        $bepDir = Join-Path $dir "BepInEx"
        if (Test-Path -LiteralPath $bepDir) { Remove-Item -LiteralPath $bepDir -Recurse -Force }
        $script:LastLoadedGameDir = ""
        Append-Log "Removed BepInEx and mod files. Vanilla ROUNDS restored."
        Refresh-Status
    } catch {
        Append-Log "ERROR: $($_.Exception.Message)"
        [System.Windows.MessageBox]::Show("Uninstall failed: $($_.Exception.Message)", "Error", "OK", "Error") | Out-Null
    }
})

$btnLaunch.Add_Click({
    Append-Log "Launching ROUNDS via Steam..."
    Start-Process "steam://rungameid/1557740"
})

$btnCheckUpdates.Add_Click({
    $btnCheckUpdates.IsEnabled = $false
    $btnCheckUpdates.Content = "Checking..."
    Append-Log "Checking GitHub releases ($GitHubRepo) for updates..."
    try {
        $res = Invoke-GitHubReleaseCheck -Repo $GitHubRepo -CurrentVer $AppVersion
        if ($res.IsUpdateAvail) {
            $script:PendingUpdate = $res
            $txtUpdateTitle.Text = "Update v$($res.LatestVersion) Available (Current: v$($res.CurrentVersion))"
            if ($res.Notes) {
                $txtUpdateNotes.Text = $res.Notes
            } else {
                $txtUpdateNotes.Text = "Click Download & Update to update mod DLLs and installer while preserving your .cfg settings."
            }
            $updateBanner.Visibility = "Visible"
            Append-Log "Update available: v$($res.LatestVersion) (you have v$($res.CurrentVersion))."
        } else {
            $updateBanner.Visibility = "Collapsed"
            Append-Log "Up to date! Installed v$($res.CurrentVersion) (latest GitHub release: v$($res.LatestVersion))."
        }
    } catch {
        Append-Log "Update check failed: $($_.Exception.Message)"
    } finally {
        $btnCheckUpdates.Content = "Check for Updates"
        $btnCheckUpdates.IsEnabled = $true
    }
})

$btnReleaseNotes.Add_Click({
    if ($script:PendingUpdate -and $script:PendingUpdate.ReleasePageUrl) {
        Start-Process $script:PendingUpdate.ReleasePageUrl
    }
})

$btnApplyUpdate.Add_Click({
    if (-not $script:PendingUpdate) { return }
    if (-not $script:PendingUpdate.DownloadUrl) {
        if ($script:PendingUpdate.ReleasePageUrl) { Start-Process $script:PendingUpdate.ReleasePageUrl }
        return
    }

    $btnApplyUpdate.IsEnabled = $false
    $btnApplyUpdate.Content = "Downloading..."
    $ver = $script:PendingUpdate.LatestVersion
    Append-Log "Downloading update v$ver..."

    try {
        $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("rounds-win-update-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
        $zipPath = Join-Path $tempRoot "RoundsUnlimited-Windows-Installer.zip"
        $extractDir = Join-Path $tempRoot "extracted"

        Invoke-WebRequest -Uri $script:PendingUpdate.DownloadUrl -OutFile $zipPath -Headers @{ "User-Agent" = "RoundsWinInstaller/$AppVersion" } -UseBasicParsing -TimeoutSec 120
        [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $extractDir)

        # Locate extracted folder (either root or nested RoundsUnlimited-Windows-Installer/)
        $srcRoot = $extractDir
        $nested = Join-Path $extractDir "RoundsUnlimited-Windows-Installer"
        if (Test-Path -LiteralPath $nested) { $srcRoot = $nested }

        $newDll = Join-Path $srcRoot "payload\RoundsUnlimitedContinue.dll"
        $newBot   = Join-Path $srcRoot "payload\RoundsNeuralBot.dll"
        $newTrace = Join-Path $srcRoot "payload\RoundsTraceRecorder.dll"
        $newBep = Join-Path $srcRoot "payload\BepInEx_win_x64.zip"
        $newPs1 = Join-Path $srcRoot "installer.ps1"
        $newBat = Join-Path $srcRoot "Install-RoundsMod.bat"

        if (Test-Path -LiteralPath $newDll) {
            if (-not (Test-Path -LiteralPath $PayloadDir)) { New-Item -ItemType Directory -Path $PayloadDir -Force | Out-Null }
            Copy-Item -LiteralPath $newDll -Destination $ModDll -Force
        }
        if (Test-Path -LiteralPath $newBot) {
            if (-not (Test-Path -LiteralPath $PayloadDir)) { New-Item -ItemType Directory -Path $PayloadDir -Force | Out-Null }
            Copy-Item -LiteralPath $newBot -Destination $NeuralBotDll -Force
        }
        if (Test-Path -LiteralPath $newTrace) {
            if (-not (Test-Path -LiteralPath $PayloadDir)) { New-Item -ItemType Directory -Path $PayloadDir -Force | Out-Null }
            Copy-Item -LiteralPath $newTrace -Destination $TraceRecorderDll -Force
        }
        if (Test-Path -LiteralPath $newBep) {
            Copy-Item -LiteralPath $newBep -Destination $BepInExZip -Force
        }
        if (Test-Path -LiteralPath $newBat) {
            Copy-Item -LiteralPath $newBat -Destination (Join-Path $ScriptDir "Install-RoundsMod.bat") -Force
        }
        if (Test-Path -LiteralPath $newPs1) {
            Copy-Item -LiteralPath $newPs1 -Destination (Join-Path $ScriptDir "installer.ps1") -Force
        }

        # If mod is already installed in ROUNDS, update the plugin DLL in-place while PRESERVING BepInEx\config\*.cfg!
        $dir = $txtGamePath.Text.Trim()
        $pluginsDir = Join-Path $dir "BepInEx\plugins"
        if ($dir -and (Test-Path -LiteralPath $pluginsDir) -and (Test-Path -LiteralPath $ModDll)) {
            Copy-Item -LiteralPath $ModDll -Destination (Join-Path $pluginsDir "RoundsUnlimitedContinue.dll") -Force
            Append-Log "Updated $pluginsDir\RoundsUnlimitedContinue.dll (existing .cfg settings preserved)."
            $botDest = Join-Path $pluginsDir "RoundsNeuralBot.dll"
            if ((Test-Path -LiteralPath $botDest) -and (Test-Path -LiteralPath $NeuralBotDll)) {
                Copy-Item -LiteralPath $NeuralBotDll -Destination $botDest -Force
                Append-Log "Updated $botDest."
            }
            $traceDest = Join-Path $pluginsDir "RoundsTraceRecorder.dll"
            if ((Test-Path -LiteralPath $traceDest) -and (Test-Path -LiteralPath $TraceRecorderDll)) {
                Copy-Item -LiteralPath $TraceRecorderDll -Destination $traceDest -Force
                Append-Log "Updated $traceDest."
            }
        }

        try { Remove-Item -LiteralPath $tempRoot -Recurse -Force } catch {}

        $txtVersionPill.Text = "v$ver"
        $updateBanner.Visibility = "Collapsed"
        Append-Log "Updated to v$ver! Restart Install-RoundsMod.bat to load any new installer UI changes."
        [System.Windows.MessageBox]::Show("Updated to v$ver! Your existing BepInEx .cfg settings were preserved.", "Update Complete", "OK", "Information") | Out-Null
    } catch {
        Append-Log "Update failed: $($_.Exception.Message)"
        [System.Windows.MessageBox]::Show("Update failed: $($_.Exception.Message)", "Update Error", "OK", "Error") | Out-Null
    } finally {
        $btnApplyUpdate.Content = "Download & Update"
        $btnApplyUpdate.IsEnabled = $true
    }
})

# Initialize UI
Apply-SettingsToUI $script:CurrentSettings
$detectedPath = Find-SteamRoundsPath
$txtGamePath.Text = $detectedPath
if ($detectedPath) {
    Append-Log "Auto-detected Steam ROUNDS at: $detectedPath"
} else {
    Append-Log "Could not auto-detect Steam ROUNDS. Click Browse... to locate ROUNDS.exe."
}
Refresh-Status

# Non-interactive off-screen render & self-test mode (never steals focus!)
if ($TestRenderPath) {
    $window.ShowActivated = $false
    $window.ShowInTaskbar = $false
    $window.WindowStartupLocation = "Manual"
    $window.Left = -10000
    $window.Top = -10000

    $window.Add_ContentRendered({
        try {
            $window.UpdateLayout()
            $w = [int][Math]::Ceiling($window.ActualWidth)
            $h = [int][Math]::Ceiling($window.ActualHeight)
            $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($w, $h, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
            $rtb.Render($window)

            $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
            $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))

            $outDir = Split-Path -Parent $TestRenderPath
            if ($outDir -and -not (Test-Path -LiteralPath $outDir)) {
                New-Item -ItemType Directory -Path $outDir -Force | Out-Null
            }
            $fs = [System.IO.File]::Open($TestRenderPath, [System.IO.FileMode]::Create)
            try { $enc.Save($fs) } finally { $fs.Dispose() }
        } finally {
            $window.Close()
        }
    })

    [void]$window.ShowDialog()
    exit 0
}

[void]$window.ShowDialog()

