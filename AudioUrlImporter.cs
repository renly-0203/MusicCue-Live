using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class AudioImportProgress
{
    internal readonly long BytesDownloaded;
    internal readonly long? TotalBytes;
    internal readonly string Stage;

    internal int Percent
    { get { return TotalBytes.GetValueOrDefault() > 0 ? (int)Math.Min(100, BytesDownloaded * 100 / TotalBytes.Value) : -1; } }

    internal AudioImportProgress(long bytesDownloaded, long? totalBytes, string stage)
    { BytesDownloaded = bytesDownloaded; TotalBytes = totalBytes; Stage = stage; }
}

internal sealed class AudioImportResult
{
    internal readonly string FilePath;
    internal readonly string DisplayName;
    internal readonly WaveformData Waveform;

    internal AudioImportResult(string filePath, string displayName, WaveformData waveform)
    { FilePath = filePath; DisplayName = displayName; Waveform = waveform; }
}

internal sealed class AudioUrlImporter : IDisposable
{
    internal const long MaxBytes = 100L * 1024 * 1024;
    private const string SizeError = "音频文件超过 100 MB 大小限制。";
    private const string FormatError = "无法识别该链接的音频格式，仅支持 MP3 / WAV / M4A / FLAC / AAC / WMA 公开直链。";
    private const string DecodeError = "下载的文件无法解码，请确认链接指向有效且未加密的音频文件。";
    private const string ContentError = "该链接返回的是网页或非音频内容，请粘贴直接指向音频文件（MP3 / WAV / M4A / FLAC / AAC / WMA）的公开直链。";
    private const string DiskError = @"无法保存导入音频，请检查 data\audio 目录权限和剩余空间。";
    private static readonly Regex Controls = new Regex(@"[\p{Cc}]|%(?:0[0-9a-f]|1[0-9a-f]|7f)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ReservedName = new Regex(@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly HttpClient client;
    private readonly string audioDirectory;

    internal AudioUrlImporter(string settingsDirectory) : this(settingsDirectory, CreateHandler()) { }

    internal AudioUrlImporter(string settingsDirectory, HttpMessageHandler handler)
    {
        audioDirectory = Path.Combine(Path.GetFullPath(settingsDirectory), "audio");
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MusicCueLive/" + AppVersion.Display);
    }

    private static HttpClientHandler CreateHandler()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
    }

    internal async Task<AudioImportResult> ImportAsync(string url, string preferredName, IProgress<AudioImportProgress> progress, CancellationToken cancellation)
    {
        Uri finalUri = ValidateUrl(url);
        string temporary = null, probe = null;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            try
            {
                string suggested, extension;
                long downloaded;
                long? total;
                var opened = await OpenAsync(finalUri, token).ConfigureAwait(false);
                finalUri = opened.Item1;
                using (var response = opened.Item2)
                {
                    if (response.StatusCode != HttpStatusCode.OK || response.Content == null)
                        throw new InvalidDataException("音频链接返回 HTTP " + (int)response.StatusCode + "，无法下载完整文件。");
                    var content = response.Content;
                    string mime = content.Headers.ContentType == null ? "" : content.Headers.ContentType.MediaType ?? "";
                    if (IsNonAudio(mime)) throw new InvalidDataException(ContentError);
                    total = content.Headers.ContentLength;
                    if (total > MaxBytes) throw new InvalidDataException(SizeError);
                    string disposition = DispositionName(content.Headers.ContentDisposition);
                    string urlName = LeafName(Uri.UnescapeDataString(finalUri.AbsolutePath));
                    suggested = !string.IsNullOrWhiteSpace(disposition) ? disposition : urlName;
                    extension = SupportedExtension(disposition) ?? SupportedExtension(urlName) ?? MimeExtension(mime);
                    token.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(audioDirectory);
                    string path = Path.Combine(audioDirectory, "." + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        temporary = path;
                        downloaded = await DownloadAsync(response, file, total, progress, token).ConfigureAwait(false);
                    }
                }

                Report(progress, downloaded, total, "正在验证音频格式…");
                token.ThrowIfCancellationRequested();
                string magic = DetectMagic(temporary, extension);
                extension = extension ?? magic;
                if (extension == null) throw new InvalidDataException(FormatError);
                if (magic != null && magic != extension) throw new InvalidDataException(DecodeError);

                // Media Foundation uses the extension to choose a decoder. This staging name is never returned to the editor.
                string validationPath = Path.ChangeExtension(temporary, extension);
                File.Move(temporary, validationPath);
                probe = validationPath;
                temporary = null;
                WaveformData waveform = await Task.Run(() => Decode(validationPath, token), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                string stem = SafeStem(string.IsNullOrWhiteSpace(preferredName) ? suggested : preferredName);
                string finalPath = MoveUnique(probe, stem, extension, token);
                probe = null;
                string displayName = string.IsNullOrWhiteSpace(preferredName) ? Path.GetFileNameWithoutExtension(finalPath) : preferredName.Trim();
                return new AudioImportResult(finalPath, displayName, waveform);
            }
            catch (OperationCanceledException error)
            {
                cancellation.ThrowIfCancellationRequested();
                throw new InvalidDataException("音频链接响应或下载超时，请稍后重试。", error);
            }
            catch (HttpRequestException error) { throw new InvalidDataException("无法下载音频，请检查网络或直链是否公开有效。", error); }
            catch (InvalidDataException) { throw; }
            catch (IOException error) { throw new InvalidDataException(DiskError, error); }
            catch (UnauthorizedAccessException error) { throw new InvalidDataException(DiskError, error); }
            catch (SecurityException error) { throw new InvalidDataException(DiskError, error); }
            finally
            {
                TryDelete(temporary);
                TryDelete(probe);
            }
        }
    }

