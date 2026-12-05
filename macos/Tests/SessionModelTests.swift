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

    @MainActor private func wait(until condition: () -> Bool) async throws {
        let clock = ContinuousClock()
        let deadline = clock.now + .seconds(2)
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
