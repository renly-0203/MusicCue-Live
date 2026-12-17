using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

[DataContract]
internal sealed class UpdateManifest
{
    [DataMember(Name = "version", IsRequired = true)] internal string VersionText { get; private set; }
    [DataMember(Name = "publishedAt", IsRequired = true)] internal string PublishedAt { get; private set; }
    [DataMember(Name = "notes", IsRequired = true)] internal string Notes { get; private set; }
    [DataMember(Name = "assetName", IsRequired = true)] internal string AssetName { get; private set; }
    [DataMember(Name = "downloadUrl", IsRequired = true)] internal string DownloadUrl { get; private set; }
    [DataMember(Name = "sha256", IsRequired = true)] internal string Sha256 { get; private set; }
    [DataMember(Name = "sizeBytes", IsRequired = true)] internal long SizeBytes { get; private set; }
    internal Version Number { get; private set; }

    internal static UpdateManifest Parse(byte[] bytes)
    {
        UpdateManifest result;
        try
        {
            using (var input = new MemoryStream(bytes))
                result = (UpdateManifest)new DataContractJsonSerializer(typeof(UpdateManifest)).ReadObject(input);
        }
        catch (SerializationException error) { throw new InvalidDataException("更新清单格式无效。", error); }

        Version number;
        DateTime date;
        if (result == null || !Version.TryParse(result.VersionText, out number) || number.Build < 0 || number.Revision != -1 ||
            number.ToString(3) != result.VersionText || number.Major > 65534 || number.Minor > 65534 || number.Build > 65534 ||
            !DateTime.TryParseExact(result.PublishedAt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ||
            result.Notes == null || result.Notes.Length > 8000 || result.AssetName != AppVersion.SetupName || result.DownloadUrl != AppVersion.AssetUrl ||
            result.Sha256 == null || !Regex.IsMatch(result.Sha256, @"\A[0-9a-f]{64}\z") || result.SizeBytes <= 0 || result.SizeBytes > 256L * 1024 * 1024)
            throw new InvalidDataException("更新清单的版本、资源地址或校验信息无效。");
        result.Number = number;
        return result;
    }
}

internal sealed class UpdateRoute
{
    internal readonly string Prefix;
    internal readonly string Host;
    internal bool IsMirror { get { return Prefix.Length > 0; } }

    internal UpdateRoute(string prefix)
    {
        Prefix = prefix ?? "";
        Host = Prefix.Length > 0 ? new Uri(Prefix).Host : "";
    }

    internal string FormatUrl(string canonicalUrl)
    {
        return Prefix.Length == 0 ? canonicalUrl : Prefix + canonicalUrl;
    }
}

internal sealed class AppUpdater : IDisposable
{
    private readonly HttpClient http;
    private readonly List<UpdateRoute> routes;
    private int preferredRouteIndex;
    internal int MirrorRaceDelayMs { get; set; }
    internal bool UsingMirror { get { return preferredRouteIndex > 0 && preferredRouteIndex < routes.Count && routes[preferredRouteIndex].IsMirror; } }

    internal AppUpdater() : this(CreateHandler(), AppVersion.MirrorPrefixes) { }

    internal AppUpdater(HttpMessageHandler transport) : this(transport, AppVersion.MirrorPrefixes) { }

    internal AppUpdater(HttpMessageHandler transport, IEnumerable<string> mirrorPrefixes)
    {
        http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MusicCueLive/" + AppVersion.Display);
        http.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
        MirrorRaceDelayMs = 2500;
        routes = new List<UpdateRoute> { new UpdateRoute("") };
        if (mirrorPrefixes != null)
        {
            foreach (string raw in mirrorPrefixes)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string normalized = raw.Trim();
                if (!normalized.EndsWith("/", StringComparison.Ordinal)) normalized += "/";
                Uri parsed;
                if (!Uri.TryCreate(normalized, UriKind.Absolute, out parsed) || parsed.Scheme != Uri.UriSchemeHttps || !parsed.IsDefaultPort) continue;
                if (!routes.Any(existing => string.Equals(existing.Prefix, normalized, StringComparison.OrdinalIgnoreCase)))
                    routes.Add(new UpdateRoute(normalized));
            }
        }
    }