    private async Task<Tuple<Uri, HttpResponseMessage>> OpenAsync(Uri uri, CancellationToken token)
    {
        using (var headers = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            headers.CancelAfter(TimeSpan.FromSeconds(20));
            for (int redirects = 0; ; redirects++)
            {
                var response = await GetResponseAsync(uri, headers.Token).ConfigureAwait(false);
                if (!IsRedirect(response.StatusCode)) return Tuple.Create(uri, response);
                using (response)
                {
                    if (redirects == 5) throw new InvalidDataException("音频链接重定向次数过多。");
                    var location = response.Headers.Location;
                    if (location == null || Controls.IsMatch(location.OriginalString))
                        throw new InvalidDataException("音频链接的重定向地址无效。");
                    uri = ValidateUrl(location.IsAbsoluteUri ? location.OriginalString : new Uri(uri, location).AbsoluteUri);
                }
            }
        }
    }

    private async Task<HttpResponseMessage> GetResponseAsync(Uri uri, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        try { return await WithCancellation(pending, token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // Dispose a late response from a handler that does not honor cancellation.
            ObserveLateResponse(pending);
            throw;
        }
    }

    private static void ObserveLateResponse(Task<HttpResponseMessage> pending)
    {
        pending.ContinueWith(task => {
            if (task.Status == TaskStatus.RanToCompletion) task.Result.Dispose();
            else if (task.IsFaulted) GC.KeepAlive(task.Exception);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void ObserveLateFault(Task pending)
    {
        pending.ContinueWith(task => GC.KeepAlive(task.Exception), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static async Task<T> WithCancellation<T>(Task<T> pending, CancellationToken token)
    {
        if (pending.IsCompleted) return await pending.ConfigureAwait(false);
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (token.Register(() => stop.TrySetResult(true)))
        {
            if (await Task.WhenAny(pending, stop.Task).ConfigureAwait(false) == pending)
                return await pending.ConfigureAwait(false);
            ObserveLateFault(pending);
            throw new OperationCanceledException(token);
        }
    }

    private static async Task<long> DownloadAsync(HttpResponseMessage response, Stream output, long? total, IProgress<AudioImportProgress> progress, CancellationToken token)
    {
        long downloaded = 0;
        long lastReport = 0;
        var buffer = new byte[65536];
        Report(progress, downloaded, total, "正在下载");
        try
        {
            using (token.Register(response.Dispose))
            {
                var input = await ReadBodyAsync(() => response.Content.ReadAsStreamAsync(), token).ConfigureAwait(false);
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    int read = await ReadBodyAsync(() => input.ReadAsync(buffer, 0, buffer.Length, token), token).ConfigureAwait(false);
                    if (read == 0) break;
                    downloaded += read;
                    if (downloaded > MaxBytes) throw new InvalidDataException(SizeError);
                    await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                    if (downloaded - lastReport >= 128 * 1024)
                    {
                        Report(progress, downloaded, total, "正在下载");
                        lastReport = downloaded;
                    }
                }
            }
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
        token.ThrowIfCancellationRequested();
        if (downloaded == 0) throw new InvalidDataException("音频链接返回了空文件。");
        if (total.HasValue && downloaded != total.Value) throw new InvalidDataException("音频下载不完整，请重试。");
        return downloaded;
    }

    private static async Task<T> ReadBodyAsync<T>(Func<Task<T>> read, CancellationToken token)
    {
        try { return await WithCancellation(read(), token).ConfigureAwait(false); }
        catch (IOException error) { throw new InvalidDataException("音频下载中断，请检查网络后重试。", error); }
        catch (HttpRequestException error) { throw new InvalidDataException("音频下载中断，请检查网络后重试。", error); }
        catch (ObjectDisposedException error) { throw new InvalidDataException("音频下载中断，请检查网络后重试。", error); }
    }

    private static WaveformData Decode(string path, CancellationToken token)
    {
        try
        {
            var waveform = WaveformData.Read(path, 700, token, requirePlayableAudio: true);
            if (!(waveform.Duration > 0) || double.IsInfinity(waveform.Duration)) throw new InvalidDataException(DecodeError);
            return waveform;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { throw new InvalidDataException(DecodeError, error); }
    }

    internal static Uri ValidateUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("请输入公开音频直链。");
        if (Controls.IsMatch(text)) throw new InvalidDataException("音频直链包含非法控制字符。");
        text = text.Trim();
        Uri uri;
        if ((!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            !Uri.TryCreate(text, UriKind.Absolute, out uri) || !uri.IsWellFormedOriginalString() || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            text.Substring(text.IndexOf("://", StringComparison.Ordinal) + 3).Split('/', '?', '#')[0].IndexOf('@') >= 0)
            throw new InvalidDataException("仅支持合法的 http:// 或 https:// 公开音频直链。");
        return uri;
    }

    private string MoveUnique(string temporary, string stem, string extension, CancellationToken token)
    {
        for (int index = 1; ; index++)
        {
            token.ThrowIfCancellationRequested();
            string suffix = index == 1 ? "" : "-" + index.ToString(CultureInfo.InvariantCulture);
            string truncated = Truncate(stem, 64 - suffix.Length - extension.Length).TrimEnd(' ', '.');
            if (IsReservedStem(truncated + suffix)) truncated = "导入音频";
            string path = Path.Combine(audioDirectory, truncated + suffix + extension);
            if (File.Exists(path) || Directory.Exists(path)) continue;
            try { File.Move(temporary, path); return path; }
            catch (IOException) { if (!File.Exists(path) && !Directory.Exists(path)) throw; }
        }
    }

    private static string SafeStem(string name)
    {
        string extension = SupportedExtension(name);
        string raw = (name ?? "").Trim();
        if (extension != null) raw = raw.Substring(0, raw.Length - extension.Length);
        var safe = new StringBuilder(raw.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in raw) safe.Append(Array.IndexOf(invalid, c) >= 0 || char.IsControl(c) ? '_' : c);
        string stem = safe.ToString();
        while (stem.Contains("..")) stem = stem.Replace("..", "_");
        stem = Truncate(stem, 64).Trim(' ', '.');
        return stem.Length == 0 || IsReservedStem(stem) ? "导入音频" : stem;
    }

    private static bool IsReservedStem(string stem)
    {
        int dot = stem.IndexOf('.');
        string firstPart = dot < 0 ? stem : stem.Substring(0, dot);
        return ReservedName.IsMatch(firstPart.TrimEnd());
    }

    private static string Truncate(string value, int length)
    {
        if (value.Length <= length) return value;
        if (char.IsHighSurrogate(value[length - 1])) length--;
        return value.Substring(0, length);
    }

    private static string LeafName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        int slash = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\'));
        return value.Substring(slash + 1).Trim();
    }

    private static string SupportedExtension(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        int dot = name.LastIndexOf('.');
        if (dot < 0 || (name.Length - dot != 4 && name.Length - dot != 5)) return null;
        string extension = name.Substring(dot).ToLowerInvariant();
        return LocalPlayer.Supports("audio" + extension) ? extension : null;
    }

    private static string MimeExtension(string value)
    {
        switch (value.ToLowerInvariant())
        {
            case "audio/mpeg": case "audio/mp3": return ".mp3";
            case "audio/wav": case "audio/x-wav": case "audio/wave": return ".wav";
            case "audio/mp4": case "audio/x-m4a": case "audio/m4a": return ".m4a";
            case "audio/flac": case "audio/x-flac": return ".flac";
            case "audio/aac": case "audio/aacp": case "audio/x-aac": return ".aac";
            case "audio/x-ms-wma": return ".wma";
            default: return null;
        }
    }

    private static string DetectMagic(string path, string hint)
    {
        byte[] bytes;
        using (var reader = new BinaryReader(File.OpenRead(path))) bytes = reader.ReadBytes(16);
        if (bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WAVE") return ".wav";
        if (bytes.Length >= 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "fLaC") return ".flac";
        if (bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 4, 4) == "ftyp") return ".m4a";
        if (bytes.Length >= 16 && new Guid(bytes) == new Guid("75b22630-668e-11cf-a6d9-00aa0062ce6c")) return ".wma";
        if (bytes.Length >= 3 && Encoding.ASCII.GetString(bytes, 0, 3) == "ID3") return hint == ".aac" ? ".aac" : ".mp3"; // Some AAC files also carry ID3 tags.
        if (bytes.Length >= 4 && bytes[0] == 0xff && (bytes[1] & 0xe0) == 0xe0 && (bytes[1] & 0x06) != 0 && (bytes[1] & 0x18) != 0x08 && (bytes[2] & 0xf0) != 0xf0 && (bytes[2] & 0x0c) != 0x0c) return ".mp3";
        return null;
    }

    private static bool IsRedirect(HttpStatusCode status)
    { return (int)status == 301 || (int)status == 302 || (int)status == 303 || (int)status == 307 || (int)status == 308; }

    private static bool IsNonAudio(string mime)
    {
        return mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
            mime.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0 || mime.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0 ||
            mime.EndsWith("xml", StringComparison.OrdinalIgnoreCase);
    }

    private static string DispositionName(ContentDispositionHeaderValue header)
    { return header == null ? null : LeafName((header.FileNameStar ?? header.FileName ?? "").Trim('"')); }

    private static void Report(IProgress<AudioImportProgress> progress, long downloaded, long? total, string stage)
    { if (progress != null) progress.Report(new AudioImportProgress(downloaded, total, stage)); }

    private static void TryDelete(string path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() { client.Dispose(); }
}
