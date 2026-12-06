using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ArenaBridge
{
    internal sealed class ProbeResult
    {
        internal readonly string Message;
        internal readonly bool Success;

        internal ProbeResult(string message, bool success = false) { Message = message; Success = success; }
    }

    internal static class RemoteProbe
    {
        private const string Modern = "2026-07-28", Legacy = "2025-11-25";
        private const int MaxCharacters = 128 * 1024;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        internal static async Task<ProbeResult> Check(string address, string token, CancellationToken cancellation,
            HttpClient client = null, IProgress<string> progress = null)
        {
            string url = Catalog.Https(address, true);
            if (url == null) return new ProbeResult("Нужен прямой HTTPS-адрес MCP без параметров и учётных данных.");
            client = client ?? Client;
            try
            {
                var modern = await Request(client, url, token, true, cancellation, progress).ConfigureAwait(false);
                return modern ?? await Request(client, url, token, false, cancellation, progress).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is OperationCanceledException || ex is InvalidOperationException)
            {
                if (cancellation.IsCancellationRequested || ex is OperationCanceledException)
                    return new ProbeResult("Сервер не ответил вовремя. Повторите проверку или уточните MCP URL.");
                for (Exception cause = ex; cause != null; cause = cause.InnerException)
                {
                    if (!(cause is WebException network)) continue;
                    if (network.Status == WebExceptionStatus.NameResolutionFailure || network.Status == WebExceptionStatus.ProxyNameResolutionFailure)
                        return new ProbeResult("Адрес сервера не найден. Проверьте домен и подключение к интернету.");
                    if (network.Status == WebExceptionStatus.TrustFailure || network.Status == WebExceptionStatus.SecureChannelFailure)
                        return new ProbeResult("Не удалось подтвердить HTTPS-соединение. Проверьте сертификат сервера и системное время.");
                }
                return new ProbeResult("Не удалось связаться с сервером. Проверьте сеть и MCP URL.");
            }
        }

        private static async Task<ProbeResult> Request(HttpClient client, string url, string token, bool modern,
            CancellationToken cancellation, IProgress<string> progress)
        {
            string id = Guid.NewGuid().ToString("N");
            var info = new { name = "Arena Bridge", version = ReleaseUpdates.Current.ToString(3) };
            var capabilities = new Dictionary<string, object>();
            object parameters = modern ? (object)new { _meta = new Dictionary<string, object> {
                { "io.modelcontextprotocol/protocolVersion", Modern }, { "io.modelcontextprotocol/clientInfo", info },
                { "io.modelcontextprotocol/clientCapabilities", capabilities } } }
                : new { protocolVersion = Legacy, clientInfo = info, capabilities };
            string method = modern ? "server/discover" : "initialize";
            string stage = "Внешний MCP · " + new Uri(url).Host + " · " + method;
            var rpc = new { jsonrpc = "2.0", id, method, @params = parameters };
            using (var message = new HttpRequestMessage(HttpMethod.Post, url))
            {
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                if (modern) message.Headers.Add("MCP-Protocol-Version", Modern);
                if (token.Length != 0) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                message.Content = new StringContent(new JavaScriptSerializer().Serialize(rpc), Encoding.UTF8, "application/json");
                progress?.Report(stage + " · отправлен запрос.");
                using (HttpResponseMessage reply = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false))
                using (cancellation.Register(reply.Dispose))
                {
                    cancellation.ThrowIfCancellationRequested();
                    int code = (int)reply.StatusCode;
                    progress?.Report(stage + " · HTTP " + code + ".");
                    if (code == 401) return new ProbeResult("Нужна авторизация (401). Укажите действующий токен или войдите через MCP-клиент по инструкции сервиса.");
                    if (code == 403) return new ProbeResult("Доступ запрещён (403). Проверьте разрешения аккаунта или токена.");
                    if (code == 429) return new ProbeResult("Слишком много запросов (429). Повторите проверку чуть позже.");
                    if (code >= 500) return new ProbeResult("Ошибка на стороне сервера (HTTP " + code + "). Повторите проверку позже.");
                    if (code >= 300 && code < 400) return new ProbeResult("Адрес перенаправляет. Возьмите прямой MCP URL из инструкции сервиса.");
                    if (!reply.IsSuccessStatusCode)
                    {
                        if (modern && (code == 400 || code == 404 || code == 405 || code == 406 || code == 415 || code == 422)) return null;
                        if (code == 404 || code == 405) return new ProbeResult("MCP по этому адресу не найден (HTTP " + code + "). Проверьте полный URL в инструкции сервиса.");
                        return new ProbeResult("Сервер отклонил проверку MCP (HTTP " + code + "). Проверьте требования сервиса.");
                    }
                    string media = reply.Content?.Headers.ContentType?.MediaType;
                    if (media != "application/json" && media != "text/event-stream")
                        return modern ? null : new ProbeResult("По этому URL пришёл ответ в другом формате. Проверьте, что это адрес MCP, а не страница сайта.");
                    using (var reader = new StreamReader(await reply.Content.ReadAsStreamAsync().ConfigureAwait(false), Encoding.UTF8))
                    {
                        string version = await ReadReply(reader, media == "text/event-stream", id, modern).ConfigureAwait(false);
                        cancellation.ThrowIfCancellationRequested();
                        return version == null ? (modern ? null : new ProbeResult("Сервер ответил, но не подтвердил протокол MCP. Проверьте URL и совместимость сервера.")) :
                            new ProbeResult("MCP отвечает · " + version + ". Скопируйте URL и вставьте его в Арену.", true);
                    }
                }
            }
        }

        internal static async Task<string> ReadReply(TextReader reader, bool sse, string id, bool modern)
        {
            var buffer = new char[1024];
            var line = new StringBuilder();
            var data = new StringBuilder();
            int total = 0, count;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
            {
                total += count;
                if (total > MaxCharacters) return null;
                if (!sse) { data.Append(buffer, 0, count); continue; }
                for (int i = 0; i < count; i++)
                {
                    if (buffer[i] != '\n') { line.Append(buffer[i]); continue; }
                    string value = line.ToString().TrimEnd('\r');
                    line.Clear();
                    if (value.StartsWith("data:", StringComparison.Ordinal)) data.AppendLine(value.Substring(5));
                    if (value.Length != 0 || data.Length == 0) continue;
                    string version = Protocol(data.ToString(), id, modern, out bool matched);
                    if (matched) return version;
                    data.Clear();
                }
            }
            return Protocol(data.ToString(), id, modern, out _);
        }

        private static string Protocol(string json, string id, bool modern, out bool matched)
        {
            matched = false;
            if (String.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var response = new JavaScriptSerializer { MaxJsonLength = MaxCharacters, RecursionLimit = 25 }
                    .Deserialize<Dictionary<string, object>>(json);
                if (Discovery.Value(response, "jsonrpc") != "2.0" || Discovery.Value(response, "id") != id) return null;
                matched = true;
                object body, capabilities;
                if (!response.TryGetValue("result", out body) || !(body is Dictionary<string, object> result) ||
                    !result.TryGetValue("capabilities", out capabilities) || !(capabilities is Dictionary<string, object>)) return null;
                if (modern) return Modern;
                string version = Discovery.Value(result, "protocolVersion");
                return version == Legacy || version == "2025-06-18" || version == "2025-03-26" ? version : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { return null; }
        }
    }

    internal sealed class RemoteWindow : Form
    {
        private readonly TextBox token;
        private readonly Label status;
        private readonly Button test;
        private readonly string address;
        private readonly Action<string> log;
        private CancellationTokenSource check;

        internal RemoteWindow(string title, string address, Action<string> log = null, Func<string> addToCodex = null)
        {
            this.address = address;
            this.log = log;
            Text = "Проверка MCP · Arena Bridge";
            ClientSize = new Size(addToCodex == null ? 600 : 695, 315);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Surface; ForeColor = Theme.Text; Font = Theme.Font();
            HandleCreated += (sender, args) => Theme.ApplyWindowChrome(this);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 17, 20, 17), ColumnCount = 1, RowCount = 8,
                BackColor = Theme.Surface };
            foreach (int height in new[] { 38, 30, 22, 36, 26, 36, 46 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(Theme.Label("Проверка MCP", Theme.TitleSize), 0, 0);
            var help = Theme.Label(title, color: Theme.Muted);
            help.AutoEllipsis = true;
            help.AutoSize = false;
            help.Dock = DockStyle.Fill;
            layout.Controls.Add(help, 0, 1);
            layout.Controls.Add(Theme.Label("MCP URL"), 0, 2);
            var url = Field("MCP URL"); url.ReadOnly = true; url.Text = address;
            var urlSurface = Theme.InputSurface(url); urlSurface.Dock = DockStyle.Fill; urlSurface.Margin = new Padding(0, 0, 0, 4);
            layout.Controls.Add(urlSurface, 0, 3);
            var label = Theme.Label("Токен сервиса (если требуется)", color: Theme.Muted);
            label.Anchor = AnchorStyles.Left;
            layout.Controls.Add(label, 0, 4);
            token = Field("Токен сервиса"); token.UseSystemPasswordChar = true; token.MaxLength = 4096;
            var tokenSurface = Theme.InputSurface(token); tokenSurface.Dock = DockStyle.Fill;
            tokenSurface.Margin = new Padding(0, 0, 0, 4);
            layout.Controls.Add(tokenSurface, 0, 5);
            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
                Margin = Padding.Empty, Padding = new Padding(0, 6, 0, 6), BackColor = Theme.Surface };
            for (int i = 0; i < (addToCodex == null ? 3 : 4); i++) actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            if (addToCodex == null) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            test = Theme.Button("Проверить MCP", addToCodex == null);
            Button copyUrl = Theme.Button("Копировать URL"), copyToken = Theme.Button("Копировать токен");
            copyToken.Enabled = false;
            test.Click += (sender, args) => Verify();
            copyUrl.Click += (sender, args) => Copy(address, "MCP URL скопирован.");
            copyToken.Click += (sender, args) => Copy(token.Text.Trim(), "Токен скопирован.");
            token.TextChanged += (sender, args) => copyToken.Enabled = token.Text.Trim().Length != 0;
            copyUrl.BackColor = copyToken.BackColor = Theme.Surface;
            actions.Controls.Add(test, 0, 0);
            actions.Controls.Add(copyUrl, 1, 0);
            actions.Controls.Add(copyToken, 2, 0);
            layout.Controls.Add(actions, 0, 6);
            status = Theme.Label("Если сайт требует входа через браузер, используйте вход в MCP-клиенте по инструкции сервиса.", color: Theme.Muted);
            status.MaximumSize = new Size(565, 0); status.Margin = new Padding(0, 7, 0, 0);
            layout.Controls.Add(status, 0, 7);
            if (addToCodex != null)
            {
                var add = Theme.Button("Добавить в Codex", true);
                add.Click += async (sender, args) => {
                    add.Enabled = false;
                    status.ForeColor = Theme.Muted;
                    status.Text = "Проверяем настройки Codex…";
                    string result = await Task.Run(addToCodex);
                    if (IsDisposed) return;
                    status.Text = result;
                    add.Enabled = true;
                };
                actions.Controls.Add(add, 3, 0);
            }
            Controls.Add(layout);
            FormClosing += (sender, args) => {
                if (check != null)
                {
                    check.Cancel();
                    log?.Invoke("Внешний MCP · проверка отменена при закрытии окна.");
                }
                token.Clear();
            };
        }

        private static TextBox Field(string label)
        {
            return new TextBox { BackColor = Theme.Field, ForeColor = Theme.Text, AccessibleName = label };
        }

        private async void Verify()
        {
            string credential = token.Text.Trim();
            foreach (char character in credential)
                if (character < 33 || character > 126)
                {
                    status.ForeColor = Theme.Error;
                    status.Text = "Токен должен быть одной строкой без пробелов.";
                    log?.Invoke("Внешний MCP · проверка отклонена. " + status.Text);
                    return;
                }
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                check = deadline;
                test.Enabled = token.Enabled = false;
                status.ForeColor = Theme.Muted;
                status.Text = "Проверяю ответ MCP по выбранному URL…";
                try
                {
                    var progress = log == null ? null : new Progress<string>(log);
                    ProbeResult result = await RemoteProbe.Check(address, credential, deadline.Token, progress: progress);
                    if (!IsDisposed && Visible)
                    {
                        status.ForeColor = result.Success ? Theme.Success : Theme.Error;
                        status.Text = result.Message;
                        log?.Invoke("Внешний MCP · результат проверки. " + result.Message);
                    }
                }
                finally { check = null; if (!IsDisposed) test.Enabled = token.Enabled = true; }
            }
        }

        private void Copy(string value, string message)
        {
            try { Clipboard.SetText(value); status.ForeColor = Theme.Muted; status.Text = message; log?.Invoke("Внешний MCP · " + message); }
            catch (System.Runtime.InteropServices.ExternalException) { status.ForeColor = Theme.Error; status.Text = "Буфер обмена занят. Повторите копирование."; }
        }
    }
}
