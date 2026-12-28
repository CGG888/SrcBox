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

        static byte[] EncodeLossyWebp(int width, int height)
        {
            using var image = new Image<Rgba32>(width, height);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    image[x, y] = new Rgba32((byte)(x % 256), (byte)(y % 256), 128, 255);
            using var ms = new MemoryStream();
            image.Save(ms, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, Quality = 80 });
            return ms.ToArray();
        }

        static byte[] EncodeVp8xHeader(int width, int height)
        {
            var bytes = new byte[30];
            bytes[0] = (byte)'R'; bytes[1] = (byte)'I'; bytes[2] = (byte)'F'; bytes[3] = (byte)'F';
            bytes[8] = (byte)'W'; bytes[9] = (byte)'E'; bytes[10] = (byte)'B'; bytes[11] = (byte)'P';
            bytes[12] = (byte)'V'; bytes[13] = (byte)'P'; bytes[14] = (byte)'8'; bytes[15] = (byte)'X';
            bytes[16] = 10;
            var w = width - 1;
            var h = height - 1;
            bytes[24] = (byte)w; bytes[25] = (byte)(w >> 8); bytes[26] = (byte)(w >> 16);
            bytes[27] = (byte)h; bytes[28] = (byte)(h >> 8); bytes[29] = (byte)(h >> 16);
            return bytes;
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

        [TestMethod]
        public void Decode_LossyWebpPoster_ResizesAndReturnsBitmap()
        {
            var bytes = EncodeLossyWebp(320, 240);

            var bitmap = VodPosterLoader.Decode(bytes, 160);

            Assert.IsNotNull(bitmap);
            Assert.AreEqual(160, bitmap!.PixelWidth);
            Assert.AreEqual(120, bitmap.PixelHeight);
            Assert.IsTrue(bitmap.IsFrozen);
        }

        [TestMethod]
        public void Decode_WebpWithOversizedCanvas_ReturnsNullBeforeDecoding()
        {
            // 20000 x 20000 = 400M pixels, above the 40M poster limit. The header is never followed by
            // real bitstream data, so returning null proves the size guard ran before the decoder.
            var bytes = EncodeVp8xHeader(20000, 20000);

            var bitmap = VodPosterLoader.Decode(bytes, 160);

            Assert.IsNull(bitmap);
        }

        [TestMethod]
        public void TryReadWebpDimensions_ReadsAllThreeBitstreamHeaders()
        {
            Assert.IsTrue(VodPosterLoader.TryReadWebpDimensions(EncodeWebp(320, 240), out var lw, out var lh));
            Assert.AreEqual(320, lw);
            Assert.AreEqual(240, lh);

            Assert.IsTrue(VodPosterLoader.TryReadWebpDimensions(EncodeLossyWebp(200, 150), out var yw, out var yh));
            Assert.AreEqual(200, yw);
            Assert.AreEqual(150, yh);

            Assert.IsTrue(VodPosterLoader.TryReadWebpDimensions(EncodeVp8xHeader(1024, 768), out var xw, out var xh));
            Assert.AreEqual(1024, xw);
            Assert.AreEqual(768, xh);
        }

        [TestMethod]
        public void TryReadWebpDimensions_RejectsTruncatedOrUnknownHeader()
        {
            Assert.IsFalse(VodPosterLoader.TryReadWebpDimensions(new byte[24], out _, out _));

            var unknownChunk = EncodeVp8xHeader(10, 10);
            unknownChunk[12] = (byte)'X'; unknownChunk[13] = (byte)'Y'; unknownChunk[14] = (byte)'Z'; unknownChunk[15] = (byte)'W';
            Assert.IsFalse(VodPosterLoader.TryReadWebpDimensions(unknownChunk, out _, out _));
        }
    }
}
