import AppKit
import SwiftUI

@main
struct RoundsMacPatcherApp: App {
    private let engine = PatcherEngine()

    init() {
        NSApplication.shared.setActivationPolicy(.regular)
    }

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environment(engine)
                .frame(minWidth: 840, minHeight: 560)
        }
        .defaultSize(width: 1080, height: 690)
        .windowToolbarStyle(.unified)
        .commands {
            CommandGroup(replacing: .newItem) {
                Button("Choose ROUNDS.app…") {
                    engine.chooseGameBundle()
                }
                .keyboardShortcut("o", modifiers: .command)

                Button("Import Thunderstore Mod (.zip)…") {
                    engine.openImportModPanel()
                }
                .keyboardShortcut("i", modifiers: .command)

                Divider()

                Button("Export Windows Friend Installer…") {
                    engine.exportWindowsInstaller()
                }
                .keyboardShortcut("e", modifiers: [.command, .shift])
            }

            CommandMenu("Patcher") {
                Button("Patch / Update ROUNDS") {
                    engine.patchGame()
                }
                .keyboardShortcut("p", modifiers: .command)
                .disabled(engine.inspection.health == .missing || engine.isBusy)

                Button("Save Optimization Config") {
                    engine.applySettingsNow()
                }
                .keyboardShortcut("s", modifiers: .command)
                .disabled(engine.inspection.health == .missing)

                Button("Refresh Diagnostics") {
                    engine.refreshInspection()
                }
                .keyboardShortcut("r", modifiers: .command)

                Divider()

                Button("Copy Steam Launch Option") {
                    engine.copySteamLaunchOption()
                }
                .disabled(engine.inspection.steamLaunchOption.isEmpty)

                Button("Launch ROUNDS via Steam") {
                    engine.launchViaSteam()
                }
                .keyboardShortcut("l", modifiers: .command)
                .disabled(engine.inspection.health == .missing)

                Divider()

                Button("Toggle Inspector") {
                    engine.inspectorPresented.toggle()
                }
                .keyboardShortcut("i", modifiers: [.command, .option])
            }
        }
    }
}
