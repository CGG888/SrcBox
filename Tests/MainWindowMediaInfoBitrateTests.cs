using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class MainWindowMediaInfoBitrateTests
    {
        [TestMethod]
        public void FormatBitrate_ConvertsRawBitsPerSecondDirectly()
        {
            Assert.AreEqual("1.0MB/s", MainWindowMediaInfoViewModel.FormatBitrate(null, 8_000_000d));
            Assert.AreEqual("0.5MB/s", MainWindowMediaInfoViewModel.FormatBitrate(null, 4_000_000d));
            Assert.AreEqual("10.0MB/s", MainWindowMediaInfoViewModel.FormatBitrate(null, 80_000_000d));
        }

        [TestMethod]
        public void FormatBitrate_KeepsVideoParamsKbitPrecedence()
        {
            Assert.AreEqual("1.0MB/s", MainWindowMediaInfoViewModel.FormatBitrate(8000d, null));
            Assert.AreEqual("0.5MB/s", MainWindowMediaInfoViewModel.FormatBitrate(4000d, 8_000_000d));
        }

        [TestMethod]
        public void FormatBitrate_InvalidValuesFallBackToDash()
        {
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatBitrate(null, null));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatBitrate(0d, 0d));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatBitrate(-1d, -1d));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatBitrate(double.NaN, double.PositiveInfinity));
        }
    }
}
