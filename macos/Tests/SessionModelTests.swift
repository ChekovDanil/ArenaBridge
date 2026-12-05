import XCTest
@testable import ArenaBridge

final class SessionModelTests: XCTestCase {
    private let endpoint = "https://arena-example.trycloudflare.com/mcp"
    private let token = String(repeating: "A", count: 43)

    @MainActor func testConnectionAndApprovalLifecycle() async throws {
        let worker = TestWorker()
        let model = SessionModel { _ in }
        model.start { worker }
        XCTAssertEqual(model.phase, .starting)
        worker.send(WorkerEvent(event: "connection", url: endpoint, token: token))
        try await wait { model.phase == .waiting }
        XCTAssertEqual(model.credentials?.token, token)
        worker.send(WorkerEvent(event: "client_ready"))
        try await wait { model.phase == .connected }
        worker.send(WorkerEvent(event: "approval", id: "request-1", title: "Test", detail: "Fixture"))
        try await wait { model.approval != nil }
        model.answer("old-id", allowed: true)
        XCTAssertTrue(worker.answers.isEmpty)
        model.answer("request-1", allowed: false)
        XCTAssertEqual(worker.answers.first?.id, "request-1")
        XCTAssertEqual(worker.answers.first?.allowed, false)
        model.stop()
        XCTAssertEqual(model.phase, .idle)
        XCTAssertNil(model.credentials)
        XCTAssertNil(model.approval)
        XCTAssertTrue(worker.stopped)
    }

    @MainActor func testStopDuringProbeAndRestartDoNotRestoreOldCredentials() async throws {
        let first = TestWorker()
        let second = TestWorker()
        let model = SessionModel { _ in try await Task.sleep(for: .seconds(30)) }
        model.start { first }
        first.send(WorkerEvent(event: "connection", url: endpoint, token: token))
        try await wait { model.phase == .verifying }
        model.stop()
        model.start { second }
        await Task.yield()
        XCTAssertEqual(model.phase, .starting)
        XCTAssertNil(model.credentials)
        XCTAssertTrue(first.stopped)
        XCTAssertFalse(second.stopped)
        model.stop()
    }

    @MainActor func testFailedVerificationDoesNotExposeCredentials() async throws {
        let worker = TestWorker()
        let model = SessionModel { _ in throw BridgeFailure.probeFailed }
        model.start { worker }
        worker.send(WorkerEvent(event: "connection", url: endpoint, token: token))
        try await wait { model.phase == .failed(BridgeFailure.probeFailed.localizedDescription) }
        XCTAssertNil(model.credentials)
        XCTAssertTrue(worker.stopped)
    }

    @MainActor func testUnexpectedWorkerExitClearsConnection() async throws {
        let worker = TestWorker()
        let model = SessionModel { _ in }
        model.start { worker }
        worker.send(WorkerEvent(event: "connection", url: endpoint, token: token))
        try await wait { model.phase == .waiting }
        worker.finish()
        try await wait { model.phase == .failed(BridgeFailure.ended.localizedDescription) }
        XCTAssertNil(model.credentials)
    }

    @MainActor func testDisconnectClearsCredentialsAndAllowsRetry() async throws {
        let worker = TestWorker()
        let retry = TestWorker()
        let model = SessionModel { _ in }
        model.start { worker }
        worker.send(WorkerEvent(event: "connection", url: endpoint, token: token))
        try await wait { model.phase == .waiting }
        worker.send(WorkerEvent(event: "tunnel_disconnected"))
        try await wait { model.phase == .failed(BridgeFailure.probeFailed.localizedDescription) }
        XCTAssertNil(model.credentials)
        XCTAssertTrue(worker.stopped)
        model.start { retry }
        XCTAssertEqual(model.phase, .starting)
        model.stop()
    }

    @MainActor func testMissingComponentCannotLeaveAPartialSession() {
        let model = SessionModel { _ in }
        let missing = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        model.start { try PythonWorker(python: missing, cloudflared: missing, workspace: missing, resources: missing) }
        XCTAssertEqual(model.phase, .failed(BridgeFailure.missingComponents.localizedDescription))
        XCTAssertNil(model.credentials)
    }

