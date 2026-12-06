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

final class NoRedirect: NSObject, URLSessionTaskDelegate, Sendable {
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
        let start = clock.now
        var deadline = start + .seconds(45)
        var stage = "Проверка без токена"
        var lastIssue = stage
        while clock.now < deadline {
            try Task.checkCancellation()
            do {
                stage = "Проверка без токена"
                let (_, anonymous) = try await session.data(from: credentials.url)
                guard let response = anonymous as? HTTPURLResponse else {
                    throw BridgeFailure.probeDetails(stage + ": получен ответ без HTTP.")
                }
                guard response.statusCode == 401,
                      response.value(forHTTPHeaderField: "X-Arena-Bridge") == "mcp",
                      response.value(forHTTPHeaderField: "WWW-Authenticate")?.lowercased()
                        .hasPrefix("bearer") == true else {
                    throw BridgeFailure.probeDetails(stage + ": HTTP \(response.statusCode), ожидался ответ моста с Bearer.")
                }
                stage = "MCP ping с токеном"
                let id = UUID().uuidString
                var request = URLRequest(url: credentials.url)
                request.httpMethod = "POST"
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.setValue("application/json", forHTTPHeaderField: "Accept")
                request.setValue("Bearer " + credentials.token, forHTTPHeaderField: "Authorization")
                request.httpBody = try JSONSerialization.data(withJSONObject: [
                    "jsonrpc": "2.0", "id": id, "method": "ping"
                ])
                let (data, authorized) = try await session.data(for: request)
                guard let ping = authorized as? HTTPURLResponse else {
                    throw BridgeFailure.probeDetails(stage + ": получен ответ без HTTP.")
                }
                guard ping.statusCode == 200, ping.value(forHTTPHeaderField: "X-Arena-Bridge") == "mcp" else {
                    throw BridgeFailure.probeDetails(stage + ": HTTP \(ping.statusCode), ожидался JSON от моста.")
                }
                guard let payload = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
                      payload["jsonrpc"] as? String == "2.0", payload["id"] as? String == id,
                      payload["result"] is [String: Any], payload["error"] == nil else {
                    throw BridgeFailure.probeDetails(stage + ": получен некорректный ответ JSON-RPC.")
                }
                return
            } catch BridgeFailure.probeDetails(let reason) {
                lastIssue = reason
            } catch let error as URLError {
                try Task.checkCancellation()
                if error.code == .cannotFindHost || error.code == .dnsLookupFailed {
                    // A newly issued Quick Tunnel hostname can briefly return a negative DNS response.
                    deadline = start + .seconds(110)
                    lastIssue = "DNS пока не видит новый адрес Cloudflare. Подождите немного и запустите сеанс снова."
                } else {
                    lastIssue = stage + ": ошибка сети \(error.errorCode)."
                }
            } catch {
                try Task.checkCancellation()
                lastIssue = stage + ": не удалось обработать ответ."
            }
            try await Task.sleep(for: .seconds(1))
        }
        throw BridgeFailure.probeDetails(lastIssue)
    }
}
