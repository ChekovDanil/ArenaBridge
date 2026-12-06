using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ArenaBridge
{
    internal sealed class ReleaseInfo
    {
        public string Version { get; set; }
        public string File { get; set; }
        public string Sha256 { get; set; }
        internal Uri GitHubDownload { get; set; }
        internal long? ExpectedSize { get; set; }

        internal static ReleaseInfo Parse(string json)
        {
            var release = new JavaScriptSerializer { MaxJsonLength = 16384, RecursionLimit = 12 }.Deserialize<ReleaseInfo>(json);
            System.Version version;
            if (release == null || !System.Version.TryParse(release.Version, out version) ||
                version.Build < 0 || version.Revision >= 0 || version.ToString(3) != release.Version ||
                !Regex.IsMatch(release.File ?? "", @"\AArena-Bridge-[0-9.]+-Setup-x64\.msi\z") ||
                !Regex.IsMatch(release.Sha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("Некорректные данные выпуска.");
            return release;
        }
    }

    internal static class ReleaseUpdates
    {
        private const long MaxInstallerBytes = 256 * 1024 * 1024;
        private const int GitHubPageSize = 20;
        private const int MaxReleaseListLength = 4 * 1024 * 1024;
        private const string GitHubRepository = "ChekovDanil/ArenaBridge";
        internal static readonly Uri GitHubFeed = new Uri("https://api.github.com/repos/" + GitHubRepository + "/releases");
        internal static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxReleaseListLength };

        private sealed class GitHubRelease
        {
            public string tag_name { get; set; }
            public bool draft { get; set; }
            public bool prerelease { get; set; }
            public GitHubAsset[] assets { get; set; }
        }

        private sealed class GitHubAsset
        {
            public string name { get; set; }
            public string state { get; set; }
            public long size { get; set; }
            public string digest { get; set; }
            public string browser_download_url { get; set; }
        }

        internal static Uri ReadFeed(string app)
        {
            string path = Path.Combine(app, "updates.url");
            if (!File.Exists(path)) return GitHubFeed;
            if (new FileInfo(path).Length > 4096) return null;
            string configured = File.ReadAllText(path).Trim();
            if (configured.Length == 0) return GitHubFeed;
            string url = Catalog.Https(configured, true);
            if (url == null) return null;
            var feed = new Uri(url);
            return feed.AbsolutePath.EndsWith("/release.json", StringComparison.Ordinal) ? feed : null;
        }

        internal static async Task<ReleaseInfo> Check(Uri feed, CancellationToken token, HttpClient testClient = null)
        {
            if (feed == GitHubFeed) return await CheckGitHub(testClient ?? Client, token).ConfigureAwait(false);
            using (var response = await (testClient ?? Client).GetAsync(feed, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return ReleaseInfo.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        private static async Task<ReleaseInfo> CheckGitHub(HttpClient client, CancellationToken token)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxReleaseListLength, RecursionLimit = 32 };
            ReleaseInfo newest = null;
            Version newestVersion = null;
            for (int page = 1; ; page++)
            {
                var endpoint = new Uri(GitHubFeed.AbsoluteUri + "?per_page=" + GitHubPageSize + "&page=" + page);
                GitHubRelease[] releases;
                using (var request = new HttpRequestMessage(HttpMethod.Get, endpoint))
                {
                    request.Headers.UserAgent.ParseAdd("ArenaBridge/" + Current.ToString(3));
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using (var response = await client.SendAsync(request, token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        releases = serializer.Deserialize<GitHubRelease[]>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                }
                if (releases == null) throw new InvalidDataException("Пустой ответ GitHub Releases.");
                foreach (var release in releases)
                {
                    token.ThrowIfCancellationRequested();
                    if (release == null || release.draft || release.prerelease || release.assets == null) continue;
                    var tag = Regex.Match(release.tag_name ?? "", @"\A(?:windows-)?v([0-9]+\.[0-9]+\.[0-9]+)\z");
                    Version version;
                    if (!tag.Success || !Version.TryParse(tag.Groups[1].Value, out version) ||
                        version.ToString(3) != tag.Groups[1].Value || (newestVersion != null && version <= newestVersion)) continue;
                    string name = "Arena-Bridge-" + version.ToString(3) + "-Setup-x64.msi";
                    var download = new Uri("https://github.com/" + GitHubRepository + "/releases/download/" + release.tag_name + "/" + name);
                    foreach (var asset in release.assets)
                    {
                        if (asset == null || asset.name != name || asset.state != "uploaded" ||
                            asset.size <= 0 || asset.size > MaxInstallerBytes || asset.browser_download_url != download.AbsoluteUri ||
                            !Regex.IsMatch(asset.digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z")) continue;
                        newest = new ReleaseInfo { Version = version.ToString(3), File = name, Sha256 = asset.digest.Substring(7),
                            GitHubDownload = download, ExpectedSize = asset.size };
                        newestVersion = version;
                        break;
                    }
                }
                if (releases.Length < GitHubPageSize) return newest;
            }
        }

        internal static Uri InstallerUri(Uri feed, ReleaseInfo release)
        {
            return release.GitHubDownload ?? new Uri(feed, "releases/" + release.Version + "/" + release.File);
        }

        private static async Task<HttpResponseMessage> FetchInstaller(HttpClient client, Uri feed, ReleaseInfo release, CancellationToken token)
        {
            var response = await client.GetAsync(InstallerUri(feed, release), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (release.GitHubDownload == null || status < 300 || status >= 400) return response;
            Uri redirect;
            using (response) redirect = response.Headers.Location;
            if (redirect == null || !redirect.IsAbsoluteUri || redirect.Scheme != Uri.UriSchemeHttps ||
                !redirect.IsDefaultPort || redirect.UserInfo.Length != 0 ||
                (redirect.Host != "release-assets.githubusercontent.com" && redirect.Host != "objects.githubusercontent.com"))
                throw new InvalidDataException("Недопустимый адрес загрузки GitHub Releases.");
            return await client.GetAsync(redirect, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }

        internal static async Task<string> Download(Uri feed, ReleaseInfo release, string directory, CancellationToken token, HttpClient testClient = null)
        {
            string destination = Path.Combine(directory, release.Version, release.File);
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(3));
                    using (var response = await FetchInstaller(testClient ?? Client, feed, release, deadline.Token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        long? length = response.Content.Headers.ContentLength;
                        if (release.ExpectedSize.HasValue && length.HasValue && length != release.ExpectedSize)
                            throw new InvalidDataException("Размер установщика не совпадает с данными релиза.");
                        if (response.Content.Headers.ContentLength > MaxInstallerBytes) throw new InvalidDataException("Размер установщика превышает лимит.");
                        using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                        using (var hash = SHA256.Create())
                        {
                            long size = 0;
                            byte[] buffer = new byte[65536];
                            int count;
                            while ((count = await source.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) > 0)
                            {
                                size += count;
                                if (size > (release.ExpectedSize ?? MaxInstallerBytes)) throw new InvalidDataException("Размер установщика превышает лимит.");
                                hash.TransformBlock(buffer, 0, count, buffer, 0);
                                await output.WriteAsync(buffer, 0, count, deadline.Token).ConfigureAwait(false);
                            }
                            hash.TransformFinalBlock(new byte[0], 0, 0);
                            if (release.ExpectedSize.HasValue && size != release.ExpectedSize.Value)
                                throw new InvalidDataException("Размер установщика не совпадает с данными релиза.");
                            string actual = BitConverter.ToString(hash.Hash).Replace("-", "");
                            if (!actual.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("Контрольная сумма установщика не совпадает.");
                        }
                    }
                }
                token.ThrowIfCancellationRequested();
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
                return destination;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static void ShowInstaller(string path)
        {
            Process.Start("explorer.exe", "/select," + MainWindow.Quote(path));
        }
    }
}
