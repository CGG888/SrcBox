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
    }
}
