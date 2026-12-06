// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "RoundsMacPatcher",
    platforms: [
        .macOS(.v14)
    ],
    products: [
        .executable(name: "RoundsMacPatcher", targets: ["RoundsMacPatcher"])
    ],
    targets: [
        .executableTarget(
            name: "RoundsMacPatcher",
            path: "Sources/RoundsMacPatcher"
        )
    ]
)
