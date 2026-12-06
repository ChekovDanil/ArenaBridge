using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using ArenaBridge;

internal static class SessionUiMatrix
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(MainWindow window, string name, object value) { typeof(MainWindow).GetField(name, Fields).SetValue(window, value); }
    private static T Get<T>(MainWindow window, string name) { return (T)typeof(MainWindow).GetField(name, Fields).GetValue(window); }
    private static void Call(MainWindow window, string name, params object[] args) { typeof(MainWindow).GetMethod(name, Fields).Invoke(window, args); }
    private static void Stage(MainWindow window, string name)
    { Call(window, "SetStartupStage", Enum.Parse(typeof(MainWindow).GetNestedType("StartupStage", BindingFlags.NonPublic), name)); }
    private const string ApprovedPrompt = "Проверь, доступен ли в этом чате MCP-коннектор Arena Bridge. " +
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
    private static string ClipboardBundle(MainWindow window)
    { return (string)typeof(MainWindow).GetMethod("CopyBundle", Fields).Invoke(window, null); }
    private static void Require(bool ok, string action) { if (!ok) throw new Exception(action); }
    private static IEnumerable<Control> All(Control c) { return new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(All)); }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr value, IntPtr position);

    private static void CheckVoiceSetup(MainWindow window)
    {
        Exception failure = null;
        using (var timer = new Timer { Interval = 60 })
        {
            timer.Tick += (sender, args) => {
                var dialog = window.OwnedForms.Single(form => form.Text == "Голосовой ввод для Arena");
                timer.Stop();
                try
                {
                    dialog.Size = dialog.MinimumSize;
                    dialog.PerformLayout();
                    var scroll = All(dialog).OfType<Panel>().Single(panel => panel.AccessibleName == "Инструкция по диктовке");
                    Require(scroll.VerticalScroll.Visible, "voice instructions scroll at minimum size");
                    SendMessage(scroll.Handle, 0x020A, (IntPtr)(-120 << 16), IntPtr.Zero);
                    Require(scroll.AutoScrollPosition.Y < 0, "mouse wheel advances the instructions");
                    scroll.AutoScrollPosition = new Point(0, scroll.DisplayRectangle.Height);
                    var last = All(scroll).OfType<Label>().Last();
                    var bottom = scroll.PointToClient(last.PointToScreen(new Point(0, last.Height))).Y;
                    Require(bottom > 0 && bottom <= scroll.ClientSize.Height, "end of dictation instructions can be read");
                    foreach (var button in All(dialog).OfType<Button>())
                        Require(dialog.RectangleToScreen(dialog.ClientRectangle).Contains(button.RectangleToScreen(button.ClientRectangle)),
                            "voice setup action is visible: " + button.Text);
                }
                catch (Exception ex) { failure = ex; }
                finally { dialog.Close(); }
            };
            timer.Start();
            All(window).OfType<Button>().Single(button => button.Text == "Голосовой ввод для Arena").PerformClick();
        }
        if (failure != null) throw new InvalidOperationException("Voice setup failed.", failure);
    }

    private static void CheckLocalHelp(Button action, string title)
    {
        bool verified = false;
        using (var timer = new Timer { Interval = 60 })
        {
            timer.Tick += (sender, args) => {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == title + " · Как подключить");
                if (dialog == null) return;
                timer.Stop();
                var available = All(dialog).OfType<Button>().Where(button => button.Visible).Select(button => button.Text).ToArray();
                verified = available.Contains("Добавить в Codex") && available.Contains("Копировать команду Codex");
                dialog.Close();
            };
            timer.Start();
            action.PerformClick();
        }
        Require(verified, title + " shows the one-click setup and its manual fallback");
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 0 && args[0] == "--config")
        {
            FakeConnector(args);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string settings = Path.Combine(args[0], "desktop-settings");
        string first = Directory.CreateDirectory(Path.Combine(args[0], "Первый проект")).FullName;
        using (var window = new MainWindow(settings) { Opacity = 0 })
        {
            window.Show();
            CheckVoiceSetup(window);
            var start = Get<Button>(window, "start");
            var folder = All(window).OfType<RadioButton>().Single(button => button.Text == "Рабочая папка");
            var computer = All(window).OfType<RadioButton>().Single(button => button.Text == "Весь компьютер");
            Require(folder.Checked && !start.Enabled, "workspace is default and needs a folder");
            Require(!All(window).OfType<CheckBox>().Any(), "no local-mode checkbox");
            Require(!start.Font.Bold, "buttons use regular text");
            computer.Checked = true;
            Require(start.Enabled && !All(window).OfType<Label>().Single(label => label.AccessibleName == "Путь рабочей папки").Visible,
                "computer choice enables start and hides the folder input");
            folder.Checked = true;
            Require(!start.Enabled, "return to workspace restores folder gate");
            Call(window, "SelectWorkspace", first);
            Call(window, "SelectWorkspace", args[0]);
            folder = All(window).OfType<RadioButton>().Single(button => button.Text == "Рабочая папка");
            computer = All(window).OfType<RadioButton>().Single(button => button.Text == "Весь компьютер");

            var journalButton = Get<Button>(window, "journalButton");
            Require(journalButton.Text == "Журнал сеанса", "journal button has a plain title");
            for (int i = 0; i < 420; i++) Call(window, "AddLog", "Строка для проверки длины журнала " + i);
            journalButton.PerformClick();
            var journal = Get<Form>(window, "journal");
            journal.Opacity = 0;
            var log = Get<TextBox>(window, "journalView");
            Require(journal.Owner == window && log.Text.Contains("длины журнала 0") && log.Text.Contains("длины журнала 419"),
                "owned journal window shows full log");
            Call(window, "AddLog", "Новое событие в открытом журнале.");
            Require(log.Text.Contains("Новое событие"), "journal updates live");
            journal.Close();
            journalButton.PerformClick();
            journal = Get<Form>(window, "journal");
            journal.Opacity = 0;
            Require(Get<TextBox>(window, "journalView").Text.Contains("Новое событие"), "closing the journal preserves entries");
            journal.Close();

            computer.Checked = true;
            Set(window, "worker", new Process());
            Stage(window, "Preparing");
            Require(Get<Label>(window, "status").Text.Contains("Подготовка"), "startup preparation is shown");
            Stage(window, "CreatingTunnel");
            Call(window, "RefreshControls");
            var hint = Get<Label>(window, "connectionHint");
            string firstCountdown = hint.Text;
            Require(hint.Visible && firstCountdown.Contains("Cloudflare") && firstCountdown.Contains("75 с."),
                "tunnel wait has a countdown");
            Require(Get<Button>(window, "stop").Visible && Get<Button>(window, "stop").ForeColor == Theme.Error,
                "stop is available and red during connection");
            System.Threading.Thread.Sleep(1100);
            Application.DoEvents();
            Require(hint.Text != firstCountdown && hint.Text.Contains("До тайм-аута"), "countdown advances in the real status label");
            Stage(window, "CheckingLocal");
            Require(hint.Text.Contains("локальный мост") && hint.Text.Contains("60 с."), "local check starts the verification deadline");
            Stage(window, "CheckingPublic");
            Require(hint.Text.Contains("через интернет"), "public check has its own explanation");
            Stage(window, "None");
            Set(window, "connected", true);
            Set(window, "sessionUrl", "https://demo.example/mcp");
            Set(window, "sessionToken", "fixture-only-test-token");
            Get<Label>(window, "urlValue").Text = "https://demo.example/mcp";
            Call(window, "SetStatus", "Активно", Theme.Success);
            Call(window, "RefreshControls");
            Require(!computer.Enabled && !folder.Enabled, "active scope is locked");
            window.Size = window.MinimumSize;
            window.PerformLayout();
            var detailButtons = All(Get<TableLayoutPanel>(window, "connectionDetails")).OfType<Button>().ToArray();
            Require(detailButtons.Select(button => button.Text).SequenceEqual(new[] { "Копировать данные", "Копировать промпт и данные" }) &&
                detailButtons.All(button => button.Visible && button.Enabled && button.Width >= button.GetPreferredSize(Size.Empty).Width),
                "at minimum size the two complete actions appear below the rows");
            string pasteHint = Get<Label>(window, "pasteHint").Text;
            Require(pasteHint.Contains("режим агента") && pasteHint.Contains("прямо в чат") && Get<Label>(window, "status").ForeColor == Theme.Success,
                "active screen shows the green indicator and Arena instructions");
            string bundle = ClipboardBundle(window);
            Require(bundle == "MCP URL: https://demo.example/mcp\r\nToken: fixture-only-test-token\r\n\r\n" +
                ApprovedPrompt, "copy bundle contains only the URL, token and approved prompt");
            Call(window, "StopSession", "Сеанс остановлен");
            Require(computer.Enabled && Get<string>(window, "sessionToken") == "" && !Get<Timer>(window, "startupTimer").Enabled,
                "stop clears session and countdown and restores scope controls");
            var folderActions = All(window).OfType<Button>().Where(button => button.Text == "Изменить…" || button.Text == "Терминал").ToArray();
            Require(folderActions.Length == 2, "both workspace buttons exist");
            for (int i = 0; i < 10; i++)
            {
                computer.Checked = true;
                Require(folderActions.All(button => !button.Visible), "workspace buttons hidden in whole-computer mode");
                var failingWorker = new Process();
                Set(window, "worker", failingWorker);
                Call(window, "RefreshControls");
                Call(window, "Receive", failingWorker, Discovery.Json.Serialize(new {
                    @event = "error", message = "DNS не смог найти адрес Cloudflare. Проверьте сеть и повторите запуск."
                }));
                Require(computer.Enabled && start.Enabled && Get<Label>(window, "feedback").Text.StartsWith("DNS") &&
                    Get<Label>(window, "status").Text.Contains("Ошибка сеанса"), "tunnel error returns to a retryable session");
                folder.Checked = true;
                window.Update();
                Require(start.Enabled && folderActions.All(button => button.Visible && button.BackColor == Theme.Surface &&
                    !button.RectangleToScreen(button.ClientRectangle).IntersectsWith(computer.RectangleToScreen(computer.ClientRectangle))),
                    "workspace buttons redraw on a solid surface below scope controls");
            }
            window.ClientSize = new Size(872, 623);
            window.OpenCatalog(false);
            Require(Get<CatalogView>(window, "catalog").Visible, "catalog remains integrated");
            var setupButton = All(window).OfType<Button>().Single(button => button.Text == "Как подключить");
            Require(setupButton.Visible, "Playwright shows a setup action");
            CheckLocalHelp(setupButton, "Playwright");
            var catalogList = All(window).OfType<CatalogList>().Single();
            catalogList.SelectRow(1);
            Require(catalogList.Current.Title == "Chrome DevTools" && setupButton.Visible, "Chrome DevTools shows a setup action");
            CheckLocalHelp(setupButton, "Chrome DevTools");
            catalogList.SelectRow(2);
            Require(catalogList.Current.Title == "Context7" && setupButton.Text == "Подключить…", "remote MCP shows a different action");
            foreach (string service in new[] { "GitHub", "Supabase" })
            {
                int row = Array.FindIndex(catalogList.Entries.ToArray(), entry => entry.Title == service);
                Require(row >= 0, service + " is in the catalog");
                catalogList.SelectRow(row);
                Require(setupButton.Text == "Открыть в Arena ↗" && setupButton.Visible,
                    service + " offers its Arena connector");
            }

            var pcNav = Get<NavigationButton>(window, "pcMode");
            pcNav.PerformClick();
            var live = new Process();
            Set(window, "worker", live);
            Set(window, "sessionUrl", "https://fixture.trycloudflare.com/mcp");
            Set(window, "sessionToken", "fixture-token");
            const string timeout = "GET без токена · истекло время ожидания ответа.";
            Call(window, "RefreshControls");
            Call(window, "OfferArenaCheck", timeout);
            Require(!Get<Button>(window, "copyBoth").Visible, "copy actions stay hidden before tunnel registration");
            Call(window, "Receive", live, "{\"event\":\"tunnel_registered\"}");
            Call(window, "OfferArenaCheck", timeout);
            Require(Get<Button>(window, "copyBoth").Visible && !Get<bool>(window, "connected") &&
                Get<Label>(window, "status").Text.Contains("Ожидает Арену"), "registered tunnel stays available after client-side timeout");
            Require(Get<Button>(window, "copyPrompt").Visible && ClipboardBundle(window) ==
                "MCP URL: https://fixture.trycloudflare.com/mcp\r\nToken: fixture-token\r\n\r\n" +
                ApprovedPrompt, "copy bundle uses the same approved text while waiting for Arena");
            Require(pcNav.Enabled && Get<NavigationButton>(window, "catalogMode").Enabled, "both tabs enabled during a session");
            window.OpenCatalog(false);
            pcNav.PerformClick();
            Require(Get<Process>(window, "worker") == live && Get<Button>(window, "stop").Visible, "return to running session");
            Call(window, "Receive", live, "{\"event\":\"client_ready\"}");
            Require(Get<bool>(window, "connected") && !Get<bool>(window, "awaitingClient"), "authenticated external client confirms the session");
            var origin = new TcpListener(IPAddress.Loopback, 0);
            origin.Start();
            try
            {
                Set(window, "sessionLocalPort", ((IPEndPoint)origin.LocalEndpoint).Port);
                Call(window, "Receive", live, "{\"event\":\"tunnel_disconnected\"}");
                Require(!Get<bool>(window, "connected") && !Get<Button>(window, "copyPrompt").Visible &&
                    Get<Label>(window, "status").Text.Contains("Туннель прерван"), "lost connector hides the stale active session details");
                Call(window, "Receive", live, "{\"event\":\"tunnel_registered\"}");
                Require(Get<Label>(window, "status").Text.Contains("Проверяем мост") && Get<Timer>(window, "startupTimer").Enabled,
                    "re-registration starts a new check of the existing address");
                Call(window, "StopSession", "Сеанс остановлен");
            }
            finally { origin.Stop(); }
            window.OpenCatalog(false);

            var category = All(window).OfType<CategoryPicker>().Single();
            var menu = (ContextMenuStrip)typeof(CategoryPicker).GetField("menu", Fields).GetValue(category);
            var pcTab = All(window).OfType<NavigationButton>().Single(button => button.Text == "Компьютер");
            var oldLocation = window.Location;
            var buttonPoint = new Point(category.Width / 2, category.Height / 2);
            var screenPoint = category.PointToScreen(buttonPoint);
            var pointer = Control.MousePosition;
            window.Location += new Size(pointer.X - screenPoint.X, pointer.Y - screenPoint.Y);
            category.PerformClick();
            menu.Close(ToolStripDropDownCloseReason.AppClicked);
            Require(menu.Visible, "a press on the owner leaves dismissal to its click handler");
            category.PerformClick();
            Require(!menu.Visible, "second click closes the category menu");
            window.Location = oldLocation;
            using (var snapshot = new Bitmap(window.Width, window.Height))
            {
                for (int i = 0; i < category.Items.Count * 5; i++)
                {
                    pcTab.PerformClick();
                    window.OpenCatalog(false);
                    category.PerformClick();
                    Application.DoEvents();
                    Require(menu.Visible && menu.Items.Count == category.Items.Count, "category popup opens with all categories");
                    ((ToolStripMenuItem)menu.Items[i % category.Items.Count]).PerformClick();
                    menu.Close();
                    Require(category.SelectedIndex == i % category.Items.Count &&
                        ((ToolStripMenuItem)menu.Items[category.SelectedIndex]).Checked, "popup selection matches filter");
                    window.Refresh();
                    window.DrawToBitmap(snapshot, new Rectangle(0, 0, snapshot.Width, snapshot.Height));
                }
            }
        }
        using (var reopened = new MainWindow(settings) { Opacity = 0 })
        {
            reopened.Show();
            Require(Get<string>(reopened, "workPath") == args[0], "last workspace restored after restart");
            var recent = All(reopened).OfType<Button>().Single(button => button.Text == "Недавние");
            Require(recent.ContextMenuStrip.Items.Count == 2 && recent.ContextMenuStrip.Items[1].Text == first, "workspace menu shows earlier folder");
            recent.ContextMenuStrip.Items[1].PerformClick();
            Require(Get<string>(reopened, "workPath") == first, "selecting an earlier folder restores it");
        }
        using (var remote = new RemoteWindow("Context7", "https://mcp.context7.com/mcp") { Opacity = 0 })
        {
            remote.Show();
            foreach (string value in new[] { "", "fixture-token", "" })
            {
                var input = All(remote).OfType<TextBox>().Single(box => box.AccessibleName == "Токен сервиса");
                input.Text = value;
                remote.Refresh();
                var actions = All(remote).OfType<Button>().ToArray();
                Require(actions.Length == 3 && actions[2].Enabled == (value.Length != 0) &&
                    actions.All(button => button.BackColor.A == 255), "remote dialog buttons have solid backgrounds and correct states");
                Require(actions.SelectMany((left, i) => actions.Skip(i + 1).Select(right => left.Bounds.IntersectsWith(right.Bounds)))
                    .All(overlap => !overlap), "remote dialog buttons occupy separate cells");
                using (var image = new Bitmap(remote.Width, remote.Height))
                    remote.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
            }
        }
        Console.WriteLine("PASS session UI: timeout fallback, live navigation, recent folders, remote dialog, journal and catalog repaint.");
        if (args.Contains("--flow")) CheckLiveFlow(args[0]);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr command, IntPtr data);

    private const string FixtureHost = "arena-ui-fixture.trycloudflare.com";
    private static string RouteFile { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixture-route.txt"); } }

    private static void FakeConnector(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        System.Threading.Thread.Sleep(1200);
        File.WriteAllText(RouteFile, args[Array.IndexOf(args, "--url") + 1]);
        Console.WriteLine("https://" + FixtureHost);
        Console.WriteLine("INF Registered tunnel connection connIndex=0 protocol=http2");
        System.Threading.Thread.Sleep(TimeSpan.FromSeconds(30));
    }

    private sealed class FixtureRelay : HttpMessageHandler
    {
        private readonly HttpClient loopback = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        internal int InitialFailures;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellation)
        {
            Require(request.RequestUri.Host == FixtureHost, "public verification uses the address assigned by the connector");
            if (request.Method == HttpMethod.Get && InitialFailures == 0)
            {
                InitialFailures++;
                await Task.Delay(350, cancellation);
                var unavailable = new HttpResponseMessage(HttpStatusCode.BadGateway);
                unavailable.Headers.Add("CF-Ray", "fixture");
                return unavailable;
            }
            var origin = new Uri(File.ReadAllText(RouteFile));
            using (var forwarded = new HttpRequestMessage(request.Method, new Uri(origin, request.RequestUri.PathAndQuery)))
            {
                forwarded.Headers.Authorization = request.Headers.Authorization;
                forwarded.Headers.Add("CF-Ray", "fixture");
                if (request.Content != null)
                    forwarded.Content = new StringContent(await request.Content.ReadAsStringAsync(), Encoding.UTF8, "application/json");
                return await loopback.SendAsync(forwarded, cancellation);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) loopback.Dispose();
            base.Dispose(disposing);
        }
    }

    private static async Task Until(Func<bool> ready, string assertion)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.ElapsedMilliseconds > 12000) throw new Exception(assertion);
            await Task.Delay(25);
        }
    }

    private static void CheckLiveFlow(string root)
    {
        string state = Directory.CreateDirectory(Path.Combine(root, "flow-settings")).FullName;
        string workspace = Directory.CreateDirectory(Path.Combine(root, "flow-workspace")).FullName;
        File.WriteAllText(Path.Combine(state, "recent-workspaces.json"), Discovery.Json.Serialize(new[] { workspace }));
        Exception failure = null;
        using (var relay = new FixtureRelay())
        using (var client = new HttpClient(relay) { Timeout = TimeSpan.FromSeconds(5) })
        using (var window = new MainWindow(state, client) { Opacity = 0 })
        {
            window.Shown += async (sender, args) => {
                try { await ClickLiveFlow(window, client, relay, workspace); }
                catch (Exception ex) { failure = ex; }
                finally { window.Close(); }
            };
            Application.Run(window);
        }
        if (failure != null) throw new Exception("Interactive session flow failed.", failure);
        Console.WriteLine("PASS clicked through WinForms: confirmed native folder dialog, cancelled startup, opened catalog, recovered from a slow tunnel and 502, called workspace listing without a popup, and stopped.");
    }

    private static async Task ClickLiveFlow(MainWindow window, HttpClient client, FixtureRelay relay, string workspace)
    {
        uint currentProcess = (uint)Process.GetCurrentProcess().Id;
        var accept = Task.Run(async () => {
            IntPtr dialog = IntPtr.Zero;
            await Until(() => {
                dialog = FindWindow("#32770", "Рабочая папка");
                return dialog != IntPtr.Zero && GetWindowThreadProcessId(dialog, out uint owner) != 0 && owner == currentProcess;
            }, "native workspace dialog did not open");
            Require(PostMessage(dialog, 0x0111, (IntPtr)1, IntPtr.Zero), "workspace dialog accepted");
        });
        All(window).OfType<Button>().Single(button => button.Text == "Изменить…").PerformClick();
        await accept;
        Require(Get<string>(window, "workPath") == workspace, "folder was selected through the dialog");

        var start = Get<Button>(window, "start");
        var stop = Get<Button>(window, "stop");
        StartWithAccess(start, false);
        Require(Get<Process>(window, "worker") == null && start.Enabled, "dismissing access settings never starts the worker");
        StartWithAccess(start, true);
        Require(stop.Visible && Get<Label>(window, "status").Text.Contains("туннель"), "click starts the packaged bridge worker");
        int cancelledProcessId = Get<Process>(window, "worker").Id;
        stop.PerformClick();
        await Until(() => {
            try { using (var process = Process.GetProcessById(cancelledProcessId)) return process.HasExited; }
            catch (ArgumentException) { return true; }
        }, "cancelled worker did not stop");
        Require(start.Visible && start.Enabled && !stop.Visible, "stop restores the start button");

        StartWithAccess(start, true, "allow_write", "allow_app_inventory", "allow_execution");
        Get<NavigationButton>(window, "catalogMode").PerformClick();
        Require(Get<CatalogView>(window, "catalog").Visible, "catalog opens while the real worker starts");
        Get<NavigationButton>(window, "pcMode").PerformClick();
        Require(Get<Label>(window, "connectionHint").Text.Contains("До тайм-аута"), "start shows wait time");
        await Until(() => Get<Label>(window, "status").ForeColor == Theme.Success, "session did not become active after the simulated gateway failure");
        Require(relay.InitialFailures == 1 && Get<Button>(window, "copyPrompt").Enabled, "public verification retried and unlocked the data buttons");

        string listing = await CallThroughRelay(window, client, "pc_list_workspace", new Dictionary<string, object>());
        Require(listing.Contains("\"isError\": false") && Get<Form>(window, "approval") == null,
            "workspace listing completes without an approval dialog");
        foreach (var tool in new[] { "pc_create_folder", "pc_list_apps", "pc_run_check" })
        {
            string denied = await CallThroughRelay(window, client, tool, new Dictionary<string, object>());
            Require(denied.Contains("unavailable in the active profile") && Get<Form>(window, "approval") == null,
                "disabled permission prevents a direct call to " + tool);
        }
        string blender = await CallThroughRelay(window, client, "mcp_find_server", new { query = "Блендер" });
        Require(blender.Contains("\"isError\": false") && blender.Contains("arena/blender") && blender.Contains("bridge_adapter"),
            "the real worker can find the built-in adapter by name");
        string github = await CallThroughRelay(window, client, "mcp_find_server", new { query = "github/github-mcp-server" });
        Require(github.Contains("api.githubcopilot.com/mcp") && github.Contains("authentication_required") && github.Contains("true"),
            "the worker identifies the published HTTPS address and whether login is needed");
        string unknown = await CallThroughRelay(window, client, "mcp_open_setup", new { server_id = "https://example.invalid/mcp" });
        Require(unknown.Contains("\"isError\": true") && !Get<CatalogView>(window, "catalog").Visible,
            "a URL outside the curated directory does not open a setup card");
        string opened = await CallThroughRelay(window, client, "mcp_open_setup", new { server_id = "arena/blender" });
        Require(opened.Contains("\"isError\": false") && opened.Contains("setup_requested"), "the worker asks the app to show the selected card");
        await Until(() => Get<CatalogView>(window, "catalog").Visible &&
            All(window).OfType<CatalogList>().Single().Current?.Name == "arena/blender", "the requested Blender setup card did not appear");
        Get<NavigationButton>(window, "pcMode").PerformClick();
        Require(Get<bool>(window, "connected"), "opening setup leaves the active session running");
        stop.PerformClick();
        Require(start.Visible && !Get<Button>(window, "copyPrompt").Visible, "stopping hides the old session data");
    }

    private static void StartWithAccess(Button start, bool accept, params string[] disabled)
    {
        bool seen = false;
        using (var timer = new System.Windows.Forms.Timer { Interval = 30 })
        {
            timer.Tick += (sender, args) => {
                var dialog = Application.OpenForms.Cast<Form>().SingleOrDefault(form => form.Text == "Доступ на этот сеанс");
                if (dialog == null) return;
                timer.Stop();
                var options = All(dialog).OfType<CheckBox>().ToList();
                seen = options.Count == 4 && options.All(option => option.Checked);
                foreach (var option in options.Where(option => disabled.Contains(option.Name))) option.Checked = false;
                dialog.DialogResult = accept ? DialogResult.OK : DialogResult.Cancel;
            };
            timer.Start();
            start.PerformClick();
        }
        Require(seen, "session access asks before starting and all four permissions are selected by default");
    }

    private static async Task<string> CallThroughRelay(MainWindow window, HttpClient client, string name, object arguments)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Post, Get<string>(window, "sessionUrl")))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Get<string>(window, "sessionToken"));
            string payload = Discovery.Json.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments } });
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using (var response = await client.SendAsync(request))
            {
                Require(response.IsSuccessStatusCode, "tool call over the test tunnel returns an HTTP success");
                return await response.Content.ReadAsStringAsync();
            }
        }
    }
}
