using System.IO;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodPosterDecodeTests
    {
        static byte[] EncodeWebp(int width, int height)
        {
            using var image = new Image<Rgba32>(width, height);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    image[x, y] = new Rgba32((byte)(x % 256), (byte)(y % 256), 128, 255);
            using var ms = new MemoryStream();
            image.Save(ms, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless });
            return ms.ToArray();
        }

        static byte[] EncodePng(int width, int height)
        {
            using var image = new Image<Rgba32>(width, height);
            using var ms = new MemoryStream();
            image.Save(ms, new PngEncoder());
            return ms.ToArray();
        }

        [TestMethod]
        public void Decode_WebpPoster_ResizesAndReturnsFrozenPngBackedBitmap()
        {
            var bytes = EncodeWebp(320, 240);

            var bitmap = VodPosterLoader.Decode(bytes, 160);

            Assert.IsNotNull(bitmap);
            Assert.AreEqual(160, bitmap!.PixelWidth);
            Assert.AreEqual(120, bitmap.PixelHeight);
            Assert.IsTrue(bitmap.IsFrozen);
        }

        [TestMethod]
        public void Decode_SmallWebpPoster_IsNotUpscaled()
        {
            var bytes = EncodeWebp(120, 90);

            var bitmap = VodPosterLoader.Decode(bytes, 480);

            Assert.IsNotNull(bitmap);
            Assert.AreEqual(120, bitmap!.PixelWidth);
            Assert.AreEqual(90, bitmap.PixelHeight);
        }

        [TestMethod]
        public void Decode_NonWebpPoster_StillUsesWicPath()
        {
            var bytes = EncodePng(64, 48);

            var bitmap = VodPosterLoader.Decode(bytes, 64);

            Assert.IsNotNull(bitmap);
            Assert.AreEqual(64, bitmap!.PixelWidth);
            Assert.AreEqual(48, bitmap.PixelHeight);
        }

        [TestMethod]
        public void Decode_MalformedWebp_ReturnsNullInsteadOfThrowing()
        {
            var garbage = new byte[32];
            garbage[0] = (byte)'R'; garbage[1] = (byte)'I'; garbage[2] = (byte)'F'; garbage[3] = (byte)'F';
            garbage[8] = (byte)'W'; garbage[9] = (byte)'E'; garbage[10] = (byte)'B'; garbage[11] = (byte)'P';

            var bitmap = VodPosterLoader.Decode(garbage, 160);

            Assert.IsNull(bitmap);
        }
    }
}
