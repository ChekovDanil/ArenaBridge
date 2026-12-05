import Foundation
import Observation

@MainActor
@Observable
final class SessionModel {
    enum Phase: Equatable {
        case idle, starting, verifying, waiting, connected, failed(String)

        var running: Bool {
            switch self {
            case .idle, .failed: return false
            default: return true
            }
        }
    }

    struct Approval: Identifiable {
        let id: String
        let title: String
        let detail: String
    }

    private(set) var phase: Phase = .idle
    private(set) var credentials: Credentials?
    private(set) var approval: Approval?
    @ObservationIgnored private var worker: WorkerSession?
    @ObservationIgnored private var listener: Task<Void, Never>?
    @ObservationIgnored private var startup: Task<Void, Never>?
    @ObservationIgnored private var verification: Task<Void, Never>?
    @ObservationIgnored private var generation = UUID()
    @ObservationIgnored private var clientConnected = false
    @ObservationIgnored private let probe: (Credentials) async throws -> Void

    init(probe: @escaping (Credentials) async throws -> Void = ConnectionProbe.verify) {
        self.probe = probe
    }

    func start(_ createWorker: () throws -> WorkerSession) {
        guard !phase.running else { return }
        reset(.starting)
        do {
            let worker = try createWorker()
            self.worker = worker
            let sessionID = generation
            listener = Task { [weak self] in
                for await event in worker.events {
                    guard let self, self.generation == sessionID, !Task.isCancelled else { return }
                    self.handle(event, sessionID: sessionID)
                }
                if let self, self.generation == sessionID, !Task.isCancelled {
                    self.fail(BridgeFailure.ended)
                }
            }
            startup = Task { [weak self] in
                do { try await Task.sleep(for: .seconds(85)) } catch { return }
                guard let self, self.generation == sessionID, self.phase == .starting else { return }
                self.fail(BridgeFailure.probeFailed)
            }
        } catch {
            fail(error)
        }
    }

    func stop() { reset(.idle) }

    func answer(_ id: String, allowed: Bool) {
        guard approval?.id == id else { return }
        approval = nil
        do { try worker?.approve(id: id, allowed: allowed) }
        catch { fail(BridgeFailure.ended) }
    }

    private func handle(_ event: WorkerEvent, sessionID: UUID) {
        switch event.event {
        case "connection":
            guard phase == .starting else { return }
            guard let endpoint = Credentials(url: event.url, token: event.token) else {
                fail(BridgeFailure.invalidConnection)
                return
            }
            startup?.cancel()
            phase = .verifying
            let verify = probe
            verification = Task { [weak self] in
                do {
                    try await verify(endpoint)
                    guard let self, self.generation == sessionID, !Task.isCancelled else { return }
                    self.credentials = endpoint
                    self.phase = self.clientConnected ? .connected : .waiting
                } catch {
                    guard let self, self.generation == sessionID, !Task.isCancelled else { return }
                    self.fail(error as? BridgeFailure ?? BridgeFailure.probeFailed)
                }
            }
        case "client_ready":
            clientConnected = true
            if phase == .waiting { phase = .connected }
        case "tunnel_disconnected":
            fail(BridgeFailure.probeFailed)
        case "approval":
            guard credentials != nil, let id = event.id, let title = event.title else { return }
            approval = Approval(id: id, title: title, detail: event.detail ?? "")
        case "approval_closed":
            if approval?.id == event.id { approval = nil }
        case "error":
            // Worker messages can contain endpoint details or process arguments.
            fail(phase == .starting ? BridgeFailure.ended : BridgeFailure.probeFailed)
        default:
            break
        }
    }

    private func fail(_ error: Error) {
        reset(.failed((error as? BridgeFailure)?.localizedDescription ?? BridgeFailure.ended.localizedDescription))
    }

    private func reset(_ next: Phase) {
        generation = UUID()
        listener?.cancel()
        startup?.cancel()
        verification?.cancel()
        listener = nil
        startup = nil
        verification = nil
        worker?.stop()
        worker = nil
        approval = nil
        credentials = nil
        clientConnected = false
        phase = next
    }
}
