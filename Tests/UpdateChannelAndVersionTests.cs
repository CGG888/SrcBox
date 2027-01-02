using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Application.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// The two update tracks never mix: Stable only reads official releases, Preview only reads
    /// pre-releases. Version precedence follows SemVer including pre-release identifiers.
    /// </summary>
    [TestClass]
    public class UpdateChannelAndVersionTests
    {
        [DataTestMethod]
        [DataRow("1.1.33", "1.1.32", true)]
        [DataRow("1.1.33", "1.1.33-beta.3", true)]
        [DataRow("1.1.33-beta.3", "1.1.33-beta.2", true)]
        [DataRow("1.1.33-beta.10", "1.1.33-beta.2", true)]
        [DataRow("1.1.33-beta.2", "1.1.33-beta.10", false)]
        [DataRow("1.1.33-beta.1", "1.1.33-alpha.9", true)]
        [DataRow("1.1.33-beta.3", "1.1.33-beta.3", false)]
        [DataRow("1.1.34-beta.1", "1.1.33", true)]
        [DataRow("1.1.33-beta.3", "1.1.34", false)]
        [DataRow("1.1.33+abc", "1.1.33+def", false)]
        [DataRow("v1.2", "1.1.15.0", true)]
        [DataRow("1.1.15.1", "1.1.15.0", true)]
        [DataRow("1.0.0-1", "1.0.0-alpha", false)]
        [DataRow("1.0.0-alpha", "1.0.0-1", true)]
        [DataRow("1.0.0-alpha.1", "1.0.0-alpha", true)]
        [DataRow("", "1.0.0", false)]
        [DataRow("not-a-version", "1.0.0", false)]
        public void IsNewerVersion_ComparesSemantically(string remote, string local, bool expected)
        {
            Assert.AreEqual(expected, GithubUpdateService.IsNewerVersion(remote, local));
            Assert.AreEqual(expected, SemanticVersion.IsNewer(remote, local));
        }

        [DataTestMethod]
        [DataRow(null, "stable")]
        [DataRow("", "stable")]
        [DataRow("stable", "stable")]
        [DataRow("PREVIEW", "preview")]
        [DataRow(" preview ", "preview")]
        [DataRow("beta", "stable")]
        public void UpdateChannel_NormalizesUnknownValuesToStable(string? raw, string expected)
        {
            Assert.AreEqual(expected, UpdateChannelOptions.Normalize(raw));
        }

        [TestMethod]
        public void UpdateChannel_TagRoundTrips()
        {
            foreach (var channel in new[] { UpdateChannel.Stable, UpdateChannel.Preview })
            {
                var tag = UpdateChannelOptions.ToTag(channel);
                Assert.AreEqual(channel, UpdateChannelOptions.Parse(tag));
            }
            Assert.AreEqual(UpdateChannel.Stable, UpdateChannelOptions.Parse(null));
            Assert.IsTrue(UpdateChannelOptions.IsPreview("preview"));
            Assert.IsFalse(UpdateChannelOptions.IsPreview("stable"));
        }

        private static JsonElement Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        private static string ReleaseJson(string tag, bool prerelease, bool draft = false, string assetName = "SrcBox_Setup.exe", string? digest = null)
        {
            var digestPart = digest == null ? "" : $",\"digest\":\"{digest}\"";
            return "{" +
                   $"\"tag_name\":\"{tag}\",\"name\":\"{tag}\",\"body\":\"notes\",\"html_url\":\"https://github.com/CGG888/SrcBox/releases/tag/{tag}\"," +
                   $"\"published_at\":\"2027-01-01T10:00:00Z\",\"prerelease\":{(prerelease ? "true" : "false")},\"draft\":{(draft ? "true" : "false")}," +
                   $"\"assets\":[{{\"name\":\"{assetName}\",\"browser_download_url\":\"https://example.com/{assetName}\"{digestPart}}}]" +
                   "}";
        }

        [TestMethod]
        public void StableRelease_ParsesOfficialReleaseMetadata()
        {
            var sha = new string('a', 64);
            var json = ReleaseJson("v1.1.33", prerelease: false, assetName: "SrcBox_Setup_v1.1.33.exe", digest: "sha256:" + sha);
            var release = GithubUpdateService.ParseRelease(Parse(json), UpdateChannel.Stable);

            Assert.IsNotNull(release);
            Assert.AreEqual("1.1.33", release!.Version);
            Assert.AreEqual("SrcBox_Setup_v1.1.33.exe", release.FileName);
            Assert.AreEqual("https://example.com/SrcBox_Setup_v1.1.33.exe", release.DownloadUrl);
            Assert.AreEqual("https://github.com/CGG888/SrcBox/releases/tag/v1.1.33", release.HtmlUrl);
            Assert.AreEqual(sha, release.Sha256);
            Assert.AreEqual(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), release.PublishedAt);
            Assert.IsFalse(release.IsPrerelease);
        }

        [TestMethod]
        public void StableRelease_RejectsPrereleaseObject()
        {
            var json = ReleaseJson("v1.1.33-beta.1", prerelease: true);
            Assert.IsNull(GithubUpdateService.ParseRelease(Parse(json), UpdateChannel.Stable));
        }

        [TestMethod]
        public void PreviewRelease_PicksHighestPrerelease_IgnoringStableAndDraft()
        {
            var json = "[" +
                       ReleaseJson("v2.0.0", prerelease: false) + "," +
                       ReleaseJson("v1.1.35-beta.2", prerelease: true) + "," +
                       ReleaseJson("v1.1.35-beta.10", prerelease: true) + "," +
                       ReleaseJson("v1.1.36-beta.1", prerelease: true, draft: true) + "," +
                       ReleaseJson("weird", prerelease: true) +
                       "]";
            var release = GithubUpdateService.ParseRelease(Parse(json), UpdateChannel.Preview);

            Assert.IsNotNull(release);
            Assert.AreEqual("1.1.35-beta.10", release!.Version);
            Assert.IsTrue(release.IsPrerelease);
        }

        [TestMethod]
        public void PreviewRelease_NoPrereleaseReturnsNull()
        {
            var json = "[" + ReleaseJson("v1.1.35", prerelease: false) + "]";
            Assert.IsNull(GithubUpdateService.ParseRelease(Parse(json), UpdateChannel.Preview));
            Assert.IsNull(GithubUpdateService.ParseRelease(Parse("[]"), UpdateChannel.Preview));
            Assert.IsNull(GithubUpdateService.ParseRelease(Parse("{}"), UpdateChannel.Preview));
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            public List<string> Uris { get; } = new();
            public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                lock (Uris) Uris.Add(request.RequestUri!.AbsoluteUri);
                return Task.FromResult(Respond(request));
            }
        }

        private static HttpClient Client(HttpMessageHandler handler) => new(handler);

        private static HttpResponseMessage JsonResponse(string json)
            => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [TestMethod]
        public async Task StableCheck_UsesLatestEndpoint_AndReportsNewerRelease()
        {
            var handler = new RecordingHandler
            {
                Respond = _ => JsonResponse(ReleaseJson("v999.0.0", prerelease: false, assetName: "SrcBox_Setup_v999.0.0.exe")),
            };
            var svc = new GithubUpdateService(Client(handler), () => Client(handler));

            var result = await svc.CheckForUpdatesAsync(UpdateChannel.Stable, useMirrors: false);

            Assert.AreEqual(GithubUpdateService.LatestReleaseApiUrl, handler.Uris[0]);
            Assert.IsTrue(result.IsNewer, result.ErrorMessage);
            Assert.AreEqual("999.0.0", result.ReleaseInfo!.Version);
            Assert.AreEqual(UpdateChannelOptions.StableTag, result.ReleaseInfo.Channel);
            Assert.IsFalse(result.ReleaseInfo.IsPrerelease);
        }

        [TestMethod]
        public async Task PreviewCheck_UsesListEndpoint_AndOnlyOffersPrereleases()
        {
            var handler = new RecordingHandler
            {
                Respond = _ => JsonResponse("[" +
                    ReleaseJson("v999.0.0", prerelease: false) + "," +
                    ReleaseJson("v999.0.0-beta.2", prerelease: true) + "," +
                    ReleaseJson("v999.0.0-beta.10", prerelease: true) + "," +
                    ReleaseJson("v999.1.0-beta.1", prerelease: true, draft: true) + "]"),
            };
            var svc = new GithubUpdateService(Client(handler), () => Client(handler));

            var result = await svc.CheckForUpdatesAsync(UpdateChannel.Preview, useMirrors: false);

            Assert.AreEqual(GithubUpdateService.ReleasesListApiUrl, handler.Uris[0]);
            Assert.IsTrue(result.IsNewer, result.ErrorMessage);
            Assert.AreEqual("999.0.0-beta.10", result.ReleaseInfo!.Version);
            Assert.AreEqual(UpdateChannelOptions.PreviewTag, result.ReleaseInfo.Channel);
            Assert.IsTrue(result.ReleaseInfo.IsPrerelease);
        }

        [TestMethod]
        public async Task PreviewCheck_NoPrerelease_IsAnAnswerRatherThanAnError()
        {
            var handler = new RecordingHandler
            {
                Respond = _ => JsonResponse("[" + ReleaseJson("v999.0.0", prerelease: false) + "]"),
            };
            var svc = new GithubUpdateService(Client(handler), () => Client(handler));

            var result = await svc.CheckForUpdatesAsync(UpdateChannel.Preview, useMirrors: false);

            Assert.IsFalse(result.IsNewer);
            Assert.IsNull(result.ReleaseInfo);
            Assert.AreEqual("", result.ErrorMessage);
        }

        [TestMethod]
        public async Task StableCheck_FallsBackToConfiguredCdnQuickLane()
        {
            var oldMirrors = AppSettings.Current.UpdateCdnMirrors;
            try
            {
                AppSettings.Current.UpdateCdnMirrors = new List<string> { "https://mirror.example" };
                var handler = new RecordingHandler
                {
                    Respond = request =>
                    {
                        if (request.RequestUri!.Host == "mirror.example")
                            return JsonResponse(ReleaseJson("v999.0.0", prerelease: false, assetName: "SrcBox_Setup_v999.0.0.exe"));
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    },
                };
                var svc = new GithubUpdateService(Client(handler), () => Client(handler));

                var result = await svc.CheckForUpdatesAsync(UpdateChannel.Stable);

                Assert.IsTrue(result.IsNewer, result.ErrorMessage);
                Assert.AreEqual("999.0.0", result.ReleaseInfo!.Version);
                Assert.IsTrue(handler.Uris.Exists(u => u.StartsWith("https://mirror.example/https://api.github.com/", StringComparison.Ordinal)),
                    "mirror prefix must be tried with the API url appended");
            }
            finally
            {
                AppSettings.Current.UpdateCdnMirrors = oldMirrors;
            }
        }

        private static string TempSettingsPath()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-update-settings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, PlaybackSettings.FileName);
        }

        [TestMethod]
        public void Settings_RoundTripUpdateChannelAndKnownRelease()
        {
            var path = TempSettingsPath();
            try
            {
                var settings = new PlaybackSettings
                {
                    UpdateChannel = UpdateChannelOptions.PreviewTag,
                    KnownNewerRelease = new ReleaseInfo
                    {
                        Version = "1.2.0-beta.1",
                        Notes = "notes",
                        DownloadUrl = "https://example.com/setup.exe",
                        FileName = "setup.exe",
                        Channel = UpdateChannelOptions.PreviewTag,
                        IsPrerelease = true,
                    },
                    KnownNewerVersion = "1.2.0-beta.1",
                };
                settings.SaveTo(path);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual(UpdateChannelOptions.PreviewTag, loaded.UpdateChannel);
                Assert.IsNotNull(loaded.KnownNewerRelease);
                Assert.AreEqual("1.2.0-beta.1", loaded.KnownNewerRelease!.Version);
                Assert.AreEqual(UpdateChannelOptions.PreviewTag, loaded.KnownNewerRelease.Channel);
                Assert.AreEqual("https://example.com/setup.exe", loaded.KnownNewerRelease.DownloadUrl);
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void Settings_InvalidChannelFallsBackToStable()
        {
            var path = TempSettingsPath();
            try
            {
                File.WriteAllText(path, "{\"UpdateChannel\":\"beta\"}");
                var loaded = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual(UpdateChannelOptions.StableTag, loaded.UpdateChannel);
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
            }
        }

        [TestMethod]
        public void Settings_LegacyKnownVersionMigratesToStableTrackRecord()
        {
            var path = TempSettingsPath();
            try
            {
                File.WriteAllText(path, "{\"KnownNewerVersion\":\"1.2.0\"}");
                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.IsNotNull(loaded.KnownNewerRelease);
                Assert.AreEqual("1.2.0", loaded.KnownNewerRelease!.Version);
                Assert.AreEqual(UpdateChannelOptions.StableTag, loaded.KnownNewerRelease.Channel);
                Assert.AreEqual("", loaded.KnownNewerRelease.DownloadUrl);
                Assert.AreEqual(UpdateChannelOptions.StableTag, loaded.UpdateChannel);
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
            }
        }
    }
}
