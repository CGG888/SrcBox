using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodWebPosterVisibilityTests
    {
        static string ReadAsset(string logicalName)
        {
            using var stream = typeof(VodWebController).Assembly.GetManifestResourceStream(logicalName);
            Assert.IsNotNull(stream, "Missing embedded web asset: " + logicalName);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        [TestMethod]
        public void LoadedPoster_HidesTheTitleFallback_ButFailuresKeepItVisible()
        {
            var css = ReadAsset("SrcBox.VodWeb.vod.css");
            var fallback = Regex.Match(css, @"\.poster-fallback\s*\{([^}]*)\}");
            Assert.IsTrue(fallback.Success);
            StringAssert.Contains(fallback.Groups[1].Value, "display: flex", "A missing poster must still show its title.");

            var hidden = Regex.Match(css, @"\.poster-wrap\.is-loaded\s+\.poster-fallback\s*\{([^}]*)\}");
            Assert.IsTrue(hidden.Success, "Loaded poster wrappers must hide their text fallback.");
            StringAssert.Contains(hidden.Groups[1].Value, "opacity: 0");
            StringAssert.Contains(hidden.Groups[1].Value, "visibility: hidden");

            var image = Regex.Match(css, @"\.poster-wrap img\s*\{([^}]*)\}");
            Assert.IsTrue(image.Success);
            StringAssert.Contains(image.Groups[1].Value, "z-index: 1", "The poster must paint above its fallback while fading in.");
        }

        [TestMethod]
        public void PosterLoadHandlers_MarkBothListAndDetailWrappers()
        {
            var script = ReadAsset("SrcBox.VodWeb.vod.js");
            Assert.IsTrue(Regex.Matches(script, @"wrap\.classList\.add\('is-loaded'\)").Count >= 3,
                "List cards and the detail poster must mark their wrapper only after a successful load.");
            Assert.IsTrue(Regex.IsMatch(script, @"function failed\(\)[\s\S]{0,260}wrap\.classList\.remove\('is-loaded'\)[\s\S]{0,120}wrap\.classList\.add\('is-failed'\)"),
                "A failed lazy poster must restore the text fallback.");
            Assert.IsTrue(Regex.IsMatch(script, @"img\.onerror = function \(\) \{[\s\S]{0,160}wrap\.classList\.remove\('is-loaded'\)[\s\S]{0,100}wrap\.classList\.add\('is-failed'\)"),
                "A failed detail poster must restore the text fallback.");
        }

        [TestMethod]
        public void VodHtml_BustsCachedAssetsForThePosterVisibilityFix()
        {
            var html = ReadAsset("SrcBox.VodWeb.vod.html");
            StringAssert.Contains(html, "/vod/vod.css?v=15");
            StringAssert.Contains(html, "/vod/vod.js?v=15");
        }
    }
}
