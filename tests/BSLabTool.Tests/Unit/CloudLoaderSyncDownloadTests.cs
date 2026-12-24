using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class CloudLoaderSyncDownloadTests
    {
        private const string Manifest =
            """{"loaders":[{"file":"fdl1_tiger.bin","url":"https://example.com/fdl1_tiger.bin"}]}""";

        [Fact]
        public async Task SyncAsync_RetriesManifestAndSucceedsOnThirdAttempt()
        {
            using var dir = new TempDir();
            var handler = new StubHandler((request, call) =>
                {
                    if (request.RequestUri!.AbsoluteUri.EndsWith("manifest.json", StringComparison.Ordinal))
                    {
                        return call < 3
                            ? throw new HttpRequestException("network down")
                            : Json(Manifest);
                    }
                    return Bytes(new byte[] { 0x11, 0x22, 0x33 });
                });

            var report = await CloudLoaderSyncService.SyncAsync(
                "https://example.com/manifest.json", dir.Path, new HttpClient(handler));

            report.Success.Should().BeTrue();
            report.ManifestFetched.Should().BeTrue();
            report.Downloaded.Should().ContainSingle();
            File.Exists(System.IO.Path.Combine(dir.Path, "fdl1_tiger.bin")).Should().BeTrue();
        }

        [Fact]
        public async Task SyncAsync_GivesUpAfterThreeManifestAttempts()
        {
            using var dir = new TempDir();
            var handler = new StubHandler((_, _) => throw new HttpRequestException("network down"));

            var report = await CloudLoaderSyncService.SyncAsync(
                "https://example.com/manifest.json", dir.Path, new HttpClient(handler));

            report.Success.Should().BeFalse();
            report.ManifestFetched.Should().BeFalse();
            report.Message.Should().Contain("3 attempt");
            report.Downloaded.Should().BeEmpty();
        }

        [Fact]
        public async Task SyncAsync_RetriesFileAndSucceedsOnLaterAttempt()
        {
            using var dir = new TempDir();
            var handler = new StubHandler((request, call) =>
                {
                    if (request.RequestUri!.AbsoluteUri.EndsWith("manifest.json", StringComparison.Ordinal))
                    {
                        return Json(Manifest);
                    }
                    return call < 3
                        ? throw new HttpRequestException("connection reset")
                        : Bytes(new byte[] { 0xAA, 0xBB });
                });

            var report = await CloudLoaderSyncService.SyncAsync(
                "https://example.com/manifest.json", dir.Path, new HttpClient(handler));

            report.Downloaded.Should().ContainSingle();
            File.ReadAllBytes(System.IO.Path.Combine(dir.Path, "fdl1_tiger.bin"))
                .Should().Equal(new byte[] { 0xAA, 0xBB });
        }

        [Fact]
        public async Task SyncAsync_FailedDownloadLeavesNoPartFile()
        {
            using var dir = new TempDir();
            var handler = new StubHandler((request, _) =>
                request.RequestUri!.AbsoluteUri.EndsWith("manifest.json", StringComparison.Ordinal)
                    ? Json(Manifest)
                    : Bytes(Array.Empty<byte>()));

            var report = await CloudLoaderSyncService.SyncAsync(
                "https://example.com/manifest.json", dir.Path, new HttpClient(handler));

            report.Downloaded.Should().BeEmpty();
            report.Failed.Should().ContainSingle();
            Directory.GetFiles(dir.Path).Should().BeEmpty();
        }

        [Fact]
        public async Task SyncAsync_SkipsFileThatAlreadyExists()
        {
            using var dir = new TempDir();
            File.WriteAllBytes(System.IO.Path.Combine(dir.Path, "fdl1_tiger.bin"), new byte[] { 1, 2 });
            var handler = new StubHandler((_, _) => Json(Manifest));

            var report = await CloudLoaderSyncService.SyncAsync(
                "https://example.com/manifest.json", dir.Path, new HttpClient(handler));

            report.Skipped.Should().ContainSingle();
            report.Downloaded.Should().BeEmpty();
        }

        [Fact]
        public async Task SyncAsync_QualcommManifest_DownloadsToRepoLayout()
        {
            using var dir = new TempDir();
            byte[] payload = new byte[] { 0x7F, 0x45, 0x4C, 0x46 };
            string hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(payload));
            string manifest =
                "{\"base\":\"https://example.com/resources/loaders\",\"loaders\":[{\"name\":\"prog_emmc_firehose_QM215.mbn\",\"chipset\":\"unknown\",\"sha256\":\"" + hash +
                "\",\"size_bytes\":4,\"path\":\"qualcomm/schok/prog_emmc_firehose_QM215.mbn\"}]}";
            var handler = new StubHandler((request, _) =>
                request.RequestUri!.AbsoluteUri.EndsWith("loader_manifest.json", StringComparison.Ordinal)
                    ? Json(manifest)
                    : Bytes(payload));

            var report = await CloudLoaderSyncService.SyncAsync(
                CloudLoaderSyncService.QualcommManifestUrl, dir.Path, new HttpClient(handler));

            report.Success.Should().BeTrue();
            report.Downloaded.Should().ContainSingle();
            string expected = System.IO.Path.Combine(dir.Path, "qualcomm", "schok", "prog_emmc_firehose_QM215.mbn");
            File.Exists(expected).Should().BeTrue();
            File.ReadAllBytes(expected).Should().Equal(payload);
        }

        [Fact]
        public async Task SyncAsync_QualcommManifest_SavesManifestForResolver()
        {
            using var dir = new TempDir();
            byte[] payload = new byte[] { 0x11, 0x22, 0x33, 0x44 };
            string hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(payload));
            string manifest =
                "{\"base\":\"https://example.com/resources/loaders\",\"loaders\":[{\"name\":\"new_fhprg.bin\",\"hwid\":\"001000E100000000\",\"pk_hash\":\"00000000\",\"chipset\":\"unknown\",\"sha256\":\"" + hash +
                "\",\"size_bytes\":4,\"path\":\"qualcomm/brand/new_fhprg.bin\"}]}";
            var handler = new StubHandler((request, _) =>
                request.RequestUri!.AbsoluteUri.EndsWith("loader_manifest.json", StringComparison.Ordinal)
                    ? Json(manifest)
                    : Bytes(payload));
            string savePath = System.IO.Path.Combine(dir.Path, "qualcomm", "loader_manifest.json");

            var report = await CloudLoaderSyncService.SyncAsync(
                CloudLoaderSyncService.QualcommManifestUrl,
                dir.Path,
                new HttpClient(handler),
                saveManifestPath: savePath);

            report.Success.Should().BeTrue();
            report.ManifestSaved.Should().BeTrue();
            File.Exists(savePath).Should().BeTrue();
            File.ReadAllText(savePath).Should().Be(manifest);

            bool resolvedOk = LoaderResolver.TryResolveQualcommProgrammer(
                "001000E1", "00000000", "00000000", string.Empty, null,
                out string resolved, out string reason, dir.Path);
            resolvedOk.Should().BeTrue(reason);
            resolved.Should().EndWith(System.IO.Path.Combine("qualcomm", "brand", "new_fhprg.bin"));
            File.Exists(resolved).Should().BeTrue();
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static HttpResponseMessage Bytes(byte[] body) =>
            new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _responder;
            private readonly Dictionary<string, int> _calls = new();

            public StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) => _responder = responder;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string key = request.RequestUri?.AbsoluteUri ?? string.Empty;
                _calls.TryGetValue(key, out int count);
                _calls[key] = count + 1;
                return Task.FromResult(_responder(request, count + 1));
            }
        }

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } =
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bslab_cloud_" + Guid.NewGuid().ToString("N"));

            public TempDir() => Directory.CreateDirectory(Path);

            public void Dispose()
            {
                try { Directory.Delete(Path, true); } catch { }
            }
        }
    }
}
