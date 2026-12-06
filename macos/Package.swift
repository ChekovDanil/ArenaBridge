// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "ArenaBridge",
    platforms: [.macOS("15.0")],
    products: [.executable(name: "ArenaBridge", targets: ["ArenaBridge"])],
    targets: [
        .executableTarget(name: "ArenaBridge", path: "Sources"),
        .testTarget(name: "ArenaBridgeTests", dependencies: ["ArenaBridge"], path: "Tests",
                    exclude: ["test_worker.py"])
    ]
)
