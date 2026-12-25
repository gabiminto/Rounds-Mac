import SwiftUI
import UniformTypeIdentifiers

struct ContentView: View {
    @Environment(PatcherEngine.self) private var engine

    var body: some View {
        @Bindable var engine = engine

        NavigationSplitView {
            List(NavSection.allCases, selection: $engine.selectedSection) { section in
                Label {
                    Text(section.rawValue)
                        .font(StudioFonts.bodyMedium(13))
                } icon: {
                    Image(systemName: section.symbol)
                        .foregroundStyle(engine.selectedSection == section ? Color.accentColor : Color.secondary)
                }
                .tag(section)
            }
            .listStyle(.sidebar)
            .navigationSplitViewColumnWidth(min: 175, ideal: 196, max: 230)
        } detail: {
            ZStack(alignment: .bottomTrailing) {
                StudioPalette.sheet
                    .ignoresSafeArea()

                CornerBayerBlobView()
                    .ignoresSafeArea()

                VStack(spacing: 0) {
                    if let banner = engine.statusBanner {
                        statusStrip(message: banner, isError: engine.statusIsError)
                        HairlineDivider()
                    }

                    Group {
                        switch engine.selectedSection {
                        case .overview:
                            OverviewSheet()
                        case .mods:
                            ModsSheet()
                        case .settings:
                            ModSettingsSheet()
                        case .windowsFriend:
                            WindowsFriendSheet()
                        }
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                }
            }
            .overlay {
                if engine.isDragTargeted {
                    RoundedRectangle(cornerRadius: 0)
                        .fill(Color.accentColor.opacity(0.08))
                        .overlay(
                            VStack(spacing: 8) {
                                Image(systemName: "arrow.down.doc")
                                    .font(.system(size: 28, weight: .medium))
                                    .foregroundStyle(StudioPalette.ink)
                                    .symbolEffect(.bounce, value: engine.isDragTargeted)
                                Text("Drop Thunderstore .zip to install into BepInEx/plugins")
                                    .font(StudioFonts.bodyMedium(13))
                                    .foregroundStyle(StudioPalette.ink)
                            }
                            .padding(.horizontal, 22)
                            .padding(.vertical, 14)
                            .background(StudioPalette.sheet.opacity(0.94), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                            .overlay(
                                RoundedRectangle(cornerRadius: 10, style: .continuous)
                                    .strokeBorder(StudioPalette.hairline, lineWidth: 1)
                            )
                        )
                        .allowsHitTesting(false)
                }
            }
            .dropDestination(for: URL.self) { urls, _ in
                let zips = urls.filter { $0.pathExtension.lowercased() == "zip" }
                guard !zips.isEmpty else { return false }
                for url in zips {
                    engine.importThunderstoreZip(url: url)
                }
                engine.selectedSection = .mods
                return true
            } isTargeted: { targeted in
                withAnimation(.snappy(duration: 0.2)) {
                    engine.isDragTargeted = targeted
                }
            }
            .inspector(isPresented: $engine.inspectorPresented) {
                InspectorSheet()
                    .inspectorColumnWidth(min: 260, ideal: 292, max: 340)
            }
        }
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                Button {
                    engine.checkForUpdates()
                } label: {
                    Label("Check for Updates", systemImage: "arrow.down.circle")
                }
                .disabled(engine.updateState == .checking || engine.updateState == .downloading)
                .help("Check GitHub Releases for a newer version of ROUNDS Mac Patcher & mods")

                Button {
                    engine.refreshInspection()
                } label: {
                    Label("Refresh", systemImage: "arrow.clockwise")
                }
                .help("Re-scan ROUNDS.app and BepInEx status (⌘R)")

                Button {
                    engine.launchViaSteam()
                } label: {
                    Label("Launch via Steam", systemImage: "play.fill")
                }
                .disabled(engine.inspection.health == .missing)
                .help("Launch ROUNDS through Steam so Steam Overlay and invites work (⌘L)")

                Button {
                    engine.inspectorPresented.toggle()
                } label: {
                    Label("Inspector", systemImage: "sidebar.right")
                }
                .help("Toggle Inspector (⌥⌘I)")
            }
        }
    }

    private func statusStrip(message: String, isError: Bool) -> some View {
        HStack(spacing: 8) {
            Circle()
                .fill(isError ? StudioPalette.danger : StudioPalette.good)
                .frame(width: 6, height: 6)
            Text(message)
                .font(StudioFonts.body(12))
                .foregroundStyle(StudioPalette.ink)
                .lineLimit(2)
            Spacer()
            Button {
                engine.statusBanner = nil
            } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundStyle(StudioPalette.mutedInk)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Dismiss status message")
        }
        .padding(.horizontal, 24)
        .padding(.vertical, 9)
        .background(isError ? StudioPalette.danger.opacity(0.08) : StudioPalette.insetWell.opacity(0.55))
    }
}

// MARK: - Overview Sheet

private struct OverviewSheet: View {
    @Environment(PatcherEngine.self) private var engine

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                // Header row with primary actions pinned cleanly top-right
                HStack(alignment: .firstTextBaseline, spacing: 16) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("ROUNDS Mac Studio")
                            .font(StudioFonts.display(26))
                            .tracking(-1.4)
                            .foregroundStyle(StudioPalette.ink)

