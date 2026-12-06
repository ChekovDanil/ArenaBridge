import Foundation
import XCTest
@testable import ArenaBridge

final class MacUpdateTests: XCTestCase {
    func testSelectsNewestPublishedMacReleaseWithMatchingAsset() throws {
        let feed = try JSONSerialization.data(withJSONObject: [
            release("windows-v9.0.0", "Arena-Bridge-9.0.0-Setup-x64.msi"),
            release("macos-v0.1.5", "Arena-Bridge-0.1.5-macOS-x86_64.zip"),
            release("macos-v0.1.8", "Arena-Bridge-0.1.8-macOS-arm64.zip", draft: true),
            release("macos-v0.1.12", "Arena-Bridge-0.1.12-macOS-arm64.zip", preview: true),
            release("macos-v0.1.11", "Arena-Bridge-0.1.11-macOS-arm64.zip")
        ])
        let apple = try XCTUnwrap(MacUpdate.newest(in: feed, current: "0.1.3", architecture: "arm64"))
        XCTAssertEqual(apple.version, "0.1.12")
        XCTAssertTrue(apple.preview)
        XCTAssertEqual(apple.releaseURL.absoluteString, "https://github.com/ChekovDanil/ArenaBridge/releases/tag/macos-v0.1.12")
        XCTAssertEqual(try MacUpdate.newest(in: feed, current: "0.1.3", architecture: "x86_64")?.version, "0.1.5")
        XCTAssertNil(try MacUpdate.newest(in: feed, current: "0.1.12", architecture: "arm64"))
    }

    private func release(_ tag: String, _ asset: String, draft: Bool = false, preview: Bool = false) -> [String: Any] {
        ["tag_name": tag, "draft": draft, "prerelease": preview, "assets": [["name": asset, "state": "uploaded"]]]
    }
}