    @MainActor func testLiveCloudflareSession() async throws {
        let env = ProcessInfo.processInfo.environment
        guard let python = env["ARENA_CI_PYTHON"], let cloudflared = env["ARENA_CI_CLOUDFLARED"],
              let resources = env["ARENA_CI_RESOURCES"] else {
            throw XCTSkip("Runs in the dedicated Cloudflare CI step")
        }
        let workspace = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: workspace, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: workspace) }
        try "Arena Bridge integration test".write(to: workspace.appendingPathComponent("fixture.txt"),
                                                  atomically: true, encoding: .utf8)

        let worker = try PythonWorker(python: URL(fileURLWithPath: python),
            cloudflared: URL(fileURLWithPath: cloudflared), workspace: workspace,
            resources: URL(fileURLWithPath: resources)) { event in
                switch event.event {
                case "connection", "client_ready", "tunnel_registered", "tunnel_disconnected":
                    print("Cloudflare fixture event: \(event.event)")
                case "error", "log":
                    guard let message = event.message,
                          event.event == "error" || message.hasPrefix("Cloudflare · ") else { return }
                    let redacted = message
                        .replacingOccurrences(of: #"https?://\S+"#, with: "[URL]", options: .regularExpression)
                        .replacingOccurrences(of: #"[A-Za-z0-9_-]{32,}"#, with: "[value]", options: .regularExpression)
                    print("Cloudflare fixture: \(redacted.prefix(400))")
                default: break
                }
            }
        defer { worker.stop() }
        let model = SessionModel()
        defer { model.stop() }
        model.start { worker }
        try await wait(seconds: 140) {
            model.phase == .waiting || !model.phase.running
        }
        guard let credentials = model.credentials else {
            XCTFail("No verified connection was published: \(model.phase)")
            return
        }
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForResource = 10
        let client = URLSession(configuration: config, delegate: NoRedirect(), delegateQueue: nil)
        defer { client.invalidateAndCancel() }
        let initialization = try await request(client, credentials, method: "initialize", params: [:])
        XCTAssertEqual((initialization["serverInfo"] as? [String: String])?["name"], "Arena Bridge")
        try await wait(seconds: 5) { model.phase == .connected }
        let listing = try await request(client, credentials, method: "tools/call",
            params: ["name": "pc_list_workspace", "arguments": [:]])
        XCTAssertNotEqual(listing["isError"] as? Bool, true)
        XCTAssertTrue((listing["content"] as? [[String: String]])?.first?["text"]?.contains("fixture.txt") == true)
        model.stop()
        XCTAssertNil(model.credentials)
        try await wait(seconds: 12) { !worker.isRunning }
    }

    private func request(_ client: URLSession, _ credentials: Credentials, method: String,
                         params: [String: Any]) async throws -> [String: Any] {
        let id = UUID().uuidString
        var request = URLRequest(url: credentials.url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.setValue("Bearer " + credentials.token, forHTTPHeaderField: "Authorization")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "jsonrpc": "2.0", "id": id, "method": method, "params": params
        ])
        let (data, response) = try await client.data(for: request)
        XCTAssertEqual((response as? HTTPURLResponse)?.statusCode, 200)
        let payload = try XCTUnwrap(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        XCTAssertEqual(payload["id"] as? String, id)
        return try XCTUnwrap(payload["result"] as? [String: Any])
    }

    func testOnlyExpectedHTTPSConnectionCanCarryToken() {
        XCTAssertNotNil(Credentials(url: endpoint, token: token))
        for invalid in [
            "http://arena-example.trycloudflare.com/mcp",
            "https://trycloudflare.com/mcp",
            "https://arena-example.trycloudflare.com.evil.example/mcp",
            "https://example.com@arena-example.trycloudflare.com/mcp",
            "https://arena-example.trycloudflare.com:444/mcp",
            "https://arena-example.trycloudflare.com/mcp?other=1",
            "https://arena-example.trycloudflare.com/other"
        ] {
            XCTAssertNil(Credentials(url: invalid, token: token), invalid)
        }
        XCTAssertNil(Credentials(url: endpoint, token: token + "\n"))
    }

    @MainActor private func wait(seconds: Int = 2, until condition: () -> Bool) async throws {
        let clock = ContinuousClock()
        let deadline = clock.now + .seconds(seconds)
        while !condition() {
            if clock.now >= deadline {
                XCTFail("The expected session state was not reached")
                throw BridgeFailure.probeFailed
            }
            try await Task.sleep(for: .milliseconds(10))
        }
    }
}

@MainActor
private final class TestWorker: WorkerSession {
    let events: AsyncStream<WorkerEvent>
    private let continuation: AsyncStream<WorkerEvent>.Continuation
    private(set) var stopped = false
    private(set) var answers: [(id: String, allowed: Bool)] = []

    init() {
        (events, continuation) = AsyncStream.makeStream(of: WorkerEvent.self)
    }

    func send(_ event: WorkerEvent) { continuation.yield(event) }
    func finish() { continuation.finish() }
    func approve(id: String, allowed: Bool) { answers.append((id, allowed)) }
    func stop() { stopped = true; finish() }
}
