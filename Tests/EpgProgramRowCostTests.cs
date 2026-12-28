using System;
using System.Collections.Generic;
using System.IO;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// The guide list scrolls through hundreds of rows, so a row must stay cheap and must repaint itself.
    /// These tests pin both halves of that: the slot state and the localized status are cached instead of
    /// recomputed on every read, and the flags the row changes raise PropertyChanged so the list no longer
    /// has to rebuild every container through Items.Refresh().
    /// </summary>
    [TestClass]
    public class EpgProgramRowCostTests
    {
        static EpgProgram Live() => new EpgProgram
        {
            Title = "Now",
            Start = DateTime.Now.AddMinutes(-10),
            End = DateTime.Now.AddMinutes(50)
        };

        [TestMethod]
        public void SlotState_StillClassifiesLiveExpiredAndScheduled()
        {
            Assert.AreEqual(EpgProgramTimeState.Live, Live().TimeState);
            Assert.AreEqual(EpgProgramTimeState.Scheduled,
                new EpgProgram { Start = DateTime.Now.AddHours(2), End = DateTime.Now.AddHours(3) }.TimeState);
            Assert.AreEqual(EpgProgramTimeState.Expired,
                new EpgProgram { Start = DateTime.Now.AddDays(-30), End = DateTime.Now.AddDays(-30).AddHours(1) }.TimeState);
        }

        [TestMethod]
        public void SlotState_IsStableAcrossRepeatedReadsWithinTheSameMinute()
        {
            var program = Live();
            var first = program.TimeState;

            for (int i = 0; i < 200; i++) Assert.AreEqual(first, program.TimeState);
        }

        [TestMethod]
        public void Status_MatchesTheSlotState()
        {
            Assert.AreEqual(ResxLocalizer.Get("EPG_Status_Live", "直播"), Live().Status);
            Assert.AreEqual(ResxLocalizer.Get("EPG_Status_Scheduled", "预约"),
                new EpgProgram { Start = DateTime.Now.AddHours(2), End = DateTime.Now.AddHours(3) }.Status);
        }

        [TestMethod]
        public void Status_IsStableAcrossRepeatedReads()
        {
            var program = Live();
            var first = program.Status;

            for (int i = 0; i < 200; i++) Assert.AreEqual(first, program.Status);
        }

        [TestMethod]
        public void PlayingFlag_RaisesPropertyChangedSoOnlyThatRowRepaints()
        {
            var program = Live();
            var raised = new List<string>();
            program.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");

            program.IsPlaying = true;
            program.IsPlaying = true;   // unchanged: must stay silent

            CollectionAssert.AreEqual(new List<string> { nameof(EpgProgram.IsPlaying) }, raised);
        }

        [TestMethod]
        public void BookedFlag_RaisesPropertyChangedSoOnlyThatRowRepaints()
        {
            var program = Live();
            var raised = new List<string>();
            program.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");

            program.IsBooked = true;
            program.IsBooked = false;

            CollectionAssert.AreEqual(
                new List<string> { nameof(EpgProgram.IsBooked), nameof(EpgProgram.IsBooked) }, raised);
        }

        [TestMethod]
        public void LocalizerVersion_ChangesWhenTheCultureIsReloaded()
        {
            var before = ResxLocalizer.Version;
            ResxLocalizer.Reload();
            Assert.AreNotEqual(before, ResxLocalizer.Version,
                "cached localized values must be invalidated by a reload");
        }

        /// <summary>
        /// The guide must stay virtualized and must not carry a permanent bitmap effect per row: both make
        /// every scroll frame redo work for every visible row.
        /// </summary>
        [TestMethod]
        public void GuideList_IsVirtualizedAndCarriesNoPermanentRowEffect()
        {
            var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "MainWindow.xaml"));
            int listStart = xaml.IndexOf("x:Name=\"ListEpg\"", StringComparison.Ordinal);
            Assert.IsTrue(listStart > 0, "ListEpg not found in MainWindow.xaml");
            int templateStart = xaml.IndexOf("<ListBox.ItemTemplate>", listStart, StringComparison.Ordinal);
            Assert.IsTrue(templateStart > listStart, "ListEpg item template not found");

            var header = xaml.Substring(listStart, templateStart - listStart);
            StringAssert.Contains(header, "VirtualizingPanel.IsVirtualizing=\"True\"");
            StringAssert.Contains(header, "VirtualizingPanel.VirtualizationMode=\"Recycling\"");
            StringAssert.Contains(header, "ScrollViewer.CanContentScroll=\"True\"");

            var template = xaml.Substring(templateStart, xaml.IndexOf("</ListBox.ItemTemplate>", templateStart, StringComparison.Ordinal) - templateStart);
            int chipStart = template.IndexOf("x:Name=\"BtnStatusChip\"", StringComparison.Ordinal);
            Assert.IsTrue(chipStart > 0, "status chip not found");
            int chipEnd = template.IndexOf("</Button>", chipStart, StringComparison.Ordinal);
            var chip = template.Substring(chipStart, chipEnd - chipStart);
            Assert.IsFalse(chip.Contains("<Border.Effect>"),
                "a permanent bitmap effect on every row forces a blur pass for each visible row on every scroll frame");
        }

        static string RepoRoot()
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(EpgProgramRowCostTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "LibmpvIptvClient.csproj"))) return directory.FullName;
            }
            throw new DirectoryNotFoundException("repository root not found");
        }
    }
}
