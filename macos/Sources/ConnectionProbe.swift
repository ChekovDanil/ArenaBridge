import Foundation

struct Credentials: Equatable {
    let url: URL
    let token: String

    init?(url: String?, token: String?) {
        guard let url, let endpoint = URL(string: url), endpoint.scheme == "https",
              let host = endpoint.host, host.range(of: #"\A[a-z0-9-]+\.trycloudflare\.com\z"#,
                  options: .regularExpression) != nil,
              endpoint.user == nil, endpoint.password == nil, endpoint.port == nil,
              endpoint.path == "/mcp", endpoint.query == nil, endpoint.fragment == nil,
              let token, token.range(of: #"\A[A-Za-z0-9_-]{32,128}\z"#,
                  options: .regularExpression) != nil else { return nil }
        self.url = endpoint
        self.token = token
    }
}

private final class NoRedirect: NSObject, URLSessionTaskDelegate, Sendable {
    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

enum ConnectionProbe {
    static func verify(_ credentials: Credentials) async throws {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 4
        config.timeoutIntervalForResource = 6
        let session = URLSession(configuration: config, delegate: NoRedirect(), delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        let clock = ContinuousClock()
        let deadline = clock.now + .seconds(45)
        while clock.now < deadline {
            try Task.checkCancellation()
            do {
                let id = UUID().uuidString
                var request = URLRequest(url: credentials.url)
                request.httpMethod = "POST"
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.setValue("application/json, text/event-stream", forHTTPHeaderField: "Accept")
                request.httpBody = try JSONSerialization.data(withJSONObject: [
                    "jsonrpc": "2.0", "id": id, "method": "ping"
                ])
                let (_, anonymous) = try await session.data(for: request)
                if let response = anonymous as? HTTPURLResponse, [401, 403].contains(response.statusCode) {
                    request.setValue("Bearer " + credentials.token, forHTTPHeaderField: "Authorization")
                    let (data, authorized) = try await session.data(for: request)
                    if let response = authorized as? HTTPURLResponse, response.statusCode == 200,
                       let payload = try JSONSerialization.jsonObject(with: data) as? [String: Any],
                       payload["jsonrpc"] as? String == "2.0", payload["id"] as? String == id,
                       payload["result"] is [String: Any], payload["error"] == nil {
                        return
                    }
                }
            } catch {
                try Task.checkCancellation()
            }
            try await Task.sleep(for: .seconds(1))
        }
        throw BridgeFailure.probeFailed
    }
}
