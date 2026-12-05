using System;
using System.Diagnostics;
using System.IO;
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
        internal static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 16384 };

        internal static Uri ReadFeed(string app)
        {
            string path = Path.Combine(app, "updates.url");
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return null;
            string url = Catalog.Https(File.ReadAllText(path).Trim(), true);
            if (url == null) return null;
            var feed = new Uri(url);
            return feed.AbsolutePath.EndsWith("/release.json", StringComparison.Ordinal) ? feed : null;
        }

        internal static async Task<ReleaseInfo> Check(Uri feed, CancellationToken token, HttpClient testClient = null)
        {
            using (var response = await (testClient ?? Client).GetAsync(feed, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return ReleaseInfo.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        internal static Uri InstallerUri(Uri feed, ReleaseInfo release)
        {
            return new Uri(feed, "releases/" + release.Version + "/" + release.File);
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
                    using (var response = await (testClient ?? Client).GetAsync(InstallerUri(feed, release), HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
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
                                if (size > MaxInstallerBytes) throw new InvalidDataException("Размер установщика превышает лимит.");
                                hash.TransformBlock(buffer, 0, count, buffer, 0);
                                await output.WriteAsync(buffer, 0, count, deadline.Token).ConfigureAwait(false);
                            }
                            hash.TransformFinalBlock(new byte[0], 0, 0);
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
