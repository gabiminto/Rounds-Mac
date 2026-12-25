import Foundation

enum NavSection: String, CaseIterable, Identifiable {
    case overview = "Overview"
    case mods = "Mods"
    case settings = "Mod Settings"
    case windowsFriend = "Windows Friend"

    var id: String { rawValue }

    var symbol: String {
        switch self {
        case .overview: return "square.grid.2x2"
        case .mods: return "puzzlepiece.extension"
        case .settings: return "slider.horizontal.3"
        case .windowsFriend: return "person.2"
        }
    }
}

enum BotOpponentMode: String, CaseIterable, Identifiable {
    case off = "Off"
    case scripted = "Scripted Bot"
    case neural = "Neural Bot"

    var id: String { rawValue }
}

enum PatchHealth: Equatable {
    case missing
    case vanilla
    case patched
    case partial

    var label: String {
        switch self {
        case .missing: return "Not Found"
        case .vanilla: return "Vanilla 1.1.2"
        case .patched: return "Patched & Ready"
        case .partial: return "Needs Update"
        }
    }
}

struct GameInspection: Equatable {
    var appURL: URL?
    var gameDirURL: URL? { appURL?.deletingLastPathComponent() }
    var health: PatchHealth = .missing
    var bundleVersion: String = "—"
    var unityVersion: String = "—"
    var assemblySha256: String = "—"
    var isVanillaAssembly: Bool = false
    var hasDoorstop: Bool = false
    var hasRunScript: Bool = false
    var hasUnlimitedContinue: Bool = false
    var hasMacFixes: Bool = false
    var hasNeuralBot: Bool = false
    var hasScriptedBot: Bool = false
    var hasTraceRecorder: Bool = false
    var bepInExVersion: String = "—"
    var architectureMode: String = "arm64 (Native)"
    var lastLogTail: String = ""

    static let vanillaAssemblySha256 = "4509e77d6af4d0a9934d39c664531585df0a740c9569b3838fc2e11fd9aa8f2a"

    var steamLaunchOption: String {
        guard let dir = gameDirURL else { return "" }
        let script = dir.appendingPathComponent("run_bepinex.sh").path
        return "\"\(script)\" %command%"
    }
}

struct ThunderstoreManifest: Codable {
    let name: String?
    let version_number: String?
    let website_url: String?
    let description: String?
    let dependencies: [String]?
}

struct InstalledMod: Identifiable, Equatable {
    let id: String
    let name: String
    let version: String
    let description: String
    let fileURL: URL
    let folderURL: URL
    let isBundledCore: Bool
    var isEnabled: Bool
    let hasLegacyWarning: Bool
    let warningText: String?
}

struct PatchSettings: Codable, Equatable {
    // Unlimited Continue
    var continueEnabled: Bool = true
    var initialRoundsToWin: Int = 5
    var extraRoundsPerContinue: Int = 5
    var offerRematchOnDecline: Bool = true
    var onlineSyncTimeoutSeconds: Int = 20
    var maxVisibleRoundPips: Int = 15
    var compactCardBarThreshold: Int = 8
    var fixFirstSlotCardFilter: Bool = false
    var installNeuralBot: Bool = false
    var installScriptedBot: Bool = false
    var installTraceRecorder: Bool = false

    // 1v1 Bot Settings
    var preferredBotEngine: String = "scripted"
    var scriptedBotStyle: String = "TacticalDuelist"
    var scriptedBotDraftMode: String = "SmartSynergy"
    var neuralBotDifficulty: String = "Competitive"
    var neuralBotDraftMode: String = "SmartSynergy"

    var scriptedBotStyleLabel: String {
        scriptedBotStyle == "MobilityStriker" ? "Mobility Striker" : "Tactical Duelist"
    }

    // Trace Recorder Settings
    var traceAutoRecord: Bool = true
    var traceShowBadge: Bool = true

