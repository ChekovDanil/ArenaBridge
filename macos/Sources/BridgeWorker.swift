import Foundation

struct WorkspaceConfiguration: Encodable {
    let path: String
    let cloudflared: String
    let tunnel_config: String
    let renders: String
    let version: String
    let local: Bool
    let allow_write: Bool
    let allow_execution: Bool
    let enabled_mcp: [String]
    let mode = "pc"
    let pc_scope = "workspace"
}

struct WorkerEvent: Decodable {
    let event: String
    var url: String?
    var token: String?
    var id: String?
    var title: String?
    var detail: String?
    var message: String?
}

@MainActor
protocol WorkerSession: AnyObject {
    var events: AsyncStream<WorkerEvent> { get }
    func approve(id: String, allowed: Bool) throws
    func stop()
}

enum BridgeFailure: LocalizedError {
    case missingComponents, invalidConnection, probeFailed, probeDetails(String), ended

    var errorDescription: String? {
        switch self {
        case .missingComponents: return "Проверьте пути к Python 3 и cloudflared в настройках."
        case .invalidConnection: return "Мост вернул недопустимый адрес подключения."
        case .probeFailed: return "Публичный туннель не прошёл проверку токена и ответа MCP."
        case .probeDetails(let reason): return "Публичный туннель не прошёл проверку. " + reason
        case .ended: return "Процесс моста завершился. Проверьте путь к рабочей папке и компоненты."
        }
    }
}

@MainActor
final class PythonWorker: WorkerSession {
    let events: AsyncStream<WorkerEvent>
    private let process = Process()
    private let input = Pipe()
    private let output = Pipe()
    private var stopped = false
    var isRunning: Bool { process.isRunning }

    init(python: URL, cloudflared: URL, workspace: URL, resources: URL,
         allowWrite: Bool = true, allowExecution: Bool = true, enabledMCP: [String] = [],
         observe: (@Sendable (WorkerEvent) -> Void)? = nil) throws {
        let files = FileManager.default
        let script = resources.appendingPathComponent("bridge.py")
        let tunnel = resources.appendingPathComponent("quick-tunnel.yml")
        guard files.isExecutableFile(atPath: python.path), files.isExecutableFile(atPath: cloudflared.path),
              files.isReadableFile(atPath: script.path), files.isReadableFile(atPath: tunnel.path) else {
            throw BridgeFailure.missingComponents
        }
        let renders = files.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Arena Bridge/Renders")
        let config = WorkspaceConfiguration(path: workspace.path, cloudflared: cloudflared.path,
            tunnel_config: tunnel.path, renders: renders.path,
            version: Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.0",
            local: false, allow_write: allowWrite, allow_execution: allowExecution, enabled_mcp: enabledMCP)
        var line = try JSONEncoder().encode(config)
        line.append(10)

        let (events, continuation) = AsyncStream.makeStream(of: WorkerEvent.self)
        self.events = events
        let reader = output.fileHandleForReading
        let decoder = WorkerOutput(continuation: continuation, observe: observe)
        reader.readabilityHandler = { handle in
            let bytes = handle.availableData
            decoder.consume(bytes)
            if bytes.isEmpty { handle.readabilityHandler = nil }
        }
        process.executableURL = python
        process.arguments = ["-E", "-s", "-u", script.path]
        process.currentDirectoryURL = resources
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        do {
            try process.run()
            // Close the parent copies so EOF is delivered when the child exits.
            try? input.fileHandleForReading.close()
            try? output.fileHandleForWriting.close()
            try input.fileHandleForWriting.write(contentsOf: line)
        } catch {
            reader.readabilityHandler = nil
            continuation.finish()
            stop()
            throw error
        }
    }

    func approve(id: String, allowed: Bool) throws {
        let command = ApprovalCommand(id: id, allow: allowed)
        var data = try JSONEncoder().encode(command)
        data.append(10)
        try input.fileHandleForWriting.write(contentsOf: data)
    }

    func stop() {
        guard !stopped else { return }
        stopped = true
        // EOF asks the worker to stop its tunnel and child processes first.
        try? input.fileHandleForWriting.close()
        Task { [process] in
            try? await Task.sleep(for: .seconds(8))
            if process.isRunning { process.terminate() }
        }
    }

    private struct ApprovalCommand: Encodable {
        let action = "approval"
        let id: String
        let allow: Bool
    }
}

// FileHandle delivers reads on a background queue. Serialize partial lines and EOF.
private final class WorkerOutput: @unchecked Sendable {
    private let continuation: AsyncStream<WorkerEvent>.Continuation
    private let observe: (@Sendable (WorkerEvent) -> Void)?
    private let lock = NSLock()
    private var data = Data()

    init(continuation: AsyncStream<WorkerEvent>.Continuation, observe: (@Sendable (WorkerEvent) -> Void)?) {
        self.continuation = continuation
        self.observe = observe
    }

    func consume(_ bytes: Data) {
        lock.lock()
        defer { lock.unlock() }
        guard !bytes.isEmpty else { continuation.finish(); return }
        data.append(bytes)
        while let newline = data.firstIndex(of: 10) {
            if let event = try? JSONDecoder().decode(WorkerEvent.self, from: Data(data[..<newline])) {
                observe?(event)
                continuation.yield(event)
            }
            data.removeSubrange(...newline)
        }
        if data.count > 1_048_576 { data.removeAll() }
    }
}
