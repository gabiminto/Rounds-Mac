import Foundation

enum NavSection: String, CaseIterable, Identifiable {
    case overview = "Overview"
    case mods = "Mods"
    case settings = "Optimization"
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

    // macOS Performance & Metal Fixes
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
