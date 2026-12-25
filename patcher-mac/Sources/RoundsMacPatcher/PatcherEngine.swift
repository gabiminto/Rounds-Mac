import AppKit
import CryptoKit
import Foundation
import Observation
import UniformTypeIdentifiers

@MainActor
@Observable
final class PatcherEngine {
    var selectedSection: NavSection = .overview
    var inspectorPresented: Bool = true
    var inspection = GameInspection()
    var installedMods: [InstalledMod] = []
    var settings = PatchSettings()
    var activities: [ActivityEntry] = []
    var isBusy: Bool = false
    var statusBanner: String?
    var statusIsError: Bool = false
    var isDragTargeted: Bool = false
    var updateState: UpdateCheckState = .idle

    var appVersion: String {
        (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String) ?? "1.1.0"
    }

    private let fm = FileManager.default
    private let savedAppPathKey = "RoundsMacPatcher.SavedAppPath"
    private let savedSettingsKey = "RoundsMacPatcher.SettingsV2"

    init() {
        loadSavedSettings()
        autoDetectGame()
    }

    // MARK: - Payload Resolution (App Bundle or Dev Workspace)

    private var devRootURL: URL? {
        if let envRoot = ProcessInfo.processInfo.environment["ROUNDS_ROOT"], !envRoot.isEmpty {
            return URL(fileURLWithPath: envRoot)
        }
        let cwd = URL(fileURLWithPath: fm.currentDirectoryPath)
        if fm.fileExists(atPath: cwd.appendingPathComponent("dist/plugins").path) {
            return cwd
        }
        return nil
    }

    private var payloadsDir: URL? {
        if let bundled = Bundle.main.resourceURL?.appendingPathComponent("Payloads"),
           fm.fileExists(atPath: bundled.path) {
            return bundled
        }
        // Fallback when running via `swift run` during development
        if let devRoot = devRootURL,
           fm.fileExists(atPath: devRoot.appendingPathComponent("dist/plugins").path) {
            return devRoot
        }
        return nil
    }

    private func payloadFile(bundledName: String, devRelativePath: String) -> URL? {
        if let bundled = Bundle.main.resourceURL?.appendingPathComponent("Payloads/\(bundledName)"),
           fm.fileExists(atPath: bundled.path) {
            return bundled
        }
        if let devURL = devRootURL?.appendingPathComponent(devRelativePath),
           fm.fileExists(atPath: devURL.path) {
            return devURL
        }
        return nil
    }

    // MARK: - Detection & Inspection

    func autoDetectGame() {
        let home = fm.homeDirectoryForCurrentUser
        var candidates: [URL] = []

        if let saved = UserDefaults.standard.string(forKey: savedAppPathKey), !saved.isEmpty {
            candidates.append(URL(fileURLWithPath: saved))
        }

        candidates.append(
            home.appendingPathComponent("Library/Application Support/Steam/steamapps/common/ROUNDS/ROUNDS.app")
        )
        if let devRoot = devRootURL {
            candidates.append(devRoot.appendingPathComponent("working-game/ROUNDS.app"))
            candidates.append(devRoot.appendingPathComponent("ROUNDS.app"))
        }

        for candidate in candidates {
            if isValidRoundsBundle(candidate) {
                inspection.appURL = candidate
                refreshInspection()
                return
            }
        }

        inspection = GameInspection()
        installedMods = []
        log("ROUNDS.app not auto-detected. Click Choose ROUNDS.app to locate your install.", isError: false)
    }

    func chooseGameBundle() {
        let panel = NSOpenPanel()
        panel.title = "Select ROUNDS.app"
        panel.message = "Choose your Steam ROUNDS.app (native macOS 1.1.2 build)."
        panel.allowedContentTypes = [.applicationBundle]
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true

        if let currentDir = inspection.gameDirURL {
            panel.directoryURL = currentDir
        } else {
            let steamDir = fm.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Steam/steamapps/common/ROUNDS")
            if fm.fileExists(atPath: steamDir.path) {
                panel.directoryURL = steamDir
            }
        }

        if panel.runModal() == .OK, let url = panel.url {
            guard isValidRoundsBundle(url) else {
                setBanner("Selected app is not a valid ROUNDS.app (missing Assembly-CSharp.dll).", isError: true)
                return
            }
            UserDefaults.standard.set(url.path, forKey: savedAppPathKey)
            inspection.appURL = url
            refreshInspection()
            setBanner("Selected \(url.path)", isError: false)
        }
    }

    private func isValidRoundsBundle(_ url: URL) -> Bool {
        let dll = url.appendingPathComponent("Contents/Resources/Data/Managed/Assembly-CSharp.dll")
        return fm.fileExists(atPath: dll.path)
    }

    func refreshInspection() {
        guard let appURL = inspection.appURL, isValidRoundsBundle(appURL) else {
            inspection.health = .missing
            installedMods = []
            return
        }

        let gameDir = appURL.deletingLastPathComponent()
        var info = GameInspection(appURL: appURL)

        let plistURL = appURL.appendingPathComponent("Contents/Info.plist")
        if let data = try? Data(contentsOf: plistURL),
           let plist = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any] {
            info.bundleVersion = (plist["CFBundleShortVersionString"] as? String) ?? "Unknown"
            if let getInfo = plist["CFBundleGetInfoString"] as? String,
               let range = getInfo.range(of: #"20\d\d\.\d+\.\d+[a-z0-9]*"#, options: .regularExpression) {
                info.unityVersion = String(getInfo[range])
            }
        }

        let assemblyURL = appURL.appendingPathComponent("Contents/Resources/Data/Managed/Assembly-CSharp.dll")
        if let data = try? Data(contentsOf: assemblyURL) {
            let digest = SHA256.hash(data: data)
            let hex = digest.map { String(format: "%02x", $0) }.joined()
            info.assemblySha256 = hex
            info.isVanillaAssembly = (hex == GameInspection.vanillaAssemblySha256)
        }

        let doorstopURL = gameDir.appendingPathComponent("libdoorstop.dylib")
        let runScriptURL = gameDir.appendingPathComponent("run_bepinex.sh")
        let pluginsDir = gameDir.appendingPathComponent("BepInEx/plugins")

        info.hasDoorstop = fm.fileExists(atPath: doorstopURL.path)
        info.hasRunScript = fm.fileExists(atPath: runScriptURL.path)
        info.hasUnlimitedContinue = fm.fileExists(atPath: pluginsDir.appendingPathComponent("RoundsUnlimitedContinue.dll").path)
        info.hasMacFixes = fm.fileExists(atPath: pluginsDir.appendingPathComponent("RoundsMacFixes.dll").path)
        info.hasNeuralBot = fm.fileExists(atPath: pluginsDir.appendingPathComponent("RoundsNeuralBot.dll").path)
        info.hasScriptedBot = fm.fileExists(atPath: pluginsDir.appendingPathComponent("RoundsScriptedBot.dll").path)
        info.hasTraceRecorder = fm.fileExists(atPath: pluginsDir.appendingPathComponent("RoundsTraceRecorder.dll").path)