                        Text("Native macOS 1.1.2 BepInEx patcher, Unlimited Continue, and Metal optimization suite.")
                            .font(StudioFonts.body(13))
                            .foregroundStyle(StudioPalette.mutedInk)
                    }

                    Spacer()

                    HStack(spacing: 8) {
                        if engine.inspection.health == .patched || engine.inspection.health == .partial {
                            Button("Restore Vanilla") {
                                engine.unpatchGame()
                            }
                            .buttonStyle(SecondaryStudioButtonStyle())
                            .disabled(engine.isBusy)
                        }

                        Button {
                            engine.patchGame()
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: engine.inspection.health == .patched ? "arrow.triangle.2.circlepath" : "bolt.fill")
                                Text(engine.inspection.health == .patched ? "Update Patch" : "Patch ROUNDS")
                            }
                        }
                        .buttonStyle(DitheredPrimaryButtonStyle())
                        .disabled(engine.inspection.health == .missing || engine.isBusy)
                    }
                }
                .padding(.horizontal, 28)
                .padding(.top, 24)
                .padding(.bottom, 20)

                if case let .available(version, notes, _, pageURL) = engine.updateState {
                    HairlineDivider()
                    HStack(alignment: .center, spacing: 14) {
                        Image(systemName: "sparkles")
                            .font(.system(size: 16, weight: .semibold))
                            .foregroundStyle(StudioPalette.warn)
                        VStack(alignment: .leading, spacing: 3) {
                            Text("Update v\(version) Available")
                                .font(StudioFonts.bodySemibold(13))
                                .foregroundStyle(StudioPalette.ink)
                            Text(notes.isEmpty ? "A newer release of ROUNDS Mac Patcher & mods is available. Existing BepInEx .cfg settings are preserved." : notes.components(separatedBy: .newlines).first ?? "")
                                .font(StudioFonts.body(11.5))
                                .foregroundStyle(StudioPalette.mutedInk)
                                .lineLimit(2)
                        }
                        Spacer()
                        Button("Release Notes") {
                            NSWorkspace.shared.open(pageURL)
                        }
                        .buttonStyle(SecondaryStudioButtonStyle())
                        Button("Download & Update") {
                            engine.downloadAndApplyUpdate()
                        }
                        .buttonStyle(DitheredPrimaryButtonStyle())
                    }
                    .padding(.horizontal, 28)
                    .padding(.vertical, 12)
                    .background(StudioPalette.warn.opacity(0.08))
                } else if engine.updateState == .checking || engine.updateState == .downloading {
                    HairlineDivider()
                    HStack(spacing: 10) {
                        ProgressView()
                            .controlSize(.small)
                        Text(engine.updateState == .checking ? "Checking GitHub for updates..." : "Downloading update...")
                            .font(StudioFonts.body(12))
                            .foregroundStyle(StudioPalette.mutedInk)
                        Spacer()
                    }
                    .padding(.horizontal, 28)
                    .padding(.vertical, 10)
                    .background(StudioPalette.insetWell.opacity(0.45))
                }

                HairlineDivider()

                // Key status telemetry strip (numericText transitions, zero card boxes)
                HStack(spacing: 0) {
                    metricColumn(
                        label: "Status",
                        value: engine.inspection.health.label,
                        tint: healthColor(engine.inspection.health)
                    )
                    verticalHairline
                    metricColumn(
                        label: "Active Plugins",
                        value: "\(engine.installedMods.filter(\.isEnabled).count)",
                        tint: StudioPalette.ink
                    )
                    verticalHairline
                    metricColumn(
                        label: "Continue Step",
                        value: "+\(engine.settings.extraRoundsPerContinue) rounds",
                        tint: StudioPalette.ink
                    )
                    verticalHairline
                    metricColumn(
                        label: "Metal Cap",
                        value: engine.settings.targetFPS == 0 ? "Uncapped" : "\(engine.settings.targetFPS) FPS",
                        tint: StudioPalette.ink
                    )
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 16)

                HairlineDivider()

                // Game Target section
                VStack(alignment: .leading, spacing: 12) {
                    HStack {
                        Text("Game Bundle")
                            .font(StudioFonts.section(15))
                            .tracking(-0.5)
                            .foregroundStyle(StudioPalette.ink)
                        Spacer()
                        Button("Choose ROUNDS.app…") {
                            engine.chooseGameBundle()
                        }
                        .buttonStyle(SecondaryStudioButtonStyle())
                    }

                    HStack(spacing: 10) {
                        Image(systemName: engine.inspection.health == .missing ? "exclamationmark.triangle" : "app.badge.checkmark")
                            .foregroundStyle(engine.inspection.health == .missing ? StudioPalette.warn : StudioPalette.good)
                        Text(engine.inspection.appURL?.path ?? "No ROUNDS.app selected")
                            .font(StudioFonts.mono(11.5))
                            .foregroundStyle(StudioPalette.ink)
                            .textSelection(.enabled)
                            .lineLimit(2)
                        Spacer()
                    }
                    .padding(.vertical, 8)
                    .padding(.horizontal, 12)
                    .background(StudioPalette.insetWell.opacity(0.55), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)

                HairlineDivider()

                // Steam Overlay & Invites Setup (Critical for Mac <-> Windows invites!)
                VStack(alignment: .leading, spacing: 12) {
                    HStack(alignment: .firstTextBaseline) {
                        Text("Steam Launch Option (Enables Steam Invites)")
                            .font(StudioFonts.section(15))
                            .tracking(-0.5)
                            .foregroundStyle(StudioPalette.ink)
                        Spacer()
                        Button {
                            engine.copySteamLaunchOption()
                        } label: {
                            Label("Copy Option", systemImage: "doc.on.doc")
                        }
                        .buttonStyle(SecondaryStudioButtonStyle())
                        .disabled(engine.inspection.steamLaunchOption.isEmpty)
                    }

                    Text("Paste this into Steam → ROUNDS → Properties → General → Launch Options so Steam injects its Overlay alongside BepInEx. Both Invite Friend and Room Codes work with Windows 1.1.2.")
                        .font(StudioFonts.body(12.5))
                        .foregroundStyle(StudioPalette.mutedInk)
                        .fixedSize(horizontal: false, vertical: true)

                    Text(engine.inspection.steamLaunchOption.isEmpty ? "Select ROUNDS.app first" : engine.inspection.steamLaunchOption)
                        .font(StudioFonts.mono(11.5))
                        .foregroundStyle(StudioPalette.ink)
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.vertical, 9)
                        .padding(.horizontal, 12)
                        .background(StudioPalette.insetWell.opacity(0.55), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)

                HairlineDivider()

                // What gets patched summary
                VStack(alignment: .leading, spacing: 10) {
                    Text("Included in Patch")
                        .font(StudioFonts.section(15))
                        .tracking(-0.5)
                        .foregroundStyle(StudioPalette.ink)

                    featureRow(
                        symbol: "infinity",
                        title: "Unlimited Continue (Mac + Windows 1.1.2)",
                        detail: "Extends rounds infinitely while keeping every stacked card. Guards RoundCounter & CardBar against overflow past 5, 15, or 50+ rounds using native Unity 2022 UI."
                    )
                    featureRow(
                        symbol: "speedometer",
                        title: "macOS Metal & Stacked-Card Performance Fixes",
                        detail: "Replaces non-Metal ARGB1555 lightmaps, fixes bullet-hit Material leaks, fixes slow-mo UI particle storms, caps dynamic lights, disables Metal Display Link freezes, and caps FPS."
                    )
                    featureRow(
                        symbol: "shippingbox",
                        title: "Thunderstore Drag-and-Drop + Shader Fallback",
                        detail: "Drop any Thunderstore .zip anywhere on this window to install into BepInEx/plugins with automatic Metal shader fallback for incompatible DX11 assets."
                    )
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)
            }
            .padding(.bottom, 40)
        }
    }

    private var verticalHairline: some View {
        Rectangle()
            .fill(StudioPalette.hairline)
            .frame(width: 1, height: 34)
            .padding(.horizontal, 18)
    }

    private func metricColumn(label: String, value: String, tint: Color) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(label)
                .font(StudioFonts.tag(10.5))
                .foregroundStyle(StudioPalette.mutedInk)
            Text(value)
                .font(StudioFonts.bodySemibold(14))
                .monospacedDigit()
                .contentTransition(.numericText())
                .foregroundStyle(tint)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func featureRow(symbol: String, title: String, detail: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(StudioPalette.mutedInk)
                .frame(width: 20, alignment: .center)
                .padding(.top, 2)
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(StudioFonts.bodySemibold(13))
                    .foregroundStyle(StudioPalette.ink)
                Text(detail)
                    .font(StudioFonts.body(12))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(.vertical, 4)
    }

    private func healthColor(_ health: PatchHealth) -> Color {
        switch health {
        case .patched: return StudioPalette.good
        case .vanilla: return StudioPalette.ink
        case .partial: return StudioPalette.warn
        case .missing: return StudioPalette.danger
        }
    }
}

