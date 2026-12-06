using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using ArenaBridge;

internal static class UpdateMatrix
{
    private sealed class Fixture : HttpMessageHandler
    {
        private readonly string manifest;
        private readonly byte[] payload;
        internal Fixture(string manifest, byte[] payload) { this.manifest = manifest; this.payload = payload; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string path = request.RequestUri.AbsolutePath;
            return Task.FromResult(path.EndsWith("release.json") ? new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(manifest)
            } : path == "/bucket/releases/2.0.0/Arena-Bridge-2.0-Setup-x64.msi" ? new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new ByteArrayContent(payload)
            } : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static void Require(bool expected, string message) { if (!expected) throw new Exception(message); }

    private sealed class GitHubFixture : HttpMessageHandler
    {
        private readonly Uri redirect;
        private readonly byte[] payload;
        private readonly long size;
        private readonly string origin = "https://github.com/ChekovDanil/ArenaBridge/releases/download/";
        internal GitHubFixture(string host, byte[] payload, long size = 3)
        {
            redirect = new Uri("https://" + host + "/asset");
            this.payload = payload;
            this.size = size;
        }

        private object Entry(string tag, string version, bool preview = false, bool draft = false, string digest = null)
        {
            var name = "Arena-Bridge-" + version + "-Setup-x64.msi";
            return new { tag_name = tag, prerelease = preview, draft = draft, assets = new[] {
                new { name, state = "uploaded", size, digest = digest ?? "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                    browser_download_url = origin + tag + "/" + name }
            } };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri.Host == "api.github.com")
            {
                Require(request.Headers.UserAgent.Count == 1, "GitHub API user agent");
                var releases = new object[] {
                    Entry("v2.0.0", "2.0.0"), Entry("macos-v10.0.0", "10.0.0"), Entry("v9.0.0", "9.0.0", preview: true),
                    Entry("v8.0.0", "8.0.0", draft: true), Entry("v7.0.0", "7.0.0", digest: ""),
                    Entry("v6.0.0", "6.0.1"), Entry("windows-v2.1.0", "2.1.0")
                };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(new JavaScriptSerializer().Serialize(releases))
                });
            }
            if (request.RequestUri.AbsoluteUri == origin + "windows-v2.1.0/Arena-Bridge-2.1.0-Setup-x64.msi")
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = redirect;
                return Task.FromResult(response);
            }
            Require(request.RequestUri.Host == "release-assets.githubusercontent.com", "only approved CDN receives the download request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
        }
    }

    private static void CheckGitHub(string root)
    {
        Require(ReleaseUpdates.ReadFeed(root) == ReleaseUpdates.GitHubFeed, "GitHub is the default with no configuration");
        File.WriteAllText(Path.Combine(root, "updates.url"), "");
        var feed = ReleaseUpdates.ReadFeed(root);
        Require(feed == ReleaseUpdates.GitHubFeed, "an empty configuration uses GitHub");
        var valid = new byte[] { 97, 98, 99 };
        using (var client = new HttpClient(new GitHubFixture("release-assets.githubusercontent.com", valid)))
        {
            var release = ReleaseUpdates.Check(feed, CancellationToken.None, client).GetAwaiter().GetResult();
            Require(release.Version == "2.1.0" && release.ExpectedSize == 3, "newest stable Windows asset selected");
            var file = ReleaseUpdates.Download(feed, release, root, CancellationToken.None, client).GetAwaiter().GetResult();
            Require(File.ReadAllText(file) == "abc", "GitHub installer verified and saved");
            foreach (var fixture in new[] {
                new GitHubFixture("example.invalid", valid),
                new GitHubFixture("release-assets.githubusercontent.com", new byte[] { 1, 2 }),
                new GitHubFixture("release-assets.githubusercontent.com", new byte[] { 1, 2, 3 })
            })
            {
                using (var invalid = new HttpClient(fixture))
                {
                    try { ReleaseUpdates.Download(feed, release, root, CancellationToken.None, invalid).GetAwaiter().GetResult(); throw new Exception("invalid GitHub download accepted"); }
                    catch (InvalidDataException) { }
                }
            }
            Require(File.ReadAllText(file) == "abc", "failed downloads preserve the verified installer");
            Require(Directory.GetFiles(Path.GetDirectoryName(file), "*.download").Length == 0, "failed temporary downloads removed");
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        string json = "{\"version\":\"2.0.0\",\"file\":\"Arena-Bridge-2.0-Setup-x64.msi\",\"sha256\":\"BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD\"}";
        var feed = new Uri("https://storage.googleapis.com/bucket/release.json");
        var root = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        CheckGitHub(root);
        File.WriteAllText(Path.Combine(root, "updates.url"), feed.AbsoluteUri);
        Require(ReleaseUpdates.ReadFeed(root) == feed, "published feed accepted");
        Require(ReleaseUpdates.Current.Build >= 0, "version embedded");
        using (var client = new HttpClient(new Fixture(json, new byte[] {97, 98, 99})))
        {
            ReleaseInfo release = ReleaseUpdates.Check(feed, CancellationToken.None, client).GetAwaiter().GetResult();
            Require(new Version(release.Version) > new Version(ReleaseUpdates.Current.ToString(3)), "new release detected");
            string file = ReleaseUpdates.Download(feed, release, root, CancellationToken.None, client).GetAwaiter().GetResult();
            Require(File.ReadAllText(file) == "abc", "verified installer saved");
            using (var malicious = new HttpClient(new Fixture(json, new byte[] {1, 2, 3})))
            {
                try { ReleaseUpdates.Download(feed, release, root, CancellationToken.None, malicious).GetAwaiter().GetResult(); throw new Exception("bad hash accepted"); }
                catch (InvalidDataException) { }
                Require(File.ReadAllText(file) == "abc", "verified installer preserved");
                Require(Directory.GetFiles(Path.GetDirectoryName(file), "*.download").Length == 0, "bad download removed");
            }
        }
        try { ReleaseInfo.Parse(json.Replace("Arena-Bridge-2.0-Setup-x64.msi", "../unsafe.msi")); throw new Exception("path traversal accepted"); }
        catch (InvalidDataException) { }
        try { ReleaseInfo.Parse(json.Replace("2.0.0", "2.0.0-preview")); throw new Exception("invalid version accepted"); }
        catch (InvalidDataException) { }
        Require(new Version("1.7.0") < new Version(ReleaseUpdates.Current.ToString(3)), "old release is not new");
        File.WriteAllText(Path.Combine(root, "updates.url"), "http://storage.googleapis.com/bucket/release.json");
        Require(ReleaseUpdates.ReadFeed(root) == null, "plaintext feed rejected");
        foreach (var card in System.Linq.Enumerable.Concat(Catalog.Popular, System.Linq.Enumerable.Concat(Catalog.BuiltIn, Catalog.Services)))
        {
            Require(Catalog.Https(card.Documentation, false) != null, "documentation URL " + card.Title);
            Require(!String.IsNullOrEmpty(card.Category), "category " + card.Title);
            foreach (var endpoint in card.Endpoints) Require(Catalog.Https(endpoint, true) != null, "valid endpoint " + card.Title);
        }
        Console.WriteLine("Passed GitHub and custom feeds, release and asset selection, CDN redirect validation, size and digest checks, path validation and all curated cards.");
    }
}