        if let doorstopVer = try? String(contentsOf: gameDir.appendingPathComponent(".doorstop_version"), encoding: .utf8) {
            info.bepInExVersion = "BepInEx 5.4.23.6 (Doorstop \(doorstopVer.trimmingCharacters(in: .whitespacesAndNewlines)))"
        } else if info.hasDoorstop {
            info.bepInExVersion = "BepInEx 5 (macOS)"
        }

        if let scriptText = try? String(contentsOf: runScriptURL, encoding: .utf8) {
            info.architectureMode = scriptText.contains("archpreference=\"x86_64\"") ? "x86_64 (Rosetta)" : "arm64 (Native)"
        }

        let logURL = gameDir.appendingPathComponent("BepInEx/LogOutput.log")
        if let logText = try? String(contentsOf: logURL, encoding: .utf8) {
            let lines = logText.components(separatedBy: .newlines)
            info.lastLogTail = lines.suffix(35).joined(separator: "\n")
        } else {
            info.lastLogTail = "No BepInEx/LogOutput.log yet. Launch ROUNDS via Steam after patching."
        }

        if info.hasDoorstop && info.hasRunScript && info.hasUnlimitedContinue && info.hasMacFixes {
            info.health = .patched
        } else if info.hasDoorstop || info.hasRunScript || info.hasUnlimitedContinue || info.hasMacFixes {
            info.health = .partial
        } else {
            info.health = .vanilla
        }

