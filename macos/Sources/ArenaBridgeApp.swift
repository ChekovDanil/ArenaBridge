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
        Window("Голосовой ввод для Arena", id: "voice") { VoiceSetupView().frame(minWidth: 350, minHeight: 230) }
            .defaultSize(width: 495, height: 360)
    }
}

@MainActor
struct ConnectionView: View {
    let session: SessionModel
    var version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.4"
    var checksUpdatesAutomatically = true
    @Environment(\.openWindow) private var openWindow
    @AppStorage("workspace") private var workspace = ""
    @AppStorage("python") private var python = ""
    @AppStorage("cloudflared") private var cloudflared = ""
    @State private var copied = false
    @State private var copiedCredentials: Credentials?
    @State private var showingGuide = false
    @State private var showingSessionAccess = false
    @State private var allowWrite = true
    @State private var allowExecution = true
    @State private var playwright = false
    @State private var devtools = false
    @State private var context7 = false
    @State private var copiedPrompt = false
    @State private var checkingUpdate = false
    @State private var announcedUpdate: String?
    @State private var updateURL: URL?
    @State private var updateMessage = ""
    @State private var showingUpdate = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            OfferBanner()
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    GroupBox {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("1. Выберите папку проекта").font(.headline)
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
                            Text("Файловые команды работают в выбранной папке. Запуск проверок требует подтверждения.")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                        .padding(8)
                    }
                    GroupBox {
                        VStack(alignment: .leading, spacing: 10) {
                            HStack {
                                Text(session.credentials == nil ? "2. Запустите сеанс" : "3. Подключите Arena").font(.headline)
                                Spacer()
                                footer
                            }
                            statusPanel
                        }
                        .padding(8)
                    }
                }
                .padding(1)
            }
            HStack {
                HStack(spacing: 5) {
                    Button { Task { await checkUpdate(manual: true) } } label: {
                        Image(systemName: "arrow.clockwise")
                    }
                    .buttonStyle(.borderless)
                    .disabled(checkingUpdate)
                    .accessibilityLabel("Проверить обновления")
                    .help("Проверить обновления")
                    .alert("Обновление Arena Bridge", isPresented: $showingUpdate) {
                        if let updateURL {
                            Button("Открыть на GitHub") { NSWorkspace.shared.open(updateURL) }
                        }
                        Button("Закрыть", role: .cancel) {}
                    } message: {
                        Text(updateMessage)
                    }
                    Text("Версия " + version)
                }
                .foregroundStyle(.secondary)
                Spacer()
                Button("Инструкция") { showingGuide = true }
                    .buttonStyle(.link)
            }
            .font(.caption)
        }
        .padding(24)
        .task {
            guard checksUpdatesAutomatically, !CommandLine.arguments.contains("--startup-smoke") else { return }
            while !Task.isCancelled {
                if !session.phase.running { await checkUpdate(manual: false) }
                do { try await Task.sleep(for: .seconds(6 * 60 * 60)) } catch { break }
            }
        }
        .onChange(of: session.credentials) { _, updated in
            if updated != copiedCredentials { copied = false; copiedPrompt = false; copiedCredentials = nil }
        }
        .onDisappear { session.stop() }
        .sheet(isPresented: $showingSessionAccess) {
            VStack(alignment: .leading, spacing: 14) {
                Text("Что будет доступно агенту?").font(.title2.weight(.semibold))
                Text("Чтение файлов в рабочей папке и её подпапках. Агент также увидит сведения о системе.")
                Text(workspace).font(.caption.monospaced()).lineLimit(2).truncationMode(.middle).help(workspace)
                Toggle("Создание и изменение файлов через мост", isOn: $allowWrite)
                Toggle("Запуск проверок проекта", isOn: $allowExecution)
                Divider()
                Toggle("Включить Playwright", isOn: $playwright)
                Toggle("Включить Chrome DevTools", isOn: $devtools)
                Toggle("Включить Context7", isOn: $context7)
                if playwright || devtools {
                    Text("Браузерные MCP запускаются в фоне при первом запросе. Нужны Node.js с npm и Chrome.")
                        .font(.callout).foregroundStyle(.secondary)
                }
                Text("Мост отдельно спросит разрешение на запуск команды. Запущенный код получит права вашего пользователя.")
                    .font(.callout).foregroundStyle(.secondary)
                HStack {
                    Spacer()
                    Button("Отмена") { showingSessionAccess = false }.keyboardShortcut(.cancelAction)
                    Button("Начать сеанс") {
                        showingSessionAccess = false
                        session.start {
                            guard let resources = Bundle.main.resourceURL else { throw BridgeFailure.missingComponents }
                            return try PythonWorker(python: URL(fileURLWithPath: python),
                                cloudflared: URL(fileURLWithPath: cloudflared),
                                workspace: URL(fileURLWithPath: workspace), resources: resources,
                                allowWrite: allowWrite, allowExecution: allowExecution,
                                enabledMCP: [(playwright, "playwright"), (devtools, "devtools"), (context7, "context7")]
                                    .compactMap { $0.0 ? $0.1 : nil })
                        }
                    }
                    .keyboardShortcut(.defaultAction)
                }
            }
            .padding(24)
            .frame(width: 440)
        }
        .sheet(isPresented: $showingGuide) {
            VStack(alignment: .leading, spacing: 15) {
                Text("Как подключить Арену").font(.title2.weight(.semibold))
                Text("1. Укажите Python 3 и cloudflared в настройках. Выберите папку проекта и нажмите «Запустить сеанс».")
                Text("2. Когда сеанс Arena Bridge будет готов, нажмите «Копировать данные». Откройте чат Арены и включите режим агента. Вставьте MCP URL и токен текущего сеанса в чат вместе с запросом проверки.")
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

    private func checkUpdate(manual: Bool) async {
        guard !checkingUpdate else { return }
        checkingUpdate = true
        defer { checkingUpdate = false }
        do {
            if let update = try await MacUpdate.check(current: version) {
                guard !Task.isCancelled, manual || (!session.phase.running && announcedUpdate != update.version) else { return }
                announcedUpdate = update.version
                let kind = update.preview ? "предварительная версия" : "версия"
                updateMessage = "Доступна \(kind) \(update.version). Сейчас установлена \(version)."
                updateURL = update.releaseURL
                showingUpdate = true
            } else if manual {
                updateMessage = "Установлена актуальная версия \(version)."
                updateURL = nil
                showingUpdate = true
            }
        } catch {
            guard manual, !Task.isCancelled else { return }
            updateMessage = "Не удалось проверить обновления. Выпуски можно открыть на GitHub."
            updateURL = MacUpdate.releasesURL
            showingUpdate = true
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
            }
            Spacer()
            Button { openWindow(id: "voice") } label: { Label("Голосовой ввод для Arena", systemImage: "mic") }
            Link(destination: URL(string: "https://arena.ai/")!) {
                Text("Arena ↗").foregroundStyle(.secondary)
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
                    .buttonStyle(.borderedProminent)
                    Button(copiedPrompt ? "Скопировано" : "Копировать промпт") {
                        let clipboard = NSPasteboard.general
                        clipboard.clearContents()
                        copiedPrompt = clipboard.setString("Покажи список файлов в подключённой рабочей папке.", forType: .string)
                        copied = false
                    }
                }
                Text("Вставьте данные сеанса в чат Arena в режиме агента и попросите проверить инструменты.")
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
            if session.phase.running {
                Button(role: .destructive) { session.stop() } label: { Text("Остановить") }
                    .accessibilityIdentifier("stop-session")
            } else {
                Button("Запустить сеанс") {
                    allowWrite = true
                    allowExecution = true
                    showingSessionAccess = true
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

        Проверь, доступен ли в этом чате MCP-коннектор Arena Bridge. Если отдельного коннектора нет, обратись к MCP URL из сообщения через HTTPS с Authorization: Bearer и токеном сеанса. Выполни initialize, затем tools/list. Перед новой задачей запрашивай свежий список инструментов. Запроси список инструментов и кратко опиши доступные действия. Если проверка не прошла, укажи этап и сообщение об ошибке. Затем дождись моей задачи.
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
struct ComponentsView: View {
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
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                Text("TEMNO VPN · 7 дней в подарок").font(.callout.weight(.medium))
                Text("Затем 85 ₽/мес. с промокодом (−50%)").font(.caption).foregroundStyle(.secondary)
            }
            Spacer(minLength: 4)
            VStack(alignment: .trailing, spacing: 5) {
                Button(feedback.isEmpty ? "Промокод  " + code : feedback) {
                    let clipboard = NSPasteboard.general
                    clipboard.clearContents()
                    feedback = clipboard.setString(code, forType: .string) ? "✓  " + code : "Повторить"
                }
                .fixedSize()
                .accessibilityLabel("Скопировать промокод " + code)
                Link("К VPN ↗", destination: trialURL)
            }
        }
        .padding(10)
        .background(.secondary.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
    }
}

@MainActor
struct VoiceSetupView: View {
    @State private var launchError = false

    var body: some View {
        VStack(spacing: 0) {
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    Label("Диктуйте промпты для Arena", systemImage: "mic").font(.title2.weight(.semibold))
                    Text("Если привыкли давать задания голосом, Handy преобразует речь в текст и вставит промпт в поле чата Arena. Распознавание работает на вашем Mac.").foregroundStyle(.secondary)
                    Text("1. Установите Handy").font(.headline)
                    Text("Разрешите доступ к микрофону и управление вводом, затем скачайте в Handy многоязычную модель Whisper.")
                    Text("2. Выберите клавишу записи").font(.headline)
                    Text("В настройках Handy выберите удержание клавиши или два нажатия для начала и конца записи.")
                    Text("3. Поставьте курсор и говорите").font(.headline)
                    Text("Индикатор покажет запись. Остановите её и проверьте текст в поле перед отправкой.")
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(20)
            }
            Divider()
            HStack {
                Link("Скачать Handy", destination: URL(string: "https://github.com/cjpais/Handy/releases/latest")!)
                Button("Открыть Handy", action: openHandy)
                Spacer()
            }
            .padding(14)
        }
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
