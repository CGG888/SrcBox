using System;
using System.IO;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class MultiScreenDecodeSettingsTests
    {
        static string NewPath(out string dir)
        {
            dir = Path.Combine(Path.GetTempPath(), "srcbox-multiscreen-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, PlaybackSettings.FileName);
        }

        [TestMethod]
        public void MultiScreenDecoder_DefaultsToAuto()
        {
            Assert.AreEqual(MultiScreenDecodeOptions.Auto, new PlaybackSettings().MultiScreenDecoder);
        }

        [TestMethod]
        public void MultiScreenDecoder_RoundTripsThroughSettingsFile()
        {
            var path = NewPath(out var dir);
            try
            {
                new PlaybackSettings { MultiScreenDecoder = MultiScreenDecodeOptions.Hardware }.SaveTo(path);
                Assert.AreEqual(MultiScreenDecodeOptions.Hardware, PlaybackSettings.LoadFrom(path).MultiScreenDecoder);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [TestMethod]
        public void MultiScreenDecoder_UnknownSavedValueNormalizesToAuto()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, "{\"MultiScreenDecoder\":\"bogus\"}");
                Assert.AreEqual(MultiScreenDecodeOptions.Auto, PlaybackSettings.LoadFrom(path).MultiScreenDecoder);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [TestMethod]
        public void PlaybackForm_NormalizesMultiScreenDecoderInBothDirections()
        {
            var vm = new SettingsPlaybackViewModel();
            var settings = new PlaybackSettings { MultiScreenDecoder = "garbage" };
            var state = vm.BuildFormState(settings);
            Assert.AreEqual(MultiScreenDecodeOptions.Auto, state.MultiScreenDecoder);

            vm.UpdateSettings(settings, state with { MultiScreenDecoder = "HARDWARE" });
            Assert.AreEqual(MultiScreenDecodeOptions.Hardware, settings.MultiScreenDecoder);

            vm.UpdateSettings(settings, state with { MultiScreenDecoder = "bogus" });
            Assert.AreEqual(MultiScreenDecodeOptions.Auto, settings.MultiScreenDecoder);
        }
    }
}