// MARK: - Mods Sheet (Drag-and-Drop Thunderstore Support)

private struct ModsSheet: View {
    @Environment(PatcherEngine.self) private var engine

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .firstTextBaseline) {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Installed Plugins")
                        .font(StudioFonts.display(24))
                        .tracking(-1.2)
                        .foregroundStyle(StudioPalette.ink)
                    Text("Drag and drop any Thunderstore .zip onto this window to install into BepInEx/plugins.")
                        .font(StudioFonts.body(12.5))
                        .foregroundStyle(StudioPalette.mutedInk)
                }

                Spacer()

                Button {
                    engine.openImportModPanel()
                } label: {
                    Label("Import .zip…", systemImage: "plus")
                }
                .buttonStyle(DitheredPrimaryButtonStyle())
                .disabled(engine.inspection.health == .missing)
            }
            .padding(.horizontal, 28)
            .padding(.top, 24)
            .padding(.bottom, 18)

            HairlineDivider()

            if engine.installedMods.isEmpty && engine.inspection.health != .patched {
                VStack(spacing: 10) {
                    Image(systemName: "puzzlepiece.extension")
                        .font(.system(size: 28, weight: .light))
                        .foregroundStyle(StudioPalette.mutedInk)
                    Text("No BepInEx plugins installed yet")
                        .font(StudioFonts.bodySemibold(14))
                        .foregroundStyle(StudioPalette.ink)
                    Text("Click Patch ROUNDS in Overview to install Unlimited Continue and macOS Fixes, or drop a Thunderstore .zip here.")
                        .font(StudioFonts.body(12.5))
                        .foregroundStyle(StudioPalette.mutedInk)
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: 400)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(engine.installedMods.filter {
                            let base = $0.fileURL.deletingPathExtension().lastPathComponent
                            let name = $0.fileURL.lastPathComponent
                            return base != "RoundsNeuralBot" && name != "RoundsNeuralBot.dll.disabled"
                                && base != "RoundsScriptedBot" && name != "RoundsScriptedBot.dll.disabled"
                                && base != "RoundsTraceRecorder" && name != "RoundsTraceRecorder.dll.disabled"
                        }) { mod in
                            modRow(mod)
                            HairlineDivider()
                        }

                        optionalNeuralBotRow()
                        HairlineDivider()

                        optionalScriptedBotRow()
                        HairlineDivider()

                        optionalTraceRecorderRow()
                        HairlineDivider()
                    }
                    .padding(.bottom, 40)
                }
            }
        }
    }

    private func optionalNeuralBotRow() -> some View {
        let isInstalled = engine.installedMods.contains {
            $0.fileURL.lastPathComponent == "RoundsNeuralBot.dll" && $0.isEnabled
        }
        return HStack(alignment: .top, spacing: 14) {
            Toggle("", isOn: Binding(
                get: { isInstalled || engine.settings.installNeuralBot },
                set: { newVal in
                    engine.setNeuralBotEnabled(newVal)
                }
            ))
            .toggleStyle(.switch)
            .labelsHidden()
            .controlSize(.small)
            .disabled(engine.inspection.health == .missing)
            .padding(.top, 2)

            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 8) {
                    Text("RoundsNeuralBot")
                        .font(StudioFonts.bodySemibold(13.5))
                        .foregroundStyle((isInstalled || engine.settings.installNeuralBot) ? StudioPalette.ink : StudioPalette.mutedInk)

                    Text("ALPHA")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.good)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(StudioPalette.good.opacity(0.12), in: RoundedRectangle(cornerRadius: 4, style: .continuous))

                    Text("CONFLICTS WITH SCRIPTED BOT")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.warn)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(StudioPalette.warn.opacity(0.12), in: RoundedRectangle(cornerRadius: 4, style: .continuous))

                    Text("OPTIONAL")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.mutedInk)
                }

                Text("Local 1v1 human-like PPO v2 AI bot with smart synergy card drafting. Press F8 in-game to toggle, adjust reaction time, or pull the latest trained weights. Enabling automatically disables RoundsScriptedBot. Disabled in online rooms.")
                    .font(StudioFonts.body(12))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Spacer()
        }
        .padding(.horizontal, 28)
        .padding(.vertical, 14)
    }

    private func optionalScriptedBotRow() -> some View {
        let isInstalled = engine.installedMods.contains {
            $0.fileURL.lastPathComponent == "RoundsScriptedBot.dll" && $0.isEnabled
        }
        return HStack(alignment: .top, spacing: 14) {
            Toggle("", isOn: Binding(
                get: { isInstalled || engine.settings.installScriptedBot },
                set: { newVal in
                    engine.setScriptedBotEnabled(newVal)
                }
            ))
            .toggleStyle(.switch)
            .labelsHidden()
            .controlSize(.small)
            .disabled(engine.inspection.health == .missing)
            .padding(.top, 2)

            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 8) {
                    Text("RoundsScriptedBot")
                        .font(StudioFonts.bodySemibold(13.5))
                        .foregroundStyle((isInstalled || engine.settings.installScriptedBot) ? StudioPalette.ink : StudioPalette.mutedInk)

                    Text("ALPHA")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.good)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(StudioPalette.good.opacity(0.12), in: RoundedRectangle(cornerRadius: 4, style: .continuous))

                    Text("CONFLICTS WITH NEURAL BOT")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.warn)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(StudioPalette.warn.opacity(0.12), in: RoundedRectangle(cornerRadius: 4, style: .continuous))

                    Text("OPTIONAL")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.mutedInk)
                }

                Text("Local 1v1 human-like, card-aware scripted bot with 4 cheat-free difficulty tiers (Novice–Ace), 5 behavioral archetypes, and smart synergy card drafting. Press F8 in-game to configure. Enabling automatically disables RoundsNeuralBot. Disabled in online rooms.")
                    .font(StudioFonts.body(12))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Spacer()
        }
        .padding(.horizontal, 28)
        .padding(.vertical, 14)
    }

    private func optionalTraceRecorderRow() -> some View {
        let isInstalled = engine.installedMods.contains {
            $0.fileURL.lastPathComponent == "RoundsTraceRecorder.dll" && $0.isEnabled
        }
        return HStack(alignment: .top, spacing: 14) {
            Toggle("", isOn: Binding(
                get: { isInstalled || engine.settings.installTraceRecorder },
                set: { newVal in
                    engine.settings.installTraceRecorder = newVal
                    engine.applySettingsNow()
                }
            ))
            .toggleStyle(.switch)
            .labelsHidden()
            .controlSize(.small)
            .disabled(engine.inspection.health == .missing)
            .padding(.top, 2)

            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 8) {
                    Text("RoundsTraceRecorder")
                        .font(StudioFonts.bodySemibold(13.5))
                        .foregroundStyle((isInstalled || engine.settings.installTraceRecorder) ? StudioPalette.ink : StudioPalette.mutedInk)

                    Text("ALPHA")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.good)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(StudioPalette.good.opacity(0.12), in: RoundedRectangle(cornerRadius: 4, style: .continuous))

                    Text("OPTIONAL")
                        .font(StudioFonts.tag(10))
                        .foregroundStyle(StudioPalette.mutedInk)
                }

                Text("Zero-overhead 60 Hz Golden Trace recorder for measuring simulator accuracy. Press F9 in-game to toggle recording; flushes JSONL asynchronously on a background thread at round end.")
                    .font(StudioFonts.body(12))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Spacer()
        }
        .padding(.horizontal, 28)
        .padding(.vertical, 14)
    }

    private func modRow(_ mod: InstalledMod) -> some View {
        HStack(alignment: .top, spacing: 14) {
            Toggle("", isOn: Binding(
                get: { mod.isEnabled },
                set: { _ in engine.toggleMod(mod) }
            ))
            .toggleStyle(.switch)
            .labelsHidden()
            .controlSize(.small)
            .padding(.top, 2)

            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 8) {
                    Text(mod.name)
                        .font(StudioFonts.bodySemibold(13.5))
                        .foregroundStyle(mod.isEnabled ? StudioPalette.ink : StudioPalette.mutedInk)

                    Text("v\(mod.version)")
                        .font(StudioFonts.tag(10.5))
                        .foregroundStyle(StudioPalette.mutedInk)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(StudioPalette.insetWell.opacity(0.7), in: RoundedRectangle(cornerRadius: 4, style: .continuous))

                    if mod.isBundledCore {
                        Text("CORE 1.1.2")
                            .font(StudioFonts.tag(10))
                            .foregroundStyle(StudioPalette.good)
                    }
                }

                Text(mod.description)
                    .font(StudioFonts.body(12))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)

                if let warning = mod.warningText {
                    HStack(spacing: 6) {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .font(.system(size: 11))
                        Text(warning)
                            .font(StudioFonts.body(11.5))
                    }
                    .foregroundStyle(StudioPalette.warn)
                    .padding(.top, 2)
                }
            }

            Spacer()

            if !mod.isBundledCore {
                Button(role: .destructive) {
                    engine.removeMod(mod)
                } label: {
                    Image(systemName: "trash")
                        .font(.system(size: 12))
                }
                .buttonStyle(.plain)
                .foregroundStyle(StudioPalette.mutedInk)
                .help("Remove mod")
            }
        }
        .padding(.horizontal, 28)
        .padding(.vertical, 14)
        .contextMenu {
            Button(mod.isEnabled ? "Disable" : "Enable") {
                engine.toggleMod(mod)
            }
            Button("Reveal in Finder") {
                NSWorkspace.shared.activateFileViewerSelecting([mod.fileURL])
            }
            if !mod.isBundledCore {
                Divider()
                Button("Remove Mod", role: .destructive) {
                    engine.removeMod(mod)
                }
            }
        }
    }
}

