using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ArenaBridge
{
    internal sealed class CatalogEntry
    {
        internal string Name, Title, Description, Version, Documentation, Repository, Mode, PackageTypes, Steps;
        internal string CodexSetup, CodexName, SetupRequirements;
        internal string[] Endpoints = new string[0];
        internal bool Saved;
        internal int Stars;
        internal string Category, Connection;
        public override string ToString() { return Title; }
    }

    internal static class CodexRegistration
    {
        internal static string Add(string name, string command)
        {
            try
            {
                string executable = FindOnPath("codex.exe") ?? FindOnPath("codex.cmd") ?? FindPackagedCli();
                if (executable == null) return "Codex CLI не найден. Установите Codex CLI, затем повторите.";
                if (FindOnPath("npx.cmd") == null && FindOnPath("npx.exe") == null)
                    return "npm не найден. Установите Node.js с npm, затем перезапустите Arena Bridge.";

                var servers = Discovery.Json.Deserialize<Dictionary<string, object>[]>(Run(executable, "mcp list --json"));
                if (servers == null) return "Не удалось прочитать список серверов Codex.";
                if (servers.Any(server => server.ContainsKey("name") && Equals(server["name"], name)))
                    return "В Codex уже есть запись «" + name + "». Проверьте её в настройках MCP.";

                Run(executable, "mcp add " + name + " " + command);
                return "Сервер добавлен. Перезапустите Codex и откройте новый сеанс.";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is TimeoutException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                return "Codex не сохранил настройку. Попробуйте выполнить команду в терминале.";
            }
        }

        private static string FindOnPath(string name)
        {
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string directory = entry.Trim().Trim('"');
                if (directory.Length < 3 || directory[1] != ':' || directory[2] != '\\') continue;
                string path = Path.Combine(directory, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private static string FindPackagedCli()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            try
            {
                return Directory.EnumerateDirectories(root, "OpenAI.Codex_*__2p2nqsd0c76g0")
                    .Select(path => new {
                        Path = Path.Combine(path, "app", "resources", "codex.exe"),
                        Version = Version.TryParse(Path.GetFileName(path).Split('_')[1], out var version) ? version : new Version()
                    })
                    .OrderByDescending(entry => entry.Version)
                    .Select(entry => entry.Path).FirstOrDefault(File.Exists);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        private static string Run(string executable, string arguments)
        {
            bool shim = executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
            var info = new ProcessStartInfo {
                FileName = shim ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : executable,
                Arguments = shim ? "/d /v:off /s /c \"\"%ARENA_BRIDGE_CODEX_CLI%\" " + arguments + "\"" : arguments,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (shim) info.EnvironmentVariables["ARENA_BRIDGE_CODEX_CLI"] = executable;
            using (var process = Process.Start(info))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15000))
                {
                    if (!process.HasExited) process.Kill();
                    throw new TimeoutException();
                }
                if (process.ExitCode != 0 || !Task.WaitAll(new Task[] { output, error }, 1000))
                    throw new InvalidOperationException("Codex MCP command failed.");
                return output.Result;
            }
        }
    }

    internal sealed class CatalogPage
    {
        internal readonly List<CatalogEntry> Entries = new List<CatalogEntry>();
        internal string Next;
    }

    internal sealed class CatalogFeed
    {
        private readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> cursors = new HashSet<string>(StringComparer.Ordinal);
        internal readonly List<CatalogEntry> Entries = new List<CatalogEntry>();
        internal string Cursor { get; private set; }
        internal bool Complete { get; private set; }

        internal CatalogEntry[] Append(CatalogPage page)
        {
            if (Complete || (!String.IsNullOrEmpty(page.Next) && !cursors.Add(page.Next)))
                throw new InvalidDataException("The registry repeated a page cursor.");
            var added = page.Entries.Where(entry => names.Add(entry.Name)).ToArray();
            Entries.AddRange(added);
            Cursor = page.Next;
            Complete = String.IsNullOrEmpty(Cursor);
            return added;
        }
    }

    internal static class Catalog
    {
        private const string Registry = "https://registry.modelcontextprotocol.io/v0.1/servers";
        private const int MaxResponse = 2 * 1024 * 1024;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = MaxResponse };

        internal static readonly CatalogEntry[] BuiltIn = {
            new CatalogEntry { Name = "arena/unreal", Title = "Unreal Engine", Mode = "unreal", Category = "Дизайн и 3D",
                Description = "Запускает выбранный проект в Unreal Editor с Unreal MCP. В Арене доступны снимок редактора, акторы, камера, ассеты и состояние Play In Editor.",
                Steps = "Нужна сборка Unreal Engine с плагинами Unreal MCP и Editor Toolset.\r\n1. Нажмите «Выбрать адаптер» и укажите проект .uproject.\r\n2. Запустите сеанс и скопируйте данные подключения в Арену.",
                Documentation = "https://dev.epicgames.com/documentation/unreal-engine/unreal-mcp-in-unreal-editor" },
            new CatalogEntry { Name = "arena/blender", Title = "Blender", Mode = "blender", Category = "Дизайн и 3D",
                Description = "Рендерит PNG-кадр выбранной сцены по запросу Арены. Запуск рендера подтверждается на этом ПК.",
                Steps = "Нужен установленный Blender.\r\n1. Нажмите «Выбрать адаптер» и укажите сцену .blend.\r\n2. Запустите сеанс и скопируйте данные подключения в Арену.",
                Documentation = "https://docs.blender.org/manual/en/latest/advanced/command_line/render.html" },
            new CatalogEntry { Name = "blender-lab/blender-mcp", Title = "Blender Lab MCP", Category = "Дизайн и 3D", Connection = "Локальная установка",
                Description = "Проект Blender Lab для Blender 5.1 и новее. Использует отдельное дополнение и сервер, который поддерживает выполнение Python внутри Blender.",
                Documentation = "https://www.blender.org/lab/mcp-server/", PackageTypes = "Дополнение Blender · MCPB" },
        };

        // Prioritized by work scenario, with GitHub stars from the 20 Nov 2026 snapshot.
        internal static readonly CatalogEntry[] Popular = {
            Featured("microsoft/playwright-mcp", "Playwright", 39921, "Браузер и тесты", "Проверка веб-интерфейсов в браузере.",
                steps: "Запускается на компьютере через MCP-клиент с поддержкой stdio. Прямое подключение к Arena не подтверждено.",
                codexName: "playwright", codexSetup: "-- cmd /d /c npx -y @playwright/mcp@latest", requirements: "Для запуска нужны Node.js 20 или новее и npm."),
            Featured("ChromeDevTools/chrome-devtools-mcp", "Chrome DevTools", 58439, "Браузер и тесты", "Консоль, сетевые запросы и производительность страницы.",
                steps: "Запускается на компьютере через MCP-клиент с поддержкой stdio. Прямое подключение к Arena не подтверждено.",
                codexName: "chrome-devtools", codexSetup: "-- cmd /d /c npx -y chrome-devtools-mcp@latest", requirements: "Для запуска нужны Node.js LTS с npm и актуальный Chrome."),
            Featured("upstash/context7", "Context7", 65156, "Код и документация", "Документация библиотек и примеры кода.", "https://mcp.context7.com/mcp"),
            Featured("github/github-mcp-server", "GitHub", 34608, "Код и документация", "Репозитории, задачи и пул-реквесты GitHub.", "https://api.githubcopilot.com/mcp/", "Нужен вход"),
            Featured("DeusData/codebase-memory-mcp", "Codebase Memory", 48905, "Код и документация", "Поиск по структуре проекта и связям в коде."),
            Featured("tirth8205/code-review-graph", "Code Review Graph", 32879, "Код и документация", "Граф связей в коде для проверки изменений."),
            Featured("oraios/serena", "Serena", 31547, "Код и документация", "Поиск символов и редактирование кода проекта."),
            Featured("ahujasid/mcp-for-blender", "Blender MCP", 35095, "Дизайн и 3D", "Работа со сценой Blender через дополнение сообщества."),
            Featured("czlonkowski/n8n-mcp", "n8n MCP", 23291, "Данные и автоматизация", "Поиск узлов и настройка рабочих процессов n8n."),
        };
        internal static readonly CatalogEntry[] Services = {
            Service("openai/docs", "OpenAI Docs", "Код и документация", "Документация OpenAI для работы с API и Codex.",
                "https://developers.openai.com/learn/docs-mcp", "https://developers.openai.com/mcp"),
            Service("gitlab/mcp", "GitLab", "Код и документация", "Проекты, задачи и merge requests.",
                "https://docs.gitlab.com/user/model_context_protocol/mcp_server/", connection: "Нужен вход"),
            Service("figma/mcp", "Figma", "Дизайн и 3D", "Данные макетов, компоненты и переменные.",
                "https://developers.figma.com/docs/figma-mcp-server/", connection: "Нужен вход",
                steps: "Откройте инструкцию Figma, выберите поддерживаемый клиент и войдите в ваш аккаунт."),
            Service("supabase/mcp", "Supabase", "Данные и автоматизация", "Работа с базой данных выбранного проекта.",
                "https://supabase.com/docs/guides/ai-tools/mcp", connection: "Нужен вход",
                steps: "В инструкции выберите проект Supabase и настройте доступ только на чтение, если нужны запросы и анализ."),
            Service("yandex/cloud-docs", "Yandex Cloud Docs", "Яндекс", "Поиск по официальной документации Yandex Cloud.",
                "https://yandex.cloud/ru/docs/overview/mcp-doc-server", "https://docs.mcp.cloud.yandex.net/mcp"),
            Service("yandex/tracker", "Яндекс Трекер", "Яндекс", "Задачи, очереди и проекты команды.",
                "https://www.yandex.ru/support/tracker/ru/user/mcp-server", connection: "Нужен вход",
                steps: "Откройте инструкцию Трекера. Настройте токен и заголовки организации в клиенте, который их поддерживает."),
            Service("yandex/wiki", "Яндекс Вики", "Яндекс", "Поиск и работа со страницами базы знаний.",
                "https://yandex.ru/support/wiki/ru/mcp", connection: "Нужен вход",
                steps: "Откройте инструкцию Вики и настройте OAuth-токен в MCP-клиенте."),
            Service("yandex/360", "Яндекс 360", "Яндекс", "Диск, Почта, Календарь и другие сервисы.",
                "https://yandex.ru/dev/yandex-360/mcp/ru/", connection: "Нужен вход",
                steps: "Выберите нужный сервис в инструкции Яндекс 360 и пройдите его настройку доступа."),
        };
        internal static IEnumerable<CatalogEntry> Curated { get { return Popular.Concat(BuiltIn).Concat(Services); } }

        internal static IEnumerable<CatalogEntry> SessionEntries(string stateDirectory)
        {
            if (stateDirectory == null) return Curated;
            try { return Curated.Concat(ReadSaved(Path.Combine(stateDirectory, "mcp-urls.json"))); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is InvalidOperationException || ex is System.Security.SecurityException) { return Curated; }
        }

        internal static string SessionId(CatalogEntry entry)
        {
            if (!entry.Saved) return entry.Name;
            using (var hash = SHA256.Create())
                return "saved/" + Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(entry.Name)))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        internal static object SessionDirectory(string stateDirectory = null)
        {
            return SessionEntries(stateDirectory).Select(entry => new {
                id = SessionId(entry), name = entry.Title, description = entry.Description,
                kind = entry.Mode != null ? "bridge_adapter" : entry.Endpoints.Length != 0 ? "remote_https" : "publisher_setup",
                urls = entry.Saved ? new string[0] : entry.Endpoints, documentation = entry.Documentation,
                authentication_required = entry.Connection == "Нужен вход"
            }).ToArray();
        }

        private static CatalogEntry Featured(string repo, string title, int stars, string category, string description,
            string url = null, string connection = null, string steps = null, string codexSetup = null, string requirements = null, string codexName = null)
        {
            var entry = Service("github/" + repo, title, category, description, "https://github.com/" + repo,
                url, connection ?? (url == null && codexSetup != null ? "Локальный MCP" : url == null ? "Локальная установка" : null), steps);
            entry.Stars = stars;
            entry.CodexSetup = codexSetup;
            entry.CodexName = codexName;
            entry.SetupRequirements = requirements;
            return entry;
        }
        private static CatalogEntry Service(string name, string title, string category, string description, string docs,
            string url = null, string connection = null, string steps = null)
        {
            return new CatalogEntry { Name = name, Title = title, Category = category, Description = description,
                Documentation = docs, Connection = connection, Steps = steps, Endpoints = url == null ? new string[0] : new[] { url } };
        }
        internal static bool AlreadyFeatured(CatalogEntry entry, string query)
        {
            return Popular.Concat(Services).Any(item => (entry.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) ||
                String.Equals((entry.Repository ?? entry.Documentation)?.TrimEnd('/'), item.Documentation, StringComparison.OrdinalIgnoreCase)) &&
                !entry.Endpoints.Except(item.Endpoints).Any() && Matches(item, query));
        }

        internal static bool Matches(CatalogEntry entry, string query)
        {
            return (entry.Title + " " + entry.Name + (entry.Category == null ? "" : " " + entry.Description))
                .IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string Https(string value, bool endpoint)
        {
            Uri uri;
            if (String.IsNullOrWhiteSpace(value) || value.Length > 1200 || value.IndexOfAny(new[] { '{', '}', '\\', '\r', '\n' }) >= 0 ||
                !Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns ||
                uri.IdnHost.IndexOf('.') < 0 || uri.IdnHost.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return null;
            if (endpoint && (uri.Fragment.Length != 0 || uri.Query.Length != 0)) return null;
            return uri.AbsoluteUri;
        }

        internal static async Task<CatalogPage> Search(string query, string cursor, CancellationToken cancellation)
        {
            string url = Registry + "?version=latest&limit=80";
            if (query.Length != 0) url += "&search=" + Uri.EscapeDataString(query);
            if (!String.IsNullOrEmpty(cursor)) url += "&cursor=" + Uri.EscapeDataString(cursor);
            using (var response = await Client.GetAsync(url, cancellation).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        private static Dictionary<string, object> Object(Dictionary<string, object> entry, string key)
        {
            object value;
            return entry != null && entry.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> entry, string key)
        {
            object value;
            return entry != null && entry.TryGetValue(key, out value) && value is IList
                ? ((IList)value).OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();
        }

        private static string Text(Dictionary<string, object> entry, string key, int max)
        {
            object value;
            string text = entry != null && entry.TryGetValue(key, out value) ? value as string : null;
            if (String.IsNullOrWhiteSpace(text)) return "";
            var clean = new string(text.Where(c => !Char.IsControl(c) || c == '\n' || c == '\t').Take(max).ToArray());
            return clean.Trim();
        }

        internal static CatalogPage Parse(string json)
        {
            var data = new JavaScriptSerializer { MaxJsonLength = MaxResponse, RecursionLimit = 40 }
                .Deserialize<Dictionary<string, object>>(json);
            object servers;
            if (data == null || !data.TryGetValue("servers", out servers) || !(servers is IList))
                throw new InvalidDataException("Invalid registry response.");
            var metadata = Object(data, "metadata");
            object next;
            string cursor = metadata != null && metadata.TryGetValue("nextCursor", out next) ? next as string : null;
            if (cursor != null && cursor.Length > 8192) throw new InvalidDataException("The registry returned an oversized cursor.");
            var page = new CatalogPage { Next = cursor };
            foreach (var record in Items(data, "servers"))
            {
                var server = Object(record, "server");
                string state = Text(Object(Object(record, "_meta"), "io.modelcontextprotocol.registry/official"), "status", 30);
                if (state.Length != 0 && state != "active") continue;
                string name = Text(server, "name", 255);
                if (name.Length == 0) continue;
                string title = Text(server, "title", 100);
                var endpoints = Items(server, "remotes").Where(remote => Text(remote, "type", 30) == "streamable-http")
                    .Select(remote => Https(Text(remote, "url", 1201), true)).Where(url => url != null).Distinct(StringComparer.Ordinal).Take(12).ToArray();
                var packages = Items(server, "packages").Select(package => Text(package, "registryType", 20))
                    .Where(x => x.Length != 0).Distinct().Take(8);
                // Registry commands, arguments and environment settings are metadata only.
                page.Entries.Add(new CatalogEntry { Name = name, Title = title.Length == 0 ? name : title,
                    Repository = Https(Text(Object(server, "repository"), "url", 1201), false), Version = Text(server, "version", 50), Description = Text(server, "description", 1800), Endpoints = endpoints,
                    Documentation = Https(Text(server, "websiteUrl", 1201), false) ??
                        Https(Text(Object(server, "repository"), "url", 1201), false) ??
                        "https://registry.modelcontextprotocol.io/?q=" + Uri.EscapeDataString(name),
                    PackageTypes = String.Join(", ", packages) });
            }
            return page;
        }

        internal static List<CatalogEntry> ReadSaved(string path)
        {
            if (!File.Exists(path)) return new List<CatalogEntry>();
            var info = new FileInfo(path);
            if (info.Length > MaxResponse) throw new InvalidDataException("Saved URLs exceed the supported size.");
            var urls = new JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(path)) ?? new string[0];
            return urls.Select(url => Https(url, true)).Where(url => url != null).Distinct(StringComparer.Ordinal)
                .Take(100).Select(SavedEntry).ToList();
        }

        internal static CatalogEntry SavedEntry(string url)
        {
            return new CatalogEntry { Name = url, Title = new Uri(url).Host, Endpoints = new[] { url }, Saved = true,
                Description = "Вставьте этот HTTPS-адрес в поле MCP URL в Арене. Для сервиса с авторизацией используйте его собственный способ входа." };
        }

        internal static void Save(string path, List<CatalogEntry> saved)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(saved.Select(entry => entry.Name).ToArray()), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal sealed class CatalogList : ListView
    {
        internal event Action Scrolled;
        private readonly List<CatalogEntry> entries = new List<CatalogEntry>();
        private readonly ImageList rowSpacing;
        private int wheelRemainder;

        internal CatalogList()
        {
            View = View.Details;
            HeaderStyle = ColumnHeaderStyle.None;
            FullRowSelect = true;
            MultiSelect = false;
            HideSelection = false;
            VirtualMode = true;
            DoubleBuffered = true;
            OwnerDraw = true;
            Columns.Add("");
            rowSpacing = new ImageList { ImageSize = new Size(1, 34) };
            SmallImageList = rowSpacing;
            RetrieveVirtualItem += (sender, args) =>
                args.Item = new ListViewItem(args.ItemIndex < entries.Count ? entries[args.ItemIndex].Title : "");
        }

        internal IReadOnlyList<CatalogEntry> Entries { get { return entries; } }
        internal int SelectedIndex { get { return SelectedIndices.Count == 0 ? -1 : SelectedIndices[0]; } }
        internal CatalogEntry Current { get { return SelectedIndex < 0 || SelectedIndex >= entries.Count ? null : entries[SelectedIndex]; } }
        private int RowHeight { get { return IsHandleCreated && VirtualListSize > 0 ? Math.Max(1, GetItemRect(0).Height) : 36; } }
        internal int VisibleRows { get { return Math.Max(1, ClientSize.Height / RowHeight); } }
        internal int LastTop { get { return Math.Max(0, entries.Count - VisibleRows); } }
        internal int TopIndex { get { return !IsHandleCreated || entries.Count == 0 ? 0 : SendMessage(Handle, 0x1027, IntPtr.Zero, IntPtr.Zero).ToInt32(); } }

        internal void Replace(CatalogEntry[] items, int selection, int top)
        {
            BeginUpdate();
            try
            {
                SelectedIndices.Clear();
                entries.Clear();
                entries.AddRange(items);
                VirtualListSize = entries.Count;
                if (selection >= 0) SelectRow(selection);
            }
            finally { EndUpdate(); }
            ScrollTo(top, false);
            Invalidate();
        }

        internal void Append(CatalogEntry[] items)
        {
            if (items.Length == 0) return;
            entries.AddRange(items);
            VirtualListSize = entries.Count;
            if (SelectedIndex < 0) SelectRow(0);
            Invalidate();
        }

        internal void SelectRow(int index)
        {
            if (index < 0 || index >= entries.Count) return;
            SelectedIndices.Clear();
            SelectedIndices.Add(index);
            Items[index].Focused = true;
        }

        internal void ScrollTo(int row, bool notify = true)
        {
            if (entries.Count == 0 || !IsHandleCreated) return;
            int target = Math.Min(LastTop, Math.Max(0, row));
            if (Math.Abs(target - TopIndex) > VisibleRows) EnsureVisible(target);
            int offset = (target - TopIndex) * RowHeight;
            if (offset != 0) SendMessage(Handle, 0x1014, IntPtr.Zero, (IntPtr)offset);
            if (notify) Scrolled?.Invoke();
        }

        internal void FitViewport(Size viewport)
        {
            // The parent clips the gutter even when Windows draws its own vertical bar.
            int gutter = SystemInformation.VerticalScrollBarWidth + 4;
            int columnWidth = Math.Max(1, viewport.Width);
            if (columnWidth < Columns[0].Width) Columns[0].Width = columnWidth;
            Size = new Size(viewport.Width + gutter, viewport.Height);
            Columns[0].Width = columnWidth;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) rowSpacing.Dispose();
        }

        protected override void WndProc(ref Message message)
        {
            const int printWindow = 0x0317, printNonClient = 0x02;
            if (message.Msg == printWindow)
                message.LParam = new IntPtr(message.LParam.ToInt64() & ~printNonClient);
            if (message.Msg == 0x020A)
            {
                wheelRemainder += unchecked((short)(message.WParam.ToInt64() >> 16));
                int turns = wheelRemainder / 120;
                wheelRemainder %= 120;
                int lines = SystemInformation.MouseWheelScrollLines;
                if (turns != 0 && lines != 0) ScrollTo(TopIndex - turns * (lines < 0 ? VisibleRows : lines));
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
            if (message.Msg == 0x0115 || message.Msg == 0x0100) Scrolled?.Invoke();
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    }

    internal sealed class CategoryPicker : Button
    {
        private readonly ContextMenuStrip menu;
        private int selectedIndex;

        internal CategoryPicker(string accessibleName, params string[] labels)
        {
            AccessibleName = accessibleName;
            AccessibleRole = AccessibleRole.ButtonDropDown;
            Height = 30;
            Margin = new Padding(0, 0, 10, 0);
            Padding = new Padding(10, 0, 24, 0);
            FlatStyle = FlatStyle.Flat;
            AutoEllipsis = true;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = FlatAppearance.MouseDownBackColor = Theme.Selected;
            UseVisualStyleBackColor = false;
            BackColor = Theme.Field;
            ForeColor = Theme.Text;
            Font = Theme.Font();
            TextAlign = ContentAlignment.MiddleLeft;
            Cursor = Cursors.Hand;
            Items = Array.AsReadOnly(labels);
            menu = CreateMenu(Font);
            menu.Closing += (sender, args) => {
                // Let this button handle the press that would otherwise dismiss the menu before Click.
                if (args.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                    RectangleToScreen(ClientRectangle).Contains(MousePosition))
                    args.Cancel = true;
            };
            foreach (string label in Items)
            {
                var item = new ToolStripMenuItem(label) { ForeColor = Theme.Text, Padding = new Padding(6, 3, 10, 3) };
                int index = menu.Items.Count;
                item.Click += (sender, args) => SelectedIndex = index;
                menu.Items.Add(item);
            }
            Text = Items[0];
            ((ToolStripMenuItem)menu.Items[0]).Checked = true;
        }

        internal IReadOnlyList<string> Items { get; }
        internal static ContextMenuStrip CreateMenu(Font font)
        {
            return new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true, Font = font,
                Renderer = new CategoryRenderer() };
        }
        internal string SelectedItem { get { return Items[selectedIndex]; } }
        internal event EventHandler SelectedIndexChanged;
        internal int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                if (selectedIndex == value) return;
                ((ToolStripMenuItem)menu.Items[selectedIndex]).Checked = false;
                selectedIndex = value;
                ((ToolStripMenuItem)menu.Items[selectedIndex]).Checked = true;
                Text = SelectedItem;
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (menu.Visible)
            {
                menu.Close();
                return;
            }
            menu.MinimumSize = new Size(Width, 0);
            menu.Show(this, new Point(0, Height + 3));
            menu.Items[selectedIndex].Select();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Alt && e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                PerformClick();
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int x = Width - 14, y = Height / 2;
            using (var pen = new Pen(Theme.Muted, 1.5f))
                e.Graphics.DrawLines(pen, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) menu?.Dispose();
            base.Dispose(disposing);
        }

        private sealed class CategoryRenderer : ToolStripProfessionalRenderer
        {
            internal CategoryRenderer() : base(new CategoryColors()) { RoundedEdges = false; }

            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var box = e.ImageRectangle;
                int x = box.Left + box.Width / 2, y = box.Top + box.Height / 2;
                using (var pen = new Pen(Theme.Accent, 1.5f))
                    e.Graphics.DrawLines(pen, new[] { new Point(x - 4, y), new Point(x - 1, y + 3), new Point(x + 4, y - 3) });
            }
        }

        private sealed class CategoryColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
            public override Color MenuBorder { get { return Theme.Field; } }
            public override Color MenuItemSelected { get { return Theme.Selected; } }
            public override Color MenuItemBorder { get { return Theme.Selected; } }
        }
    }

    internal sealed class CatalogScrollBar : Control
    {
        private readonly CatalogList list;
        private int grabOffset;

        internal CatalogScrollBar(CatalogList list)
        {
            this.list = list;
            Dock = DockStyle.Right;
            Width = 12;
            BackColor = Theme.Surface;
            AccessibleName = "Прокрутка серверов MCP";
            AccessibleRole = AccessibleRole.ScrollBar;
            TabStop = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        private int TrackHeight { get { return Math.Max(0, Height - 8); } }
        private int ThumbHeight { get { return Math.Min(TrackHeight, Math.Max(24, TrackHeight * list.VisibleRows / Math.Max(1, list.Entries.Count))); } }
        private int ThumbTop { get { return 4 + (TrackHeight - ThumbHeight) * list.TopIndex / Math.Max(1, list.LastTop); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (list.LastTop == 0 || TrackHeight < 6) return;
            using (var thumb = new Pen(Color.FromArgb(100, 100, 100), 5))
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                thumb.StartCap = thumb.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                e.Graphics.DrawLine(thumb, Width / 2, ThumbTop + 3, Width / 2, ThumbTop + ThumbHeight - 3);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || list.LastTop == 0) return;
            grabOffset = e.Y >= ThumbTop && e.Y < ThumbTop + ThumbHeight ? e.Y - ThumbTop : ThumbHeight / 2;
            Capture = true;
            MoveThumb(e.Y);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Capture) MoveThumb(e.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; }

        private void MoveThumb(int pointer)
        {
            int travel = Math.Max(1, TrackHeight - ThumbHeight);
            int offset = Math.Max(0, Math.Min(travel, pointer - grabOffset - 4));
            list.ScrollTo((int)Math.Round((double)offset * list.LastTop / travel));
        }
    }

    internal sealed class CatalogView : UserControl
    {
        private readonly TextBox search;
        private readonly CatalogList names;
        private readonly ComboBox addresses;
        private readonly CategoryPicker category;
        private readonly Label title, meta, notice, details;
        private readonly Button select, source, refresh, forget, checkDirect;
        private readonly CatalogScrollBar scrollBar;
        private readonly string savedPath;
        private readonly Action<string> log;
        private readonly RowStyle addressesRow;
        private List<CatalogEntry> saved = new List<CatalogEntry>();
        private CatalogFeed browseFeed = new CatalogFeed();
        private CatalogFeed feed;
        private readonly HashSet<string> displayedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource request;
        private readonly Func<string, string, CancellationToken, Task<CatalogPage>> searchRegistry;
        private readonly System.Windows.Forms.Timer debounce;
        private string query = "";
        private bool canFetch, failed, started;
        internal event Action<string> AdapterSelected;
        internal event Action SavedChanged;
        internal void ShowNotice(string message) { notice.Text = message; }

        internal CatalogView(string stateDirectory, Func<string, string, CancellationToken, Task<CatalogPage>> searchRegistry = null,
            Action<string> log = null)
        {
            this.log = log;
            feed = browseFeed;
            this.searchRegistry = searchRegistry ?? Catalog.Search;
            savedPath = Path.Combine(stateDirectory, "mcp-urls.json");
            Dock = DockStyle.Fill;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Font();

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(0, 0, 0, 4) };
            foreach (int height in new[] { 48, 42, 40 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);
            var heading = Theme.Label("Каталог MCP", Theme.TitleSize);
            heading.Anchor = AnchorStyles.Left;
            layout.Controls.Add(heading, 0, 0);

            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
                Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 4) };
            searchRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            search = Input("Название MCP-сервера"); search.MaxLength = 100;
            var fieldBody = Theme.InputSurface(search);
            fieldBody.Dock = DockStyle.Fill;
            fieldBody.Margin = new Padding(0, 0, 8, 0);
            refresh = Theme.Button("Обновить");
            Button manual = Theme.Button("Добавить URL");
            refresh.Dock = manual.Dock = DockStyle.Fill;
            manual.Margin = Padding.Empty;
            refresh.Click += (sender, args) => {
                log?.Invoke("Каталог MCP · запрошено обновление.");
                if (failed && String.Equals(search.Text.Trim(), query, StringComparison.Ordinal)) { failed = false; LoadPages(); }
                else { if (search.Text.Trim().Length == 0) browseFeed = new CatalogFeed(); ResetSearch(); }
            };
            manual.Click += (sender, args) => AddManual();
            var searchLabel = Theme.Label("Поиск MCP", color: Theme.Muted);
            searchLabel.Anchor = AnchorStyles.Left; searchLabel.Margin = new Padding(0, 0, 12, 0);
            searchRow.Controls.Add(searchLabel, 0, 0); searchRow.Controls.Add(fieldBody, 1, 0);
            searchRow.Controls.Add(refresh, 2, 0); searchRow.Controls.Add(manual, 3, 0);
            layout.Controls.Add(searchRow, 0, 1);
            debounce = new System.Windows.Forms.Timer { Interval = 320 };
            debounce.Tick += (sender, args) => ResetSearch();
            search.TextChanged += (sender, args) => {
                CancelRequest();
                canFetch = false;
                debounce.Stop(); debounce.Start();
                UpdateStatus();
            };
            search.KeyDown += (sender, args) => {
                if (args.KeyCode != Keys.Enter) return;
                args.SuppressKeyPress = true;
                ResetSearch();
            };

            var countRow = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4), ColumnCount = 2 };
            countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
            countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            category = new CategoryPicker("Категория каталога MCP", "Все серверы", "Код и документация",
                "Браузер и тесты", "Дизайн и 3D", "Данные и автоматизация", "Яндекс");
            category.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            notice = Theme.Label("", color: Theme.Muted); notice.AutoSize = false; notice.AutoEllipsis = true;
            notice.Dock = DockStyle.Fill; notice.TextAlign = ContentAlignment.MiddleRight;
            countRow.Controls.Add(category, 0, 0); countRow.Controls.Add(notice, 1, 0);
            layout.Controls.Add(countRow, 0, 2);

            var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            names = new CatalogList {
                BackColor = Theme.Surface, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, AccessibleName = "Серверы MCP" };
            scrollBar = new CatalogScrollBar(names);
            var listPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = new Padding(0, 0, 11, 0) };
            var viewport = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            viewport.Controls.Add(names);
            viewport.ClientSizeChanged += (sender, args) => names.FitViewport(viewport.ClientSize);
            names.FitViewport(viewport.ClientSize);
            listPanel.Controls.Add(viewport);
            listPanel.Controls.Add(scrollBar);
            names.DrawSubItem += DrawEntry;
            names.SelectedIndexChanged += (sender, args) => ShowEntry();
            names.DoubleClick += (sender, args) => UseSelected();
            names.Scrolled += () => {
                scrollBar.Invalidate();
                if (!failed && NearEnd) LoadPages();
            };
            names.SizeChanged += (sender, args) => scrollBar.Invalidate();
            cards.Controls.Add(listPanel, 0, 0);

            var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty,
                Padding = new Padding(16, 14, 14, 12), BackColor = Theme.Surface };
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            addressesRow = new RowStyle(SizeType.Absolute, 0);
            card.RowStyles.Add(addressesRow);
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            title = Theme.Label("", 15); title.AutoSize = false; title.AutoEllipsis = true; title.Dock = DockStyle.Fill;
            meta = Theme.Label("", color: Theme.Muted); meta.AutoSize = false; meta.AutoEllipsis = true; meta.Dock = DockStyle.Fill;
            details = Theme.Label("");
            details.AutoEllipsis = true;
            details.Margin = new Padding(0, 0, 0, 14);
            card.ClientSizeChanged += (sender, args) => {
                details.MaximumSize = new Size(Math.Max(1, card.ClientSize.Width - card.Padding.Horizontal), details.Font.Height * 6);
            };
            details.AccessibleName = "Описание сервера";
            addresses = Theme.Selection("MCP URL");
            addresses.Margin = Padding.Empty;
            addresses.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            select = Theme.Button("Выбрать", true); source = Theme.Button("Инструкция"); forget = Theme.Button("Удалить URL");
            select.Click += (sender, args) => UseSelected(); source.Click += (sender, args) => OpenSource(); forget.Click += (sender, args) => RemoveSelected();
            checkDirect = Theme.Button("Проверить URL");
            checkDirect.Click += (sender, args) => UseSelected(checkUrl: true);
            actions.Controls.AddRange(new Control[] { select, checkDirect, source, forget });
            card.Controls.Add(title, 0, 0); card.Controls.Add(meta, 0, 1); card.Controls.Add(details, 0, 2);
            card.Controls.Add(addresses, 0, 3); card.Controls.Add(actions, 0, 4);
            cards.Controls.Add(card, 1, 0);
            layout.Controls.Add(cards, 0, 3);

            try { saved = Catalog.ReadSaved(savedPath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException)
            { notice.Text = "Сохранённые адреса не удалось прочитать."; }
            category.SelectedIndexChanged += (sender, args) => {
                log?.Invoke("Каталог MCP · выбрана категория " + category.SelectedItem + ".");
                ResetSearch();
            };
            Display();
            UpdateStatus();
        }

        internal void Open(bool loadOnline = true)
        {
            if (names.Current == null && names.Entries.Count > 0) names.SelectRow(0);
            if (!loadOnline) return;
            if (started) { if (!failed && NearEnd) LoadPages(); return; }
            started = true;
            ResetSearch();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { debounce?.Dispose(); CancelRequest(); }
            base.Dispose(disposing);
        }

        private static TextBox Input(string label)
        {
            return new TextBox { AccessibleName = label, BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Font() };
        }

        private CatalogEntry Current { get { return names.Current; } }

        private void DrawEntry(object sender, DrawListViewSubItemEventArgs args)
        {
            if (args.ItemIndex < 0 || args.ItemIndex >= names.Entries.Count) return;
            var item = names.Entries[args.ItemIndex];
            bool selected = args.ItemIndex == names.SelectedIndex;
            using (var brush = new SolidBrush(selected ? Theme.Selected : Theme.Surface)) args.Graphics.FillRectangle(brush, args.Bounds);
            if (selected)
                using (var marker = new SolidBrush(Theme.Accent)) args.Graphics.FillRectangle(marker, args.Bounds.X, args.Bounds.Y + 7, 2, args.Bounds.Height - 14);
            var heading = Rectangle.Inflate(args.Bounds, -12, 0);
            var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(args.Graphics, item.Title, Font, heading, Theme.Text, flags);
        }

        private static string Kind(CatalogEntry entry)
        {
            if (entry.Mode != null) return "Встроенный адаптер";
            if (entry.Saved) return "Мой URL";
            return entry.Connection ?? (entry.Endpoints.Length > 0 ? "Готовый URL" : "По инструкции автора");
        }

        private void Display(string prefer = null)
        {
            string previous = prefer ?? Current?.Name;
            displayedNames.Clear();
            var cached = query.Length == 0 ? Enumerable.Empty<CatalogEntry>() : browseFeed.Entries.Where(entry => Catalog.Matches(entry, query));
            var curated = Catalog.Curated;
            var candidates = category.SelectedIndex == 0
                ? curated.Concat(saved).Where(entry => Catalog.Matches(entry, query))
                    .Concat(cached.Concat(feed.Entries).Where(entry => !Catalog.AlreadyFeatured(entry, query)))
                : curated.Where(entry => entry.Category == (string)category.SelectedItem && Catalog.Matches(entry, query));
            var visible = candidates.Where(entry => displayedNames.Add(entry.Name)).ToArray();
            int oldTop = names.TopIndex;
            int index = Array.FindIndex(visible, entry => entry.Name == previous);
            names.Replace(visible, visible.Length == 0 ? -1 : Math.Max(0, index), prefer == null ? oldTop : 0);
            if (prefer != null && index >= 0) names.ScrollTo(index, false);
            UpdateStatus();
            ShowEntry();
        }

        internal void SelectEntry(string id)
        {
            search.Clear();
            if (category.SelectedIndex == 0) ResetSearch();
            else category.SelectedIndex = 0;
            Display(id);
        }

        private void ShowEntry()
        {
            CatalogEntry item = Current;
            title.Text = item?.Title ?? "Выберите сервер";
            addresses.Items.Clear();
            bool hasAddresses = item != null && item.Endpoints.Length != 0;
            bool inArena = HasArenaConnector(item);
            addresses.Visible = hasAddresses && !inArena;
            addressesRow.Height = hasAddresses && !inArena ? 40 : 0;
            select.Visible = item != null && (inArena || item.Mode != null || hasAddresses || item.CodexSetup != null);
            checkDirect.Visible = inArena && hasAddresses;
            source.Visible = item?.Documentation != null;
            forget.Visible = item?.Saved == true;
            if (item == null) { details.Text = ""; meta.Text = ""; return; }
            string steps = inArena
                ? "Откройте Agent Mode, выберите " + item.Title + " под полем сообщения и войдите в сервис."
                : item.Steps ?? (item.Connection == "Нужен вход"
                ? "Откройте инструкцию и войдите в сервис через поддерживаемый MCP-клиент. Для проверки с токеном используйте токен этого сервиса."
                : hasAddresses
                ? "Нажмите «Подключить…», проверьте ответ MCP и добавьте URL в клиент с поддержкой внешних MCP."
                : "Откройте «Инструкция». Если сервер запускается локально, подключите его в клиенте с поддержкой stdio. Для Арены нужен доступный ей HTTPS MCP URL.");
            meta.Text = (inArena ? "Коннектор Arena" : Kind(item)) + (String.IsNullOrEmpty(item.Version) ? "" : "  ·  " + item.Version);
            details.Text = item.Description + "\r\n" + steps;
            select.Text = inArena ? "Открыть в Arena ↗" : item.Mode != null ? "Выбрать адаптер" :
                hasAddresses ? "Подключить…" : "Как подключить";
            if (hasAddresses) { addresses.Items.AddRange(item.Endpoints); addresses.SelectedIndex = 0; }
        }

        private void CancelRequest()
        {
            var previous = request;
            request = null;
            previous?.Cancel();
        }

        private void ResetSearch()
        {
            debounce.Stop();
            CancelRequest();
            string selectedQuery = search.Text.Trim();
            if (query != selectedQuery && selectedQuery.Length != 0) log?.Invoke("Каталог MCP · отправлен поисковый запрос.");
            query = selectedQuery;
            feed = query.Length == 0 ? browseFeed : new CatalogFeed();
            canFetch = started && category.SelectedIndex == 0 && (query.Length == 0 || query.Length >= 3);
            failed = false;
            Display();
            names.ScrollTo(0, false);
            LoadPages();
        }

        private void UpdateStatus()
        {
            scrollBar.Invalidate();
            refresh.Text = failed ? "Повторить" : "Обновить";
            notice.ForeColor = failed ? Theme.Error : Theme.Muted;
            notice.Text = category.SelectedIndex != 0 ? (names.Entries.Count == 0 ? "В подборке ничего не найдено." : "Подборка по задаче") :
                failed ? "Реестр недоступен. Нажмите «Повторить»." :
                request != null ? "Загрузка серверов…" :
                query.Length > 0 && query.Length < 3 ? "Для поиска в реестре введите минимум три символа." :
                feed.Complete && names.Entries.Count == 0 ? "Серверы не найдены." : "";
        }

        private bool NearEnd { get { return names.Entries.Count - names.TopIndex <= names.VisibleRows + 4; } }

        private async void LoadPages()
        {
            if (!canFetch || request != null || feed.Complete) return;
            using (var current = new CancellationTokenSource())
            {
                request = current;
                UpdateStatus();
                try
                {
                    while (true)
                    {
                        CatalogPage page = await searchRegistry(query, feed.Cursor, current.Token);
                        if (request != current || IsDisposed || current.IsCancellationRequested) return;
                        var added = feed.Append(page).Where(entry => !Catalog.AlreadyFeatured(entry, query) && displayedNames.Add(entry.Name)).ToArray();
                        names.Append(added);
                        log?.Invoke("Каталог MCP · получено карточек от реестра: " + page.Entries.Count + ".");
                        UpdateStatus();
                        if (feed.Complete || !Visible || !NearEnd) break;
                        await Task.Delay(450, current.Token);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is ArgumentException ||
                    ex is InvalidOperationException || ex is OperationCanceledException)
                {
                    if (request == current && !IsDisposed && !current.IsCancellationRequested)
                    {
                        failed = true;
                        log?.Invoke("Каталог MCP · реестр не ответил.");
                    }
                }
                finally
                {
                    if (request == current)
                    {
                        request = null;
                        if (!IsDisposed) UpdateStatus();
                    }
                }
            }
        }

        private static bool HasArenaConnector(CatalogEntry item)
        {
            return item?.Name == "github/github/github-mcp-server" || item?.Name == "supabase/mcp";
        }

        private void UseSelected(bool checkUrl = false)
        {
            CatalogEntry item = Current;
            if (item == null) return;
            log?.Invoke("Каталог MCP · открыта настройка карточки " + item.Title + ".");
            if (item.Mode != null) { AdapterSelected?.Invoke(item.Mode); return; }
            if (!checkUrl && HasArenaConnector(item))
            {
                OpenLink("https://arena.ai/agent");
                return;
            }
            string url = addresses.SelectedItem as string;
            if (url == null)
            {
                if (item.CodexSetup != null) OpenLocalSetup(item);
                return;
            }
            using (var connection = new RemoteWindow(item.Title, url, log)) connection.ShowDialog(this);
        }

        private void OpenLocalSetup(CatalogEntry item)
        {
            using (var dialog = new Form { Text = item.Title + " · Как подключить", StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                ClientSize = new Size(630, 225), BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Font, AutoScaleMode = AutoScaleMode.Dpi })
            {
                dialog.HandleCreated += (sender, args) => Theme.ApplyWindowChrome(dialog);
                var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 5,
                    BackColor = Theme.Surface };
                foreach (int height in new[] { 28, 33, 42, 38, 40 }) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                panel.Controls.Add(Theme.Label("Локальная настройка · " + item.Title, Theme.SectionSize), 0, 0);
                panel.Controls.Add(Theme.Label(item.SetupRequirements), 0, 1);
                string command = "codex mcp add " + item.CodexName + " " + item.CodexSetup;
                var copy = Theme.Button("Копировать команду Codex");
                copy.Anchor = AnchorStyles.Left;
                copy.Click += (sender, args) => {
                    try { Clipboard.SetText(command); copy.Text = "Команда скопирована"; log?.Invoke("Каталог MCP · скопирована команда настройки."); }
                    catch (ExternalException) { copy.Text = "Повторить копирование"; }
                };
                var add = Theme.Button("Добавить в Codex");
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
                actions.Controls.AddRange(new Control[] { add, copy });
                panel.Controls.Add(actions, 0, 2);
                var instruction = Theme.Label("Для веб-клиента нужен доступный ему HTTPS MCP URL.", color: Theme.Muted);
                instruction.AutoSize = false;
                instruction.Dock = DockStyle.Fill;
                panel.Controls.Add(instruction, 0, 3);
                add.Click += async (sender, args) => {
                    add.Enabled = false;
                    instruction.Text = "Проверяем настройки Codex…";
                    string result = await Task.Run(() => CodexRegistration.Add(item.CodexName, item.CodexSetup));
                    if (dialog.IsDisposed) return;
                    instruction.Text = result;
                    add.Enabled = true;
                };
                var docs = Theme.Button("Инструкция разработчика ↗", true);
                docs.Anchor = AnchorStyles.Left;
                docs.Click += (sender, args) => OpenSource();
                panel.Controls.Add(docs, 0, 4);
                dialog.Controls.Add(panel);
                dialog.ShowDialog(this);
            }
        }

        private void OpenSource()
        {
            string url = Catalog.Https(Current?.Documentation, false);
            if (url != null) OpenLink(url);
        }

        private void OpenLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                log?.Invoke("Каталог MCP · открыта ссылка в браузере.");
            }
            catch (System.ComponentModel.Win32Exception) { notice.Text = "Не удалось открыть ссылку в браузере."; log?.Invoke("Каталог MCP · " + notice.Text); }
        }

        private void AddManual()
        {
            log?.Invoke("Каталог MCP · открыт диалог добавления URL.");
            using (var dialog = new Form { Text = "Добавить MCP по URL", StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                ClientSize = new Size(540, 142), BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Font })
            {
                var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 4 };
                foreach (int height in new[] { 22, 31, 26, 36 }) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                panel.Controls.Add(Theme.Label("MCP URL (HTTPS)"));
                var input = Input("MCP URL"); input.MaxLength = 1200;
                var surface = Theme.InputSurface(input); surface.Dock = DockStyle.Fill;
                panel.Controls.Add(surface);
                var error = Theme.Label("Streamable HTTP. Ключи и токены вводятся в клиенте.", color: Theme.Muted);
                panel.Controls.Add(error);
                var button = Theme.Button("Добавить", true); panel.Controls.Add(button);
                dialog.Controls.Add(panel); dialog.AcceptButton = button;
                button.Click += (sender, args) => {
                    string url = Catalog.Https(input.Text.Trim(), true);
                    if (url == null) { error.Text = "Укажите URL HTTPS без параметров и учётных данных."; error.ForeColor = Theme.Error; return; }
                    if (saved.Any(entry => entry.Name == url)) { error.Text = "Этот URL уже в каталоге."; return; }
                    if (saved.Count >= 100) { error.Text = "Сохранено 100 адресов. Удалите один, чтобы добавить новый."; return; }
                    var updated = new List<CatalogEntry>(saved) { Catalog.SavedEntry(url) };
                    if (!WriteSaved(updated)) { error.Text = "Не удалось сохранить адрес."; return; }
                    dialog.DialogResult = DialogResult.OK;
                    RevealSaved(url);
                    log?.Invoke("Каталог MCP · адрес сохранён для " + new Uri(url).Host + ".");
                };
                dialog.ShowDialog(this);
            }
        }

        internal void RevealSaved(string url)
        {
            bool hadSearch = search.Text.Length != 0;
            if (hadSearch) search.Clear();
            if (category.SelectedIndex != 0) category.SelectedIndex = 0;
            else if (hadSearch) ResetSearch();
            Display(url);
            notice.Text = "Свой MCP URL добавлен.";
        }

        private bool WriteSaved(List<CatalogEntry> updated)
        {
            try { Catalog.Save(savedPath, updated); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            { return false; }
            saved = updated;
            SavedChanged?.Invoke();
            return true;
        }

        private void RemoveSelected()
        {
            CatalogEntry entry = Current;
            if (entry?.Saved != true) return;
            if (WriteSaved(saved.Where(item => item != entry).ToList())) { Display(); notice.Text = "Адрес удалён из каталога."; log?.Invoke("Каталог MCP · сохранённый адрес удалён."); }
            else notice.Text = "Не удалось удалить сохранённый адрес.";
        }
    }
}
