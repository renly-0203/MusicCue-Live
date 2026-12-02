using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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

internal sealed class AppUpdater : IDisposable
{
    private readonly HttpClient http;

    internal AppUpdater() : this(CreateHandler()) { }

    internal AppUpdater(HttpMessageHandler transport)
    {
        http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MusicCueLive/" + AppVersion.Display);
        http.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
    }

    private static HttpClientHandler CreateHandler()
    {
        if ((int)ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
    }

    internal async Task<UpdateManifest> CheckAsync(CancellationToken token)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using (var response = await OpenAsync(AppVersion.ManifestUrl, timeout.Token).ConfigureAwait(false))
            using (var buffer = new MemoryStream())
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                await TransferAsync(response, buffer, 64 * 1024, null, null, timeout.Token).ConfigureAwait(false);
                return UpdateManifest.Parse(buffer.ToArray());
            }
        }
    }

    internal async Task DownloadAsync(UpdateManifest manifest, Stream output, IProgress<int> progress, CancellationToken token)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            using (var response = await OpenAsync(manifest.DownloadUrl, timeout.Token).ConfigureAwait(false))
            using (var sha = SHA256.Create())
            {
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.OK ||
                    (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != manifest.SizeBytes))
                    throw new InvalidDataException("安装包长度与更新清单不一致。");
                long size = await TransferAsync(response, output, manifest.SizeBytes, sha, progress, timeout.Token).ConfigureAwait(false);
                sha.TransformFinalBlock(new byte[0], 0, 0);
                if (size != manifest.SizeBytes || Hex(sha.Hash) != manifest.Sha256)
                    throw new InvalidDataException("安装包大小或 SHA-256 校验失败，请稍后重新下载。");
            }
        }
    }

    private async Task<HttpResponseMessage> OpenAsync(string url, CancellationToken token)
    {
        var uri = new Uri(url);
        for (int i = 0; i < 6; i++)
        {
            if (!IsReleaseUri(uri)) throw new InvalidDataException("更新下载跳转到未经允许的地址。");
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

    private static bool IsReleaseUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        if (uri.Host == "github.com")
            return uri.AbsolutePath.StartsWith("/renly-0203/MusicCue-Live/releases/download/", StringComparison.Ordinal) ||
                uri.AbsoluteUri == AppVersion.ManifestUrl || uri.AbsoluteUri == AppVersion.AssetUrl;
        return uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com" ||
            uri.Host == "github-releases.githubusercontent.com";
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
                if (progress != null) progress.Report((int)(100 * size / limit));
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
                throw new InvalidDataException("安装包 SHA-256 校验失败，请重新下载。");
            var assembly = AssemblyName.GetAssemblyName(path);
            if (assembly.Name != "MusicCueLive-Setup" || assembly.Version != new Version(manifest.VersionText + ".0"))
                throw new InvalidDataException("安装包的版本与更新清单不一致。");
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(path, "--update-dir \"" + directory.TrimEnd('\\') + "\" --launch --show-errors") {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true
            };
            using (var process = Process.Start(start))
                if (process == null) throw new IOException("无法启动安装包。");
        }
    }

    internal static string CreateDownloadPath()
    {
        string cache = Path.Combine(Path.GetTempPath(), "MusicCueLive-Updates");
        Directory.CreateDirectory(cache);
        foreach (var previous in Directory.GetFiles(cache, "MusicCueLive-Setup-*.exe"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(previous) < DateTime.UtcNow.AddDays(-1)) TryDeleteDownload(previous);
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        return Path.Combine(cache, "MusicCueLive-Setup-" + Guid.NewGuid().ToString("N") + ".exe");
    }

    internal static void TryDeleteDownload(string path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
    public void Dispose() { http.Dispose(); }
}
