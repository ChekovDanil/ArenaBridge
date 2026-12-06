using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace ArenaBridge
{
    internal sealed class BridgeButton : Button
    {
        private readonly bool primary;

        internal BridgeButton(bool primary) { this.primary = primary; }

        protected override void OnPaint(PaintEventArgs paint)
        {
            if (Enabled) { base.OnPaint(paint); return; }
            if (primary) paint.Graphics.Clear(Theme.Field);
            else if (!BackColor.IsEmpty && BackColor.A == 255) paint.Graphics.Clear(BackColor);
            TextRenderer.DrawText(paint.Graphics, Text, Font, ClientRectangle, Theme.Disabled,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class NavigationButton : Button
    {
        private bool selected;

        internal NavigationButton(string text)
        {
            Text = text;
            Font = Theme.Font(10);
            FlatStyle = FlatStyle.Flat;
            AccessibleRole = AccessibleRole.PageTab;
            Cursor = Cursors.Hand;
        }

        internal bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        protected override void OnPaint(PaintEventArgs paint)
        {
            paint.Graphics.Clear(Theme.Bg);
            Color text = Enabled && Selected ? Theme.Text : Theme.Muted;
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            var bounds = ClientRectangle;
            if (AccessibleRole == AccessibleRole.PushButton)
            {
                using (var glyph = new Font("Segoe MDL2 Assets", 12))
                    TextRenderer.DrawText(paint.Graphics, "\uE720", glyph, new Rectangle(0, 0, 22, Height), text, flags);
                bounds.X += 25;
                bounds.Width -= 25;
            }
            TextRenderer.DrawText(paint.Graphics, Text, Font, bounds, text, flags);
            if (Selected)
            {
                int labelWidth = TextRenderer.MeasureText(paint.Graphics, Text, Font, ClientSize, flags).Width;
                using (var brush = new SolidBrush(Theme.Accent)) paint.Graphics.FillRectangle(brush, 0, Height - 2, labelWidth, 2);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(paint.Graphics, Rectangle.Inflate(ClientRectangle, -1, -3));
        }
    }

    internal sealed class ScopeRadioButton : RadioButton
    {
        protected override void OnPaint(PaintEventArgs paint)
        {
            paint.Graphics.Clear(BackColor);
            int diameter = Math.Max(12, Font.Height - 3);
            var ring = new Rectangle(1, (Height - diameter) / 2, diameter, diameter);
            Color indicator = Checked ? Theme.Accent : Theme.Muted;
            paint.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var outline = new Pen(indicator)) paint.Graphics.DrawEllipse(outline, ring);
            if (Checked)
            {
                ring.Inflate(-3, -3);
                using (var fill = new SolidBrush(indicator)) paint.Graphics.FillEllipse(fill, ring);
            }
            int textStart = diameter + 5;
            var bounds = new Rectangle(textStart, 0, Width - textStart, Height);
            TextRenderer.DrawText(paint.Graphics, Text, Font, bounds, Enabled ? Theme.Text : Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(paint.Graphics, bounds);
        }
    }

    internal static class Theme
    {
        internal static readonly Color Bg = Color.FromArgb(20, 24, 31), Surface = Color.FromArgb(31, 38, 48),
            Field = Color.FromArgb(45, 54, 68), Text = Color.FromArgb(244, 244, 244),
            Muted = Color.FromArgb(177, 188, 203), Disabled = Color.FromArgb(152, 152, 152),
            Accent = Color.FromArgb(130, 219, 201), Selected = Color.FromArgb(57, 70, 81),
            Success = Color.FromArgb(153, 222, 181), Error = Color.FromArgb(246, 165, 167);
        internal const int ActionHeight = 32;
        internal const float TitleSize = 21, SectionSize = 12, CaptionSize = 11;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        internal static void ApplyWindowChrome(Form window)
        {
            const int useImmersiveDarkMode = 20;
            int enabled = 1;
            DwmSetWindowAttribute(window.Handle, useImmersiveDarkMode, ref enabled, sizeof(int));
        }

        internal static Font Font(float size = CaptionSize) { return new Font(size >= SectionSize ? "Segoe UI Semibold" : "Segoe UI", size); }
        internal static Label Label(string value, float size = CaptionSize, Color? color = null)
        {
            return new Label { Text = value, AutoSize = true, ForeColor = color ?? Text,
                Font = Font(size), Margin = Padding.Empty };
        }
        internal static Button Button(string value, bool primary = false)
        {
            var button = new BridgeButton(primary) { Text = value, Height = ActionHeight, AutoSize = true, MinimumSize = new Size(0, ActionHeight),
                Padding = new Padding(10, 0, 10, 0), Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false,
                FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Color.Transparent, ForeColor = primary ? Bg : Text,
                Font = Font(), Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(158, 232, 218) : Field;
            button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(106, 192, 177) : Selected;
            return button;
        }

        internal static TableLayoutPanel InputSurface(TextBox field)
        {
            var surface = new TableLayoutPanel { ColumnCount = 1, RowCount = 1,
                BackColor = Field, Padding = new Padding(10, 0, 10, 0), Margin = Padding.Empty };
            surface.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            surface.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            field.BorderStyle = BorderStyle.None;
            field.Margin = Padding.Empty;
            field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            surface.Controls.Add(field, 0, 0);
            surface.Click += (sender, args) => field.Focus();
            field.Enter += (sender, args) => surface.BackColor = field.BackColor = Selected;
            field.Leave += (sender, args) => surface.BackColor = field.BackColor = Field;
            return surface;
        }

        internal static ComboBox Selection(string label)
        {
            var selection = new ComboBox { AccessibleName = label, Margin = new Padding(0, 1, 8, 1),
                FlatStyle = FlatStyle.Flat, BackColor = Field, ForeColor = Text, DropDownStyle = ComboBoxStyle.DropDownList,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 26 };
            selection.DrawItem += (sender, args) => {
                bool selected = (args.State & DrawItemState.Selected) != 0 && (args.State & DrawItemState.ComboBoxEdit) == 0;
                bool active = selection.Enabled;
                using (var fill = new SolidBrush(selected ? Selected : Field)) args.Graphics.FillRectangle(fill, args.Bounds);
                if (args.Index < 0 || args.Index >= selection.Items.Count || args.Bounds.Width <= 8) return;
                var bounds = args.Bounds;
                bounds.Inflate(-4, 0);
                TextRenderer.DrawText(args.Graphics, selection.GetItemText(selection.Items[args.Index]), selection.Font,
                    bounds, active ? Text : Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                args.DrawFocusRectangle();
            };
            return selection;
        }
    }

    internal sealed class MainWindow : Form
    {
        private const int FieldLabelWidth = 88;
        private const int SetupHeight = 152, CompactSetupHeight = 128;
        private const int ConnectionIdleHeight = 96, ConnectionStartingHeight = 110, ConnectionActiveHeight = 200;
        private const int TunnelTimeoutSeconds = 75, CheckTimeoutSeconds = 60;
        private const string ArenaPrompt = "Проверь, доступен ли в этом чате MCP-коннектор Arena Bridge. " +
        "Если отдельного коннектора нет, обратись к MCP URL из сообщения через HTTPS с Authorization: Bearer и токеном сеанса. Выполни initialize, затем tools/list. Перед новой задачей запрашивай свежий список инструментов. " +
            "Если подключение работает, запроси список инструментов и кратко расскажи, какие действия доступны. " +
            "Если проверка не прошла, укажи, на каком этапе возникла проблема, и приведи сообщение об ошибке. " +
            "После проверки дождись моей задачи. " +
            "Если я попрошу подключить MCP-сервер, найди его через mcp_find_server и передай его идентификатор в mcp_open_setup. " +
            "Это откроет карточку настройки на моём ПК. Для входа в аккаунт направь меня на страницу авторизации провайдера в поддерживаемом MCP-клиенте. " +
            "Считай сервер подключённым только после успешной проверки его инструментов. " +
            "Прочитай правила сеанса через bridge_get_guidance. Для каждой моей задачи сам проверь, какие инструменты уже доступны. " +
            "Для задачи на ПК сам найди нужные программы и проекты, если мост даёт такие инструменты. " +
            "Например, на «хочу создать игру» сначала проверь установленные движки и проекты. " +
            "Если дополнительный MCP поможет, предложи его и объясни зачем. Дождись моего согласия перед настройкой. " +
            "После работы проверь результат и скажи, где он находится.";
        private enum StartupStage { None, Preparing, CreatingTunnel, CheckingLocal, CheckingPublic }
        private readonly string app = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string stateDirectory;
        private readonly string workspaceFile;
        private readonly List<string> recentWorkspaces;
        private readonly NavigationButton pcMode, catalogMode;
        private readonly Panel content, sessionScroll;
        private readonly Control offerBanner;
        private readonly TableLayoutPanel sessionLayout;
        private CatalogView catalog;
        private bool catalogVisible;
        private readonly TableLayoutPanel options;
        private readonly Label heading, setupTitle, description, status, editorStatus, feedback, connectionHint, urlValue, pasteHint;
        private readonly TableLayoutPanel connectionDetails;
        private readonly Label sessionTitle;
        private readonly Button journalButton;
        private readonly Button start, stop, copyBoth, copyPrompt, openRenders;
        private readonly StringBuilder journalText = new StringBuilder();
        private readonly string journalPath;
        private StreamWriter journalWriter;
        private bool journalFileUnavailable;
        private Form journal;
        private TextBox journalView;
        private readonly CancellationTokenSource life = new CancellationTokenSource();
        private string mode = "pc", workPath, projectPath = "", extraSearch = "", blendPath = "", blenderExe = "", renderFolder;
        private string sessionUrl = "", sessionToken = "";
        private bool wholeComputer;
        private Engine engine;
        private Discovery found;
        private Process worker;
        private StreamWriter workerInput;
        private bool starting, connected, scanning, editorReady;
        private readonly HashSet<string> enabledMcp = new HashSet<string>(StringComparer.Ordinal);
        private bool tunnelRegistered, tunnelInterrupted, clientInitialized, awaitingClient;
        private int sessionLocalPort;
        private Form approval;
        private string approvalId;
        private readonly System.Windows.Forms.Timer startupTimer;
        private readonly Stopwatch startupClock = new Stopwatch();
        private StartupStage startupStage;
        private readonly System.Windows.Forms.Timer updateTimer;
        private bool checkingUpdates;
        private string announcedVersion;
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 16384 };
        private readonly HttpClient publicProbe;
        private static readonly HttpClient Loopback = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 16384 };
        private CancellationTokenSource connectionCheck;

        internal MainWindow(string dataDirectory = null, HttpClient publicProbe = null)
        {
            this.publicProbe = publicProbe ?? Http;
            stateDirectory = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArenaBridgeData");
            journalPath = Path.Combine(stateDirectory, "Logs", "ArenaBridge-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
            workspaceFile = Path.Combine(stateDirectory, "recent-workspaces.json");
            recentWorkspaces = ReadWorkspaces(workspaceFile);
            workPath = recentWorkspaces.FirstOrDefault() ?? "";
            Text = "Arena Bridge";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(872, 590);
            MinimumSize = new Size(730, 606);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font();
            HandleCreated += (sender, args) => Theme.ApplyWindowChrome(this);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(24, 13, 24, 10) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            Controls.Add(layout);

            status = Theme.Label("●  Неактивно", color: Theme.Muted);

            var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 4) };
            tabs.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122));
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 214));
            tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pcMode = new NavigationButton("Компьютер"); catalogMode = new NavigationButton("Каталог MCP");
            foreach (Button button in new[] { pcMode, catalogMode }) { button.Margin = Padding.Empty; button.Dock = DockStyle.Fill; }
            pcMode.Click += (sender, args) => {
                AddLog("Интерфейс · открыт экран сеанса.");
                if (worker != null || starting || mode == "pc") ShowSession(); else SelectMode("pc");
            };
            catalogMode.Click += (sender, args) => { AddLog("Интерфейс · открыт каталог MCP."); OpenCatalog(); };
            tabs.Controls.Add(pcMode, 0, 0);
            tabs.Controls.Add(catalogMode, 1, 0);
            var updates = Theme.Button("↻");
            updates.AccessibleName = "Проверить обновления";
            updates.Font = Theme.Font(15);
            updates.ForeColor = Theme.Muted;
            var updateTip = new ToolTip();
            updateTip.SetToolTip(updates, updates.AccessibleName);
            updates.Disposed += (sender, args) => updateTip.Dispose();
            updates.AutoSize = false;
            updates.Size = new Size(30, 30);
            updates.Padding = Padding.Empty;
            updates.Margin = new Padding(0, 0, 3, 0);
            updates.Click += async (sender, args) => { AddLog("Интерфейс · запрошена проверка обновлений."); await CheckForUpdates(true); };
            var voice = new NavigationButton("Голосовой ввод для Arena") { AccessibleRole = AccessibleRole.PushButton, Margin = Padding.Empty, Dock = DockStyle.Fill };
            voice.Click += (sender, args) => ShowVoiceSetup();
            tabs.Controls.Add(voice, 2, 0);
            var arena = Theme.Button("Arena ↗");
            arena.ForeColor = Theme.Muted;
            arena.Click += (sender, args) => OpenWebPage("https://arena.ai/");
            var utilityTabs = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
                FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            utilityTabs.Controls.Add(arena);

            tabs.Controls.Add(utilityTabs, 3, 0);
            layout.Controls.Add(tabs, 0, 0);
            offerBanner = CreateOfferBanner();
            layout.Controls.Add(offerBanner, 0, 1);

            content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            sessionScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            sessionLayout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
            sessionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 48, SetupHeight, ConnectionIdleHeight, 40 }) sessionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            sessionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            sessionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sessionScroll.Controls.Add(sessionLayout);
            content.Controls.Add(sessionScroll);
            layout.Controls.Add(content, 0, 2);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var version = Theme.Label("Версия " + ReleaseUpdates.Current.ToString(3), color: Theme.Muted);
            version.Anchor = AnchorStyles.Left;
            var buildInfo = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
            buildInfo.Controls.Add(updates);
            buildInfo.Controls.Add(version);
            footer.Controls.Add(buildInfo, 0, 0);
            var guide = new LinkLabel { Text = "Инструкция", AutoSize = true, Anchor = AnchorStyles.Right,
                LinkColor = Theme.Muted, ActiveLinkColor = Theme.Accent, VisitedLinkColor = Theme.Muted };
            guide.LinkClicked += (sender, args) => ShowGuide();
            footer.Controls.Add(guide, 2, 0);
            layout.Controls.Add(footer, 0, 3);

            heading = Theme.Label("", Theme.TitleSize);
            heading.Anchor = AnchorStyles.Left;
            sessionLayout.Controls.Add(heading, 0, 0);

            var setup = Card(3);
            setup.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            setup.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            setup.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            setupTitle = Theme.Label("", Theme.SectionSize);
            description = Theme.Label("", color: Theme.Muted);
            description.Anchor = AnchorStyles.Left;
            setupTitle.Anchor = AnchorStyles.Left;
            editorStatus = Theme.Label("", color: Theme.Muted);
            options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty,
                BackColor = Theme.Surface };
            options.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            options.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            setup.Controls.Add(setupTitle, 0, 0);
            setup.Controls.Add(description, 0, 1);
            setup.Controls.Add(options, 0, 2);
            sessionLayout.Controls.Add(setup, 0, 1);

            var launchActions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Right };
            start = Theme.Button("Запустить сеанс", true);
            stop = Theme.Button("Остановить");
            stop.ForeColor = Theme.Error;
            stop.BackColor = Color.FromArgb(59, 38, 40);
            stop.FlatAppearance.MouseOverBackColor = Color.FromArgb(75, 43, 46);
            stop.FlatAppearance.MouseDownBackColor = Color.FromArgb(87, 47, 51);
            start.Margin = stop.Margin = Padding.Empty;
            start.Click += StartSession;
            stop.Click += (sender, args) => { AddLog("Интерфейс · нажата кнопка остановки."); StopSession("Сеанс остановлен"); };
            status.Margin = new Padding(0, 7, 16, 0);
            launchActions.Controls.AddRange(new Control[] { status, start, stop });
            var connection = Card(2);
            connection.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            connection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            sessionTitle = Theme.Label("2. Запустите сеанс", Theme.SectionSize);
            sessionTitle.Dock = DockStyle.Left;
            sessionTitle.AutoSize = false;
            sessionTitle.Width = 245;
            sessionTitle.TextAlign = ContentAlignment.MiddleLeft;
            launchActions.Dock = DockStyle.Right;
            header.Controls.Add(sessionTitle);
            header.Controls.Add(launchActions);
            connection.Controls.Add(header, 0, 0);
            var connectionBody = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            connectionHint = Theme.Label("", color: Theme.Muted);
            connectionHint.AutoSize = false;
            connectionHint.Dock = DockStyle.Fill;
            connectionHint.Padding = new Padding(0, 4, 0, 0);
            connectionDetails = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            connectionDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 32, 32, 36, 24 }) connectionDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            urlValue = Theme.Label("");
            var maskedToken = Theme.Label("●●●●●●●●", 9, Theme.Muted);
            maskedToken.AccessibleName = "Токен скрыт";
            connectionDetails.Controls.Add(OutputRow("MCP URL", urlValue), 0, 0);
            connectionDetails.Controls.Add(OutputRow("Токен", maskedToken), 0, 1);
            copyBoth = Theme.Button("Копировать данные", true);
            copyBoth.Click += (sender, args) => Copy(ConnectionData(), "Данные для Арены скопированы.");
            copyPrompt = Theme.Button("Копировать промпт и данные");
            copyPrompt.BackColor = Theme.Surface;
            copyPrompt.Click += (sender, args) => Copy(CopyBundle(), "Скопировано. Вставьте в чат Арены в режиме агента.");
            var copyActions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, BackColor = Theme.Surface };
            copyActions.Controls.AddRange(new Control[] { copyBoth, copyPrompt });
            connectionDetails.Controls.Add(copyActions, 0, 2);
            pasteHint = Theme.Label("", color: Theme.Muted);
            pasteHint.AutoSize = false;
            pasteHint.Dock = DockStyle.Fill;
            pasteHint.TextAlign = ContentAlignment.MiddleLeft;
            connectionDetails.Controls.Add(pasteHint, 0, 3);
            connectionBody.Controls.Add(connectionDetails);
            connectionBody.Controls.Add(connectionHint);
            connection.Controls.Add(connectionBody, 0, 1);
            sessionLayout.Controls.Add(connection, 0, 2);

            var activityHeading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = Padding.Empty };
            activityHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            activityHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            activityHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            journalButton = Theme.Button("Журнал сеанса");
            journalButton.Anchor = AnchorStyles.Left;
            journalButton.ForeColor = Theme.Muted;
            journalButton.Click += (sender, args) => OpenJournal();
            editorStatus.Margin = new Padding(15, 0, 0, 0);
            editorStatus.Anchor = AnchorStyles.Left;
            openRenders = Theme.Button("Показать рендер");
            openRenders.Margin = Padding.Empty;
            openRenders.Visible = false;
            openRenders.Click += (sender, args) => Process.Start("explorer.exe", Quote(renderFolder));
            activityHeading.Controls.Add(journalButton, 0, 0);
            activityHeading.Controls.Add(editorStatus, 1, 0);
            activityHeading.Controls.Add(openRenders, 2, 0);
            sessionLayout.Controls.Add(activityHeading, 0, 3);
            feedback = Theme.Label("", color: Theme.Muted);
            feedback.Anchor = AnchorStyles.Left;
            sessionLayout.Controls.Add(feedback, 0, 4);
            startupTimer = new System.Windows.Forms.Timer { Interval = 250 };
            startupTimer.Tick += (sender, args) => TickStartup();
            updateTimer = new System.Windows.Forms.Timer { Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds };
            updateTimer.Tick += async (sender, args) => await CheckForUpdates(false);
            Shown += async (sender, args) => {
                updateTimer.Start();
                await CheckForUpdates(false);
            };
            FormClosing += (sender, args) => { updateTimer.Dispose(); life.Cancel(); StopSession("Сеанс остановлен"); AddLog("Arena Bridge закрывается."); startupTimer.Dispose(); };
            SelectMode("pc");
            AddLog("Arena Bridge запущен. Версия " + ReleaseUpdates.Current.ToString(3) + ".");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                journalFileUnavailable = true;
                journalWriter?.Dispose();
            }
            base.Dispose(disposing);
        }

        private async Task CheckForUpdates(bool manual)
        {
            if (checkingUpdates || life.IsCancellationRequested) return;
            checkingUpdates = true;
            string current = ReleaseUpdates.Current.ToString(3);
            bool downloading = false;
            try
            {
                var feed = ReleaseUpdates.ReadFeed(app);
                if (feed == null)
                {
                    if (manual) MessageBox.Show(this, "Версия " + current + ". Канал обновлений не настроен.", "Обновления");
                    return;
                }
                var release = await ReleaseUpdates.Check(feed, life.Token);
                if (life.IsCancellationRequested) return;
                if (release == null)
                {
                    if (manual) MessageBox.Show(this, "Подходящих стабильных выпусков для Windows пока нет. Установлена версия " + current + ".", "Обновления");
                    return;
                }
                if (new Version(release.Version) <= new Version(current))
                {
                    if (manual) MessageBox.Show(this, "Установлена актуальная версия " + current + ".", "Обновления");
                    return;
                }
                if (!manual && release.Version == announcedVersion) return;
                announcedVersion = release.Version;
                if (MessageBox.Show(this, "Доступна версия " + release.Version + ". Сейчас установлена " + current +
                    ".\r\n\r\nСкачать установщик?", "Обновление Arena Bridge", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                downloading = true;
                AddLog("Загрузка обновления " + release.Version + ".");
                string path = await ReleaseUpdates.Download(feed, release, Path.Combine(stateDirectory, "updates"), life.Token);
                if (life.IsCancellationRequested) return;
                AddLog("Установщик проверен и загружен.");
                MessageBox.Show(this, "Установщик проверен. Перед установкой остановите сеанс и закройте Arena Bridge.", "Обновления");
                ReleaseUpdates.ShowInstaller(path);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is HttpRequestException || ex is OperationCanceledException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
            {
                if (life.IsCancellationRequested) return;
                string message = downloading ? "Не удалось подготовить установщик." : "Не удалось проверить обновления.";
                AddLog(message + " " + ex.Message);
                if (manual || downloading) MessageBox.Show(this, message + " Подробности в журнале сеанса.", "Обновления");
            }
            finally { checkingUpdates = false; }
        }

        internal static string Quote(string value) { return "\"" + value.TrimEnd('\\') + "\""; }
        private static TableLayoutPanel Card(int rows)
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows,
                Margin = new Padding(0, 0, 0, 8), Padding = new Padding(16, 10, 16, 10), BackColor = Theme.Surface };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private static TableLayoutPanel OutputRow(string name, Label value)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, FieldLabelWidth));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var label = Theme.Label(name, color: Theme.Muted);
            label.Anchor = AnchorStyles.Left;
            value.AutoSize = false;
            value.AutoEllipsis = true;
            value.TextAlign = ContentAlignment.MiddleLeft;
            value.Dock = DockStyle.Fill;
            row.Controls.Add(label, 0, 0);
            row.Controls.Add(value, 1, 0);
            return row;
        }
        private static TextBox Field(string label)
        {
            return new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text,
                Font = Theme.Font(), AccessibleName = label };
        }
        private static TableLayoutPanel FieldRow(string label, Control field, params Button[] buttons)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 + buttons.Length, RowCount = 1,
                Margin = Padding.Empty, BackColor = Theme.Surface };
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, FieldLabelWidth));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var caption = Theme.Label(label, color: Theme.Muted);
            caption.Anchor = AnchorStyles.Left;
            row.Controls.Add(caption, 0, 0);
            if (field is TextBox input)
            {
                var surface = Theme.InputSurface(input);
                surface.Height = Theme.ActionHeight;
                surface.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                surface.Margin = new Padding(0, 2, 8, 2);
                row.Controls.Add(surface, 1, 0);
            }
            else
            {
                field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                row.Controls.Add(field, 1, 0);
            }
            for (int i = 0; i < buttons.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                buttons[i].Anchor = AnchorStyles.Left;
                if (buttons[i].BackColor == Color.Transparent) buttons[i].BackColor = row.BackColor;
                if (i == buttons.Length - 1) buttons[i].Margin = new Padding(buttons[i].Margin.Left, 0, 0, 0);
                row.Controls.Add(buttons[i], i + 2, 0);
            }
            return row;
        }

        private void ShowSession()
        {
            catalogVisible = false;
            catalog?.Hide();
            sessionScroll.Show();
            offerBanner.Show();
            UpdateNavigation();
        }

        private void SelectMode(string value)
        {
            if (worker != null || starting) return;
            ShowSession();
            mode = value;
            AddFeedback("");
            RenderMode();
            if (mode != "pc" && found == null && !scanning) Scan();
        }

        internal void OpenCatalog(bool loadOnline = true)
        {
            if (catalog == null)
            {
                catalog = new CatalogView(stateDirectory, log: AddLog);
                catalog.SavedChanged += () => {
                    if (workerInput == null) return;
                    try { Send(new Dictionary<string, object> { { "action", "catalog" }, { "entries", Catalog.SessionDirectory(stateDirectory) } }); }
                    catch (IOException) { AddLog("Каталог MCP · не удалось обновить список в текущем сеансе."); }
                    catch (InvalidOperationException) { AddLog("Каталог MCP · не удалось обновить список в текущем сеансе."); }
                };
                catalog.AdapterSelected += value => {
                    if (worker != null || starting) catalog.ShowNotice("Остановите текущий сеанс, чтобы выбрать другой адаптер.");
                    else SelectMode(value);
                };
                catalog.IsSessionToolEnabled = enabledMcp.Contains;
                catalog.ToggleSessionTool = ToggleMcp;
                content.Controls.Add(catalog);
            }
            catalogVisible = true;
            sessionScroll.Hide();
            offerBanner.Hide();
            catalog.Show();
            catalog.BringToFront();
            UpdateNavigation();
            catalog.Open(loadOnline);
        }

        private void ToggleMcp(string provider)
        {
            if (starting || (worker != null && mode != "pc"))
            {
                catalog.ShowNotice("Переключите MCP в сеансе «Компьютер».");
                return;
            }
            bool enabled = !enabledMcp.Contains(provider);
            string[] requested = enabled ? enabledMcp.Append(provider).ToArray() : enabledMcp.Where(value => value != provider).ToArray();
            try
            {
                if (workerInput != null)
                    Send(new Dictionary<string, object> { { "action", "enabled_mcp" }, { "names", requested } });
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException)
            {
                catalog.ShowNotice("Сеанс уже завершён. Попробуйте ещё раз.");
                return;
            }
            if (enabled) enabledMcp.Add(provider);
            else enabledMcp.Remove(provider);
            catalog.RefreshEntry();
            catalog.ShowNotice(workerInput == null
                ? (enabled ? "MCP включится при запуске сеанса «Компьютер»." : "MCP выключен.")
                : (enabled ? "MCP включён. В Arena обновите список инструментов." : "MCP выключен."));
        }

        private void UpdateNavigation()
        {
            pcMode.Selected = !catalogVisible;
            catalogMode.Selected = catalogVisible;
        }

        private void RenderMode()
        {
            options.SuspendLayout();
            while (options.Controls.Count != 0) options.Controls[0].Dispose();
            UpdateNavigation();
            if (mode == "pc") RenderPc();
            else if (mode == "unreal") RenderUnreal();
            else RenderBlender();
            options.ResumeLayout(true);
            RefreshControls();
            options.Invalidate(true);
        }

        private void RenderPc()
        {
            heading.Text = "Подключение к Арене";
            setupTitle.Text = "1. Выберите область доступа";
            var scope = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, BackColor = Theme.Surface };
            var folderScope = new ScopeRadioButton { Text = "Рабочая папка", Checked = !wholeComputer, AutoSize = true, Margin = new Padding(0, 4, 22, 0) };
            var computerScope = new ScopeRadioButton { Text = "Весь компьютер", Checked = wholeComputer, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            scope.Controls.AddRange(new Control[] { folderScope, computerScope });
            options.Controls.Add(scope, 0, 0);

            var folder = Theme.Button(workPath.Length == 0 ? "Выбрать папку" : "Изменить…", workPath.Length == 0);
            folder.Click += (sender, args) => ChooseFolder("Рабочая папка", SelectWorkspace, workPath);
            var field = Theme.Label(workPath.Length == 0 ? "Папка не выбрана" : workPath,
                color: workPath.Length == 0 ? Theme.Muted : Theme.Text);
            field.AccessibleName = "Путь рабочей папки";
            field.AutoSize = false;
            field.AutoEllipsis = true;
            field.Height = Theme.ActionHeight;
            field.TextAlign = ContentAlignment.MiddleLeft;
            field.Margin = new Padding(0, 0, 8, 0);
            var pathTip = new ToolTip();
            pathTip.SetToolTip(field, workPath);
            field.Disposed += (sender, args) => pathTip.Dispose();
            var actions = new List<Button> { folder };
            if (recentWorkspaces.Count > 0)
            {
                var recent = Theme.Button("Недавние");
                var menu = CategoryPicker.CreateMenu(Font);
                foreach (string path in recentWorkspaces)
                {
                    var item = new ToolStripMenuItem(path.Replace("&", "&&")) { ForeColor = Theme.Text,
                        Checked = String.Equals(path, workPath, StringComparison.OrdinalIgnoreCase) };
                    item.Click += (sender, args) => SelectWorkspace(path);
                    menu.Items.Add(item);
                }
                recent.ContextMenuStrip = menu;
                recent.Click += (sender, args) => menu.Show(recent, new Point(0, recent.Height));
                recent.Disposed += (sender, args) => menu.Dispose();
                actions.Add(recent);
            }
            if (workPath.Length != 0)
            {
                var terminal = Theme.Button("Терминал");
                terminal.Click += (sender, args) => OpenTerminal();
                actions.Add(terminal);
            }
            var folderRow = FieldRow("Путь", field, actions.ToArray());
            options.Controls.Add(folderRow, 0, 1);
            Action updateScope = () => {
                folderRow.Visible = !wholeComputer;
                description.Text = wholeComputer
                    ? "Поиск проектов по дискам. Для доступа к папке потребуется подтверждение."
                    : workPath.Length != 0 && !Directory.Exists(workPath)
                        ? "Выбранная папка недоступна. Укажите другую или проверьте диск."
                        : "Файлы в этой папке. Список программ и проверки — по подтверждению.";
            };
            computerScope.CheckedChanged += (sender, args) => {
                wholeComputer = computerScope.Checked;
                AddLog("Интерфейс · область доступа: " + (wholeComputer ? "весь компьютер" : "рабочая папка") + ".");
                updateScope();
                AddFeedback("");
                RefreshControls();
                options.Invalidate(true);
            };
            updateScope();
        }

        private static List<string> ReadWorkspaces(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length <= 65536)
                {
                    var stored = Discovery.Json.Deserialize<string[]>(File.ReadAllText(path)) ?? new string[0];
                    return stored.Where(folder => !String.IsNullOrWhiteSpace(folder) && Path.IsPathRooted(folder))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is InvalidOperationException) { }
            return new List<string>();
        }

        private void SelectWorkspace(string path)
        {
            if (worker != null || starting) return;
            if (!Directory.Exists(path)) { AddFeedback("Папка недоступна. Проверьте диск или выберите другую.", true); return; }
            workPath = Path.GetFullPath(path);
            recentWorkspaces.RemoveAll(folder => String.Equals(folder, workPath, StringComparison.OrdinalIgnoreCase));
            recentWorkspaces.Insert(0, workPath);
            if (recentWorkspaces.Count > 8) recentWorkspaces.RemoveAt(8);
            string temporary = workspaceFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(stateDirectory);
                File.WriteAllText(temporary, Discovery.Json.Serialize(recentWorkspaces));
                if (File.Exists(workspaceFile)) File.Replace(temporary, workspaceFile, null);
                else File.Move(temporary, workspaceFile);
                AddFeedback("");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                AddFeedback("Папка выбрана, но историю не удалось сохранить.", true);
            }
            RenderMode();
        }

        private void RenderUnreal()
        {
            heading.Text = "Проект Unreal Engine";
            setupTitle.Text = "1. Выберите проект и движок";
            description.Text = scanning ? "Ищу установленные движки и проекты…" : "Выберите проект для отдельного сеанса MCP.";
            var project = Theme.Selection("Проект Unreal Engine");
            var projects = found == null ? new List<string>() : found.Projects.ToList();
            if (projectPath.Length > 0 && !projects.Contains(projectPath, StringComparer.OrdinalIgnoreCase)) projects.Insert(0, projectPath);
            project.Items.AddRange(projects.Cast<object>().ToArray());
            project.SelectedItem = projectPath;
            var engines = Theme.Selection("Установка Unreal Engine");
            var list = found == null ? new List<Engine>() : found.Engines.ToList();
            if (engine != null && !list.Contains(engine)) list.Insert(0, engine);
            engines.Items.AddRange(list.Cast<object>().ToArray());
            engines.SelectedItem = engine;
            project.SelectedIndexChanged += (sender, args) => { if (project.SelectedItem != null) SetProject((string)project.SelectedItem); };
            engines.SelectedIndexChanged += (sender, args) => { engine = engines.SelectedItem as Engine; RefreshControls(); };
            var chooseProject = Theme.Button("Файл…");
            var search = Theme.Button("Искать в папке…");
            chooseProject.Click += (sender, args) => ChooseFile("Проект Unreal|*.uproject", SetProject);
            search.Click += (sender, args) => ChooseFolder("Папка для поиска проектов", path => { extraSearch = path; Scan(); }, extraSearch);
            var chooseEngine = Theme.Button("Выбрать…");
            int projectActionsWidth = chooseProject.GetPreferredSize(Size.Empty).Width + chooseProject.Margin.Right + search.GetPreferredSize(Size.Empty).Width;
            chooseEngine.Margin = new Padding(Math.Max(0, projectActionsWidth - chooseEngine.GetPreferredSize(Size.Empty).Width), 0, 0, 0);
            chooseEngine.Click += (sender, args) => ChooseFolder("Корневая папка Unreal Engine", path => {
                Engine item = Discovery.GetEngine(path, "");
                if (item == null) AddFeedback("В папке нет Engine\\Binaries\\Win64\\UnrealEditor.exe.", true);
                else { engine = item; RenderMode(); }
            }, engine?.Root);
            options.Controls.Add(FieldRow("Проект", project, chooseProject, search), 0, 0);
            options.Controls.Add(FieldRow("Движок", engines, chooseEngine), 0, 1);
        }

        private void SetProject(string path)
        {
            projectPath = path;
            engine = found == null ? null : found.Match(path);
            AddFeedback(engine == null ? "Для этого проекта выберите установку Unreal Engine." : "");
            RenderMode();
        }

        private void RenderBlender()
        {
            heading.Text = "Сцена Blender";
            setupTitle.Text = "1. Выберите сцену и Blender";
            description.Text = scanning ? "Ищу установленный Blender…" : "Запрос на рендер кадра подтверждается на этом ПК.";
            var executable = Field("Путь к Blender"); executable.Text = blenderExe;
            var scene = Field("Сцена Blender"); scene.Text = blendPath;
            var chooseScene = Theme.Button("Выбрать…");
            var chooseExe = Theme.Button("Выбрать…");
            chooseScene.Click += (sender, args) => ChooseFile("Сцены Blender|*.blend", path => { blendPath = path; RenderMode(); });
            chooseExe.Click += (sender, args) => ChooseFile("Blender|blender.exe", path => { blenderExe = path; RenderMode(); });
            options.Controls.Add(FieldRow("Сцена", scene, chooseScene), 0, 0);
            options.Controls.Add(FieldRow("Blender", executable, chooseExe), 0, 1);
        }

        private async void Scan()
        {
            if (scanning) return;
            scanning = true;
            string root = extraSearch;
            RenderMode();
            try
            {
                found = await Task.Run(() => Discovery.Scan(root, life.Token), life.Token);
                if (projectPath.Length > 0 && engine == null) engine = found.Match(projectPath);
                if (blenderExe.Length == 0) blenderExe = found.Blenders.FirstOrDefault() ?? "";
                AddLog(String.Format("Найдено: Unreal Engine — {0}, проектов — {1}, Blender — {2}.", found.Engines.Count, found.Projects.Count, found.Blenders.Count));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AddFeedback("Автопоиск: " + ex.Message, true); }
            finally { scanning = false; if (!IsDisposed && !life.IsCancellationRequested) RenderMode(); }
        }

        private void ChooseFolder(string title, Action<string> accept, string initialPath)
        {
            AddLog("Интерфейс · открыт диалог выбора папки.");
            string path;
            try { path = FolderPicker.Choose(Handle, title, initialPath); }
            catch (COMException ex) { AddFeedback("Windows не смог открыть выбор папки. Код: " + ex.ErrorCode.ToString("X8"), true); return; }
            if (path != null) accept(path);
            else AddLog("Интерфейс · выбор папки отменён.");
        }

        private void ChooseFile(string filter, Action<string> accept)
        {
            using (var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, DereferenceLinks = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) accept(dialog.FileName);
        }

        private void OpenTerminal()
        {
            if (!Directory.Exists(workPath)) { AddFeedback("Выберите существующую рабочую папку.", true); return; }
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/D /K") { WorkingDirectory = workPath, UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { AddFeedback("Windows не смог открыть терминал в этой папке.", true); }
        }

        private void RefreshControls()
        {
            bool busy = worker != null || starting;
            pcMode.Text = mode != "pc" && busy ? "Сеанс" : "Компьютер";
            foreach (Control row in options.Controls)
                foreach (Control field in row.Controls)
                    if (field is Button || field is ComboBox || field is RadioButton) field.Enabled = !busy;
            bool selected = (mode == "pc" && (wholeComputer || Directory.Exists(workPath))) || (mode == "unreal" && projectPath.Length != 0 && engine != null) ||
                (mode == "blender" && blendPath.Length != 0 && blenderExe.Length != 0);
            start.Enabled = !busy && selected;
            start.Visible = !busy;
            stop.Visible = worker != null;
            bool showDetails = connected || awaitingClient;
            copyBoth.Enabled = copyPrompt.Enabled = showDetails;
            sessionTitle.Text = showDetails ? "3. Подключите Arena" : "2. Запустите сеанс";
            connectionDetails.Visible = showDetails;
            connectionHint.Visible = !showDetails;
            pasteHint.Text = "Включите режим агента в Арене. Вставьте URL и токен прямо в чат и отправьте сообщение.";
            UpdateStartupHint();
            sessionLayout.RowStyles[1].Height = mode == "pc" && wholeComputer ? CompactSetupHeight : SetupHeight;
            sessionLayout.RowStyles[2].Height = showDetails ? ConnectionActiveHeight : busy ? ConnectionStartingHeight : ConnectionIdleHeight;
            sessionLayout.Height = (int)Math.Ceiling(sessionLayout.RowStyles.Cast<RowStyle>()
                .Where(row => row.SizeType == SizeType.Absolute).Sum(row => row.Height));
        }

        private void OpenJournal()
        {
            if (journal != null)
            {
                if (journal.WindowState == FormWindowState.Minimized) journal.WindowState = FormWindowState.Normal;
                journal.Activate();
                return;
            }
            AddLog("Интерфейс · открыт журнал.");
            journal = new Form { Text = "Журнал сеанса · Arena Bridge", ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(686, 416), MinimumSize = new Size(460, 275), BackColor = Theme.Bg, ForeColor = Theme.Text,
                Font = Theme.Font(), Padding = new Padding(16), AutoScaleMode = AutoScaleMode.Dpi };
            journal.HandleCreated += (sender, args) => Theme.ApplyWindowChrome((Form)sender);
            journalView = Field("Полный журнал сеанса");
            journalView.Dock = DockStyle.Fill;
            journalView.Multiline = true;
            journalView.ScrollBars = ScrollBars.Vertical;
            journalView.MaxLength = 0;
            journalView.BackColor = Theme.Surface;
            journalView.Text = journalText.ToString();
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 41, WrapContents = false, BackColor = Theme.Bg };
            var copy = Theme.Button("Копировать журнал");
            copy.Click += (sender, args) => Copy(journalText.ToString(), "Журнал скопирован.");
            var showFile = Theme.Button("Показать файл");
            showFile.Enabled = File.Exists(journalPath);
            showFile.Click += (sender, args) => {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select," + Quote(journalPath)) { UseShellExecute = true });
                    AddLog("Интерфейс · файл журнала показан в Проводнике.");
                }
                catch (System.ComponentModel.Win32Exception) { AddFeedback("Проводник не смог открыть папку журнала.", true); }
            };
            actions.Controls.AddRange(new Control[] { copy, showFile });
            journal.Controls.Add(journalView);
            journal.Controls.Add(actions);
            journal.FormClosed += (sender, args) => { journal = null; journalView = null; };
            journal.Show(this);
            journalView.SelectionStart = journalView.TextLength;
            journalView.ScrollToCaret();
        }

        private bool ConfirmSessionAccess(Dictionary<string, object> configuration, string selected)
        {
            using (var dialog = new Form { Text = "Доступ на этот сеанс", ClientSize = new Size(555, 413),
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false,
                MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.Font(), Padding = new Padding(18) })
            {
                dialog.HandleCreated += (sender, args) => Theme.ApplyWindowChrome((Form)sender);
                var details = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                    WrapContents = false, AutoScroll = true };
                Action<string> addText = value => details.Controls.Add(new Label {
                    Text = value, AutoSize = true, MaximumSize = new Size(485, 0), Margin = new Padding(3, 4, 3, 6)
                });
                details.Controls.Add(Theme.Label("Что будет доступно агенту?", 12));
                if (mode == "pc")
                {
                    addText(wholeComputer
                        ? "Поиск проектов по локальным дискам. Чтобы открыть папку проекта или посмотреть её содержимое, агент попросит подтверждение."
                        : "Чтение файлов в рабочей папке и её подпапках. Агент также увидит сведения о системе.");
                    if (!wholeComputer) addText(selected);
                }
                else
                {
                    addText(mode == "blender"
                        ? "Данные выбранной сцены Blender. Для рендера кадра потребуется подтверждение."
                        : "Данные выбранного проекта Unreal Engine, включая снимки редактора и выделенные объекты.");
                    addText(selected);
                }
                var options = new Dictionary<string, CheckBox>();
                Action<string, string> addOption = (key, label) => {
                    var check = new CheckBox { Name = key, Text = label, Checked = true, AutoSize = true,
                        Margin = new Padding(3, 4, 3, 4) };
                    options.Add(key, check);
                    details.Controls.Add(check);
                };
                if (mode == "pc")
                {
                    addOption("allow_write", "Создание и изменение файлов через мост");
                    addOption("allow_app_inventory", "Названия и версии установленных программ");
                    addOption("allow_execution", "Запуск тестов, сборок и рендера");
                }
                addOption("allow_catalog", "Каталог MCP и сохранённые в нём адреса");
                if (mode == "pc")
                    addText("Просмотр программ и запуск команд требуют подтверждения. Запущенный код получит права вашего пользователя.");
                if (mode == "pc" && (enabledMcp.Contains("playwright") || enabledMcp.Contains("devtools")))
                    addText("Браузерные MCP включены. Адрес сайта, клики и ввод подтверждаются отдельно.");

                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 41,
                    FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
                var accept = Theme.Button("Начать сеанс", true);
                accept.DialogResult = DialogResult.OK;
                var cancel = Theme.Button("Отмена");
                cancel.DialogResult = DialogResult.Cancel;
                buttons.Controls.AddRange(new Control[] { accept, cancel });
                dialog.Controls.Add(details);
                dialog.Controls.Add(buttons);
                dialog.AcceptButton = accept;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                foreach (var option in options) configuration[option.Key] = option.Value.Checked;
                return true;
            }
        }

        private async void StartSession(object sender, EventArgs args)
        {
            AddLog("Интерфейс · запрошен запуск сеанса.");
            starting = true;
            SetStartupStage(StartupStage.Preparing);
            RefreshControls();
            try
            {
                string python = Path.Combine(app, @"runtime\python.exe"), bridge = Path.Combine(app, "bridge.py"), cf = Path.Combine(app, "cloudflared.exe");
                string configPath = Path.Combine(app, "quick-tunnel.yml");
                if (!File.Exists(python) || !File.Exists(bridge) || !File.Exists(cf) || !File.Exists(configPath))
                    throw new InvalidOperationException("Компоненты моста отсутствуют. Переустановите Arena Bridge.");
                string selected = workPath, executable = "";
                if (mode == "pc" && !wholeComputer && !Directory.Exists(workPath)) throw new InvalidOperationException("Выберите существующую рабочую папку.");
                if (mode == "unreal")
                {
                    selected = projectPath;
                    executable = engine.Editor;
                    if (!File.Exists(selected) || !File.Exists(executable)) throw new InvalidOperationException("Проект или выбранный движок недоступен.");
                    if (!engine.SupportsMcp) throw new InvalidOperationException("В этой сборке Unreal Engine отсутствует плагин Unreal MCP. Выберите совместимую сборку.");
                    bool open = false;
                    try { open = await Task.Run(() => Discovery.IsProjectOpen(selected)); }
                    catch (Exception ex) when (ex is ManagementException || ex is UnauthorizedAccessException ||
                        ex is System.Security.SecurityException || ex is System.Runtime.InteropServices.COMException)
                    {
                        if (Process.GetProcessesByName("UnrealEditor").Length != 0) throw new InvalidOperationException("Не удалось определить открытый проект. Закройте Unreal Editor и повторите запуск.");
                    }
                    if (open) throw new InvalidOperationException("Этот проект уже открыт. Сохраните изменения и закройте его перед запуском отдельного сеанса.");
                }
                if (mode == "blender")
                {
                    selected = blendPath;
                    executable = blenderExe;
                    if (!File.Exists(selected) || !File.Exists(executable) || !String.Equals(Path.GetFileName(executable), "blender.exe", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Сцена или Blender недоступны.");
                }
                if (life.IsCancellationRequested) return;
                var configuration = new Dictionary<string, object> { { "mode", mode }, { "path", selected }, { "executable", executable },
                    { "local", false }, { "cloudflared", cf }, { "tunnel_config", configPath }, { "renders", Path.Combine(stateDirectory, "Renders") } };
                if (!ConfirmSessionAccess(configuration, selected))
                {
                    SetStartupStage(StartupStage.None);
                    SetStatus("Неактивно", Theme.Muted);
                    return;
                }
                Directory.CreateDirectory(stateDirectory);
                configuration["version"] = ReleaseUpdates.Current.ToString(3);
                configuration["mcp_catalog"] = Catalog.SessionDirectory(stateDirectory);
                if (mode == "pc") configuration["enabled_mcp"] = enabledMcp.ToArray();
                if (mode == "pc" && wholeComputer)
                {
                    configuration["pc_scope"] = "computer";
                    configuration["drives"] = DriveInfo.GetDrives().Where(drive =>
                        drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable || drive.DriveType == DriveType.CDRom)
                        .Select(drive => drive.Name).ToArray();
                }
                var launch = new ProcessStartInfo(python, "-I -B " + Quote(bridge)) { WorkingDirectory = app, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
                var process = new Process { StartInfo = launch, EnableRaisingEvents = true };
                process.OutputDataReceived += (source, output) => { if (output.Data != null) OnUi(() => Receive(process, output.Data)); };
                process.ErrorDataReceived += (source, output) => { if (output.Data != null) OnUi(() => { if (worker == process) AddLog("Мост · " + output.Data); }); };
                process.Exited += (source, exited) => Task.Run(() => {
                    int exitCode;
                    try { process.WaitForExit(); exitCode = process.ExitCode; }
                    catch (InvalidOperationException) { return; }
                    OnUi(() => {
                        if (worker != process) return;
                        StopSession("Ошибка сеанса");
                        AddFeedback("Мост завершился (код " + exitCode + "). Подробности в журнале сеанса.", true);
                    });
                });
                process.Start();
                worker = process;
                workerInput = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                Send(configuration);
                SetStartupStage(StartupStage.CreatingTunnel);
                AddLog("Запуск · " + (mode == "pc" ? (wholeComputer ? "Весь компьютер" : "Рабочая папка") : mode == "unreal" ? "Unreal Engine" : "Blender"));
                AddFeedback("");
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !life.IsCancellationRequested)
                {
                    StopSession("Ошибка сеанса");
                    AddFeedback(ex.Message, true);
                }
            }
            finally { starting = false; if (!IsDisposed) RefreshControls(); }
        }

        private void SetStartupStage(StartupStage stage)
        {
            startupStage = stage;
            switch (stage)
            {
                case StartupStage.None:
                    startupTimer.Stop();
                    startupClock.Reset();
                    break;
                case StartupStage.Preparing:
                    SetStatus("Подготовка…", Theme.Muted);
                    break;
                case StartupStage.CreatingTunnel:
                    SetStatus("Создаём туннель…", Theme.Muted);
                    startupClock.Restart();
                    startupTimer.Start();
                    break;
                case StartupStage.CheckingLocal:
                    SetStatus("Проверяем мост…", Theme.Muted);
                    startupClock.Restart();
                    startupTimer.Start();
                    break;
                case StartupStage.CheckingPublic:
                    SetStatus("Проверяем URL…", Theme.Muted);
                    break;
            }
            UpdateStartupHint();
        }

        private void TickStartup()
        {
            if (startupStage == StartupStage.CreatingTunnel && startupClock.Elapsed.TotalSeconds >= TunnelTimeoutSeconds)
            {
                StopSession("Нет соединения");
                AddFeedback("Cloudflare не выдал адрес туннеля вовремя. Подробности в журнале сеанса.", true);
                return;
            }
            UpdateStartupHint();
        }

        private void UpdateStartupHint()
        {
            switch (startupStage)
            {
                case StartupStage.Preparing:
                    connectionHint.Text = "Проверяем компоненты и выбранную область доступа. Подождите немного.";
                    return;
                case StartupStage.CreatingTunnel:
                    connectionHint.Text = "Ждём адрес от Cloudflare. " + Countdown(TunnelTimeoutSeconds);
                    return;
                case StartupStage.CheckingLocal:
                    connectionHint.Text = "Адрес получен. Проверяем локальный мост. " + Countdown(CheckTimeoutSeconds);
                    return;
                case StartupStage.CheckingPublic:
                    connectionHint.Text = "Локальный мост отвечает. Проверяем доступ к адресу через интернет. " + Countdown(CheckTimeoutSeconds);
                    return;
                default:
                    connectionHint.Text = tunnelInterrupted ? "Cloudflare восстанавливает доступ к этому адресу. Сеанс можно остановить."
                        : "URL и токен появятся после запуска сеанса.";
                    return;
            }
        }

        private string Countdown(int timeout)
        {
            int seconds = Math.Max(0, (int)Math.Ceiling(timeout - startupClock.Elapsed.TotalSeconds));
            return "До тайм-аута " + seconds + " с.";
        }

        private string ConnectionData() { return "MCP URL: " + sessionUrl + "\r\nToken: " + sessionToken; }
        private string CopyBundle()
        {
            return ConnectionData() + "\r\n\r\n" + ArenaPrompt;
        }

        private void OnUi(Action callback)
        {
            if (!IsDisposed && IsHandleCreated)
                try { BeginInvoke(callback); } catch (InvalidOperationException) { }
        }

        private void Send(Dictionary<string, object> message)
        {
            workerInput.WriteLine(Discovery.Json.Serialize(message));
            workerInput.Flush();
        }

        private void Receive(Process process, string line)
        {
            if (worker != process) return;
            Dictionary<string, object> message;
            try { message = Discovery.Json.Deserialize<Dictionary<string, object>>(line); }
            catch (ArgumentException) { return; }
            switch (Discovery.Value(message, "event"))
            {
                case "connection":
                    int.TryParse(Discovery.Value(message, "localPort"), out int localPort);
                    VerifyConnection(process, Discovery.Value(message, "url"), Discovery.Value(message, "token"), localPort);
                    break;
                case "tunnel_registered":
                    tunnelRegistered = true;
                    if (tunnelInterrupted) ResumeTunnelCheck(process);
                    else if (clientInitialized) ConfirmClient();
                    break;
                case "tunnel_disconnected":
                    tunnelRegistered = clientInitialized = false;
                    if (connected || awaitingClient)
                    {
                        connected = awaitingClient = false;
                        tunnelInterrupted = true;
                        SetStatus("Туннель прерван", Theme.Error);
                        AddLog("Cloudflare потерял соединение с туннелем. Ждём переподключения.");
                        AddFeedback("");
                        RefreshControls();
                    }
                    break;
                case "client_ready":
                    clientInitialized = true;
                    ConfirmClient();
                    break;
                case "mcp_setup_requested":
                    string serverId = Discovery.Value(message, "server_id");
                    var entry = Catalog.SessionEntries(stateDirectory).FirstOrDefault(item => Catalog.SessionId(item) == serverId);
                    if (entry != null)
                    {
                        AddLog("MCP · запрошена локальная настройка " + serverId + ".");
                        OpenCatalog(false);
                        catalog.SelectEntry(entry.Name);
                    }
                    break;
                case "project_selected":
                    string selectedName = Discovery.Value(message, "name");
                    AddLog("Проект · подтверждён доступ на время сеанса.");
                    AddFeedback("Рабочий проект · " + selectedName);
                    break;
                case "editor":
                    editorReady = Discovery.Value(message, "ready") == "True";
                    editorStatus.Text = editorReady ? "Unreal MCP отвечает" : "Ожидание Unreal Editor…";
                    if (editorReady) AddLog("Unreal MCP готов.");
                    break;
                case "log": AddLog(Discovery.Value(message, "message")); break;
                case "error":
                    string error = Discovery.Value(message, "message");
                    StopSession("Ошибка сеанса");
                    AddFeedback(error, true);
                    break;
                case "approval": ShowApproval(Discovery.Value(message, "id"), Discovery.Value(message, "title"), Discovery.Value(message, "detail"),
                    Discovery.Value(message, "session_access") == "True"); break;
                case "approval_closed":
                    if (approvalId == Discovery.Value(message, "id"))
                    {
                        AddLog("Время на подтверждение истекло.");
                        CloseApproval();
                    }
                    break;
                case "render":
                    renderFolder = Discovery.Value(message, "folder");
                    bool success = Discovery.Value(message, "success") == "True";
                    AddLog(success ? "Blender · кадр готов" : "Blender · рендер завершился с ошибкой. Откройте render.log.");
                    openRenders.Text = success ? "Показать рендер" : "Показать журнал рендера";
                    openRenders.Visible = Directory.Exists(renderFolder);
                    break;
            }
        }

        private void ResumeTunnelCheck(Process process)
        {
            if (worker != process || !tunnelInterrupted || !tunnelRegistered || connectionCheck != null) return;
            tunnelInterrupted = false;
            AddLog("Cloudflare снова подключён. Перепроверяем публичный MCP.");
            VerifyConnection(process, sessionUrl, sessionToken, sessionLocalPort);
        }

        private async void VerifyConnection(Process process, string address, string token, int localPort)
        {
            if (worker != process || connectionCheck != null || connected) return;
            Uri uri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.AbsolutePath != "/mcp" ||
                uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.Host == "api.trycloudflare.com" ||
                !uri.Host.EndsWith(".trycloudflare.com", StringComparison.Ordinal) ||
                localPort < 1 || localPort > 65535 || String.IsNullOrEmpty(token))
            {
                StopSession("Ошибка сеанса");
                AddFeedback("Мост вернул неверный MCP URL. Перезапустите сеанс.", true);
                return;
            }
            SetStartupStage(StartupStage.CheckingLocal);
            AddLog("Адрес туннеля получен. Проверяем локальный мост и публичный HTTPS.");
            using (var check = CancellationTokenSource.CreateLinkedTokenSource(life.Token))
            {
                connectionCheck = check;
                check.CancelAfter(TimeSpan.FromSeconds(CheckTimeoutSeconds));
                string lastIssue = null;
                try
                {
                    var origin = new Uri("http://127.0.0.1:" + localPort + "/mcp");
                    string localIssue = await CheckSessionEndpoint(Loopback, origin, token, check.Token);
                    if (worker != process) return;
                    check.Token.ThrowIfCancellationRequested();
                    if (localIssue != null)
                    {
                        StopSession("Нет соединения");
                        AddFeedback("Локальный MCP не прошёл проверку. " + localIssue, true);
                        return;
                    }
                    AddLog("Локальный MCP отвечает. Проверяем публичный адрес.");
                    sessionUrl = address;
                    sessionToken = token;
                    sessionLocalPort = localPort;
                    ConfirmClient();
                    if (connected) return;
                    SetStartupStage(StartupStage.CheckingPublic);
                    await WaitForSessionEndpoint(publicProbe, uri, token, issue => {
                        lastIssue = issue;
                        AddLog("Публичный URL · " + issue);
                    }, check.Token);
                    if (worker != process || check.IsCancellationRequested) return;
                    SetConnected("Публичный MCP отвечает. Проверка токена пройдена.");
                }
                catch (OperationCanceledException)
                {
                    if (worker == process && !connected && !life.IsCancellationRequested)
                    {
                        if (!OfferArenaCheck(lastIssue))
                        {
                            StopSession("Нет соединения");
                            AddFeedback("Публичный MCP URL не прошёл проверку. " + (lastIssue ?? "Истекло время ожидания ответа HTTPS."), true);
                        }
                    }
                }
                finally
                {
                    if (connectionCheck == check)
                    {
                        connectionCheck = null;
                        ResumeTunnelCheck(process);
                    }
                }
            }
        }

        private bool OfferArenaCheck(string issue)
        {
            if (!tunnelRegistered || sessionUrl.Length == 0 || !String.Equals(issue, "GET без токена · " + ProbeTimeout, StringComparison.Ordinal))
                return false;
            SetStartupStage(StartupStage.None);
            awaitingClient = true;
            urlValue.Text = sessionUrl;
            SetStatus("Ожидает Арену", Theme.Muted);
            AddLog("Туннель открыт. Проверка HTTPS с этого ПК не ответила.");
            AddFeedback("");
            RefreshControls();
            return true;
        }

        private void ConfirmClient()
        {
            if (!clientInitialized || !tunnelRegistered || connected || sessionUrl.Length == 0) return;
            SetConnected("Внешний MCP-клиент подключился с действующим токеном.");
            connectionCheck?.Cancel();
        }

        private void SetConnected(string message)
        {
            bool wasAwaiting = awaitingClient;
            SetStartupStage(StartupStage.None);
            awaitingClient = false;
            connected = true;
            urlValue.Text = sessionUrl;
            SetStatus("Активно", Theme.Success);
            if (wasAwaiting) AddFeedback("");
            AddLog(message);
            RefreshControls();
        }

        internal static async Task WaitForSessionEndpoint(HttpClient client, Uri uri, string token, Action<string> issueChanged,
            CancellationToken cancellation)
        {
            string previous = null;
            while (true)
            {
                var issue = await CheckSessionEndpoint(client, uri, token, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (issue == null) return;
                if (issue != previous) issueChanged(issue);
                previous = issue;
                await Task.Delay(2000, cancellation);
            }
        }

        private const string ProbeTimeout = "истекло время ожидания ответа.";

        internal static async Task<string> CheckSessionEndpoint(HttpClient client, Uri uri, string token, CancellationToken cancellation)
        {
            string stage = "GET без токена";
            try
            {
                using (var anonymous = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation))
                {
                    if (anonymous.StatusCode != HttpStatusCode.Unauthorized) return ProbeHttpIssue(stage, anonymous);
                    if (!anonymous.Headers.WwwAuthenticate.Any(header => header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)))
                        return stage + " · HTTP 401 без запроса Bearer.";
                }
                stage = "MCP ping с токеном";
                using (var request = new HttpRequestMessage(HttpMethod.Post, uri))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    request.Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(request, cancellation))
                    {
                        if (!response.IsSuccessStatusCode) return ProbeHttpIssue(stage, response);
                        if (!String.Equals(response.Content?.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                            return stage + " · HTTP " + (int)response.StatusCode + ", ожидался JSON.";
                        var payload = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16384, RecursionLimit = 12 }
                            .Deserialize<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
                        bool valid = payload != null && Discovery.Value(payload, "jsonrpc") == "2.0" &&
                            payload.TryGetValue("id", out object id) && id is int number && number == 1 &&
                            !payload.ContainsKey("error") && payload.TryGetValue("result", out object result) &&
                            result is Dictionary<string, object>;
                        return valid ? null : stage + " · неожиданный ответ JSON-RPC.";
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { return stage + " · " + ProbeTimeout; }
            catch (HttpRequestException ex)
            {
                var webError = ex.InnerException as WebException;
                return stage + " · ошибка сети" + (webError == null ? "." : " (" + webError.Status + ").");
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            { return stage + " · ответ не удалось разобрать."; }
        }

        private static string ProbeHttpIssue(string stage, HttpResponseMessage response)
        {
            int code = (int)response.StatusCode;
            if (response.Headers.Contains("CF-Ray") && !response.Headers.Contains("X-Arena-Bridge"))
            {
                if (code == 530) return stage + " · HTTP 530. Cloudflare не смог открыть публичный адрес туннеля.";
                if (code == 502) return stage + " · HTTP 502. Cloudflare не получил корректный ответ от сервиса за туннелем.";
            }
            string source = response.Headers.Contains("X-Arena-Bridge") ? " · ответ локального моста" :
                response.Headers.Contains("CF-Ray") ? " · ответ через Cloudflare" : "";
            return stage + " · HTTP " + code + source + ".";
        }

        private void ShowApproval(string id, string title, string detail, bool sessionAccess)
        {
            AddLog("Запрос разрешения · " + title);
            CloseApproval();
            approvalId = id;
            var dialog = new Form { Text = "Разрешение Arena Bridge", Owner = this, ShowInTaskbar = false, TopMost = true,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(538, 236), BackColor = Theme.Surface, ForeColor = Theme.Text };
            approval = dialog;
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, Padding = new Padding(16), ColumnCount = 1 };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            panel.Controls.Add(Theme.Label(title, 14));
            TextBox path = Field("Действие"); path.Text = detail; path.Multiline = true; path.ScrollBars = ScrollBars.Vertical; path.Dock = DockStyle.Fill;
            panel.Controls.Add(path);
            panel.Controls.Add(Theme.Label("Запрос истекает через 25 секунд.", color: Theme.Muted));
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, FlowDirection = FlowDirection.RightToLeft };
            Button deny = Theme.Button("Отклонить"), allow = Theme.Button(sessionAccess ? "На время сеанса" : "Разрешить один раз", true);
            buttons.Controls.Add(deny); buttons.Controls.Add(allow); panel.Controls.Add(buttons);
            dialog.Controls.Add(panel);
            dialog.CancelButton = deny;
            dialog.ActiveControl = deny;
            allow.Click += (sender, args) => Respond(true);
            deny.Click += (sender, args) => Respond(false);
            dialog.FormClosed += (sender, args) => { if (approval == dialog) Respond(false); };
            dialog.Show(this);
        }

        private void Respond(bool allow)
        {
            string id = approvalId;
            CloseApproval();
            if (worker == null || id == null) return;
            try { Send(new Dictionary<string, object> { { "action", "approval" }, { "id", id }, { "allow", allow } }); }
            catch (IOException) { return; }
            catch (InvalidOperationException) { return; }
            AddLog(allow ? "Действие разрешено локально." : "Действие отклонено.");
        }

        private void CloseApproval()
        {
            Form current = approval;
            approval = null;
            approvalId = null;
            if (current != null && !current.IsDisposed) current.Close();
        }

        private void StopSession(string message)
        {
            var pendingCheck = connectionCheck;
            connectionCheck = null;
            pendingCheck?.Cancel();
            Process process = worker;
            if (process != null)
            {
                try { if (workerInput != null) Send(new Dictionary<string, object> { { "action", "stop" } }); } catch (IOException) { } catch (InvalidOperationException) { }
                try { if (workerInput != null) workerInput.Dispose(); } catch (IOException) { } catch (InvalidOperationException) { }
                workerInput = null;
                worker = null;
                Task.Run(() => {
                    using (process)
                        try { if (!process.WaitForExit(5500)) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                });
                AddLog(message + ".");
            }
            SetStartupStage(StartupStage.None);
            CloseApproval();
            connected = false;
            tunnelRegistered = tunnelInterrupted = clientInitialized = awaitingClient = false;
            sessionLocalPort = 0;
            sessionUrl = sessionToken = "";
            urlValue.Text = "";
            editorStatus.Text = "";
            bool failed = message == "Ошибка сеанса" || message == "Нет соединения";
            SetStatus(failed ? message : "Неактивно", failed ? Theme.Error : Theme.Muted);
            RefreshControls();
        }

        private void SetStatus(string value, Color color) { status.Text = "●  " + value; status.ForeColor = color; }
        private void AddFeedback(string value, bool error = false)
        {
            feedback.Text = value;
            feedback.ForeColor = error ? Theme.Error : Theme.Muted;
            if (error) AddLog(value);
        }
        private void AddLog(string value)
        {
            if (sessionToken.Length != 0) value = value.Replace(sessionToken, "[токен скрыт]");
            value = Regex.Replace(value, @"(?i)\b(Bearer\s+|(?:access[_-]?token|refresh[_-]?token|token)\s*[:=]\s*)[^\s&,]+", "$1[скрыт]");
            value = value.Replace('\r', ' ').Replace('\n', ' ');
            string entry = DateTime.Now.ToString("HH:mm:ss.fff") + "   " + value + Environment.NewLine;
            journalText.Append(entry);
            journalView?.AppendText(entry);
            if (journalFileUnavailable) return;
            try
            {
                if (journalWriter == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(journalPath));
                    journalWriter = new StreamWriter(new FileStream(journalPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false)) { AutoFlush = true };
                }
                journalWriter.Write(entry);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                journalFileUnavailable = true;
                AddLog("Файл журнала недоступен. Запись продолжается в окне.");
            }
        }
        private Control CreateOfferBanner()
        {
            const string promoCode = "TEMNO50";
            var banner = new TableLayoutPanel { Name = "vpnOffer", ColumnCount = 3, Dock = DockStyle.Fill,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.FromArgb(25, 30, 39),
                Padding = new Padding(12, 6, 8, 6), Margin = new Padding(0, 5, 0, 8) };
            banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            banner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            banner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var copyColor = Theme.Muted;
            var offer = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
            offer.Controls.Add(Theme.Label("TEMNO VPN · 7 дней в подарок", 11));
            offer.Controls.Add(Theme.Label("Затем 85 ₽/мес. с промокодом (−50%)", 9, copyColor));
            banner.Controls.Add(offer, 0, 0);
            var copy = Theme.Button("Промокод  " + promoCode);
            copy.ForeColor = copyColor;
            copy.BackColor = Theme.Surface;
            copy.AccessibleName = "Скопировать промокод " + promoCode;
            copy.Anchor = AnchorStyles.Right;
            copy.Click += (sender, args) => {
                try { Clipboard.SetText(promoCode); copy.Text = "✓  " + promoCode; }
                catch (System.Runtime.InteropServices.ExternalException) { AddFeedback("Не удалось скопировать промокод.", true); }
            };
            banner.Controls.Add(copy, 1, 0);
            var trial = Theme.Button("К VPN ↗");
            trial.ForeColor = copyColor;
            trial.Anchor = AnchorStyles.Right;
            trial.Click += (sender, args) => OpenWebPage("https://temnovpn.online/trial");
            banner.Controls.Add(trial, 2, 0);
            return banner;
        }

        private void OpenWebPage(string address)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) {
                MessageBox.Show(this, "Не удалось открыть браузер. Адрес: " + address, "Arena Bridge");
            }
        }

        private void ShowGuide()
        {
            MessageBox.Show(this,
                "1. Выберите рабочую папку и нажмите «Запустить сеанс».\r\n\r\n" +
                "2. Нажмите «Копировать данные». Откройте Arena в режиме агента. " +
                "Если доступен коннектор Arena Bridge, передайте ему MCP URL и токен текущего сеанса.\r\n\r\n" +
                "3. Начинайте работу. Скопируйте готовый промпт и вставьте его в чат или сразу опишите свою задачу.",
                "Инструкция Arena Bridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ShowVoiceSetup()
        {
            using (var dialog = new Form { Text = "Голосовой ввод для Arena", StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false, MinimizeBox = false, ClientSize = new Size(495, 360), MinimumSize = new Size(345, 225),
                AutoScaleMode = AutoScaleMode.Dpi, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.Font() })
            {
                dialog.HandleCreated += (sender, args) => Theme.ApplyWindowChrome(dialog);
                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, TabStop = true, AccessibleName = "Инструкция по диктовке" };
                var body = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    ColumnCount = 1, Padding = new Padding(18, 14, 18, 4), Margin = Padding.Empty };
                body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Action<string, float, Color> line = (value, size, color) => {
                    var label = Theme.Label(value, size, color);
                    label.Dock = DockStyle.Fill;
                    label.Margin = new Padding(0, 0, 0, 6);
                    body.Controls.Add(label);
                };
                line("Диктуйте промпты для Arena", 16, Theme.Text);
                line("Если привыкли давать задания голосом, Handy преобразует речь в текст и вставит промпт в поле чата Arena. Распознавание работает на вашем компьютере.", 11, Theme.Muted);
                line("1. Установите Handy", 12, Theme.Text);
                line("Разрешите доступ к микрофону и скачайте в Handy многоязычную модель Whisper.", 11, Theme.Muted);
                line("2. Выберите клавишу записи", 12, Theme.Text);
                line("В настройках Handy выберите удержание клавиши или два нажатия для начала и конца записи.", 11, Theme.Muted);
                line("3. Поставьте курсор и говорите", 12, Theme.Text);
                line("Индикатор покажет запись. Остановите её, дождитесь текста в поле и проверьте его перед отправкой.", 11, Theme.Muted);
                scroll.Controls.Add(body);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(18, 8, 8, 10),
                    BackColor = Theme.Surface, WrapContents = true };
                var launch = Theme.Button("Открыть Handy");
                launch.Click += (sender, args) => OpenHandy(dialog);
                var download = Theme.Button("Скачать Handy", true);
                download.Click += (sender, args) => OpenWebPage("https://github.com/cjpais/Handy/releases/latest");
                actions.Controls.AddRange(new Control[] { download, launch });
                dialog.Controls.Add(scroll);
                dialog.Controls.Add(actions);
                dialog.ShowDialog(this);
            }
        }

        private static void OpenHandy(IWin32Window owner)
        {
            foreach (var folder in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFiles })
            {
                string root = Environment.GetFolderPath(folder);
                if (string.IsNullOrEmpty(root)) continue;
                string executable = Path.Combine(root, "Handy", "handy.exe");
                if (!File.Exists(executable)) continue;
                try {
                    using (Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true })) { }
                    return;
                }
                catch (System.ComponentModel.Win32Exception) { }
            }
            MessageBox.Show(owner, "Откройте Handy через меню «Пуск». Если Handy ещё не установлен, нажмите «Скачать Handy».",
                "Голосовой ввод", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void Copy(string value, string confirmation)
        {
            try { if (value.Length > 0) { Clipboard.SetText(value); AddFeedback(confirmation); AddLog("Интерфейс · " + confirmation); } }
            catch (System.Runtime.InteropServices.ExternalException) { AddFeedback("Буфер обмена занят. Повторите копирование.", true); }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && (args[0] == "--snapshot" || args[0] == "--snapshot-catalog" || args[0] == "--snapshot-remote"))
            {
                using (Form window = args[0] == "--snapshot-remote"
                    ? (Form)new RemoteWindow("Пример MCP-сервера", "https://example.com/mcp") : new MainWindow())
                {
                    window.Opacity = 0;
                    window.Show();
                    if (args[0] == "--snapshot-catalog") ((MainWindow)window).OpenCatalog(false);
                    Application.DoEvents();
                    window.PerformLayout();
                    using (var bitmap = new Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                return;
            }
            using (var mutex = new Mutex(true, "Local\\ArenaBridge.Desktop", out bool isNew))
            {
                if (!isNew) { MessageBox.Show("Arena Bridge уже запущен.", "Arena Bridge"); return; }
                Application.Run(new MainWindow());
            }
        }
    }
}
