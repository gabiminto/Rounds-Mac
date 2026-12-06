import AppKit
import SwiftUI

enum StudioPalette {
    static let sheet = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0x101214)
            : NSColor(hex: 0xFAF7F0)
    })

    static let inspectorGround = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0x16191D)
            : NSColor(hex: 0xF2EDE4)
    })

    static let insetWell = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0x232830)
            : NSColor(hex: 0xE8E2D5)
    })

    static let ink = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0xECE7DC)
            : NSColor(hex: 0x16181A)
    })

    static let mutedInk = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0x9A9892)
            : NSColor(hex: 0x646669)
    })

    static let primaryFill = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0xECE7DC)
            : NSColor(hex: 0x16181A)
    })

    static let primaryLabel = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0x101214)
            : NSColor(hex: 0xFAF7F0)
    })

    static let hairline = ink.opacity(0.09)
    static let good = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0x5CC98A)
            : NSColor(hex: 0x1A7F4B)
    })
    static let warn = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0xE5B55C)
            : NSColor(hex: 0xA66308)
    })
    static let danger = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(hex: 0xE57373)
            : NSColor(hex: 0xB83232)
    })
}

extension NSColor {
    convenience init(hex: UInt32, alpha: CGFloat = 1.0) {
        let r = CGFloat((hex >> 16) & 0xFF) / 255.0
        let g = CGFloat((hex >> 8) & 0xFF) / 255.0
        let b = CGFloat(hex & 0xFF) / 255.0
        self.init(srgbRed: r, green: g, blue: b, alpha: alpha)
    }
}

enum StudioFonts {
    private static func resolved(_ candidates: [String], size: CGFloat, fallbackWeight: Font.Weight, design: Font.Design = .default) -> Font {
        for name in candidates {
            if NSFont(name: name, size: size) != nil {
                return .custom(name, size: size)
            }
        }
        return .system(size: size, weight: fallbackWeight, design: design)
    }

    static func display(_ size: CGFloat) -> Font {
        resolved(["FunnelDisplay-SemiBold", "FunnelDisplay-Bold", "Funnel Display"], size: size, fallbackWeight: .semibold)
    }

    static func section(_ size: CGFloat) -> Font {
        resolved(["FunnelDisplay-Medium", "FunnelDisplay-SemiBold", "Inter-SemiBold"], size: size, fallbackWeight: .semibold)
    }

    static func body(_ size: CGFloat = 13) -> Font {
        resolved(["Inter-Regular", "Inter"], size: size, fallbackWeight: .regular)
    }

    static func bodyMedium(_ size: CGFloat = 13) -> Font {
        resolved(["Inter-Medium", "Inter"], size: size, fallbackWeight: .medium)
    }

    static func bodySemibold(_ size: CGFloat = 13) -> Font {
        resolved(["Inter-SemiBold", "Inter-Medium"], size: size, fallbackWeight: .semibold)
    }

    static func mono(_ size: CGFloat = 11.5) -> Font {
        resolved(["GeistMono-Regular", "Geist Mono"], size: size, fallbackWeight: .regular, design: .monospaced)
    }

    static func tag(_ size: CGFloat = 11) -> Font {
        resolved(["DepartureMono-Regular", "GeistMono-Medium"], size: size, fallbackWeight: .medium, design: .monospaced)
    }
}

struct HairlineDivider: View {
    var body: some View {
        Rectangle()
            .fill(StudioPalette.hairline)
            .frame(height: 1)
    }
}

/// Corner-anchored 4x4 ordered-Bayer dithertone anchored directly on the outer corner vertex (0.99w, 0.99h).
struct CornerBayerBlobView: View {
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var colorScheme

    private static let bayer4: [[Double]] = [
        [0, 8, 2, 10],
        [12, 4, 14, 6],
        [3, 11, 1, 9],
        [15, 7, 13, 5]
    ]

    var body: some View {
        if reduceMotion {
            blobCanvas(phase: 0)
        } else {
            TimelineView(.periodic(from: .now, by: 1.0 / 15.0)) { context in
                let t = context.date.timeIntervalSinceReferenceDate * 0.35
                blobCanvas(phase: t)
            }
        }
    }

