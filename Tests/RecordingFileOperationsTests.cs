using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class RecordingFileOperationsTests
    {
        private string _root = "";

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "srcbox-recording-files-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                foreach (var path in Directory.GetFiles(_root))
                    File.SetAttributes(path, FileAttributes.Normal);
                Directory.Delete(_root, true);
            }
            catch { }
        }

        [TestMethod]
        public void DeleteLocal_RemovesMediaAndSidecar()
        {
            var media = Path.Combine(_root, "clip.ts");
            var sidecar = Path.ChangeExtension(media, ".json");
            File.WriteAllBytes(media, new byte[] { 1, 2, 3 });
            File.WriteAllText(sidecar, "{\"title\":\"News\"}");

            var outcome = RecordingFileOperations.DeleteLocal(media, out var error);

            Assert.AreEqual(LocalRecordingDeleteOutcome.Deleted, outcome);
            Assert.IsNull(error);
            Assert.IsFalse(File.Exists(media));
            Assert.IsFalse(File.Exists(sidecar));
        }

        [TestMethod]
        public void DeleteLocal_ReturnsNotFoundForMissingOrEmptyPath()
        {
            Assert.AreEqual(LocalRecordingDeleteOutcome.NotFound,
                RecordingFileOperations.DeleteLocal("", out _));
            Assert.AreEqual(LocalRecordingDeleteOutcome.NotFound,
                RecordingFileOperations.DeleteLocal(Path.Combine(_root, "missing.ts"), out _));
        }

        [TestMethod]
        public void DeleteLocal_ReturnsFailedWhenFileCannotBeDeleted()
        {
            var media = Path.Combine(_root, "locked.ts");
            File.WriteAllBytes(media, new byte[] { 1, 2, 3 });
            File.SetAttributes(media, FileAttributes.ReadOnly);

            var outcome = RecordingFileOperations.DeleteLocal(media, out var error);

            Assert.AreEqual(LocalRecordingDeleteOutcome.Failed, outcome);
            Assert.IsFalse(string.IsNullOrWhiteSpace(error));
            Assert.IsTrue(File.Exists(media));
        }

        [TestMethod]
        public void ResolveFolderToOpen_PrefersLocalParentThenFallsBackToScanRoot()
        {
            var chanDir = Path.Combine(_root, "CCTV-1");
            Directory.CreateDirectory(chanDir);
            var media = Path.Combine(chanDir, "clip.ts");
            File.WriteAllBytes(media, new byte[] { 1, 2, 3 });

            Assert.AreEqual(chanDir, RecordingFileOperations.ResolveFolderToOpen(media, _root));
            Assert.AreEqual(Path.GetFullPath(chanDir), RecordingFileOperations.ResolveFolderToOpen(chanDir, _root));
            // Remote URLs and missing files fall back to the local scan root.
            Assert.AreEqual(_root, RecordingFileOperations.ResolveFolderToOpen(
                "https://host/srcbox/recordings/CCTV-1/clip.ts", _root));
            Assert.AreEqual(_root, RecordingFileOperations.ResolveFolderToOpen(
                Path.Combine(_root, "not-there.ts"), _root));
            Assert.IsNull(RecordingFileOperations.ResolveFolderToOpen(null, _root));
            Assert.IsNull(RecordingFileOperations.ResolveFolderToOpen("https://host/a.ts", null));
        }

        [TestMethod]
        public void OpenContainingFolder_ReportsFailureWhenNoFolderCanBeResolved()
        {
            var opened = RecordingFileOperations.OpenContainingFolder(
                Path.Combine(_root, "missing.ts"), null, out var folder, out var error);

            Assert.IsFalse(opened);
            Assert.IsNull(folder);
            Assert.AreEqual("Recording folder was not found", error);
        }

        [TestMethod]
        public void OpenContainingFolder_ReportsFailureWhenFallbackScanRootIsMissing()
        {
            var missingRoot = Path.Combine(_root, "missing-root");
            var opened = RecordingFileOperations.OpenContainingFolder(
                Path.Combine(missingRoot, "clip.ts"), missingRoot, out var folder, out var error);

            Assert.IsFalse(opened);
            Assert.IsNull(folder);
            Assert.AreEqual("Recording folder was not found", error);
        }

        [TestMethod]
        public void WriteMetadataSidecar_WritesTitleAndTimesNextToMedia()
        {
            var media = Path.Combine(_root, "programme.ts");
            File.WriteAllBytes(media, new byte[] { 1, 2, 3 });
            var start = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);
            var end = start.AddMinutes(35);

            var written = RecordingFileOperations.WriteMetadataSidecar(
                media, "CCTV-1", "晚间新闻", start, end);

            Assert.IsTrue(written);
            var sidecar = Path.ChangeExtension(media, ".json");
            Assert.IsTrue(File.Exists(sidecar));
            var json = File.ReadAllText(sidecar);
            StringAssert.Contains(json, "晚间新闻");
            StringAssert.Contains(json, "CCTV-1");
            StringAssert.Contains(json, "start_utc");
            StringAssert.Contains(json, "end_utc");
            Assert.IsFalse(RecordingFileOperations.WriteMetadataSidecar(null, "CCTV-1", "t", start, end),
                "An empty media path must not produce a sidecar");
        }
    }
}
