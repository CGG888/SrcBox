using System;
using System.Runtime.InteropServices;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests;

[TestClass]
public class BrowsePreviewPipelineTests
{
    private static byte[] Pack(byte[] source, int width, int height, int stride, string format)
    {
        var native = Marshal.AllocHGlobal(source.Length);
        try
        {
            Marshal.Copy(source, 0, native, source.Length);
            var result = MpvInterop.PackFrameToBgr32(native, width, height, stride, format);
            Assert.IsNotNull(result);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(native);
        }
    }

    [TestMethod]
    public void PackBgr0_CopiesBgrBytesAndRemovesSourceRowPadding()
    {
        int width = 2, height = 2, stride = 12;
        // Each row holds two BGRX pixels plus four bytes of stride padding.
        byte[] source =
        {
            0x10, 0x20, 0x30, 0x00, 0x40, 0x50, 0x60, 0x00, 0xEE, 0xEE, 0xEE, 0xEE,
            0x11, 0x21, 0x31, 0x00, 0x41, 0x51, 0x61, 0x00, 0xDD, 0xDD, 0xDD, 0xDD
        };

        var packed = Pack(source, width, height, stride, "bgr0");

        Assert.AreEqual(width * height * 4, packed.Length);
        CollectionAssert.AreEqual(new byte[] { 0x10, 0x20, 0x30 }, packed[0..3]);
        CollectionAssert.AreEqual(new byte[] { 0x40, 0x50, 0x60 }, packed[4..7]);
        CollectionAssert.AreEqual(new byte[] { 0x11, 0x21, 0x31 }, packed[8..11]);
        CollectionAssert.AreEqual(new byte[] { 0x41, 0x51, 0x61 }, packed[12..15]);
    }

    [TestMethod]
    public void PackBgr24_ExpandsToBgraWithOpaqueAlpha()
    {
        int width = 2, height = 1, stride = 8;
        byte[] source = { 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0xAA, 0xBB };

        var packed = Pack(source, width, height, stride, "bgr24");

        CollectionAssert.AreEqual(new byte[] { 0x10, 0x20, 0x30, 255, 0x40, 0x50, 0x60, 255 }, packed);
    }

    [TestMethod]
    public void PackRgb24_SwapsRedAndBlueChannels()
    {
        byte[] source = { 0x10, 0x20, 0x30, 0x99 };

        var packed = Pack(source, 1, 1, 4, "rgb24");

        CollectionAssert.AreEqual(new byte[] { 0x30, 0x20, 0x10, 255 }, packed);
    }

    [TestMethod]
    public void PackRgbx_SwapsChannelsAcrossRowPadding()
    {
        int stride = 12;
        byte[] source =
        {
            0x10, 0x20, 0x30, 0x00, 0x40, 0x50, 0x60, 0x00, 0xEE, 0xEE, 0xEE, 0xEE,
            0x11, 0x21, 0x31, 0x00, 0x41, 0x51, 0x61, 0x00, 0xDD, 0xDD, 0xDD, 0xDD
        };

        var packed = Pack(source, 2, 2, stride, "rgbx");

        CollectionAssert.AreEqual(new byte[] { 0x30, 0x20, 0x10, 255, 0x60, 0x50, 0x40, 255, 0x31, 0x21, 0x11, 255, 0x61, 0x51, 0x41, 255 }, packed);
    }

    [TestMethod]
    public void Pack_RejectsUnknownFormatAndShortStride()
    {
        var native = Marshal.AllocHGlobal(32);
        try
        {
            Assert.IsNull(MpvInterop.PackFrameToBgr32(native, 2, 2, 8, "yuv420p"));
            Assert.IsNull(MpvInterop.PackFrameToBgr32(native, 2, 2, 4, "bgr0"));
            Assert.IsNull(MpvInterop.PackFrameToBgr32(IntPtr.Zero, 2, 2, 8, "bgr0"));
        }
        finally
        {
            Marshal.FreeHGlobal(native);
        }
    }

    [TestMethod]
    public void PreviewDecodeThreads_StayBoundedPerLane()
    {
        Assert.AreEqual(2, MpvInterop.ResolveBrowseDecodeThreads(4));
        Assert.AreEqual(2, MpvInterop.ResolveBrowseDecodeThreads(16));
        Assert.AreEqual(3, MpvInterop.ResolveBrowseDecodeThreads(24));
        Assert.AreEqual(4, MpvInterop.ResolveBrowseDecodeThreads(36));
        Assert.AreEqual(4, MpvInterop.ResolveBrowseDecodeThreads(128));
    }

    [TestMethod]
    public void PreviewCaptureCadence_IsSmoothForBothBrowseModes()
    {
        Assert.AreEqual(80, BrowseSession.DefaultFrameIntervalMilliseconds);
        Assert.AreEqual(BrowseSession.DefaultFrameIntervalMilliseconds, BrowseLiveWallSession.DefaultFrameIntervalMilliseconds);
        Assert.AreEqual(480, MpvInterop.BrowsePreviewCaptureWidth);
        StringAssert.Contains(MpvInterop.BrowsePreviewVideoFilter, "scale=w=480");
    }
}