    private func blobCanvas(phase: Double) -> some View {
        Canvas { ctx, size in
            guard size.width > 40, size.height > 40 else { return }
            let cell: Double = 2.0
            let regionW = min(size.width * 0.44, 340.0)
            let regionH = min(size.height * 0.40, 260.0)
            let startX = Int((size.width - regionW) / cell)
            let startY = Int((size.height - regionH) / cell)
            let endX = Int(ceil(size.width / cell))
            let endY = Int(ceil(size.height / cell))

            let dx = sin(phase) * 0.015
            let dy = cos(phase * 0.8) * 0.015

            // Primary lobe directly on literal outer corner (0.99w, 0.99h) + edge feathers.
            let cx0 = size.width * (0.99 + dx)
            let cy0 = size.height * (0.99 + dy)
            let cx1 = size.width * (0.76 + dx * 0.7)
            let cy1 = size.height * 0.99
            let cx2 = size.width * 0.99
            let cy2 = size.height * (0.74 + dy * 0.7)

            let rx0 = regionW * 0.56
            let ry0 = regionH * 0.56
            let rx1 = regionW * 0.46
            let ry1 = regionH * 0.32
            let rx2 = regionW * 0.32
            let ry2 = regionH * 0.46

            let dotColor = (colorScheme == .dark ? Color(nsColor: NSColor(hex: 0xECE7DC)) : Color(nsColor: NSColor(hex: 0x16181A))).opacity(0.145)
            var path = Path()

            for gy in startY...endY {
                let py = Double(gy) * cell
                let by = gy & 3
                for gx in startX...endX {
                    let px = Double(gx) * cell
                    let d0 = pow((px - cx0) / rx0, 2) + pow((py - cy0) / ry0, 2)
                    let d1 = pow((px - cx1) / rx1, 2) + pow((py - cy1) / ry1, 2)
                    let d2 = pow((px - cx2) / rx2, 2) + pow((py - cy2) / ry2, 2)
                    let field = exp(-d0 * 1.4) + 0.55 * exp(-d1 * 1.9) + 0.55 * exp(-d2 * 1.9)
                    let intensity = max(0.0, min(1.0, (field - 0.18) * 0.82))
                    if intensity <= 0.0 { continue }

                    let threshold = (Self.bayer4[by][gx & 3] + 0.5) / 16.0 + 0.03125
                    if intensity > threshold {
                        path.addRect(CGRect(x: px, y: py, width: cell, height: cell))
                    }
                }
            }
            ctx.fill(path, with: .color(dotColor))
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// Bone/Ink primary button with subtle bottom-edge 35% Bayer halftone fade.
struct DitheredPrimaryButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        DitheredPrimaryButtonBody(configuration: configuration)
    }

    private struct DitheredPrimaryButtonBody: View {
        let configuration: Configuration
        @Environment(\.isEnabled) private var isEnabled
        private var _isHovering = State(initialValue: false)
        private var isHovering: Bool { _isHovering.wrappedValue }

        private static let bayer4: [[Double]] = [
            [0, 8, 2, 10],
            [12, 4, 14, 6],
            [3, 11, 1, 9],
            [15, 7, 13, 5]
        ]

        var body: some View {
            configuration.label
                .font(StudioFonts.bodySemibold(12.5))
                .foregroundStyle(StudioPalette.primaryLabel)
                .padding(.horizontal, 14)
                .frame(height: 28)
                .background {
                    ZStack {
                        RoundedRectangle(cornerRadius: 7, style: .continuous)
                            .fill(StudioPalette.primaryFill.opacity(isEnabled ? (configuration.isPressed ? 0.85 : (isHovering ? 0.94 : 1.0)) : 0.4))

                        Canvas { ctx, size in
                            let cell: Double = 2.0
                            let bandTop = size.height * 0.65
                            let cols = Int(ceil(size.width / cell))
                            let rows = Int(ceil(size.height / cell))
                            let startRow = Int(floor(bandTop / cell))
                            var path = Path()
                            for r in startRow..<rows {
                                let py = Double(r) * cell
                                let progress = max(0.0, min(1.0, (py - bandTop) / max(1.0, size.height - bandTop)))
                                let strength = progress * (isHovering ? 0.24 : 0.36)
                                for c in 0..<cols {
                                    let t = (Self.bayer4[r & 3][c & 3] + 0.5) / 16.0
                                    if strength > t {
                                        path.addRect(CGRect(x: Double(c) * cell, y: py, width: cell, height: cell))
                                    }
                                }
                            }
                            ctx.fill(path, with: .color(StudioPalette.sheet.opacity(0.45)))
                        }
                        .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
                        .allowsHitTesting(false)
                    }
                }
                .scaleEffect(configuration.isPressed ? 0.985 : 1.0)
                .animation(.spring(duration: 0.18, bounce: 0.15), value: configuration.isPressed)
                .onHover { hovering in
                    _isHovering.wrappedValue = hovering
                }
        }
    }
}

struct SecondaryStudioButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        SecondaryStudioButtonBody(configuration: configuration)
    }

    private struct SecondaryStudioButtonBody: View {
        let configuration: Configuration
        @Environment(\.isEnabled) private var isEnabled
        private var _isHovering = State(initialValue: false)
        private var isHovering: Bool { _isHovering.wrappedValue }

        var body: some View {
            configuration.label
                .font(StudioFonts.bodyMedium(12.5))
                .foregroundStyle(StudioPalette.ink.opacity(isEnabled ? 1.0 : 0.45))
                .padding(.horizontal, 12)
                .frame(height: 28)
                .background(
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .fill(StudioPalette.insetWell.opacity(configuration.isPressed ? 0.95 : (isHovering ? 0.85 : 0.62)))
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .strokeBorder(StudioPalette.hairline, lineWidth: 1)
                )
                .onHover { _isHovering.wrappedValue = $0 }
        }
    }
}
