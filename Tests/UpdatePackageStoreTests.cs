using System;
using System.IO;
using System.Linq;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Installer packages live per channel and version. Completed packages survive restarts and are
    /// reused without downloading again; the two tracks never overwrite each other; a newly completed
    /// package removes the previous version on the same channel only.
    /// </summary>
    [TestClass]
    public class UpdatePackageStoreTests
    {
        private sealed class TempStore : IDisposable
        {
            public string Root { get; }
            public UpdatePackageStore Store { get; }
            public TempStore()
            {
                Root = Path.Combine(Path.GetTempPath(), "srcbox-update-store-" + Guid.NewGuid().ToString("N"));
                Store = new UpdatePackageStore(Root);
            }
            public void Dispose()
            {
                try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
            }
        }

        private static ReleaseInfo Release(string version, string channel = "stable", string sha = "")
        {
            return new ReleaseInfo
            {
                Version = version,
                FileName = $"SrcBox_Setup_v{version}.exe",
                DownloadUrl = $"https://github.com/CGG888/SrcBox/releases/download/v{version}/SrcBox_Setup_v{version}.exe",
                Channel = channel,
                IsPrerelease = channel == "preview",
                Sha256 = sha,
                Notes = "notes",
                HtmlUrl = $"https://github.com/CGG888/SrcBox/releases/tag/v{version}",
            };
        }

        private static CompletedUpdatePackage Complete(UpdatePackageStore store, UpdateChannel channel, ReleaseInfo release, byte[] content)
        {
            var meta = store.CreateMetadata(channel, release, release.FileName);
            var part = store.GetPartPath(channel, release.Version, release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, content);
            var completed = store.MarkCompleted(channel, release.Version, release.FileName, meta);
            Assert.IsNotNull(completed, "MarkCompleted must validate the renamed file");
            return completed!;
        }

        [TestMethod]
        public void CompletedPackage_SurvivesReopen_AndIsFoundWithoutNetwork()
        {
            using var temp = new TempStore();
            var release = Release("1.1.34");
            Complete(temp.Store, UpdateChannel.Stable, release, new byte[] { 1, 2, 3, 4 });

            var reopened = new UpdatePackageStore(temp.Root);
            var found = reopened.TryGetCompleted(UpdateChannel.Stable, release);

            Assert.IsNotNull(found);
            Assert.AreEqual("1.1.34", found!.Release.Version);
            Assert.AreEqual(4, found.SizeBytes);
            Assert.IsTrue(File.Exists(found.FilePath));
            Assert.AreEqual("completed", found.Metadata.State);
            Assert.AreEqual(release.DownloadUrl, found.Release.DownloadUrl);
        }

        [TestMethod]
        public void StableAndPreviewPackages_DoNotConflict_EvenForTheSameVersion()
        {
            using var temp = new TempStore();
            var stable = Release("1.1.34");
            var preview = Release("1.1.34", "preview");
            var stablePkg = Complete(temp.Store, UpdateChannel.Stable, stable, new byte[] { 1, 1, 1 });
            var previewPkg = Complete(temp.Store, UpdateChannel.Preview, preview, new byte[] { 2, 2, 2, 2, 2 });

            Assert.AreNotEqual(stablePkg.FilePath, previewPkg.FilePath);
            Assert.AreEqual(3, stablePkg.SizeBytes);
            Assert.AreEqual(5, previewPkg.SizeBytes);
            Assert.AreEqual(3, temp.Store.TryGetCompleted(UpdateChannel.Stable, Release("1.1.34"))!.SizeBytes);
            Assert.AreEqual(5, temp.Store.TryGetCompleted(UpdateChannel.Preview, Release("1.1.34", "preview"))!.SizeBytes);
            Assert.IsTrue(stablePkg.FilePath.Contains(Path.Combine("stable", "1.1.34")));
            Assert.IsTrue(previewPkg.FilePath.Contains(Path.Combine("preview", "1.1.34")));
            // Same version on the other track resolves to that track's own package.
            Assert.AreEqual(5, temp.Store.TryGetCompleted(UpdateChannel.Preview, Release("1.1.34"))!.SizeBytes);
        }

        [TestMethod]
        public void PartialDownload_IsReportedAcrossStoreInstances()
        {
            using var temp = new TempStore();
            var release = Release("1.1.34");
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, release, release.FileName);
            meta.TotalBytes = 100;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);
            var part = temp.Store.GetPartPath(UpdateChannel.Stable, "1.1.34", release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, new byte[40]);

            var partial = new UpdatePackageStore(temp.Root).TryGetPartial(UpdateChannel.Stable, release);

            Assert.IsNotNull(partial);
            Assert.AreEqual(40, partial!.BytesDownloaded);
            Assert.AreEqual(100, partial.TotalBytes);
            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, release));
        }

        [TestMethod]
        public void CorruptedCompletedPackage_IsRejectedAndDropped()
        {
            using var temp = new TempStore();
            var release = Release("1.1.34");
            var pkg = Complete(temp.Store, UpdateChannel.Stable, release, new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(pkg.FilePath, new byte[] { 1, 2 }); // truncated

            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, release));
            Assert.IsNull(temp.Store.TryGetPartial(UpdateChannel.Stable, release));
            Assert.IsFalse(Directory.Exists(temp.Store.GetPackageDirectory(UpdateChannel.Stable, "1.1.34")));
        }

        [TestMethod]
        public void Sha256Mismatch_IsRejectedAndDropped()
        {
            using var temp = new TempStore();
            var wrongSha = new string('0', 64);
            var release = Release("1.1.34", sha: wrongSha);
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, release, release.FileName);
            meta.State = "completed";
            var path = temp.Store.GetFinalPath(UpdateChannel.Stable, "1.1.34", release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
            meta.TotalBytes = 4;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);

            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, release));
            Assert.IsFalse(Directory.Exists(temp.Store.GetPackageDirectory(UpdateChannel.Stable, "1.1.34")));
        }

        [TestMethod]
        public void Sha256Match_IsAccepted()
        {
            using var temp = new TempStore();
            var content = new byte[] { 9, 8, 7, 6 };
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
            var release = Release("1.1.34", sha: sha);

            var pkg = Complete(temp.Store, UpdateChannel.Stable, release, content);

            Assert.AreEqual(4, pkg.SizeBytes);
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, release));
        }

        [TestMethod]
        public void CleanupOlderInChannel_RemovesOnlyOlderPackagesOnThatChannel()
        {
            using var temp = new TempStore();
            Complete(temp.Store, UpdateChannel.Stable, Release("1.0.0"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Stable, Release("1.1.0"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Preview, Release("1.0.5", "preview"), new byte[] { 1 });

            temp.Store.CleanupOlderInChannel(UpdateChannel.Stable, "1.1.0");

            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, Release("1.0.0")));
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, Release("1.1.0")));
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Preview, Release("1.0.5", "preview")));
        }

        [TestMethod]
        public void CleanupOlderPartials_KeepsCompletedPackages()
        {
            using var temp = new TempStore();
            var oldCompleted = Release("1.0.0");
            Complete(temp.Store, UpdateChannel.Stable, oldCompleted, new byte[] { 1 });

            var oldPartialRelease = Release("1.0.5");
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, oldPartialRelease, oldPartialRelease.FileName);
            meta.TotalBytes = 100;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);
            var part = temp.Store.GetPartPath(UpdateChannel.Stable, "1.0.5", oldPartialRelease.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, new byte[10]);

            temp.Store.CleanupOlderPartials(UpdateChannel.Stable, "1.1.0");

            Assert.IsNull(temp.Store.TryGetPartial(UpdateChannel.Stable, oldPartialRelease));
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, oldCompleted));
        }

        [TestMethod]
        public void CleanupObsolete_RemovesPackagesNotNewerThanRunningBuild()
        {
            using var temp = new TempStore();
            Complete(temp.Store, UpdateChannel.Stable, Release("1.0.0"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Preview, Release("1.0.0-beta.1", "preview"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Preview, Release("2.0.0-beta.1", "preview"), new byte[] { 1 });

            temp.Store.CleanupObsolete("1.0.0");

            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, Release("1.0.0")));
            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Preview, Release("1.0.0-beta.1", "preview")));
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Preview, Release("2.0.0-beta.1", "preview")));
        }

        [TestMethod]
        public void FindLatestCompleted_PicksHighestNewerPackageOnTheChannel()
        {
            using var temp = new TempStore();
            Complete(temp.Store, UpdateChannel.Stable, Release("1.0.0"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Stable, Release("1.1.0"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Stable, Release("1.2.0"), new byte[] { 1 });
            Complete(temp.Store, UpdateChannel.Preview, Release("9.0.0-beta.1", "preview"), new byte[] { 1 });

            Assert.AreEqual("1.2.0", temp.Store.FindLatestCompleted(UpdateChannel.Stable, "1.0.0")!.Release.Version);
            Assert.AreEqual("1.2.0", temp.Store.FindLatestCompleted(UpdateChannel.Stable)!.Release.Version);
            Assert.IsNull(temp.Store.FindLatestCompleted(UpdateChannel.Stable, "1.2.0"));
            Assert.AreEqual("9.0.0-beta.1", temp.Store.FindLatestCompleted(UpdateChannel.Preview, "1.0.0")!.Release.Version);
        }
    }
}