// MARK: - Mod Settings Sheet

private struct ModSettingsSheet: View {
    @Environment(PatcherEngine.self) private var engine

    var body: some View {
        @Bindable var engine = engine

        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                HStack(alignment: .firstTextBaseline) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("Mod Settings")
                            .font(StudioFonts.display(24))
                            .tracking(-1.2)
                            .foregroundStyle(StudioPalette.ink)
                        Text("Configure your 1v1 bot opponent, Unlimited Continue rules, trace recording, and display cap.")
                            .font(StudioFonts.body(12.5))
                            .foregroundStyle(StudioPalette.mutedInk)
                    }

                    Spacer()

                    Button("Save Config") {
                        engine.applySettingsNow()
                    }
                    .buttonStyle(DitheredPrimaryButtonStyle())
                    .disabled(engine.inspection.health == .missing)
                }
                .padding(.horizontal, 28)
                .padding(.top, 24)
                .padding(.bottom, 18)

                HairlineDivider()

                // 1v1 Bot Opponent Selector
                VStack(alignment: .leading, spacing: 14) {
                    Text("1v1 Bot Opponent (Local Versus)")
                        .font(StudioFonts.section(14.5))
                        .foregroundStyle(StudioPalette.ink)

                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Active Bot")
                                .font(StudioFonts.bodyMedium(13))
                            Text("Choose which AI plays as Player 2 in Local 1v1. Automatically disabled in online rooms.")
                                .font(StudioFonts.body(11.5))
                                .foregroundStyle(StudioPalette.mutedInk)
                        }
                        Spacer()
                        Picker("", selection: Binding(
                            get: { engine.activeBotMode },
                            set: { engine.setBotMode($0) }
                        )) {
                            ForEach(BotOpponentMode.allCases) { mode in
                                Text(mode.rawValue).tag(mode)
                            }
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()
                        .frame(width: 260)
                        .disabled(engine.inspection.health == .missing)
                    }

                    if engine.activeBotMode == .scripted {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Difficulty Tier")
                                    .font(StudioFonts.bodyMedium(13))
                                Text("Cheat-free human reaction speed, aim slew, and blocking skill.")
                                    .font(StudioFonts.body(11.5))
                                    .foregroundStyle(StudioPalette.mutedInk)
                            }
                            Spacer()
                            Picker("", selection: $engine.settings.scriptedBotDifficulty) {
                                Text("Novice (T0)").tag("T0Novice")
                                Text("Casual (T1)").tag("T1Casual")
                                Text("Skilled (T2)").tag("T2Skilled")
                                Text("Ace (T3)").tag("T3Ace")
                            }
                            .labelsHidden()
                            .frame(width: 175)
                            .onChange(of: engine.settings.scriptedBotDifficulty) { _, _ in engine.applySettingsNow() }
                        }

                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Playstyle Archetype")
                                    .font(StudioFonts.bodyMedium(13))
                                Text("Select a specific fighting style or Auto to rotate every match.")
                                    .font(StudioFonts.body(11.5))
                                    .foregroundStyle(StudioPalette.mutedInk)
                            }
                            Spacer()
                            Picker("", selection: $engine.settings.scriptedBotArchetype) {
                                Text("Auto (Rotate)").tag("Auto")
                                Text("Rusher").tag("Rusher")
                                Text("Cover Peeker").tag("CoverPeeker")
                                Text("Aerial Kiter").tag("AerialKiter")
                                Text("Bait Punisher").tag("BaitPunisher")
                                Text("Cautious Reloader").tag("CautiousReloader")
                            }
                            .labelsHidden()
                            .frame(width: 175)
                            .onChange(of: engine.settings.scriptedBotArchetype) { _, _ in engine.applySettingsNow() }
                        }

                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Card Drafting")
                                    .font(StudioFonts.bodyMedium(13))
                                Text("How the bot picks cards between rounds.")
                                    .font(StudioFonts.body(11.5))
                                    .foregroundStyle(StudioPalette.mutedInk)
                            }
                            Spacer()
                            Picker("", selection: $engine.settings.scriptedBotDraftMode) {
                                Text("Smart Synergy").tag("SmartSynergy")
                                Text("Random").tag("Random")
                            }
                            .labelsHidden()
                            .frame(width: 175)
                            .onChange(of: engine.settings.scriptedBotDraftMode) { _, _ in engine.applySettingsNow() }
                        }
                    } else if engine.activeBotMode == .neural {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Reaction Preset")
                                    .font(StudioFonts.bodyMedium(13))
                                Text("Human reaction-time cap for the PPO Neural Bot.")
                                    .font(StudioFonts.body(11.5))
                                    .foregroundStyle(StudioPalette.mutedInk)
                            }
                            Spacer()
                            Picker("", selection: $engine.settings.neuralBotDifficulty) {
                                Text("Casual (260ms)").tag("Casual")
                                Text("Competitive (200ms)").tag("Competitive")
                                Text("Sweaty (150ms)").tag("Sweaty")
                            }
                            .labelsHidden()
                            .frame(width: 175)
                            .onChange(of: engine.settings.neuralBotDifficulty) { _, _ in engine.applySettingsNow() }
                        }

                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Card Drafting")
                                    .font(StudioFonts.bodyMedium(13))
                                Text("How the bot picks cards between rounds.")
                                    .font(StudioFonts.body(11.5))
                                    .foregroundStyle(StudioPalette.mutedInk)
                            }
                            Spacer()
                            Picker("", selection: $engine.settings.neuralBotDraftMode) {
                                Text("Smart Synergy").tag("SmartSynergy")
                                Text("Random").tag("Random")
                            }
                            .labelsHidden()
                            .frame(width: 175)
                            .onChange(of: engine.settings.neuralBotDraftMode) { _, _ in engine.applySettingsNow() }
                        }
                    }
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)

                HairlineDivider()

                // Unlimited Continue section
                VStack(alignment: .leading, spacing: 12) {
                    Text("Unlimited Continue (Synced Mac + Windows)")
                        .font(StudioFonts.section(14.5))
                        .foregroundStyle(StudioPalette.ink)

                    settingToggle("Enable Infinite Continue", subtitle: "Host controls Initial Rounds & +Rounds per Continue for both players online.", isOn: $engine.settings.continueEnabled)
                    settingToggle("Offer Rematch When Declining Continue", subtitle: "Choosing No on Continue falls through to a synced Rematch? prompt (fresh cards) in both Online and Local play.", isOn: $engine.settings.offerRematchOnDecline)

                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Initial Rounds to Win")
                                .font(StudioFonts.bodyMedium(13))
                            Text("Rounds needed before the first Continue prompt (vanilla = 5).")
                                .font(StudioFonts.body(11.5))
                                .foregroundStyle(StudioPalette.mutedInk)
                        }
                        Spacer()
                        Stepper("\(engine.settings.initialRoundsToWin)", value: $engine.settings.initialRoundsToWin, in: 1...50)
                            .font(StudioFonts.mono(12.5))
                            .monospacedDigit()
                            .frame(width: 110, alignment: .trailing)
                    }

                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Extra Rounds per Continue")
                                .font(StudioFonts.bodyMedium(13))
                            Text("Rounds added each time both players choose Continue.")
                                .font(StudioFonts.body(11.5))
                                .foregroundStyle(StudioPalette.mutedInk)
                        }
                        Spacer()
                        Stepper("+\(engine.settings.extraRoundsPerContinue)", value: $engine.settings.extraRoundsPerContinue, in: 1...50)
                            .font(StudioFonts.mono(12.5))
                            .monospacedDigit()
                            .frame(width: 110, alignment: .trailing)
                    }

                    settingToggle(
                        "Fix Slot-1 Card Filter Bug",
                        subtitle: "Fixes vanilla skipping allowMultiple, blacklistedCategories, and lockGunToDefault on the 1st card slot. Synced from host.",
                        isOn: $engine.settings.fixFirstSlotCardFilter
                    )
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)

                HairlineDivider()

                // Trace Recorder section
                VStack(alignment: .leading, spacing: 12) {
                    Text("Trace Recorder")
                        .font(StudioFonts.section(14.5))
                        .foregroundStyle(StudioPalette.ink)

                    settingToggle("Record Matches Automatically", subtitle: "Starts 60 Hz Golden Trace recording on launch (press F9 in-game to pause/resume).", isOn: $engine.settings.traceAutoRecord)
                    settingToggle("Show REC Corner Badge", subtitle: "Displays a tiny ● REC badge in the top-right corner while recording.", isOn: $engine.settings.traceShowBadge)
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)

                HairlineDivider()

                // Display & macOS section (essential user-facing knobs only)
                VStack(alignment: .leading, spacing: 12) {
                    Text("Display & macOS")
                        .font(StudioFonts.section(14.5))
                        .foregroundStyle(StudioPalette.ink)

                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Frame Rate Cap")
                                .font(StudioFonts.bodyMedium(13))
                            Text("Prevents uncapped-FPS Metal input lag and MacBook heat throttling.")
                                .font(StudioFonts.body(11.5))
                                .foregroundStyle(StudioPalette.mutedInk)
                        }
                        Spacer()
                        Picker("", selection: $engine.settings.targetFPS) {
                            Text("60 FPS").tag(60)
                            Text("90 FPS").tag(90)
                            Text("120 FPS").tag(120)
                            Text("144 FPS").tag(144)
                            Text("Uncapped").tag(0)
                        }
                        .labelsHidden()
                        .frame(width: 120)
                    }

                    settingToggle("Disable Animated Background Art", subtitle: "Ultra-FPS mode for older Macs.", isOn: $engine.settings.disableBackgroundArt)
                    settingToggle("Force Rosetta 2 (x86_64)", subtitle: "Leave OFF for native Apple Silicon speed; enable only if a 3rd-party plugin requires x86_64.", isOn: $engine.settings.forceRosettaX64)
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)
            }
            .padding(.bottom, 40)
        }
    }

    private func settingToggle(_ title: String, subtitle: String, isOn: Binding<Bool>) -> some View {
        Toggle(isOn: isOn) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(StudioFonts.bodyMedium(13))
                    .foregroundStyle(StudioPalette.ink)
                Text(subtitle)
                    .font(StudioFonts.body(11.5))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .toggleStyle(.switch)
        .controlSize(.small)
    }
}

