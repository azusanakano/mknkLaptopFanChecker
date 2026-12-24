using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Mknk.LaptopFanChecker
{
    // Trust only the public release channel for this project. Never take a download URL
    // or a local destination from release text, settings or command-line arguments.
    internal sealed class PortableRelease
    {
        private const string Api = "https://api.github.com/repos/azusanakano/mknkLaptopFanChecker/releases/";
        internal const string AssetName = "mknkLaptopFanChecker.exe";
        internal const int MaxBytes = 64 * 1024 * 1024;
        private const int MetadataLimit = 1024 * 1024;

        [DataContract]
        private sealed class Release
        {
            [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Preview { get; set; }
            [DataMember(Name = "assets")] public Asset[] Assets { get; set; }
        }

        [DataContract]
        private sealed class Asset
        {
            [DataMember(Name = "id")] public long Id { get; set; }
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
        }

        public Version Version { get; private set; }
        public string Sha256 { get; private set; }
        public int Size { get; private set; }
        private long AssetId { get; set; }

        internal static PortableRelease Parse(byte[] metadata, Version current)
        {
            if (metadata == null || metadata.Length > MetadataLimit) throw new InvalidDataException();
            Release release;
            using (var stream = new MemoryStream(metadata, false))
                release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            if (release == null || release.Draft || release.Preview ||
                !Regex.IsMatch(release.Tag ?? "", @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z"))
                throw new InvalidDataException("正式版のタグを確認できません。");
            var version = new Version(release.Tag.Substring(1));
            if (release.Tag != "v" + version || version.Major > 65535 || version.Minor > 65535 || version.Build > 65535)
                throw new InvalidDataException("版番号が不正です。");
            if (version <= current) return null;

            var matches = (release.Assets ?? new Asset[0]).Where(a => a != null && a.Name == AssetName).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("単体EXEが見つからないか、重複しています。");
            Asset asset = matches[0];
            if (asset.State != "uploaded" || asset.Id <= 0 || asset.Size <= 0 || asset.Size > MaxBytes ||
                !Regex.IsMatch(asset.Digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("EXEのサイズまたはSHA-256を確認できません。");
            return new PortableRelease {
                Version = version, Sha256 = asset.Digest.Substring(7).ToUpperInvariant(),
                AssetId = asset.Id, Size = (int)asset.Size
            };
        }

        internal static bool AllowedAssetRedirect(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
                uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
                (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com" ||
                 uri.Host == "github-releases.githubusercontent.com");
        }

        public static async Task<PendingUpdate> CheckAsync(HttpClient client, string host, string originalHash, CancellationToken token)
        {
            Version current = PortableHost.Inspect(host);
            if (PortableHost.FileHash(host) != originalHash) throw new IOException("起動後にEXEが変更されました。");
            byte[] metadata = await ReadAsync(client, new Uri(Api + "latest"), MetadataLimit, false, token).ConfigureAwait(false);
            if (metadata == null) return null; // The repository has no published release yet.
            PortableRelease release = Parse(metadata, current);
            if (release == null) return null;
            var asset = new Uri(Api + "assets/" + release.AssetId.ToString(CultureInfo.InvariantCulture));
            byte[] bytes = await ReadAsync(client, asset, release.Size, true, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return PendingUpdate.Create(host, originalHash, release, bytes);
        }

        private static async Task<byte[]> ReadAsync(HttpClient client, Uri url, int limit, bool binary, CancellationToken token)
        {
            for (int redirects = 0; redirects <= 3; redirects++)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.UserAgent.ParseAdd("mknkLaptopFanChecker/" + AppInfo.Version);
                    request.Headers.Accept.ParseAdd(binary ? "application/octet-stream" : "application/vnd.github+json");
                    using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        if (!binary && response.StatusCode == HttpStatusCode.NotFound) return null;
                        int code = (int)response.StatusCode;
                        if (binary && (code == 302 || code == 307) && AllowedAssetRedirect(response.Headers.Location))
                        {
                            url = response.Headers.Location;
                            continue;
                        }
                        if (code != 200 || response.Content == null)
                            throw new HttpRequestException("GitHub HTTP " + code);
                        long? length = response.Content.Headers.ContentLength;
                        if (length > limit || (binary && length.HasValue && length != limit)) throw new InvalidDataException();
                        using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (token.Register(source.Dispose))
                        using (var result = new MemoryStream(length.HasValue ? (int)length : 0))
                        {
                            byte[] buffer = new byte[65536];
                            int read;
                            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                            {
                                if (result.Length + read > limit) throw new InvalidDataException();
                                result.Write(buffer, 0, read);
                            }
                            return result.ToArray();
                        }
                    }
                }
            }
            throw new InvalidDataException("転送回数が上限を超えました。");
        }
    }
}
