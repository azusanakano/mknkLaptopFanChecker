using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mknk.LaptopFanChecker;

// An isolated copy is supplied by Run-PackagingTests.ps1. This never contacts GitHub.
internal static class PortableUpdateWindowsTests
{
    private static int _passed;
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        _passed++;
    }

    private static void Reject<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { _passed++; return; }
        throw new Exception("Expected rejection: " + message);
    }

    private sealed class Feed : HttpMessageHandler
    {
        public byte[] Payload;
        public string Json;
        public string Redirect;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            const string root = "https://api.github.com/repos/azusanakano/mknkLaptopFanChecker/releases/";
            Requests++;
            if (request.RequestUri.AbsoluteUri == root + "latest")
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Json) });
            if (request.RequestUri.AbsoluteUri == root + "assets/101" && Redirect != null)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(Redirect);
                return Task.FromResult(redirect);
            }
            if (request.RequestUri.AbsoluteUri != (Redirect ?? root + "assets/101"))
                throw new Exception("Unexpected URL");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        }
    }

    private static string Metadata(string version, byte[] bytes)
    {
        string hash;
        using (var stream = new MemoryStream(bytes, false)) hash = PortableHost.Hash(stream).ToLowerInvariant();
        return "{\"tag_name\":\"v" + version + "\",\"draft\":false,\"prerelease\":false,\"assets\":[" +
            "{\"id\":101,\"state\":\"uploaded\",\"name\":\"mknkLaptopFanChecker.exe\",\"size\":" +
            bytes.Length + ",\"digest\":\"sha256:" + hash + "\"}]}";
    }

    private static PortableRelease Parse(string json, string version)
    {
        return PortableRelease.Parse(Encoding.UTF8.GetBytes(json), new Version(version));
    }

    private static void Run(string host, string next, string gui)
    {
        string original = PortableHost.FileHash(host);
        byte[] bytes = File.ReadAllBytes(next);
        string version = PortableHost.Inspect(next).ToString();
        string json = Metadata(version, bytes);
        Check(PortableHost.Inspect(host).ToString() == "0.0.1", "requires a disposable test host");
        Check(Parse(json, version) == null && Parse(json, "65535.0.0") == null, "no reinstall or downgrade");
        Check(Parse(Metadata("1.10.0", bytes), "1.9.9") != null, "compare versions numerically");
        foreach (string bad in new[] {
            json.Replace("draft\":false", "draft\":true"), json.Replace("prerelease\":false", "prerelease\":true"),
            json.Replace("v" + version, "v1.2.3-rc"), json.Replace("sha256:", "sha1:"),
            json.Replace("mknkLaptopFanChecker.exe", "setup.exe"), json.Replace("uploaded", "pending"),
            json.Replace("\"size\":" + bytes.Length, "\"size\":67108865"), json.Replace("\"id\":101", "\"id\":0")
        })
            Reject<InvalidDataException>(() => Parse(bad, "0.0.1"), "invalid release");
        foreach (string uri in new[] { "http://release-assets.githubusercontent.com/x", "https://example.com/x",
            "https://release-assets.githubusercontent.com.evil.example/x", "https://user@objects.githubusercontent.com/x",
            "https://objects.githubusercontent.com:8000/x", "file:///C:/update.exe" })
            Check(!PortableRelease.AllowedAssetRedirect(new Uri(uri)), "untrusted redirect");

        var feed = new Feed { Json = json, Payload = bytes };
        using (var http = new HttpClient(feed))
        {
            Func<PendingUpdate> check = () => PortableRelease.CheckAsync(http, host, original, CancellationToken.None).GetAwaiter().GetResult();
            feed.Status = HttpStatusCode.NotFound;
            Check(check() == null && feed.Requests == 1, "no releases yet");
            feed.Status = HttpStatusCode.Forbidden;
            Reject<HttpRequestException>(() => check(), "rate limited");
            feed.Status = HttpStatusCode.OK;
            feed.Redirect = "https://example.com/other";
            Reject<HttpRequestException>(() => check(), "untrusted location not followed");
            feed.Redirect = null;
            feed.Payload = new byte[64];
            Reject<InvalidDataException>(() => check(), "incomplete transfer");
            feed.Payload = (byte[])bytes.Clone();
            feed.Payload[100] ^= 1;
            Reject<InvalidDataException>(() => check(), "wrong hash");
            feed.Payload = File.ReadAllBytes(gui);
            feed.Json = Metadata(version, feed.Payload);
            Reject<InvalidDataException>(() => check(), "reject the managed payload even with a valid digest");
            feed.Payload = File.ReadAllBytes(typeof(PortableUpdateWindowsTests).Assembly.Location);
            feed.Json = Metadata(version, feed.Payload);
            Reject<InvalidDataException>(() => check(), "reject a different product even with a valid digest");
            feed.Payload = bytes;
            feed.Json = Metadata("5.6.7", bytes);
            Reject<InvalidDataException>(() => check(), "tag does not match the binary");
            feed.Json = json;
            Reject<IOException>(() => PortableRelease.CheckAsync(http, host, "changed", CancellationToken.None)
                .GetAwaiter().GetResult(), "host changed since startup");
            Reject<OperationCanceledException>(() => PortableRelease.CheckAsync(http, host, original, new CancellationToken(true))
                .GetAwaiter().GetResult(), "cancelled download");
            Check(check() != null, "direct GitHub download");
            feed.Redirect = "https://release-assets.githubusercontent.com/test-asset";
            var pending = check();
            Check(pending != null && pending.Version.ToString() == version && PortableHost.FileHash(host) == original,
                "download does not replace a running app");
            using (File.Open(host, FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject<IOException>(() => pending.Install(), "locked host");
            Check(PortableHost.FileHash(host) == original, "failed install preserved the old host");
            pending.Install();
            Check(PortableHost.FileHash(host) == PortableHost.FileHash(next), "replacement matches release");
            Check(PortableRelease.CheckAsync(http, host, PortableHost.FileHash(host), CancellationToken.None)
                .GetAwaiter().GetResult() == null, "updated copy is current");
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            string root = Path.GetFullPath(args[0]);
            if (!Path.GetFileName(root).StartsWith("fan-package-", StringComparison.Ordinal) ||
                !String.Equals(Directory.GetParent(root).FullName.TrimEnd('\\'), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Test fixture required");
            string host = Path.Combine(root, "alternate", "更新 テスト.exe");
            if (args.Length == 2 && args[1] == "cleanup")
            {
                PendingUpdate.CleanupPrevious(host, PortableHost.FileHash(host));
                Check(Directory.GetFiles(Path.GetDirectoryName(host)).Length == 1, "temporary files cleaned");
            }
            else
                Run(host, Path.Combine(root, "mknkLaptopFanChecker.exe"), Path.Combine(root, "build", "gui", "mknkLaptopFanChecker.exe"));
            Console.WriteLine("PASS: {0} portable update checks", _passed);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
