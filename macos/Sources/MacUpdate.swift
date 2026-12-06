import Foundation

struct MacUpdate: Equatable {
    let version: String
    let preview: Bool
    let releaseURL: URL

    private struct Release: Decodable {
        let tag_name: String
        let draft: Bool
        let prerelease: Bool
        let assets: [Asset]
    }

    private struct Asset: Decodable {
        let name: String
        let state: String
    }

    private static let repository = "ChekovDanil/ArenaBridge"
    static let releasesURL = URL(string: "https://github.com/" + repository + "/releases?q=macos")!

    static func check(current: String) async throws -> MacUpdate? {
        let feed = URL(string: "https://api.github.com/repos/" + repository + "/releases?per_page=50")!
        var request = URLRequest(url: feed, timeoutInterval: 12)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("ArenaBridge/" + current, forHTTPHeaderField: "User-Agent")
        let (data, response) = try await URLSession.shared.data(for: request)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
        #if arch(arm64)
        let architecture = "arm64"
        #else
        let architecture = "x86_64"
        #endif
        return try newest(in: data, current: current, architecture: architecture)
    }

    static func newest(in data: Data, current: String, architecture: String) throws -> MacUpdate? {
        guard var newestVersion = components(current) else { throw URLError(.cannotParseResponse) }
        let releases = try JSONDecoder().decode([Release].self, from: data)
        let prefix = "macos-v"
        var newest: MacUpdate?
        for release in releases where !release.draft && release.tag_name.hasPrefix(prefix) {
            let version = String(release.tag_name.dropFirst(prefix.count))
            guard let candidate = components(version), newestVersion.lexicographicallyPrecedes(candidate),
                  release.assets.contains(where: {
                      $0.name == "Arena-Bridge-\(version)-macOS-\(architecture).zip" && $0.state == "uploaded"
                  }) else { continue }
            let url = URL(string: "https://github.com/" + repository + "/releases/tag/" + release.tag_name)!
            newest = MacUpdate(version: version, preview: release.prerelease, releaseURL: url)
            newestVersion = candidate
        }
        return newest
    }

    private static func components(_ value: String) -> [Int]? {
        let pieces = value.split(separator: ".", omittingEmptySubsequences: false)
        guard pieces.count == 3 else { return nil }
        let numbers = pieces.compactMap { part -> Int? in
            guard let number = Int(part), number >= 0, String(number) == part else { return nil }
            return number
        }
        return numbers.count == 3 ? numbers : nil
    }
}