// MARK: - Windows Friend Installer Sheet

private struct WindowsFriendSheet: View {
    @Environment(PatcherEngine.self) private var engine

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                HStack(alignment: .firstTextBaseline) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("Windows Friend Installer")
                            .font(StudioFonts.display(24))
                            .tracking(-1.2)
                            .foregroundStyle(StudioPalette.ink)
                        Text("Export a 1-click Windows installer pre-configured to match your exact Continue settings.")
                            .font(StudioFonts.body(12.5))
                            .foregroundStyle(StudioPalette.mutedInk)
                    }

                    Spacer()

                    Button {
                        engine.exportWindowsInstaller()
                    } label: {
                        Label("Export Windows .zip…", systemImage: "square.and.arrow.up")
                    }
                    .buttonStyle(DitheredPrimaryButtonStyle())
                }
                .padding(.horizontal, 28)
                .padding(.top, 24)
                .padding(.bottom, 20)

                HairlineDivider()

                VStack(alignment: .leading, spacing: 14) {
                    Text("How Your Friend Installs (30 Seconds)")
                        .font(StudioFonts.section(15))
                        .foregroundStyle(StudioPalette.ink)

                    stepRow(num: "01", title: "Stay on Normal Steam ROUNDS (1.1.2)", detail: "Do NOT switch to old-rounds-for-mods. Both Mac and Windows run the default public 1.1.2 branch so Photon networking and Steam invites match natively.")
                    stepRow(num: "02", title: "Unzip & Double-Click Install-RoundsMod.bat", detail: "The Windows GUI installer auto-detects Steam's ROUNDS folder across all drives, installs BepInEx 5.4.23.6 + RoundsUnlimitedContinue.dll, and applies your matching rounds settings (\(engine.settings.initialRoundsToWin) initial, +\(engine.settings.extraRoundsPerContinue) per Continue).")
                    stepRow(num: "03", title: "Launch via Steam & Invite", detail: "Your friend clicks Launch via Steam and accepts your Steam Invite (or enters your Room Code). They can click Uninstall / Restore Vanilla in the same window at any time.")

                    HStack(spacing: 10) {
                        Button {
                            engine.copyDiscordFriendInstructions()
                        } label: {
                            Label("Copy Discord Instructions", systemImage: "doc.on.doc")
                        }
                        .buttonStyle(SecondaryStudioButtonStyle())
                    }
                    .padding(.top, 6)
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 22)
            }
        }
    }

    private func stepRow(num: String, title: String, detail: String) -> some View {
        HStack(alignment: .top, spacing: 14) {
            Text(num)
                .font(StudioFonts.tag(11))
                .foregroundStyle(StudioPalette.mutedInk)
                .frame(width: 24, alignment: .leading)
                .padding(.top, 2)
            VStack(alignment: .leading, spacing: 3) {
                Text(title)
                    .font(StudioFonts.bodySemibold(13.5))
                    .foregroundStyle(StudioPalette.ink)
                Text(detail)
                    .font(StudioFonts.body(12.5))
                    .foregroundStyle(StudioPalette.mutedInk)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

// MARK: - Single Unified Native Inspector

private struct InspectorSheet: View {
    @Environment(PatcherEngine.self) private var engine

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                VStack(alignment: .leading, spacing: 10) {
                    Text("Bundle Diagnostics")
                        .font(StudioFonts.section(13.5))
                        .foregroundStyle(StudioPalette.ink)

                    kvRow("Version", engine.inspection.bundleVersion)
                    kvRow("Unity", engine.inspection.unityVersion)
                    kvRow("Loader", engine.inspection.bepInExVersion)
                    kvRow("Arch", engine.inspection.architectureMode)
                    kvRow(
                        "Assembly-CSharp",
                        engine.inspection.isVanillaAssembly ? "Vanilla Verified" : (engine.inspection.health == .missing ? "—" : "Modified")
                    )

                    HStack(spacing: 8) {
                        Button("Reveal Folder") {
                            engine.revealGameFolder()
                        }
                        .buttonStyle(SecondaryStudioButtonStyle())
                        .disabled(engine.inspection.gameDirURL == nil)

                        Button("Open Log") {
                            engine.openLogFile()
                        }
                        .buttonStyle(SecondaryStudioButtonStyle())
                        .disabled(engine.inspection.gameDirURL == nil)
                    }
                    .padding(.top, 4)
                }
                .padding(16)

                HairlineDivider()

                VStack(alignment: .leading, spacing: 8) {
                    Text("BepInEx Log Tail")
                        .font(StudioFonts.section(13.5))
                        .foregroundStyle(StudioPalette.ink)

                    ScrollView([.vertical, .horizontal]) {
                        Text(engine.inspection.lastLogTail)
                            .font(StudioFonts.mono(10.5))
                            .foregroundStyle(StudioPalette.mutedInk)
                            .textSelection(.enabled)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .frame(height: 190)
                    .padding(10)
                    .background(StudioPalette.insetWell.opacity(0.6), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                }
                .padding(16)

                HairlineDivider()

                VStack(alignment: .leading, spacing: 8) {
                    Text("Activity")
                        .font(StudioFonts.section(13.5))
                        .foregroundStyle(StudioPalette.ink)

                    if engine.activities.isEmpty {
                        Text("Ready.")
                            .font(StudioFonts.body(12))
                            .foregroundStyle(StudioPalette.mutedInk)
                    } else {
                        ForEach(engine.activities.prefix(12)) { entry in
                            HStack(alignment: .top, spacing: 6) {
                                Text(entry.timestamp, format: .dateTime.hour().minute().second())
                                    .font(StudioFonts.mono(10))
                                    .foregroundStyle(StudioPalette.mutedInk)
                                Text(entry.message)
                                    .font(StudioFonts.body(11.5))
                                    .foregroundStyle(entry.isError ? StudioPalette.danger : StudioPalette.ink)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                        }
                    }
                }
                .padding(16)
            }
        }
        .background(StudioPalette.inspectorGround)
    }

    private func kvRow(_ key: String, _ value: String) -> some View {
        HStack(alignment: .firstTextBaseline) {
            Text(key)
                .font(StudioFonts.body(11.5))
                .foregroundStyle(StudioPalette.mutedInk)
            Spacer()
            Text(value)
                .font(StudioFonts.mono(11))
                .foregroundStyle(StudioPalette.ink)
                .multilineTextAlignment(.trailing)
        }
    }
}
