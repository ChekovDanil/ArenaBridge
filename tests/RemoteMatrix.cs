using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using ArenaBridge;

internal static class RemoteMatrix
{
    private const string Endpoint = "https://example.com/mcp";

    private sealed class Transport : HttpMessageHandler
    {
        internal int Calls;
        private readonly Func<HttpRequestMessage, Dictionary<string, object>, CancellationToken, Task<HttpResponseMessage>> respond;
        internal Transport(Func<HttpRequestMessage, Dictionary<string, object>, CancellationToken, Task<HttpResponseMessage>> respond) { this.respond = respond; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Calls++;
            Require(message.Method == HttpMethod.Post && message.RequestUri.AbsoluteUri == Endpoint, "only the selected endpoint receives POST");
            Require(message.Headers.Accept.Count == 2, "Streamable HTTP content types offered");
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(await message.Content.ReadAsStringAsync());
            return await respond(message, data, token);
        }
    }

    private static void Require(bool value, string action) { if (!value) throw new Exception(action); }
    private static HttpResponseMessage Reply(int code, string text = "", string media = "application/json")
    { return new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(text, Encoding.UTF8, media) }; }

    private static HttpResponseMessage Success(Dictionary<string, object> call, bool sse = false)
    {
        string id = (string)call["id"];
        string ok = "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":{\"capabilities\":{},\"protocolVersion\":\"2025-11-25\"}}";
        return Reply(200, sse ? "event: message\r\ndata: " + ok + "\r\n\r\n" : ok, sse ? "text/event-stream" : "application/json");
    }

    private static async Task Scenarios()
    {
        using (var handler = new Transport((request, call, token) => Task.FromResult(Success(call))))
        using (var client = new HttpClient(handler))
        {
            Require((await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client)).Success && handler.Calls == 1, "modern handshake");
            Require(!(await RemoteProbe.Check("http://example.com/mcp", "", CancellationToken.None, client)).Success && handler.Calls == 1, "reject invalid URL without sending");
        }
        using (var handler = new Transport((request, call, token) => Task.FromResult((string)call["method"] == "server/discover" ? Reply(400) : Success(call, true))))
        using (var client = new HttpClient(handler))
            Require((await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client)).Success && handler.Calls == 2, "legacy fallback and SSE");

        using (var handler = new Transport((request, call, token) => Task.FromResult(request.Headers.Authorization?.Parameter == "fixture-token" ? Success(call) : Reply(401))))
        using (var client = new HttpClient(handler))
        {
            Require((await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client)).Message.Contains("Нужна авторизация (401)"), "auth requested");
            Require((await RemoteProbe.Check(Endpoint, "fixture-token", CancellationToken.None, client)).Success && handler.Calls == 2, "auth retry succeeds");
        }

        var cases = new[] { (403, "Доступ запрещён", 1), (404, "не найден", 2), (405, "не найден", 2),
            (302, "перенаправляет", 1), (429, "Слишком много", 1), (503, "Ошибка на стороне сервера", 1) };
        foreach (var item in cases)
        using (var handler = new Transport((request, call, token) => Task.FromResult(Reply(item.Item1))))
        using (var client = new HttpClient(handler))
        {
            var result = await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client);
            Require(!result.Success && result.Message.Contains(item.Item2) && handler.Calls == item.Item3, "HTTP " + item.Item1);
        }
        using (var handler = new Transport((request, call, token) => Task.FromResult(Reply(200, "<html>not an MCP server</html>", "text/html"))))
        using (var client = new HttpClient(handler))
            Require((await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client)).Message.Contains("другом формате"), "HTML page rejected");
        using (var handler = new Transport((request, call, token) => Task.FromResult(Reply(200,"{\"jsonrpc\":\"2.0\",\"id\":\"wrong\",\"result\":{\"capabilities\":{}}}"))))
        using (var client = new HttpClient(handler))
            Require((await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client)).Message.Contains("не подтвердил"), "wrong JSON-RPC response rejected");
        using (var handler = new Transport(async (request, call, token) => { await Task.Delay(1500,token); return Success(call); }))
        using (var client = new HttpClient(handler))
        using (var timeout = new CancellationTokenSource(80))
            Require((await RemoteProbe.Check(Endpoint, "", timeout.Token, client)).Message.Contains("вовремя"), "timeout explained");
        foreach (var item in new[] { (WebExceptionStatus.NameResolutionFailure,"Адрес сервера не найден"), (WebExceptionStatus.TrustFailure,"сертификат") })
        using (var handler = new Transport((request, call, token) => throw new HttpRequestException("fixture", new WebException("fixture",item.Item1))))
        using (var client = new HttpClient(handler))
            Require((await RemoteProbe.Check(Endpoint, "", CancellationToken.None, client)).Message.Contains(item.Item2), "specific network error " + item.Item1);
        Console.WriteLine("MCP scenarios passed: modern, legacy, SSE, bearer retry, invalid URL, redirects, authorization, HTTP/DNS/TLS failures, HTML, wrong ID, timeout.");
    }

    private static void Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Scenarios().GetAwaiter().GetResult();
    }
}