    private static HttpClientHandler CreateHandler()
    {
        if ((int)ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
    }

    private sealed class ManifestAttempt
    {
        internal int RouteIndex;
        internal bool Succeeded;
        internal bool NotFound;
        internal UpdateManifest Manifest;
        internal Exception Error;
    }

    internal async Task<UpdateManifest> CheckAsync(CancellationToken token)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (var race = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(22));
            var pending = new List<Task<ManifestAttempt>>();
            var directTask = TryFetchManifestAsync(0, race.Token);
            pending.Add(directTask);

            if (routes.Count > 1)
            {
                var grace = Task.Delay(Math.Max(0, MirrorRaceDelayMs), race.Token);
                var first = await Task.WhenAny(directTask, grace).ConfigureAwait(false);
                if (first == directTask)
                {
                    var direct = await directTask.ConfigureAwait(false);
                    if (direct.Succeeded)
                    {
                        preferredRouteIndex = 0;
                        return direct.Manifest;
                    }
                    pending.Remove(directTask);
                    if (direct.NotFound && routes.Count == 1) return null;
                }
                for (int i = 1; i < routes.Count; i++)
                    pending.Add(TryFetchManifestAsync(i, race.Token));
            }

            bool sawNotFound = false;
            Exception lastError = null;
            while (pending.Count > 0)
            {
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);
                var attempt = await finished.ConfigureAwait(false);
                if (attempt.Succeeded)
                {
                    preferredRouteIndex = attempt.RouteIndex;
                    race.Cancel();
                    return attempt.Manifest;
                }
                if (attempt.NotFound) sawNotFound = true;
                else if (attempt.Error != null) lastError = attempt.Error;
            }
            if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
            if (sawNotFound) return null;
            if (lastError != null) throw lastError;
            throw new OperationCanceledException(timeout.Token);
        }
    }

    private async Task<ManifestAttempt> TryFetchManifestAsync(int routeIndex, CancellationToken token)
    {
        try
        {
            var route = routes[routeIndex];
            using (var response = await OpenAsync(route.FormatUrl(AppVersion.ManifestUrl), route, token).ConfigureAwait(false))
            using (var buffer = new MemoryStream())
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return new ManifestAttempt { RouteIndex = routeIndex, NotFound = true };
                response.EnsureSuccessStatusCode();
                await TransferAsync(response, buffer, 64 * 1024, null, null, token).ConfigureAwait(false);
                return new ManifestAttempt { RouteIndex = routeIndex, Succeeded = true, Manifest = UpdateManifest.Parse(buffer.ToArray()) };
            }
        }
        catch (Exception error)
        {
            return new ManifestAttempt { RouteIndex = routeIndex, Error = error };
        }
    }

    internal async Task DownloadAsync(UpdateManifest manifest, Stream output, IProgress<int> progress, CancellationToken token)
    {
        if (manifest == null || manifest.DownloadUrl != AppVersion.AssetUrl)
            throw new InvalidDataException("更新清单的下载地址无效。");

        var order = new List<int>(routes.Count);
        if (preferredRouteIndex >= 0 && preferredRouteIndex < routes.Count) order.Add(preferredRouteIndex);
        for (int i = 0; i < routes.Count; i++) if (i != preferredRouteIndex) order.Add(i);

        using (var totalTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            totalTimeout.CancelAfter(TimeSpan.FromMinutes(5));
            Exception lastError = null;
            foreach (int index in order)
            {
                totalTimeout.Token.ThrowIfCancellationRequested();
                var route = routes[index];
                if (output.CanSeek) { output.Position = 0; output.SetLength(0); }
                if (progress != null) progress.Report(0);
                try
                {
                    using (var routeTimeout = CancellationTokenSource.CreateLinkedTokenSource(totalTimeout.Token))
                    {
                        routeTimeout.CancelAfter(TimeSpan.FromMinutes(2));
                        using (var response = await OpenAsync(route.FormatUrl(manifest.DownloadUrl), route, routeTimeout.Token).ConfigureAwait(false))
                        using (var sha = SHA256.Create())
                        {
                            response.EnsureSuccessStatusCode();
                            if (response.StatusCode != HttpStatusCode.OK ||
                                (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != manifest.SizeBytes))
                                throw new InvalidDataException("安装包长度与更新清单不一致。");
                            long size = await TransferAsync(response, output, manifest.SizeBytes, sha, progress, routeTimeout.Token).ConfigureAwait(false);
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            if (size != manifest.SizeBytes || Hex(sha.Hash) != manifest.Sha256)
                                throw new InvalidDataException("安装包大小或 SHA-256 校验失败，请稍后重新下载。");
                            preferredRouteIndex = index;
                            return;
                        }
                    }
                }
                catch (Exception error)
                {
                    if (token.IsCancellationRequested) throw;
                    lastError = error;
                }
            }
            if (lastError != null) throw lastError;
            throw new OperationCanceledException(totalTimeout.Token);
        }
    }

    private async Task<HttpResponseMessage> OpenAsync(string url, UpdateRoute route, CancellationToken token)
    {
        var uri = new Uri(url);
        for (int i = 0; i < 6; i++)
        {
            if (!IsReleaseUri(uri, route)) throw new InvalidDataException("更新下载跳转到未经允许的地址。");
            var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308) return response;
            using (response)
            {
                var location = response.Headers.Location;
                if (location == null || !Uri.TryCreate(uri, location, out uri))
                    throw new InvalidDataException("更新下载跳转地址无效。");
            }
        }
        throw new InvalidDataException("更新下载跳转次数过多。");
    }

    private static bool IsReleaseUri(Uri uri, UpdateRoute route)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        if (uri.Host == "github.com")
            return uri.AbsolutePath.StartsWith("/renly-0203/MusicCue-Live/releases/download/", StringComparison.Ordinal) ||
                uri.AbsoluteUri == AppVersion.ManifestUrl || uri.AbsoluteUri == AppVersion.AssetUrl;
        if (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com" ||
            uri.Host == "github-releases.githubusercontent.com")
            return true;
        if (route != null && route.IsMirror && string.Equals(uri.Host, route.Host, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static async Task<long> TransferAsync(HttpResponseMessage response, Stream output, long limit, HashAlgorithm sha,
        IProgress<int> progress, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("下载超过允许的大小。");
        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        using (token.Register(() => response.Dispose()))
        {
            var buffer = new byte[65536];
            long size = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
            {
                size += read;
                if (size > limit) throw new InvalidDataException("下载超过允许的大小。");
                if (sha != null) sha.TransformBlock(buffer, 0, read, buffer, 0);
                await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                if (progress != null && limit > 0) progress.Report((int)(size * 100 / limit));
            }
            token.ThrowIfCancellationRequested();
            return size;
        }
    }

    internal static void StartVerifiedSetup(string path, UpdateManifest manifest, string directory, CancellationToken token)
    {
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sha = SHA256.Create())
        {
            if (locked.Length != manifest.SizeBytes || Hex(sha.ComputeHash(locked)) != manifest.Sha256)
                throw new InvalidDataException("下载的安装包校验失败，未启动安装。");
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(path, "--silent --update --close-running --launch --dir \"" + directory.TrimEnd('\\') + "\"")
            { UseShellExecute = false };
            using (Process.Start(start)) { }
        }
    }

    internal static string CreateDownloadPath()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MusicCueLive-Update");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, Guid.NewGuid().ToString("N") + "-" + AppVersion.SetupName);
    }

    internal static void TryDeleteDownload(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string Hex(byte[] hash)
    {
        var chars = new char[hash.Length * 2];
        const string digits = "0123456789abcdef";
        for (int i = 0; i < hash.Length; i++)
        {
            chars[i * 2] = digits[hash[i] >> 4];
            chars[i * 2 + 1] = digits[hash[i] & 15];
        }
        return new string(chars);
    }

    public void Dispose() { http.Dispose(); }
}
