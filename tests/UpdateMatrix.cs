using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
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

    [STAThread]
    private static void Main(string[] args)
    {
        string json = "{\"version\":\"2.0.0\",\"file\":\"Arena-Bridge-2.0-Setup-x64.msi\",\"sha256\":\"BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD\"}";
        var feed = new Uri("https://storage.googleapis.com/bucket/release.json");
        var root = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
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
        Console.WriteLine("Passed update feed, version, checksum verification, hash mismatch, path validation and all curated cards.");
    }
}