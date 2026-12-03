using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

internal static class AudioUrlImporterTests
{
    internal sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> response;
        internal Handler(Func<HttpRequestMessage, HttpResponseMessage> response) { this.response = response; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { return Task.FromResult(response(request)); }
    }

    internal sealed class FixtureContent : HttpContent
    {
        private readonly Stream stream;
        internal FixtureContent(Stream stream) { this.stream = stream; }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream output, TransportContext context)
        { throw new NotSupportedException(); }
        protected override Task<Stream> CreateContentReadStreamAsync() { return Task.FromResult(stream); }
        protected override void Dispose(bool disposing)
        { if (disposing) stream.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class StreamingFixture : Stream
    {
        private long remaining;
        private readonly TaskCompletionSource<bool> waiting;
        internal StreamingFixture(long remaining, TaskCompletionSource<bool> waiting = null)
        { this.remaining = remaining; this.waiting = waiting; }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long length) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int length = (int)Math.Min(remaining, count);
            remaining -= length;
            Array.Clear(buffer, offset, length);
            return length;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            if (remaining != 0 || waiting == null) return Task.FromResult(Read(buffer, offset, count));
            waiting.TrySetResult(true);
            // The downloader must be able to stop even when a response stream ignores cancellation.
            return new TaskCompletionSource<int>().Task;
        }
    }

    private sealed class Reports : IProgress<AudioImportProgress>
    {
        internal readonly List<AudioImportProgress> Items = new List<AudioImportProgress>();
        public void Report(AudioImportProgress value) { Items.Add(value); }
    }

    private static int checks;
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
        Console.WriteLine("PASS " + message);
    }

    internal static byte[] Wav()
    {
        using (var output = new MemoryStream())
        {
            using (var writer = new WaveFileWriter(output, new WaveFormat(48000, 16, 1)))
                writer.Write(new byte[48000 * 2 * 2], 0, 48000 * 2 * 2);
            return output.ToArray();
        }
    }

    internal static HttpResponseMessage Response(byte[] bytes, string mime = null)
    {
        var content = new ByteArrayContent(bytes);
        if (mime != null) content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task Reject(Func<Task<AudioImportResult>> input, string expected, string name)
    {
        try { await input(); }
        catch (InvalidDataException error) { Require(error.Message.Contains(expected), name + " (" + error.Message + ")"); return; }
        throw new InvalidOperationException(name + " accepted invalid input");
    }

    private static async Task Run(string root)
    {
        string audio = Path.Combine(root, "audio");
        byte[] wav = Wav();
        var requests = new List<string>();
        var report = new Reports();
        using (var importer = new AudioUrlImporter(root, new Handler(request => {
            requests.Add(request.RequestUri.AbsolutePath);
            if (requests.Count == 1) return new HttpResponseMessage(HttpStatusCode.Found) {
                Headers = { Location = new Uri("/test.wav", UriKind.Relative) }
            };
            return Response(wav);
        })))
        {
            var first = await importer.ImportAsync("https://example.test/start", null, report, CancellationToken.None);
            var second = await importer.ImportAsync("https://example.test/test.wav", null, null, CancellationToken.None);
            Require(requests.Take(2).SequenceEqual(new[] { "/start", "/test.wav" }) && Path.GetDirectoryName(first.FilePath) == audio &&
                Path.GetFileName(first.FilePath) == "test.wav" && Path.GetFileName(second.FilePath) == "test-2.wav" &&
                File.ReadAllBytes(first.FilePath).SequenceEqual(wav), "302 relative redirect, file bytes, cache location, and no overwrite");
            Require(first.Waveform.Duration >= 1900 && report.Items.Any(item => item.Percent == 100 && item.BytesDownloaded == wav.Length),
                "download progress and decoded waveform are returned");
        }
        using (var importer = new AudioUrlImporter(root, new Handler(request => Response(wav, "audio/x-wav"))))
        {
            var third = await importer.ImportAsync("http://example.test/no-extension", null, null, CancellationToken.None);
            Require(Path.GetFileName(third.FilePath) == "no-extension.wav", "MIME selects an extension for an extensionless URL");
        }
        using (var importer = new AudioUrlImporter(root, new Handler(request => {
            var response = Response(wav, "audio/mpeg");
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = "下载.wav" };
            return response;
        })))
        {
            var fourth = await importer.ImportAsync("https://example.test/mismatch.mp3", null, null, CancellationToken.None);
            Require(Path.GetFileName(fourth.FilePath) == "下载.wav", "Content-Disposition takes precedence over URL and MIME");
        }
        using (var importer = new AudioUrlImporter(root, new Handler(request => Response(wav, "application/octet-stream"))))
        {
            var magic = await importer.ImportAsync("https://example.test/opaque", "CON.other", null, CancellationToken.None);
            var name = await importer.ImportAsync("https://example.test/opaque", "../" + new string('长', 90), null, CancellationToken.None);
            Require(Path.GetExtension(magic.FilePath) == ".wav" && Path.GetFileName(magic.FilePath) == "导入音频.wav" &&
                Path.GetDirectoryName(name.FilePath) == audio && Path.GetFileName(name.FilePath).Length <= 64 && !Path.GetFileName(name.FilePath).Contains(".."),
                "magic-byte fallback and safe filename handling");
        }

        var before = Directory.GetFiles(audio).OrderBy(path => path).ToArray();
        int called = 0;
        using (var importer = new AudioUrlImporter(root, new Handler(request => { called++; return Response(wav); })))
        {
            foreach (string url in new[] { "file:///C:/track.wav", "javascript:alert(1)", "ftp://example.test/a.wav",
                "https://name:pass@example.test/a.wav", "https://example.test/a.wav\r\n", "https://example.test/a%0a.wav" })
                await Reject(() => importer.ImportAsync(url, null, null, CancellationToken.None), "直链", "URI gate rejects illegal input");
            Require(called == 0, "invalid URLs never reach HTTP transport");
        }
        int redirectCalls = 0;
        using (var importer = new AudioUrlImporter(root, new Handler(request => {
            redirectCalls++;
            return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("file:///C:/track.wav") } };
        })))
        {
            await Reject(() => importer.ImportAsync("https://example.test/start", null, null, CancellationToken.None), "http", "redirect target is revalidated");
            Require(redirectCalls == 1, "unsafe redirect never reaches HTTP transport");
        }
        redirectCalls = 0;
        using (var importer = new AudioUrlImporter(root, new Handler(request => {
            redirectCalls++;
            return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = request.RequestUri } };
        })))
        {
            await Reject(() => importer.ImportAsync("https://example.test/loop", null, null, CancellationToken.None), "重定向次数", "redirect loops are bounded");
            Require(redirectCalls == 6, "at most five redirects are followed");
        }
        foreach (string mime in new[] { "text/html", "text/plain", "application/xhtml+xml", "application/json", "image/png" })
        {
            using (var importer = new AudioUrlImporter(root, new Handler(request => Response(wav, mime))))
                await Reject(() => importer.ImportAsync("https://example.test/page.wav", null, null, CancellationToken.None), "非音频", "non-audio MIME is rejected");
        }
        using (var importer = new AudioUrlImporter(root, new Handler(request => {
            var response = Response(wav);
            response.Content.Headers.ContentLength = AudioUrlImporter.MaxBytes + 1;
            return response;
        })))
            await Reject(() => importer.ImportAsync("https://example.test/huge.wav", null, null, CancellationToken.None), "100 MB", "declared size limit is enforced");
        using (var importer = new AudioUrlImporter(root, new Handler(request => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new FixtureContent(new StreamingFixture(AudioUrlImporter.MaxBytes + 1))
        })))
            await Reject(() => importer.ImportAsync("https://example.test/stream.wav", null, null, CancellationToken.None), "100 MB", "unbounded response is stopped at the streaming size limit");
        using (var importer = new AudioUrlImporter(root, new Handler(request => Response(new byte[] { 1, 2, 3, 4 }))))
        {
            await Reject(() => importer.ImportAsync("https://example.test/damaged.wav", null, null, CancellationToken.None), "无法解码", "fake audio with a supported extension is rejected");
            await Reject(() => importer.ImportAsync("https://example.test/unknown", null, null, CancellationToken.None), "无法识别", "unknown audio type is rejected");
        }
        using (var importer = new AudioUrlImporter(root, new Handler(request => {
            var response = Response(wav);
            response.Content.Headers.ContentLength = wav.Length + 100;
            return response;
        })))
            await Reject(() => importer.ImportAsync("https://example.test/truncated.wav", null, null, CancellationToken.None), "下载不完整", "truncated response does not reach the decoder");
        var stalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var importer = new AudioUrlImporter(root, new Handler(request => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new FixtureContent(new StreamingFixture(180 * 1024, stalled))
        })))
        using (var stop = new CancellationTokenSource())
        {
            var pending = importer.ImportAsync("https://example.test/cancel.wav", null, null, stop.Token);
            if (await Task.WhenAny(stalled.Task, Task.Delay(3000)) != stalled.Task) throw new InvalidOperationException("Cancellation fixture failed to stream data");
            stop.Cancel();
            if (await Task.WhenAny(pending, Task.Delay(3000)) != pending) throw new InvalidOperationException("Cancellation did not stop the download");
            try { await pending; throw new InvalidOperationException("Cancelled stream was accepted"); }
            catch (OperationCanceledException) { Require(true, "download cancellation completes even for a stalled stream"); }
        }
        Require(before.SequenceEqual(Directory.GetFiles(audio).OrderBy(path => path)), "failed and cancelled imports leave neither staging nor final files");
    }

    [STAThread] private static int Main(string[] args)
    {
        try { Run(args[0]).GetAwaiter().GetResult(); Console.WriteLine("PASS " + checks + " audio URL checks"); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
