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

        Settings { ComponentsView().frame(width: 520, height: 220) }
        Window("Голосовой ввод", id: "voice") { VoiceSetupView().frame(width: 465) }
            .windowResizability(.contentSize)
    }
}

@MainActor
private struct ConnectionView: View {
    let session: SessionModel
    @Environment(\.openWindow) private var openWindow
    @AppStorage("workspace") private var workspace = ""
    @AppStorage("python") private var python = ""
    @AppStorage("cloudflared") private var cloudflared = ""
    @State private var copied = false
    @State private var copiedCredentials: Credentials?
    @State private var showingGuide = false
    @State private var copiedPrompt = false

    var body: some View {
        VStack(alignment: .leading, spacing: 22) {
            header
            OfferBanner()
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
            HStack {
                Text("Версия " + (Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.1"))
                    .foregroundStyle(.secondary)
                Spacer()
                Button("Инструкция") { showingGuide = true }
                    .buttonStyle(.link)
            }
            .font(.caption)
        }
        .padding(28)
        .onChange(of: session.credentials) { _, updated in
            if updated != copiedCredentials { copied = false; copiedPrompt = false; copiedCredentials = nil }
        }
        .onDisappear { session.stop() }
        .sheet(isPresented: $showingGuide) {
            VStack(alignment: .leading, spacing: 15) {
                Text("Как подключить Арену").font(.title2.weight(.semibold))
                Text("1. Укажите Python 3 и cloudflared в настройках. Выберите папку проекта и нажмите «Запустить сеанс».")
                Text("2. Когда сеанс Arena Bridge будет готов, нажмите «Копировать данные». Откройте чат Арены и включите режим агента. Вставьте URL и токен прямо в чат и отправьте сообщение.")
                Text("3. Начинайте работу. Вставьте готовый промпт или опишите свою задачу. По окончании остановите сеанс в Arena Bridge.")
                HStack {
                    Link("Открыть Арену", destination: URL(string: "https://arena.ai/")!)
                    Spacer()
                    Button("Готово") { showingGuide = false }.keyboardShortcut(.defaultAction)
                }
            }
            .padding(24)
            .frame(width: 440)
        }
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
            Button { openWindow(id: "voice") } label: { Label("Голосовой ввод", systemImage: "mic") }
            Link(destination: URL(string: "https://arena.ai/")!) {
                Image(systemName: "arrow.up.right.square").accessibilityLabel("Открыть Арену")
            }
            .help("Открыть Арену")
            SettingsLink { Image(systemName: "gearshape").accessibilityLabel("Настройки") }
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
                HStack {
                    Button { copy(credentials); copiedPrompt = false } label: {
                        Label(copied ? "Скопировано" : "Копировать данные", systemImage: copied ? "checkmark" : "doc.on.doc")
                    }
                    Button(copiedPrompt ? "Скопировано" : "Копировать промпт") {
                        let clipboard = NSPasteboard.general
                        clipboard.clearContents()
                        copiedPrompt = clipboard.setString("Покажи список файлов в подключённой рабочей папке.", forType: .string)
                        copied = false
                    }
                }
                Text("Вставьте URL и токен в чат Арены в режиме агента и отправьте сообщение.")
                    .font(.caption).foregroundStyle(.secondary)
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
private struct OfferBanner: View {
    private let code = "TEMNO50"
    private let trialURL = URL(string: "https://temnovpn.online/trial")!
    @State private var feedback = ""

    var body: some View {
        GroupBox {
            HStack(spacing: 10) {
                VStack(alignment: .leading, spacing: 3) {
                    Text("TEMNO VPN · 7 дней бесплатно").font(.headline)
                    Text("Быстрый VPN · 50% скидка на подписку").font(.caption).foregroundStyle(.secondary)
                }
                Spacer(minLength: 4)
                Button(feedback.isEmpty ? code : feedback) {
                    let clipboard = NSPasteboard.general
                    clipboard.clearContents()
                    feedback = clipboard.setString(code, forType: .string) ? "Скопировано" : "Повторить"
                }
                .accessibilityLabel("Скопировать промокод " + code)
                Link("Попробовать бесплатно", destination: trialURL).controlSize(.small)
            }
            .padding(5)
        }
    }
}

@MainActor
private struct VoiceSetupView: View {
    @State private var launchError = false

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Label("Диктовка без набора текста", systemImage: "mic").font(.title2.weight(.semibold))
            Text("Handy — голосовой ввод для браузера, редакторов и чатов. Поставьте курсор в поле и говорите: Handy превратит речь в текст и вставит его за вас. Распознавание работает на вашем компьютере.").foregroundStyle(.secondary)
            Text("1. Установите и откройте Handy. Выдайте системные разрешения и скачайте многоязычную модель Whisper в Handy.")
            Text("2. В настройках Handy выберите горячую клавишу и режим записи. Можно удерживать клавишу или нажимать её для запуска и остановки.")
            Text("3. Поставьте курсор в поле и начните говорить. Индикатор покажет, что идёт запись. После её остановки дождитесь текста в поле. Сообщение отправьте сами.")
            HStack {
                Button("Открыть Handy", action: openHandy).buttonStyle(.borderedProminent)
                Link("Скачать Handy", destination: URL(string: "https://github.com/cjpais/Handy/releases/latest")!)
            }
        }
        .padding(24)
        .alert("Не удалось открыть Handy", isPresented: $launchError) {
            Button("OK", role: .cancel) {}
        } message: {
            Text("Откройте Handy из папки «Программы». Если Handy ещё не установлен, нажмите «Скачать Handy».")
        }
    }

    private func openHandy() {
        let workspace = NSWorkspace.shared
        guard let app = workspace.urlForApplication(withBundleIdentifier: "com.pais.handy") else {
            launchError = true
            return
        }
        workspace.openApplication(at: app, configuration: NSWorkspace.OpenConfiguration()) { _, error in
            if error != nil { Task { @MainActor in launchError = true } }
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