    // macOS Performance & Metal Fixes (sensible defaults kept under the hood)
    var disableMetalDisplayLink: Bool = true
    var forceRosettaX64: Bool = false
    var targetFPS: Int = 60
    var vSyncMode: Int = 0
    var renderScale: Double = 0.85
    var gcTimeSliceMs: Double = 2.0
    var fixMacCursorReset: Bool = true
    var fixMetalLightmapFormat: Bool = true
    var lightmapDownscaleMultiplier: Double = 1.5
    var enableSoftShadows: Bool = true
    var maxDynamicLights: Int = 24
    var reducePostProcessing: Bool = true
    var disableBackgroundArt: Bool = false
    var fixBulletMaterialLeak: Bool = true
    var maxBulletHitSpawnsPerFrame: Int = 4
    var fixSlowMoParticleStorm: Bool = true
    var particleRateMultiplier: Double = 0.75
    var fixMapLoadRace: Bool = true
    var enableModShaderFallback: Bool = true

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        continueEnabled = try c.decodeIfPresent(Bool.self, forKey: .continueEnabled) ?? true
        initialRoundsToWin = try c.decodeIfPresent(Int.self, forKey: .initialRoundsToWin) ?? 5
        extraRoundsPerContinue = try c.decodeIfPresent(Int.self, forKey: .extraRoundsPerContinue) ?? 5
        offerRematchOnDecline = try c.decodeIfPresent(Bool.self, forKey: .offerRematchOnDecline) ?? true
        onlineSyncTimeoutSeconds = try c.decodeIfPresent(Int.self, forKey: .onlineSyncTimeoutSeconds) ?? 20
        maxVisibleRoundPips = try c.decodeIfPresent(Int.self, forKey: .maxVisibleRoundPips) ?? 15
        compactCardBarThreshold = try c.decodeIfPresent(Int.self, forKey: .compactCardBarThreshold) ?? 8
        fixFirstSlotCardFilter = try c.decodeIfPresent(Bool.self, forKey: .fixFirstSlotCardFilter) ?? false
        installNeuralBot = try c.decodeIfPresent(Bool.self, forKey: .installNeuralBot) ?? false
        installScriptedBot = try c.decodeIfPresent(Bool.self, forKey: .installScriptedBot) ?? false
        installTraceRecorder = try c.decodeIfPresent(Bool.self, forKey: .installTraceRecorder) ?? false
        preferredBotEngine = try c.decodeIfPresent(String.self, forKey: .preferredBotEngine) ?? (installNeuralBot ? "neural" : "scripted")
        let rawStyle = try c.decodeIfPresent(String.self, forKey: .scriptedBotStyle) ?? "TacticalDuelist"
        scriptedBotStyle = rawStyle == "MobilityStriker" ? "MobilityStriker" : "TacticalDuelist"
        scriptedBotDraftMode = try c.decodeIfPresent(String.self, forKey: .scriptedBotDraftMode) ?? "SmartSynergy"
        neuralBotDifficulty = try c.decodeIfPresent(String.self, forKey: .neuralBotDifficulty) ?? "Competitive"
        neuralBotDraftMode = try c.decodeIfPresent(String.self, forKey: .neuralBotDraftMode) ?? "SmartSynergy"
        traceAutoRecord = try c.decodeIfPresent(Bool.self, forKey: .traceAutoRecord) ?? true
        traceShowBadge = try c.decodeIfPresent(Bool.self, forKey: .traceShowBadge) ?? true
        disableMetalDisplayLink = try c.decodeIfPresent(Bool.self, forKey: .disableMetalDisplayLink) ?? true
        forceRosettaX64 = try c.decodeIfPresent(Bool.self, forKey: .forceRosettaX64) ?? false
        targetFPS = try c.decodeIfPresent(Int.self, forKey: .targetFPS) ?? 60
        vSyncMode = try c.decodeIfPresent(Int.self, forKey: .vSyncMode) ?? 0
        renderScale = try c.decodeIfPresent(Double.self, forKey: .renderScale) ?? 0.85
        gcTimeSliceMs = try c.decodeIfPresent(Double.self, forKey: .gcTimeSliceMs) ?? 2.0
        fixMacCursorReset = try c.decodeIfPresent(Bool.self, forKey: .fixMacCursorReset) ?? true
        fixMetalLightmapFormat = try c.decodeIfPresent(Bool.self, forKey: .fixMetalLightmapFormat) ?? true
        lightmapDownscaleMultiplier = try c.decodeIfPresent(Double.self, forKey: .lightmapDownscaleMultiplier) ?? 1.5
        enableSoftShadows = try c.decodeIfPresent(Bool.self, forKey: .enableSoftShadows) ?? true
        maxDynamicLights = try c.decodeIfPresent(Int.self, forKey: .maxDynamicLights) ?? 24
        reducePostProcessing = try c.decodeIfPresent(Bool.self, forKey: .reducePostProcessing) ?? true
        disableBackgroundArt = try c.decodeIfPresent(Bool.self, forKey: .disableBackgroundArt) ?? false
        fixBulletMaterialLeak = try c.decodeIfPresent(Bool.self, forKey: .fixBulletMaterialLeak) ?? true
        maxBulletHitSpawnsPerFrame = try c.decodeIfPresent(Int.self, forKey: .maxBulletHitSpawnsPerFrame) ?? 4
        fixSlowMoParticleStorm = try c.decodeIfPresent(Bool.self, forKey: .fixSlowMoParticleStorm) ?? true
        particleRateMultiplier = try c.decodeIfPresent(Double.self, forKey: .particleRateMultiplier) ?? 0.75
        fixMapLoadRace = try c.decodeIfPresent(Bool.self, forKey: .fixMapLoadRace) ?? true
        enableModShaderFallback = try c.decodeIfPresent(Bool.self, forKey: .enableModShaderFallback) ?? true
    }
}

struct ActivityEntry: Identifiable, Equatable {
    let id = UUID()
    let timestamp: Date
    let message: String
    let isError: Bool
}

struct GitHubReleaseAsset: Codable {
    let name: String
    let browser_download_url: String
}

struct GitHubLatestRelease: Codable {
    let tag_name: String
    let name: String?
    let body: String?
    let html_url: String
    let assets: [GitHubReleaseAsset]
}

enum UpdateCheckState: Equatable {
    case idle
    case checking
    case upToDate(current: String, latest: String)
    case available(version: String, notes: String, downloadURL: URL?, pageURL: URL)
    case downloading
    case failed(String)
}