        inspection = info
        scanInstalledMods(gameDir: gameDir)
        loadConfigFromGameIfPresent(gameDir: gameDir)
    }

    // MARK: - Patch & Unpatch

    func patchGame() {
        guard let appURL = inspection.appURL, let gameDir = inspection.gameDirURL else {
            setBanner("Choose a valid ROUNDS.app first.", isError: true)
            return
        }

        guard let bepZip = payloadFile(bundledName: "BepInEx_macos_universal_5.4.23.6.zip", devRelativePath: ".tools/bepinex/BepInEx_macos_universal_5.4.23.6.zip"),
              let continueDll = payloadFile(bundledName: "RoundsUnlimitedContinue.dll", devRelativePath: "dist/plugins/RoundsUnlimitedContinue.dll"),
              let macFixesDll = payloadFile(bundledName: "RoundsMacFixes.dll", devRelativePath: "dist/plugins/RoundsMacFixes.dll") else {
            setBanner("Missing embedded mod payloads. Rebuild mods/RoundsMods.sln first.", isError: true)
            return
        }

        isBusy = true
        defer { isBusy = false }

        do {
            // 1. Extract BepInEx 5 macOS Universal into game directory
            try runProcess("/usr/bin/unzip", arguments: ["-oq", bepZip.path, "-d", gameDir.path])

            // 2. Install bundled plugins
            let pluginsDir = gameDir.appendingPathComponent("BepInEx/plugins")
            try fm.createDirectory(at: pluginsDir, withIntermediateDirectories: true)

            try replaceFile(from: continueDll, to: pluginsDir.appendingPathComponent("RoundsUnlimitedContinue.dll"))
            try replaceFile(from: macFixesDll, to: pluginsDir.appendingPathComponent("RoundsMacFixes.dll"))
            try syncOptionalNeuralBot(pluginsDir: pluginsDir)
            try syncOptionalScriptedBot(pluginsDir: pluginsDir)
            try syncOptionalTraceRecorder(pluginsDir: pluginsDir)

            // 3. Patch run_bepinex.sh for ROUNDS.app, Metal Display Link fix, and chosen arch
            let runScriptURL = gameDir.appendingPathComponent("run_bepinex.sh")
            try configureRunScript(at: runScriptURL, appName: appURL.lastPathComponent)

            // 4. Write Steam AppID fallback file (does not interfere with Steam launch)
            let appIdURL = gameDir.appendingPathComponent("steam_appid.txt")
            try "1557740\n".write(to: appIdURL, atomically: true, encoding: .utf8)

            // 5. Write BepInEx mod config files
            try writeConfigFiles(gameDir: gameDir)

            // 6. Strip quarantine attributes on Doorstop, launcher script, and extracted BepInEx folder
            _ = try? runProcess("/usr/bin/xattr", arguments: [
                "-cr",
                gameDir.appendingPathComponent("libdoorstop.dylib").path,
                runScriptURL.path,
                gameDir.appendingPathComponent("BepInEx").path
            ])
            try runProcess("/bin/chmod", arguments: ["+x", runScriptURL.path])

            // 7. Restore vanilla Assembly-CSharp.dll if a leftover .vanilla_backup exists from an earlier mod attempt
            let managedDir = appURL.appendingPathComponent("Contents/Resources/Data/Managed")
            let oldBackup = managedDir.appendingPathComponent("Assembly-CSharp.dll.vanilla_backup")
            let curAssembly = managedDir.appendingPathComponent("Assembly-CSharp.dll")
            if !inspection.isVanillaAssembly && fm.fileExists(atPath: oldBackup.path) {
                try replaceFile(from: oldBackup, to: curAssembly)
                log("Restored clean vanilla Assembly-CSharp.dll from leftover backup.", isError: false)
            }

            saveSettingsToDefaults()
            refreshInspection()
            setBanner("Patched ROUNDS cleanly! Set the Steam Launch Option and launch via Steam for invites.", isError: false)
        } catch {
            setBanner("Patch failed: \(error.localizedDescription)", isError: true)
        }
    }

    func unpatchGame() {
        guard let gameDir = inspection.gameDirURL else { return }
        isBusy = true
        defer { isBusy = false }

        let targets = [
            "libdoorstop.dylib",
            "run_bepinex.sh",
            ".doorstop_version",
            "changelog.txt",
            "steam_appid.txt",
            "BepInEx"
        ]

        do {
            for name in targets {
                let url = gameDir.appendingPathComponent(name)
                if fm.fileExists(atPath: url.path) {
                    try fm.removeItem(at: url)
                }
            }
            refreshInspection()
            setBanner("Removed BepInEx and all mods. ROUNDS.app is back to clean vanilla.", isError: false)
        } catch {
            setBanner("Restore failed: \(error.localizedDescription)", isError: true)
        }
    }

    func applySettingsNow() {
        saveSettingsToDefaults()
        guard let gameDir = inspection.gameDirURL, let appURL = inspection.appURL else { return }
        do {
            if fm.fileExists(atPath: gameDir.appendingPathComponent("BepInEx").path) {
                let pluginsDir = gameDir.appendingPathComponent("BepInEx/plugins")
                try fm.createDirectory(at: pluginsDir, withIntermediateDirectories: true)
                try syncOptionalNeuralBot(pluginsDir: pluginsDir)
                try syncOptionalScriptedBot(pluginsDir: pluginsDir)
                try syncOptionalTraceRecorder(pluginsDir: pluginsDir)
                try writeConfigFiles(gameDir: gameDir)
            }
            let runScriptURL = gameDir.appendingPathComponent("run_bepinex.sh")
            if fm.fileExists(atPath: runScriptURL.path) {
                try configureRunScript(at: runScriptURL, appName: appURL.lastPathComponent)
            }
            refreshInspection()
            setBanner("Saved settings to BepInEx/config and run_bepinex.sh.", isError: false)
        } catch {
            setBanner("Failed saving config: \(error.localizedDescription)", isError: true)
        }
    }

    var activeBotMode: BotOpponentMode {
        let hasScripted = installedMods.contains { $0.fileURL.lastPathComponent == "RoundsScriptedBot.dll" && $0.isEnabled }
        let hasNeural = installedMods.contains { $0.fileURL.lastPathComponent == "RoundsNeuralBot.dll" && $0.isEnabled }
        if hasScripted || settings.installScriptedBot { return .scripted }
        if hasNeural || settings.installNeuralBot { return .neural }
        return .off
    }

    func setBotMode(_ mode: BotOpponentMode) {
        switch mode {
        case .off:
            settings.installScriptedBot = false
            settings.installNeuralBot = false
        case .scripted:
            settings.preferredBotEngine = "scripted"
            settings.installScriptedBot = true
            settings.installNeuralBot = false
        case .neural:
            settings.preferredBotEngine = "neural"
            settings.installNeuralBot = true
            settings.installScriptedBot = false
        }
        applySettingsNow()
    }

    func setUnifiedBotEnabled(_ enabled: Bool) {
        if !enabled {
            setBotMode(.off)
        } else {
            let target: BotOpponentMode = (settings.preferredBotEngine == "neural") ? .neural : .scripted
            setBotMode(target)
        }
    }

    func setNeuralBotEnabled(_ enabled: Bool) {
        let disabledConflicting = enabled && settings.installScriptedBot
        settings.installNeuralBot = enabled
        if enabled {
            settings.installScriptedBot = false
        }
        applySettingsNow()
        if disabledConflicting {
            setBanner("Enabled RoundsNeuralBot and disabled conflicting RoundsScriptedBot.", isError: false)
        }
    }

    func setScriptedBotEnabled(_ enabled: Bool) {
        let disabledConflicting = enabled && settings.installNeuralBot
        settings.installScriptedBot = enabled
        if enabled {
            settings.installNeuralBot = false
        }
        applySettingsNow()
        if disabledConflicting {
            setBanner("Enabled RoundsScriptedBot and disabled conflicting RoundsNeuralBot.", isError: false)
        }
    }

    private func configureRunScript(at scriptURL: URL, appName: String) throws {
        var text = try String(contentsOf: scriptURL, encoding: .utf8)

        // Inject UNITY_USE_METAL_DISPLAY_LINK=0 right after shebang if enabled
        let metalMarker = "# ROUNDS_MAC_PATCHER_METAL_FIX"
        if !text.contains(metalMarker) {
            let inject = settings.disableMetalDisplayLink
                ? "#!/bin/sh\n\(metalMarker)\nexport UNITY_USE_METAL_DISPLAY_LINK=0\n"
                : "#!/bin/sh\n\(metalMarker)\n# UNITY_USE_METAL_DISPLAY_LINK disabled by user\n"
            text = text.replacingOccurrences(of: "#!/bin/sh\n", with: inject, options: [], range: text.range(of: "#!/bin/sh\n"))
        } else {
            let desired = settings.disableMetalDisplayLink
                ? "export UNITY_USE_METAL_DISPLAY_LINK=0"
                : "# UNITY_USE_METAL_DISPLAY_LINK disabled by user"
            text = text.replacingOccurrences(of: "export UNITY_USE_METAL_DISPLAY_LINK=0", with: desired)
            text = text.replacingOccurrences(of: "# UNITY_USE_METAL_DISPLAY_LINK disabled by user", with: desired)
        }

        // Set top-level executable_name="ROUNDS.app" (anchored to column 0 so line 104 `    executable_name="$1"` is untouched!)
        text = text.replacingOccurrences(
            of: #"(?m)^executable_name="[^"]*""#,
            with: "executable_name=\"\(appName)\"",
            options: .regularExpression
        )

        // Set top-level architecture preference (native arm64 default, or Rosetta x86_64 if requested)
        let archPref = settings.forceRosettaX64 ? "x86_64" : "arm64,x86_64"
        text = text.replacingOccurrences(
            of: #"(?m)^archpreference="[^"]*""#,
            with: "archpreference=\"\(archPref)\"",
            options: .regularExpression
        )

        try text.write(to: scriptURL, atomically: true, encoding: .utf8)
    }

    private func writeConfigFiles(gameDir: URL) throws {
        let cfgDir = gameDir.appendingPathComponent("BepInEx/config")
        try fm.createDirectory(at: cfgDir, withIntermediateDirectories: true)

        // Unity 2022 destroys BepInEx_Manager on scene load unless HideManagerGameObject = true!
        let bepCfgURL = cfgDir.appendingPathComponent("BepInEx.cfg")
        if fm.fileExists(atPath: bepCfgURL.path), var bepText = try? String(contentsOf: bepCfgURL, encoding: .utf8) {
            if bepText.contains("HideManagerGameObject = false") {
                bepText = bepText.replacingOccurrences(of: "HideManagerGameObject = false", with: "HideManagerGameObject = true")
                try bepText.write(to: bepCfgURL, atomically: true, encoding: .utf8)
            }
        } else {
            let minBepCfg = """
            [Chainloader]
            HideManagerGameObject = true
            """
            try minBepCfg.write(to: bepCfgURL, atomically: true, encoding: .utf8)
        }

        let continueCfg = """
        ## Generated by RoundsMacPatcher
        [Continue]
        Enabled = \(settings.continueEnabled ? "true" : "false")
        InitialRoundsToWin = \(settings.initialRoundsToWin)
        ExtraRoundsPerContinue = \(settings.extraRoundsPerContinue)
        OfferRematchOnDecline = \(settings.offerRematchOnDecline ? "true" : "false")
        OnlineSyncTimeoutSeconds = \(settings.onlineSyncTimeoutSeconds)

        [UI]
        MaxVisibleRoundPips = \(settings.maxVisibleRoundPips)
        CompactCardBarThreshold = \(settings.compactCardBarThreshold)

        [Stability]
        FixFirstSlotCardFilter = \(settings.fixFirstSlotCardFilter ? "true" : "false")
        """
        try continueCfg.write(
            to: cfgDir.appendingPathComponent("com.roundsmac.rounds.unlimitedcontinue.cfg"),
            atomically: true,
            encoding: .utf8
        )

        let macFixesCfg = """
        ## Generated by RoundsMacPatcher
        [Display]
        TargetFPS = \(settings.targetFPS)
        VSyncMode = \(settings.vSyncMode)
        RenderScale = \(String(format: "%.2f", settings.renderScale))
        GcTimeSliceMs = \(String(format: "%.1f", settings.gcTimeSliceMs))
        FixMacCursorReset = \(settings.fixMacCursorReset ? "true" : "false")

        [Graphics]
        FixMetalLightmapFormat = \(settings.fixMetalLightmapFormat ? "true" : "false")
        LightmapDownscaleMultiplier = \(String(format: "%.2f", settings.lightmapDownscaleMultiplier))
        EnableSoftShadows = \(settings.enableSoftShadows ? "true" : "false")
        MaxDynamicLights = \(settings.maxDynamicLights)
        ReducePostProcessing = \(settings.reducePostProcessing ? "true" : "false")
        DisableBackgroundArt = \(settings.disableBackgroundArt ? "true" : "false")

        [Particles]
        FixBulletMaterialLeak = \(settings.fixBulletMaterialLeak ? "true" : "false")
        MaxBulletHitSpawnsPerFrame = \(settings.maxBulletHitSpawnsPerFrame)
        FixSlowMoParticleStorm = \(settings.fixSlowMoParticleStorm ? "true" : "false")
        ParticleRateMultiplier = \(String(format: "%.2f", settings.particleRateMultiplier))

        [Stability]
        FixMapLoadRace = \(settings.fixMapLoadRace ? "true" : "false")
        MapLoadTimeoutSeconds = 6

        [Compatibility]
        EnableModShaderFallback = \(settings.enableModShaderFallback ? "true" : "false")
        """
        try macFixesCfg.write(
            to: cfgDir.appendingPathComponent("com.roundsmac.rounds.macfixes.cfg"),
            atomically: true,
            encoding: .utf8
        )

        let scriptedBotCfg = """
        ## Generated by RoundsMacPatcher
        [Bot]
        Enabled = true
        BotStyle = \(settings.scriptedBotStyle)
        DraftMode = \(settings.scriptedBotDraftMode)
        """
        try scriptedBotCfg.write(
            to: cfgDir.appendingPathComponent("com.rounds.scriptedbot.cfg"),
            atomically: true,
            encoding: .utf8
        )

        let neuralBotCfg = """
        ## Generated by RoundsMacPatcher
        [Bot]
        Enabled = true
        Difficulty = \(settings.neuralBotDifficulty)
        DraftMode = \(settings.neuralBotDraftMode)

        [Sync]
        UpdateBaseUrl = http://100.107.122.66:8765
        AutoUpdateOnStartup = true
        """
        try neuralBotCfg.write(
            to: cfgDir.appendingPathComponent("com.rounds.neuralbot.cfg"),
            atomically: true,
            encoding: .utf8
        )

        let traceRecorderCfg = """
        ## Generated by RoundsMacPatcher
        [Recording]
        AutoRecord = \(settings.traceAutoRecord ? "true" : "false")
        MaxDiskUsageMB = 50

        [UI]
        ShowRecBadge = \(settings.traceShowBadge ? "true" : "false")
        """
        try traceRecorderCfg.write(
            to: cfgDir.appendingPathComponent("com.rounds.tracerecorder.cfg"),
            atomically: true,
            encoding: .utf8
        )
    }

    // MARK: - Drag-and-Drop Thunderstore Mod Installation

    func openImportModPanel() {
        let panel = NSOpenPanel()
        panel.title = "Import Thunderstore Mod (.zip)"
        panel.allowedContentTypes = [.zip]
        panel.allowsMultipleSelection = true
        if panel.runModal() == .OK {
            for url in panel.urls {
                importThunderstoreZip(url: url)
            }
        }
    }

    func importThunderstoreZip(url: URL) {
        guard let gameDir = inspection.gameDirURL else {
            setBanner("Select ROUNDS.app and patch it before importing Thunderstore mods.", isError: true)
            return
        }

        let pluginsDir = gameDir.appendingPathComponent("BepInEx/plugins")
        if !fm.fileExists(atPath: pluginsDir.path) {
            patchGame()
        }
        guard fm.fileExists(atPath: pluginsDir.path) else {
            return
        }

        let tempDir = fm.temporaryDirectory.appendingPathComponent("rounds-mod-\(UUID().uuidString)")
        do {
            try fm.createDirectory(at: tempDir, withIntermediateDirectories: true)
            defer { try? fm.removeItem(at: tempDir) }

            try runProcess("/usr/bin/unzip", arguments: ["-oq", url.path, "-d", tempDir.path])

            // Parse manifest.json if present
            let manifestURL = tempDir.appendingPathComponent("manifest.json")
            var manifest: ThunderstoreManifest?
            if let data = try? Data(contentsOf: manifestURL) {
                manifest = try? JSONDecoder().decode(ThunderstoreManifest.self, from: data)
            }

            let modName = manifest?.name ?? url.deletingPathExtension().lastPathComponent
            if modName.lowercased().contains("bepinexpack") {
                setBanner("Skipped \(modName): native macOS BepInEx 5.4.23.6 is already installed (Windows winhttp.dll is not needed on Mac).", isError: false)
                return
            }

            // Collect plugin DLLs (excluding BepInEx core / Windows doorstop)
            var foundDlls: [URL] = []
            if let enumerator = fm.enumerator(at: tempDir, includingPropertiesForKeys: nil) {
                for case let fileURL as URL in enumerator {
                    let ext = fileURL.pathExtension.lowercased()
                    let fname = fileURL.lastPathComponent.lowercased()
                    if ext == "dll" && fname != "winhttp.dll" && !fileURL.path.contains("/core/") {
                        foundDlls.append(fileURL)
                    }
                }
            }

            guard !foundDlls.isEmpty else {
                setBanner("No plugin .dll files found inside \(url.lastPathComponent).", isError: true)
                return
            }

            let safeFolder = modName.replacingOccurrences(of: #"[^A-Za-z0-9._-]"#, with: "_", options: .regularExpression)
            let destFolder = pluginsDir.appendingPathComponent(safeFolder)
            if fm.fileExists(atPath: destFolder.path) {
                try fm.removeItem(at: destFolder)
            }
            try fm.createDirectory(at: destFolder, withIntermediateDirectories: true)

            // Copy manifest.json alongside for metadata display
            if fm.fileExists(atPath: manifestURL.path) {
                try replaceFile(from: manifestURL, to: destFolder.appendingPathComponent("manifest.json"))
            }

            // Copy plugins subtree or flat-zip DLLs + companion assets (e.g., AssetBundles)
            let pluginSubdirs = [
                tempDir.appendingPathComponent("BepInEx/plugins"),
                tempDir.appendingPathComponent("plugins")
            ]
            if let srcPlugins = pluginSubdirs.first(where: { fm.fileExists(atPath: $0.path) }) {
                let contents = try fm.contentsOfDirectory(at: srcPlugins, includingPropertiesForKeys: nil)
                for item in contents {
                    try replaceFile(from: item, to: destFolder.appendingPathComponent(item.lastPathComponent))
                }
            } else {
                let skipTop = Set(["manifest.json", "readme.md", "icon.png", "changelog.md", "license", "license.txt", "winhttp.dll", "doorstop_config.ini"])
                let contents = try fm.contentsOfDirectory(at: tempDir, includingPropertiesForKeys: nil)
                for item in contents {
                    if skipTop.contains(item.lastPathComponent.lowercased()) { continue }
                    try replaceFile(from: item, to: destFolder.appendingPathComponent(item.lastPathComponent))
                }
            }

            let deps = manifest?.dependencies ?? []
            let needsLegacy = deps.contains { $0.lowercased().contains("unboundlib") || $0.lowercased().contains("mmhook") }
            refreshInspection()
            if needsLegacy {
                setBanner("Installed \(modName) (note: depends on legacy UnboundLib/2019 hooks; Metal shader fallback is enabled).", isError: false)
            } else {
                setBanner("Installed Thunderstore mod: \(modName) (\(foundDlls.count) DLL\(foundDlls.count == 1 ? "" : "s")).", isError: false)
            }
        } catch {
            setBanner("Failed to import \(url.lastPathComponent): \(error.localizedDescription)", isError: true)
        }
    }

    func toggleMod(_ mod: InstalledMod) {
        let currentURL = mod.fileURL
        let newURL: URL
        if mod.isEnabled {
            newURL = currentURL.appendingPathExtension("disabled")
        } else if currentURL.pathExtension == "disabled" {
            newURL = currentURL.deletingPathExtension()
        } else {
            return
        }

        do {
            try fm.moveItem(at: currentURL, to: newURL)
            refreshInspection()
            setBanner("\(mod.isEnabled ? "Disabled" : "Enabled") \(mod.name).", isError: false)
        } catch {
            setBanner("Could not toggle \(mod.name): \(error.localizedDescription)", isError: true)
        }
    }

    func removeMod(_ mod: InstalledMod) {
        guard !mod.isBundledCore else { return }
        do {
            if mod.folderURL.lastPathComponent != "plugins" {
                try fm.removeItem(at: mod.folderURL)
            } else {
                try fm.removeItem(at: mod.fileURL)
            }
            refreshInspection()
            setBanner("Removed \(mod.name).", isError: false)
        } catch {
            setBanner("Could not remove \(mod.name): \(error.localizedDescription)", isError: true)
        }
    }

    private func scanInstalledMods(gameDir: URL) {
        let pluginsDir = gameDir.appendingPathComponent("BepInEx/plugins")
        guard fm.fileExists(atPath: pluginsDir.path) else {
            installedMods = []
            return
        }

        var mods: [InstalledMod] = []
        if let enumerator = fm.enumerator(at: pluginsDir, includingPropertiesForKeys: nil) {
            for case let fileURL as URL in enumerator {
                let name = fileURL.lastPathComponent
                let isEnabledDll = name.hasSuffix(".dll")
                let isDisabledDll = name.hasSuffix(".dll.disabled")
                guard isEnabledDll || isDisabledDll else { continue }

                let folder = fileURL.deletingLastPathComponent()
                let baseName = name
                    .replacingOccurrences(of: ".dll.disabled", with: "")
                    .replacingOccurrences(of: ".dll", with: "")

                let isCore = (baseName == "RoundsUnlimitedContinue" || baseName == "RoundsMacFixes")
                var displayName = baseName
                var version = "1.0.0"
                var desc = ""
                var hasLegacy = false
                var warnText: String?

                if baseName == "RoundsUnlimitedContinue" {
                    displayName = "ROUNDS Unlimited Continue"
                    desc = "Infinite Continue past 5 rounds keeping all stacked cards (Mac + Windows 1.1.2 synced)."
                } else if baseName == "RoundsMacFixes" {
                    displayName = "ROUNDS macOS Fixes & Optimizations"
                    desc = "Metal lightmap fix, bullet material-leak fix, slow-mo particle fix, FPS cap, MapManager race fix, and Metal shader fallback."
                } else if baseName == "RoundsNeuralBot" {
                    displayName = "ROUNDS Neural Bot (1v1)"
                    desc = "Optional Local 1v1 AI bot powered by trained PPO v2 neural weights (press F8 in-game to configure or update weights). Conflicts with RoundsScriptedBot. Auto-disabled online."
                } else if baseName == "RoundsScriptedBot" {
                    displayName = "ROUNDS Scripted Bot (1v1)"
                    desc = "Optional Local 1v1 human-like bot featuring Tactical Duelist and Mobility Striker fighting styles (press ~ or F8 in-game to configure). Conflicts with RoundsNeuralBot. Auto-disabled online."
                } else if baseName == "RoundsTraceRecorder" {
                    displayName = "ROUNDS Trace Recorder"
                    desc = "Optional zero-overhead 60 Hz Golden Trace recorder (press F9 in-game to toggle; saves JSONL traces asynchronously at round end)."
                } else {
                    let manifestURL = folder.appendingPathComponent("manifest.json")
                    if let data = try? Data(contentsOf: manifestURL),
                       let manifest = try? JSONDecoder().decode(ThunderstoreManifest.self, from: data) {
                        displayName = manifest.name ?? baseName
                        version = manifest.version_number ?? "—"
                        desc = manifest.description ?? "Imported Thunderstore plugin."
                        let deps = manifest.dependencies ?? []
                        if deps.contains(where: { $0.lowercased().contains("unboundlib") || $0.lowercased().contains("mmhook") }) {
                            hasLegacy = true
                            warnText = "Targets legacy 2019 UnboundLib/MMHook — may not load cleanly on 1.1.2."
                        }
                    } else {
                        desc = "Third-party BepInEx plugin."
                    }
                }

                mods.append(InstalledMod(
                    id: fileURL.path,
                    name: displayName,
                    version: version,
                    description: desc,
                    fileURL: fileURL,
                    folderURL: folder,
                    isBundledCore: isCore,
                    isEnabled: isEnabledDll,
                    hasLegacyWarning: hasLegacy,
                    warningText: warnText
                ))
            }
        }

        installedMods = mods.sorted { a, b in
            if a.isBundledCore != b.isBundledCore { return a.isBundledCore }
            return a.name.localizedCaseInsensitiveCompare(b.name) == .orderedAscending
        }
    }

    // MARK: - Windows Friend Export & Steam Helpers

    func exportWindowsInstaller() {
        guard let sourceZip = payloadFile(bundledName: "RoundsUnlimited-Windows-Installer.zip", devRelativePath: "dist/RoundsUnlimited-Windows-Installer.zip") else {
            setBanner("Windows installer bundle not found. Run installer-win/build-windows-bundle.sh first.", isError: true)
            return
        }

        let panel = NSSavePanel()
        panel.title = "Export Windows Friend Installer"
        panel.nameFieldStringValue = "RoundsUnlimited-Windows-Installer.zip"
        panel.allowedContentTypes = [.zip]

        if panel.runModal() == .OK, let destURL = panel.url {
            do {
                let stage = fm.temporaryDirectory.appendingPathComponent("win-export-\(UUID().uuidString)")
                try fm.createDirectory(at: stage, withIntermediateDirectories: true)
                defer { try? fm.removeItem(at: stage) }

                try runProcess("/usr/bin/unzip", arguments: ["-oq", sourceZip.path, "-d", stage.path])

                // Inject matching Continue settings so both players match immediately
                let cfgURL = stage.appendingPathComponent("RoundsUnlimited-Windows-Installer/payload/com.roundsmac.rounds.unlimitedcontinue.cfg")
                let cfg = """
                [Continue]
                Enabled = \(settings.continueEnabled ? "true" : "false")
                InitialRoundsToWin = \(settings.initialRoundsToWin)
                ExtraRoundsPerContinue = \(settings.extraRoundsPerContinue)
                OfferRematchOnDecline = \(settings.offerRematchOnDecline ? "true" : "false")
                OnlineSyncTimeoutSeconds = \(settings.onlineSyncTimeoutSeconds)

                [UI]
                MaxVisibleRoundPips = \(settings.maxVisibleRoundPips)
                CompactCardBarThreshold = \(settings.compactCardBarThreshold)

                [Stability]
                FixFirstSlotCardFilter = \(settings.fixFirstSlotCardFilter ? "true" : "false")
                """
                try cfg.write(to: cfgURL, atomically: true, encoding: .utf8)

                if fm.fileExists(atPath: destURL.path) {
                    try fm.removeItem(at: destURL)
                }
                try runProcess("/usr/bin/zip", arguments: ["-qr", destURL.path, "RoundsUnlimited-Windows-Installer"], currentDirectory: stage)
                setBanner("Exported Windows installer to \(destURL.lastPathComponent) (Initial=\(settings.initialRoundsToWin), +\(settings.extraRoundsPerContinue)/continue).", isError: false)
                NSWorkspace.shared.activateFileViewerSelecting([destURL])
            } catch {
                setBanner("Export failed: \(error.localizedDescription)", isError: true)
            }
        }
    }

    func copySteamLaunchOption() {
        let opt = inspection.steamLaunchOption
        guard !opt.isEmpty else { return }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(opt, forType: .string)
        setBanner("Copied Steam Launch Option to clipboard.", isError: false)
    }

    func copyDiscordFriendInstructions() {
        let text = """
        How to install ROUNDS Unlimited Continue (Windows Steam 1.1.2):
        1. Stay on normal default Steam ROUNDS (do NOT switch to old-rounds-for-mods).
        2. Unzip `RoundsUnlimited-Windows-Installer.zip` and double-click `Install-RoundsMod.bat`.
        3. Click "Install / Update Mod", launch ROUNDS from Steam, and join my Steam Invite or Room Code!
        (Initial rounds: \(settings.initialRoundsToWin), +\(settings.extraRoundsPerContinue) rounds per Continue — all cards stay stacked!)
        """
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        setBanner("Copied Discord instructions for your Windows friend.", isError: false)
    }

    func launchViaSteam() {
        if let url = URL(string: "steam://rungameid/1557740") {
            NSWorkspace.shared.open(url)
            log("Opened steam://rungameid/1557740 (native Steam Overlay & invites enabled).", isError: false)
        }
    }

    func revealGameFolder() {
        if let dir = inspection.gameDirURL {
            NSWorkspace.shared.activateFileViewerSelecting([dir])
        }
    }

    func openLogFile() {
        if let dir = inspection.gameDirURL {
            let logURL = dir.appendingPathComponent("BepInEx/LogOutput.log")
            if fm.fileExists(atPath: logURL.path) {
                NSWorkspace.shared.open(logURL)
            }
        }
    }

    // MARK: - GitHub Release Updater

    func checkForUpdates() {
        guard updateState != .checking && updateState != .downloading else { return }
        updateState = .checking
        log("Checking GitHub releases for updates (current v\(appVersion))...", isError: false)

        Task {
            do {
                guard let url = URL(string: "https://api.github.com/repos/gabiminto/Rounds-Mac/releases/latest") else { return }
                var req = URLRequest(url: url)
                req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
                req.setValue("RoundsMacPatcher/\(appVersion)", forHTTPHeaderField: "User-Agent")
                req.timeoutInterval = 15

                let (data, response) = try await URLSession.shared.data(for: req)
                if let http = response as? HTTPURLResponse, !(200...299).contains(http.statusCode) {
                    throw NSError(domain: "UpdateChecker", code: http.statusCode, userInfo: [
                        NSLocalizedDescriptionKey: "GitHub API returned HTTP \(http.statusCode)."
                    ])
                }

                let release = try JSONDecoder().decode(GitHubLatestRelease.self, from: data)
                let latestVer = Self.normalizeVersion(release.tag_name)
                let currentVer = Self.normalizeVersion(appVersion)

                if Self.isVersion(latestVer, newerThan: currentVer) {
                    let macAsset = release.assets.first { asset in
                        let lower = asset.name.lowercased()
                        return lower.hasSuffix(".zip") && (lower.contains("mac") || lower.contains("patcher"))
                    }
                    let dlURL = macAsset.flatMap { URL(string: $0.browser_download_url) }
                    let pageURL = URL(string: release.html_url) ?? URL(string: "https://github.com/gabiminto/Rounds-Mac/releases/latest")!
                    let notes = (release.body ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                    updateState = .available(version: latestVer, notes: notes, downloadURL: dlURL, pageURL: pageURL)
                    setBanner("Update available: v\(latestVer) (you have v\(currentVer)). Existing BepInEx .cfg files are preserved.", isError: false)
                } else {
                    updateState = .upToDate(current: currentVer, latest: latestVer)
                    setBanner("RoundsMacPatcher is up to date (v\(currentVer); latest release is v\(latestVer)).", isError: false)
                }
            } catch {
                updateState = .failed(error.localizedDescription)
                setBanner("Update check failed: \(error.localizedDescription)", isError: true)
            }
        }
    }

    func downloadAndApplyUpdate() {
        guard case let .available(version, _, downloadURL, pageURL) = updateState else { return }
        guard let dlURL = downloadURL else {
            NSWorkspace.shared.open(pageURL)
            return
        }

        updateState = .downloading
        log("Downloading RoundsMacPatcher v\(version)...", isError: false)

        Task {
            do {
                var req = URLRequest(url: dlURL)
                req.setValue("RoundsMacPatcher/\(appVersion)", forHTTPHeaderField: "User-Agent")
                req.timeoutInterval = 120

                let (tempZip, response) = try await URLSession.shared.download(for: req)
                if let http = response as? HTTPURLResponse, !(200...299).contains(http.statusCode) {
                    throw NSError(domain: "UpdateChecker", code: http.statusCode, userInfo: [
                        NSLocalizedDescriptionKey: "Download failed with HTTP \(http.statusCode)."
                    ])
                }

                let stageDir = fm.temporaryDirectory.appendingPathComponent("rounds-update-\(UUID().uuidString)")
                try fm.createDirectory(at: stageDir, withIntermediateDirectories: true)
                let stagedZip = stageDir.appendingPathComponent("RoundsMacPatcher-macOS.zip")
                try fm.moveItem(at: tempZip, to: stagedZip)

                try runProcess("/usr/bin/ditto", arguments: ["-xk", stagedZip.path, stageDir.path])

                guard let newApp = findAppBundle(in: stageDir) else {
                    throw NSError(domain: "UpdateChecker", code: 2, userInfo: [
                        NSLocalizedDescriptionKey: "Downloaded archive did not contain RoundsMacPatcher.app."
                    ])
                }

                let currentBundleURL = Bundle.main.bundleURL
                let canReplaceInPlace = currentBundleURL.pathExtension == "app"
                    && fm.isWritableFile(atPath: currentBundleURL.deletingLastPathComponent().path)

                if canReplaceInPlace {
                    // Replace app bundle cleanly after exit and relaunch; BepInEx .cfg files in ROUNDS are untouched.
                    let scriptURL = stageDir.appendingPathComponent("apply-update.sh")
                    let pid = ProcessInfo.processInfo.processIdentifier
                    let script = """
                    #!/bin/sh
                    while kill -0 \(pid) 2>/dev/null; do sleep 0.2; done
                    rm -rf "\(currentBundleURL.path)"
                    ditto "\(newApp.path)" "\(currentBundleURL.path)"
                    xattr -cr "\(currentBundleURL.path)" 2>/dev/null || true
                    open "\(currentBundleURL.path)"
                    rm -rf "\(stageDir.path)"
                    """
                    try script.write(to: scriptURL, atomically: true, encoding: .utf8)
                    try runProcess("/bin/chmod", arguments: ["+x", scriptURL.path])

                    let proc = Process()
                    proc.executableURL = URL(fileURLWithPath: "/bin/sh")
                    proc.arguments = [scriptURL.path]
                    try proc.run()

                    setBanner("Applying update v\(version) and relaunching (BepInEx .cfg settings preserved)...", isError: false)
                    try? await Task.sleep(nanoseconds: 300_000_000)
                    NSApp.terminate(nil)
                } else {
                    let downloads = fm.urls(for: .downloadsDirectory, in: .userDomainMask).first ?? fm.homeDirectoryForCurrentUser
                    let destApp = downloads.appendingPathComponent("RoundsMacPatcher-v\(version).app")
                    if fm.fileExists(atPath: destApp.path) {
                        try fm.removeItem(at: destApp)
                    }
                    try runProcess("/usr/bin/ditto", arguments: [newApp.path, destApp.path])
                    _ = try? runProcess("/usr/bin/xattr", arguments: ["-cr", destApp.path])
                    try? fm.removeItem(at: stageDir)
                    updateState = .idle
                    NSWorkspace.shared.activateFileViewerSelecting([destApp])
                    setBanner("Downloaded v\(version) to Downloads/\(destApp.lastPathComponent). Existing BepInEx .cfg files are preserved.", isError: false)
                }
            } catch {
                updateState = .failed(error.localizedDescription)
                setBanner("Update download failed: \(error.localizedDescription)", isError: true)
            }
        }
    }

    private func findAppBundle(in dir: URL) -> URL? {
        if let items = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil) {
            if let direct = items.first(where: { $0.pathExtension == "app" }) {
                return direct
            }
        }
        return nil
    }

    private static func normalizeVersion(_ raw: String) -> String {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.hasPrefix("v") || s.hasPrefix("V") {
            s.removeFirst()
        }
        return s
    }

    private static func isVersion(_ lhs: String, newerThan rhs: String) -> Bool {
        let a = lhs.split(separator: ".").map { Int($0.prefix { $0.isNumber }) ?? 0 }
        let b = rhs.split(separator: ".").map { Int($0.prefix { $0.isNumber }) ?? 0 }
        let n = max(a.count, b.count)
        for i in 0..<n {
            let av = i < a.count ? a[i] : 0
            let bv = i < b.count ? b[i] : 0
            if av != bv { return av > bv }
        }
        return false
    }

    // MARK: - Persistence & Process Helpers

    private func loadSavedSettings() {
        if let data = UserDefaults.standard.data(forKey: savedSettingsKey),
           let decoded = try? JSONDecoder().decode(PatchSettings.self, from: data) {
            settings = decoded
        }
    }

    private func saveSettingsToDefaults() {
        if let data = try? JSONEncoder().encode(settings) {
            UserDefaults.standard.set(data, forKey: savedSettingsKey)
        }
    }

    private func loadConfigFromGameIfPresent(gameDir: URL) {
        let cfgDir = gameDir.appendingPathComponent("BepInEx/config")
        if let contText = try? String(contentsOf: cfgDir.appendingPathComponent("com.roundsmac.rounds.unlimitedcontinue.cfg"), encoding: .utf8) {
            if let v = parseInt(contText, key: "InitialRoundsToWin") { settings.initialRoundsToWin = v }
            if let v = parseInt(contText, key: "ExtraRoundsPerContinue") { settings.extraRoundsPerContinue = v }
            if let v = parseBool(contText, key: "FixFirstSlotCardFilter") { settings.fixFirstSlotCardFilter = v }
        }
        if let botText = try? String(contentsOf: cfgDir.appendingPathComponent("com.rounds.scriptedbot.cfg"), encoding: .utf8) {
            if let style = parseString(botText, key: "BotStyle") {
                settings.scriptedBotStyle = style == "MobilityStriker" ? "MobilityStriker" : "TacticalDuelist"
            }
            if let draft = parseString(botText, key: "DraftMode"), (draft == "SmartSynergy" || draft == "Random") {
                settings.scriptedBotDraftMode = draft
            }
        }
        let neuralPath = gameDir.appendingPathComponent("BepInEx/plugins/RoundsNeuralBot.dll").path
        settings.installNeuralBot = fm.fileExists(atPath: neuralPath)
        let scriptedPath = gameDir.appendingPathComponent("BepInEx/plugins/RoundsScriptedBot.dll").path
        settings.installScriptedBot = fm.fileExists(atPath: scriptedPath)
        let tracePath = gameDir.appendingPathComponent("BepInEx/plugins/RoundsTraceRecorder.dll").path
        settings.installTraceRecorder = fm.fileExists(atPath: tracePath)
    }

    private func syncOptionalNeuralBot(pluginsDir: URL) throws {
        if settings.installNeuralBot && settings.installScriptedBot {
            settings.installScriptedBot = false
        }
        let dest = pluginsDir.appendingPathComponent("RoundsNeuralBot.dll")
        let disabledDest = pluginsDir.appendingPathComponent("RoundsNeuralBot.dll.disabled")
        if settings.installNeuralBot {
            if let src = payloadFile(bundledName: "RoundsNeuralBot.dll", devRelativePath: "dist/plugins/RoundsNeuralBot.dll") {
                try replaceFile(from: src, to: dest)
                if fm.fileExists(atPath: disabledDest.path) {
                    try? fm.removeItem(at: disabledDest)
                }
                let botCfgDir = pluginsDir.deletingLastPathComponent().appendingPathComponent("config/RoundsNeuralBot")
                try fm.createDirectory(at: botCfgDir, withIntermediateDirectories: true)
                if let modelSrc = payloadFile(bundledName: "best.json", devRelativePath: "mods/RoundsNeuralBot/Payloads/best.json") {
                    try replaceFile(from: modelSrc, to: botCfgDir.appendingPathComponent("best.json"))
                }
                if let synSrc = payloadFile(bundledName: "card-synergies.json", devRelativePath: "mods/RoundsNeuralBot/Payloads/card-synergies.json") {
                    try replaceFile(from: synSrc, to: botCfgDir.appendingPathComponent("card-synergies.json"))
                }
            }
        } else {
            if fm.fileExists(atPath: dest.path) { try fm.removeItem(at: dest) }
            if fm.fileExists(atPath: disabledDest.path) { try fm.removeItem(at: disabledDest) }
        }
    }

    private func syncOptionalScriptedBot(pluginsDir: URL) throws {
        let dest = pluginsDir.appendingPathComponent("RoundsScriptedBot.dll")
        let disabledDest = pluginsDir.appendingPathComponent("RoundsScriptedBot.dll.disabled")
        if settings.installScriptedBot {
            if let src = payloadFile(bundledName: "RoundsScriptedBot.dll", devRelativePath: "dist/plugins/RoundsScriptedBot.dll") {
                try replaceFile(from: src, to: dest)
                if fm.fileExists(atPath: disabledDest.path) {
                    try? fm.removeItem(at: disabledDest)
                }
                let botCfgDir = pluginsDir.deletingLastPathComponent().appendingPathComponent("config/RoundsScriptedBot")
                try fm.createDirectory(at: botCfgDir, withIntermediateDirectories: true)
                if let synSrc = payloadFile(bundledName: "card-synergies.json", devRelativePath: "mods/RoundsNeuralBot/Payloads/card-synergies.json") {
                    try replaceFile(from: synSrc, to: botCfgDir.appendingPathComponent("card-synergies.json"))
                }
            }
        } else {
            if fm.fileExists(atPath: dest.path) { try fm.removeItem(at: dest) }
            if fm.fileExists(atPath: disabledDest.path) { try fm.removeItem(at: disabledDest) }
        }
    }

    private func syncOptionalTraceRecorder(pluginsDir: URL) throws {
        let dest = pluginsDir.appendingPathComponent("RoundsTraceRecorder.dll")
        let disabledDest = pluginsDir.appendingPathComponent("RoundsTraceRecorder.dll.disabled")
        if settings.installTraceRecorder {
            if let src = payloadFile(bundledName: "RoundsTraceRecorder.dll", devRelativePath: "dist/plugins/RoundsTraceRecorder.dll") {
                try replaceFile(from: src, to: dest)
                if fm.fileExists(atPath: disabledDest.path) {
                    try? fm.removeItem(at: disabledDest)
                }
            }
        } else {
            if fm.fileExists(atPath: dest.path) { try fm.removeItem(at: dest) }
            if fm.fileExists(atPath: disabledDest.path) { try fm.removeItem(at: disabledDest) }
        }
    }

    private func parseBool(_ text: String, key: String) -> Bool? {
        for line in text.components(separatedBy: .newlines) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("\(key)") {
                let parts = trimmed.split(separator: "=", maxSplits: 1)
                if parts.count == 2 {
                    let val = parts[1].trimmingCharacters(in: .whitespaces).lowercased()
                    if val == "true" { return true }
                    if val == "false" { return false }
                }
            }
        }
        return nil
    }

    private func parseInt(_ text: String, key: String) -> Int? {
        for line in text.components(separatedBy: .newlines) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("\(key)") {
                let parts = trimmed.split(separator: "=", maxSplits: 1)
                if parts.count == 2, let n = Int(parts[1].trimmingCharacters(in: .whitespaces)) {
                    return n
                }
            }
        }
        return nil
    }

    private func parseString(_ text: String, key: String) -> String? {
        for line in text.components(separatedBy: .newlines) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("\(key)") {
                let parts = trimmed.split(separator: "=", maxSplits: 1)
                if parts.count == 2 {
                    let val = parts[1].trimmingCharacters(in: .whitespaces)
                    if !val.isEmpty { return val }
                }
            }
        }
        return nil
    }

    private func replaceFile(from src: URL, to dst: URL) throws {
        if fm.fileExists(atPath: dst.path) {
            try fm.removeItem(at: dst)
        }
        try fm.copyItem(at: src, to: dst)
    }

    @discardableResult
    private func runProcess(_ executable: String, arguments: [String], currentDirectory: URL? = nil) throws -> String {
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: executable)
        proc.arguments = arguments
        if let cwd = currentDirectory {
            proc.currentDirectoryURL = cwd
        }
        let pipe = Pipe()
        proc.standardOutput = pipe
        proc.standardError = pipe
        try proc.run()
        // Read stdout/stderr BEFORE waitUntilExit to avoid 64KB pipe deadlock!
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        proc.waitUntilExit()
        let out = String(data: data, encoding: .utf8) ?? ""
        if proc.terminationStatus != 0 {
            throw NSError(domain: "RoundsMacPatcher", code: Int(proc.terminationStatus), userInfo: [
                NSLocalizedDescriptionKey: out.isEmpty ? "\(executable) exited with code \(proc.terminationStatus)" : out
            ])
        }
        return out
    }

    private func setBanner(_ message: String, isError: Bool) {
        statusBanner = message
        statusIsError = isError
        log(message, isError: isError)
    }

    private func log(_ message: String, isError: Bool) {
        activities.insert(ActivityEntry(timestamp: Date(), message: message, isError: isError), at: 0)
        if activities.count > 40 {
            activities.removeLast(activities.count - 40)
        }
    }
}
