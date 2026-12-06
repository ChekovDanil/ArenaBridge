using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ArenaBridge;

internal static class WindowsMatrix
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);

    private static void Require(bool expected, string message) { if (!expected) throw new Exception(message); }
    private static IEnumerable<Control> All(Control c) { return new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(All)); }
    private static async Task Until(Func<bool> ready, string assertion)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.ElapsedMilliseconds > 7000) throw new Exception(assertion);
            await Task.Delay(20);
        }
    }

    private sealed class Reply : HttpMessageHandler
    {
        private readonly HttpStatusCode gate;
        private readonly string body, media;
        private readonly bool cloudflare;
        internal int Posts;

        internal Reply(string body, HttpStatusCode gate = HttpStatusCode.Unauthorized, string media = "application/json", bool cloudflare = false)
        { this.body = body; this.gate = gate; this.media = media; this.cloudflare = cloudflare; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method == HttpMethod.Get)
            {
                Require(request.Headers.Authorization == null, "anonymous connectivity check sent a token");
                var response = new HttpResponseMessage(gate);
                if (cloudflare) response.Headers.Add("CF-Ray", "fixture");
                if (gate == HttpStatusCode.Unauthorized)
                    response.Headers.WwwAuthenticate.ParseAdd("Bearer");
                return Task.FromResult(response);
            }
            Posts++;
            Require(request.Headers.Authorization != null && request.Headers.Authorization.Scheme == "Bearer" &&
                request.Headers.Authorization.Parameter == "fixture-token", "authenticated ping lost its token");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, media) });
        }
    }

    private static async Task CheckTunnel()
    {
        var url = new Uri("https://arena-test.trycloudflare.com/mcp");
        var cases = new[] {
            (@"{""jsonrpc"":""2.0"",""id"":1,""result"":{}}", HttpStatusCode.Unauthorized, "application/json", true, 1),
            (@"{""jsonrpc"":""2.0"", ""id"":1, ""result"": { ""_meta"": {} }}", HttpStatusCode.Unauthorized, "application/json", true, 1),
            (@"{""jsonrpc"":""2.0"",""id"":2,""result"": {}}", HttpStatusCode.Unauthorized, "application/json", false, 1),
            (@"{""id"":1,""result"": {}}", HttpStatusCode.Unauthorized, "application/json", false, 1),
            (@"{""jsonrpc"":""2.0"",""id"":1,""result"":null}", HttpStatusCode.Unauthorized, "application/json", false, 1),
            (@"{""jsonrpc"":""2.0"",""id"":1,""result"":{},""error"":{}}", HttpStatusCode.Unauthorized, "application/json", false, 1),
            (@"{""jsonrpc"":""2.0"",""id"":1,""result"": {}}", HttpStatusCode.Unauthorized, "text/html", false, 1),
            ("{invalid", HttpStatusCode.Unauthorized, "application/json", false, 1),
            (@"{""jsonrpc"":""2.0"",""id"":1,""result"":{}}", HttpStatusCode.OK, "application/json", false, 0)
        };
        foreach (var item in cases)
        using (var handler = new Reply(item.Item1, item.Item2, item.Item3))
        using (var client = new HttpClient(handler))
        {
            var actual = await MainWindow.CheckSessionEndpoint(client, url, "fixture-token", CancellationToken.None);
            Require((actual == null) == item.Item4 && handler.Posts == item.Item5, "invalid tunnel decision for " + item.Item1);
        }
        foreach (var item in new[] { (502, "сервиса за туннелем"), (530, "публичный адрес туннеля") })
        using (var handler = new Reply("", (HttpStatusCode)item.Item1, cloudflare: true))
        using (var client = new HttpClient(handler))
        {
            string issue = await MainWindow.CheckSessionEndpoint(client, url, "fixture-token", CancellationToken.None);
            Require(issue.Contains("HTTP " + item.Item1) && issue.Contains(item.Item2) && handler.Posts == 0,
                "Cloudflare HTTP " + item.Item1 + " is reported without sending the token");
        }
        Console.WriteLine("PASS tunnel readiness: 11 cases including Cloudflare 502/530, matching JSON-RPC ID and authentication.");
    }

    private static void Wheel(CatalogList list, int delta)
    {
        SendMessage(list.Handle, 0x020A, new IntPtr((long)(ushort)(short)delta << 16), IntPtr.Zero);
    }

    private static async Task ClickDialog(string title, int command)
    {
        IntPtr dialog = IntPtr.Zero;
        await Until(() => (dialog = FindWindow("#32770", title)) != IntPtr.Zero, "folder picker did not open");
        PostMessage(dialog, 0x0111, (IntPtr)command, IntPtr.Zero);
    }

    private static async Task CheckCatalog(Form form, CatalogView view, string root, Func<int> requests)
    {
        var list = All(view).OfType<CatalogList>().Single();
        var category = All(view).OfType<CategoryPicker>().Single();
        var search = All(view).OfType<TextBox>().Single(c => c.AccessibleName == "Название MCP-сервера");
        var refresh = All(view).OfType<Button>().Single(c => c.Text == "Обновить");
        view.Open();
        await Until(() => list.Entries.Count == 101, "first registry page");
        CheckScrollSurface(list);
        int first = requests();
        await Task.Delay(650);
        Require(requests() == first, "registry preloaded an offscreen page");
        list.SelectRow(15);
        var selected = list.Current;
        Wheel(list, -120);
        Require(list.TopIndex > 0, "wheel down");
        Wheel(list, 120);
        Require(list.TopIndex == 0, "wheel up");
        SendMessage(list.Handle, 0x0100, (IntPtr)Keys.End, IntPtr.Zero);
        await Until(() => All(view).OfType<Label>().Any(c => c.Text.StartsWith("Реестр недоступен")), "visible network error at page boundary");
        Require(refresh.Text == "Повторить", "registry retry button");
        var beforeRetry = list.Current;
        refresh.PerformClick();
        await Until(() => list.Entries.Count == 181, "retry resumed cursor");
        Require(ReferenceEquals(beforeRetry, list.Current), "retry changed selection");
        SendMessage(list.Handle, 0x0100, (IntPtr)Keys.Home, IntPtr.Zero);
        Require(list.TopIndex == 0, "Home navigation");
        list.SelectRow(15);
        Require(ReferenceEquals(selected, list.Current), "original row was replaced");
        var bar = All(view).OfType<CatalogScrollBar>().Single();
        typeof(CatalogScrollBar).GetMethod("MoveThumb", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(bar, new object[] { bar.Height });
        Require(list.TopIndex >= list.LastTop - 1, "scrollbar drag could not reach bottom");
        typeof(CatalogScrollBar).GetMethod("MoveThumb", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(bar, new object[] { 0 });
        Require(list.TopIndex == 0, "scrollbar drag could not return to top");
        var all = list.Entries.Count;
        var curated = Catalog.Popular.Concat(Catalog.BuiltIn).Concat(Catalog.Services).ToArray();
        Size originalSize = form.ClientSize;
        form.ClientSize = new Size(420, 215);
        for (int i = 1; i < category.Items.Count; i++)
        {
            category.SelectedIndex = i;
            var expected = curated.Count(c => c.Category == (string)category.SelectedItem);
            Require(expected > 0 && list.Entries.Count == expected && list.Entries.All(c => c.Category == (string)category.SelectedItem),
                "wrong category contents: " + category.SelectedItem);
            for (int wheel = 0; wheel < expected; wheel++) Wheel(list, -120);
            Require(list.TopIndex == list.LastTop, "category scroll end");
            CheckScrollSurface(list);
            for (int wheel = 0; wheel < expected; wheel++) Wheel(list, 120);
            Require(list.TopIndex == 0, "category scroll start");
            Console.WriteLine("PASS category " + category.SelectedItem + " (" + expected + "), reached bottom and returned with wheel.");
        }
        form.ClientSize = originalSize;
        var searchStart = requests();
        search.Text = "not-a-yandex-service-xyz";
        await Until(() => list.Entries.Count == 0, "empty category search");
        Require(requests() == searchStart, "category search queried remote registry");
        view.RevealSaved("https://saved.example.com/mcp");
        Require(category.SelectedIndex == 0 && search.Text == "" && list.Current?.Saved == true, "saved URL hidden in category");
        var remove = All(view).OfType<Button>().Single(c => c.Text == "Удалить URL");
        remove.PerformClick();
        Require(Catalog.ReadSaved(Path.Combine(root, "mcp-urls.json")).Count == 0 && list.Entries.Count == all - 1, "saved URL removal");
        search.Text = "qz";
        await Until(() => All(view).OfType<Label>().Any(c => c.Text.Contains("минимум три")), "minimum search length");
        search.Text = "Audit global query";
        await Until(() => list.Entries.Count == 1 && list.Current?.Name == "registry/audit", "global registry search");
        search.Clear();
        await Until(() => list.Entries.Count == all - 1, "return to cached registry");
        int total = 100000;
        var entries = Enumerable.Range(0, total).Select(i => new CatalogEntry { Name = "s" + i, Title = "Fixture " + i }).ToArray();
        list.Replace(entries, total - 2, total - 12);
        Require(list.VirtualMode && list.VirtualListSize == total && list.TopIndex > 90000 && list.Current == entries[total - 2], "virtual list at scale");
        CheckScrollSurface(list);
        list.ScrollTo(0, false);
        Require(list.TopIndex == 0, "virtual list returned from large offset");
        Console.WriteLine("PASS catalog: wheel, keyboard, scrollbar, retries, filtering, saved URL, global search, 100000 virtual rows.");

        string title = "Arena Bridge test folder " + Guid.NewGuid().ToString("N");
        var dialog = Task.Run(() => ClickDialog(title, 1));
        Require(String.Equals(FolderPicker.Choose(form.Handle, title, root), root, StringComparison.OrdinalIgnoreCase), "native folder selection");
        await dialog;
        title += " cancel";
        dialog = Task.Run(() => ClickDialog(title, 2));
        Require(FolderPicker.Choose(form.Handle, title, root) == null, "native folder cancellation");
        await dialog;
        Console.WriteLine("PASS native folder picker selection and cancellation.");
    }

    private static void CheckScrollSurface(CatalogList list)
    {
        int viewportWidth = list.Parent.ClientSize.Width;
        Require(list.Right >= viewportWidth + SystemInformation.VerticalScrollBarWidth, "native scrollbar is inside the visible viewport");
        Require(list.Columns[0].Width == viewportWidth && list.ClientSize.Width >= viewportWidth, "column extends past the native client width");
        Require((GetWindowLong(list.Handle, -16) & 0x00100000) == 0, "native horizontal scrollbar is enabled");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args[0] == "--probe-worker")
        {
            using (var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(4) })
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            {
                string token = Console.ReadLine();
                try
                {
                    if (args.Length == 3)
                        MainWindow.WaitForSessionEndpoint(client, new Uri(args[1]), token, Console.WriteLine, deadline.Token).GetAwaiter().GetResult();
                    else
                    {
                        string issue = MainWindow.CheckSessionEndpoint(client, new Uri(args[1]), token, deadline.Token).GetAwaiter().GetResult();
                        if (issue != null) { Console.WriteLine(issue); return 1; }
                    }
                }
                catch (OperationCanceledException) { return 2; }
                Console.WriteLine("OK");
                return 0;
            }
        }
        CheckTunnel().GetAwaiter().GetResult();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var root = Path.Combine(Path.GetFullPath(args[0]), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Catalog.Save(Path.Combine(root, "mcp-urls.json"), new List<CatalogEntry> { Catalog.SavedEntry("https://saved.example.com/mcp") });
        int requests = 0, pageFailures = 0, exit = 1;
        using (var form = new Form { ClientSize = new Size(840, 600), Opacity = 0, BackColor = Theme.Bg })
        using (var view = new CatalogView(root, async (query, cursor, token) => {
            requests++;
            await Task.Delay(25, token);
            if (query.Length > 0)
            {
                var match = new CatalogPage();
                match.Entries.Add(new CatalogEntry { Name = "registry/audit", Title = query });
                return match;
            }
            if (cursor != null && pageFailures++ == 0) throw new HttpRequestException("test outage");
            var page = new CatalogPage { Next = cursor == null ? "page2" : null };
            for (int i = 0; i < 80; i++)
            {
                var name = (cursor == null ? "A" : "B") + i;
                page.Entries.Add(new CatalogEntry { Name = name, Title = "Registry " + name });
            }
            return page;
        }))
        {
            form.Controls.Add(view);
            form.Shown += async (sender, e) => {
                try { await CheckCatalog(form, view, root, () => requests); exit = 0; }
                catch (Exception ex) { Console.WriteLine(ex); }
                finally { form.Close(); }
            };
            Application.Run(form);
        }
        return exit;
    }
}
