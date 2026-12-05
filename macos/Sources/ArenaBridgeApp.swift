import AppKit
import SwiftUI

@main
@MainActor
struct ArenaBridgeApp: App {
    @State private var session = SessionModel()

    var body: some Scene {
        Window("Arena Bridge", id: "main") {
            ConnectionView(session: session)
                .frame(minWidth: 540, idealWidth: 640, minHeight: 420)
                .task {
                    if CommandLine.arguments.contains("--startup-smoke") {
                        print("Arena Bridge: main view mounted")
                        fflush(stdout)
                        NSApplication.shared.terminate(nil)
                    }
                }
                .onReceive(NotificationCenter.default.publisher(for: NSApplication.willTerminateNotification)) { _ in
                    session.stop()
                }
        }
        .defaultSize(width: 640, height: 480)

        Settings { ComponentsView() }
    }
}

@MainActor
private struct ConnectionView: View {
    let session: SessionModel
    @AppStorage("workspace") private var workspace = ""
    @AppStorage("python") private var python = ""
    @AppStorage("cloudflared") private var cloudflared = ""
    @State private var copied = false
    @State private var copiedCredentials: Credentials?

    var body: some View {
        VStack(alignment: .leading, spacing: 22) {
            header
            Divider()
            VStack(alignment: .leading, spacing: 8) {
                Text("Рабочая папка").font(.headline)
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: 3) {
                        Text(workspace.isEmpty ? "Папка не выбрана" : URL(fileURLWithPath: workspace).lastPathComponent)
                        if !workspace.isEmpty {
                            Text(workspace).font(.caption).foregroundStyle(.secondary)
                                .lineLimit(1).truncationMode(.middle).help(workspace)
                        }
                    }
                    Spacer(minLength: 12)
                    Button("Выбрать…") {
                        if let url = chooseURL(directory: true) { workspace = url.path }
                    }
                    .accessibilityIdentifier("choose-workspace")
                    .disabled(session.phase.running)
                }
            }
            GroupBox {
                statusPanel.padding(8)
            }
            Spacer(minLength: 0)
            footer
        }
        .padding(28)
        .onChange(of: session.credentials) { _, updated in
            if updated != copiedCredentials { copied = false; copiedCredentials = nil }
        }
        .onDisappear { session.stop() }
        .alert(session.approval?.title ?? "Разрешение", isPresented: Binding(
            get: { session.approval != nil },
            set: { presented in
                if !presented, let request = session.approval { session.answer(request.id, allowed: false) }
            }
        ), presenting: session.approval) { request in
            Button("Разрешить") { session.answer(request.id, allowed: true) }
            Button("Отклонить", role: .cancel) { session.answer(request.id, allowed: false) }
        } message: { request in
            Text(request.detail)
        }
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 14) {
            Image(systemName: "link.circle.fill")
                .font(.system(size: 38))
                .symbolRenderingMode(.hierarchical)
                .foregroundStyle(Color.accentColor)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                Text("Подключение к Арене").font(.title2.weight(.semibold))
                Text("Доступ к выбранной рабочей папке").foregroundStyle(.secondary)
            }
            Spacer()
            SettingsLink { Label("Настройки", systemImage: "gearshape") }
        }
    }

    private var statusPanel: some View {
        VStack(alignment: .leading, spacing: 12) {
            Label(status, systemImage: statusIcon)
                .foregroundStyle(statusColor)
                .font(.headline)
                .accessibilityIdentifier("connection-status")
            if let credentials = session.credentials {
                LabeledContent("MCP URL") {
                    Text(credentials.url.absoluteString).font(.system(.caption, design: .monospaced))
                        .lineLimit(1).truncationMode(.middle)
                }
                LabeledContent("Токен") { Text("••••••••••••").accessibilityLabel("Токен скрыт") }
                Button { copy(credentials) } label: {
                    Label(copied ? "Скопировано" : "Копировать данные", systemImage: copied ? "checkmark" : "doc.on.doc")
                }
            } else if case .failed(let reason) = session.phase {
                Text(reason).foregroundStyle(.secondary)
            } else if session.phase == .starting || session.phase == .verifying {
                ProgressView().controlSize(.small).accessibilityLabel(status)
            } else if python.isEmpty || cloudflared.isEmpty {
                Text("Укажите Python 3 и cloudflared в настройках.").foregroundStyle(.secondary)
            } else {
                Text("После проверки туннеля здесь появятся данные для подключения.")
                    .foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var footer: some View {
        HStack {
            Spacer()
            if session.phase.running {
                Button(role: .destructive) { session.stop() } label: { Text("Остановить") }
                    .accessibilityIdentifier("stop-session")
            } else {
                Button("Запустить сеанс") {
                    session.start {
                        guard let resources = Bundle.main.resourceURL else { throw BridgeFailure.missingComponents }
                        return try PythonWorker(python: URL(fileURLWithPath: python),
                            cloudflared: URL(fileURLWithPath: cloudflared),
                            workspace: URL(fileURLWithPath: workspace), resources: resources)
                    }
                }
                .accessibilityIdentifier("start-session")
                .buttonStyle(.borderedProminent)
                .disabled(workspace.isEmpty || python.isEmpty || cloudflared.isEmpty)
            }
        }
    }

    private var status: String {
        switch session.phase {
        case .idle: return "Сеанс остановлен"
        case .starting: return "Запускаем туннель"
        case .verifying: return "Проверяем подключение"
        case .waiting: return "Ожидаем Арену"
        case .connected: return "Арена подключена"
        case .failed: return "Сеанс завершился с ошибкой"
        }
    }

    private var statusIcon: String {
        switch session.phase {
        case .idle: return "circle"
        case .starting, .verifying: return "arrow.clockwise"
        case .waiting: return "clock"
        case .connected: return "checkmark.circle.fill"
        case .failed: return "exclamationmark.triangle"
        }
    }

    private var statusColor: Color {
        switch session.phase {
        case .connected: return .green
        case .failed: return .orange
        default: return .secondary
        }
    }

    private func copy(_ credentials: Credentials) {
        let text = """
        MCP URL: \(credentials.url.absoluteString)
        Token: \(credentials.token)

        Проверь, доступен ли в этом чате MCP-коннектор Arena Bridge. Запроси список инструментов и кратко опиши доступные действия. Если проверка не прошла, укажи этап и сообщение об ошибке. Затем дождись моей задачи.
        """
        let clipboard = NSPasteboard.general
        clipboard.clearContents()
        if clipboard.setString(text, forType: .string) {
            copied = true
            copiedCredentials = credentials
        }
    }
}

@MainActor
private struct ComponentsView: View {
    @AppStorage("python") private var python = ""
    @AppStorage("cloudflared") private var cloudflared = ""

    var body: some View {
        Form {
            component("Python 3", path: $python)
            component("cloudflared", path: $cloudflared)
        }
        .formStyle(.grouped)
        .frame(width: 520, height: 220)
    }

    private func component(_ name: String, path: Binding<String>) -> some View {
        LabeledContent(name) {
            HStack {
                Text(path.wrappedValue.isEmpty ? "Не выбран" : path.wrappedValue)
                    .lineLimit(1).truncationMode(.middle).foregroundStyle(.secondary)
                Button("Выбрать…") {
                    if let url = chooseURL(directory: false) { path.wrappedValue = url.path }
                }
                .accessibilityLabel("Выбрать " + name)
            }
        }
    }
}

@MainActor
private func chooseURL(directory: Bool) -> URL? {
    let panel = NSOpenPanel()
    panel.canChooseFiles = !directory
    panel.canChooseDirectories = directory
    panel.allowsMultipleSelection = false
    panel.prompt = "Выбрать"
    return panel.runModal() == .OK ? panel.url : nil
}
