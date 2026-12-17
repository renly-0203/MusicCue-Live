using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class UpdaterMirrorTests
{
    private static int passed;
    private static int failed;

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;
        internal readonly List<string> RequestedUrls = new List<string>();

        internal FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            this.respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (RequestedUrls) RequestedUrls.Add(request.RequestUri.AbsoluteUri);
            return respond(request, cancellationToken);
        }
    }

    private static int Main()
    {
        try
        {
            TestDirectSuccessSkipsMirrors().GetAwaiter().GetResult();
            TestDirectBlockedFallsBackToMirror().GetAwaiter().GetResult();
            TestTamperedMirrorFallsBackToHealthyMirror().GetAwaiter().GetResult();
            TestUnauthorizedRedirectRejected().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("UNHANDLED: " + ex);
        }
        Console.WriteLine("UpdaterMirrorTests: " + passed + " passed, " + failed + " failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string label)
    {
        if (condition) { passed++; Console.WriteLine("PASS: " + label); }
        else { failed++; Console.WriteLine("FAIL: " + label); }
    }

    private static byte[] MakeManifestJson(byte[] payload)
    {
        string sha;
        using (var hash = SHA256.Create())
            sha = BitConverter.ToString(hash.ComputeHash(payload)).Replace("-", "").ToLowerInvariant();
        string json = "{\"version\":\"9.9.9\",\"publishedAt\":\"2026-12-17\",\"notes\":\"test\",\"assetName\":\"" +
            AppVersion.SetupName + "\",\"downloadUrl\":\"" + AppVersion.AssetUrl + "\",\"sha256\":\"" +
            sha + "\",\"sizeBytes\":" + payload.Length + "}";
        return Encoding.UTF8.GetBytes(json);
    }

    private static async Task TestDirectSuccessSkipsMirrors()
    {
        byte[] payload = Encoding.UTF8.GetBytes("valid-setup-bytes-direct");
        byte[] manifestBytes = MakeManifestJson(payload);
        var handler = new FakeHandler((req, ct) =>
        {
            if (req.RequestUri.AbsoluteUri == AppVersion.ManifestUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        });
        using (var updater = new AppUpdater(handler, new[] { "https://mirror1.example/", "https://mirror2.example/" }) { MirrorRaceDelayMs = 500 })
        {
            var manifest = await updater.CheckAsync(CancellationToken.None);
            Check(manifest != null && manifest.VersionText == "9.9.9" && !updater.UsingMirror && handler.RequestedUrls.Count == 1,
                "Fast direct GitHub succeeds without touching mirrors");
        }
    }

    private static async Task TestDirectBlockedFallsBackToMirror()
    {
        byte[] payload = Encoding.UTF8.GetBytes("valid-setup-bytes-from-mirror");
        byte[] manifestBytes = MakeManifestJson(payload);
        var handler = new FakeHandler(async (req, ct) =>
        {
            string url = req.RequestUri.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                await Task.Delay(10000, ct);
                throw new HttpRequestException("blocked");
            }
            if (url == "https://mirror2.example/" + AppVersion.ManifestUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) };
            if (url == "https://mirror2.example/" + AppVersion.AssetUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using (var updater = new AppUpdater(handler, new[] { "https://mirror1.example/", "https://mirror2.example/" }) { MirrorRaceDelayMs = 60 })
        {
            var manifest = await updater.CheckAsync(CancellationToken.None);
            Check(manifest != null && manifest.VersionText == "9.9.9" && updater.UsingMirror,
                "Blocked direct GitHub automatically races and succeeds via working mirror");

            using (var output = new MemoryStream())
            {
                await updater.DownloadAsync(manifest, output, null, CancellationToken.None);
                Check(output.ToArray().Length == payload.Length && updater.UsingMirror,
                    "DownloadAsync reuses winning mirror and verifies SHA-256");
            }
        }
    }

    private static async Task TestTamperedMirrorFallsBackToHealthyMirror()
    {
        byte[] goodPayload = Encoding.UTF8.GetBytes("authentic-installer-payload-12345");
        byte[] badPayload = Encoding.UTF8.GetBytes("tampered--installer-payload-99999");
        byte[] manifestBytes = MakeManifestJson(goodPayload);
        var handler = new FakeHandler((req, ct) =>
        {
            string url = req.RequestUri.AbsoluteUri;
            if (url == "https://mirror1.example/" + AppVersion.ManifestUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) });
            if (url == "https://mirror1.example/" + AppVersion.AssetUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(badPayload) });
            if (url == "https://mirror2.example/" + AppVersion.AssetUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(goodPayload) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        });
        using (var updater = new AppUpdater(handler, new[] { "https://mirror1.example/", "https://mirror2.example/" }) { MirrorRaceDelayMs = 20 })
        {
            var manifest = await updater.CheckAsync(CancellationToken.None);
            using (var output = new MemoryStream())
            {
                await updater.DownloadAsync(manifest, output, null, CancellationToken.None);
                Check(Encoding.UTF8.GetString(output.ToArray()) == "authentic-installer-payload-12345",
                    "Tampered mirror payload fails SHA-256 and automatically falls back to healthy mirror");
            }
        }
    }

    private static async Task TestUnauthorizedRedirectRejected()
    {
        var handler = new FakeHandler((req, ct) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example/fake.json");
            return Task.FromResult(redirect);
        });
        using (var updater = new AppUpdater(handler, new[] { "https://mirror1.example/" }) { MirrorRaceDelayMs = 20 })
        {
            bool rejected = false;
            try { await updater.CheckAsync(CancellationToken.None); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Redirect to unauthorized third-party host is rejected");
        }
    }
}
