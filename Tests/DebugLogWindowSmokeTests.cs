using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Smoke test for the reworked debug window: the XAML must load with the app dictionaries, the level
    /// selector must offer All plus the six levels, and the newest buffered entries must be present.
    /// It deliberately runs without creating Application resources: those are global to the test
    /// process and would leak into palette tests that expect a bare window.
    /// </summary>
    [TestClass]
    public class DebugLogWindowSmokeTests
    {
        [TestMethod]
        public void DebugWindow_LoadsXaml_AndShowsBufferedEntries()
        {
            var previous = Logger.MinimumLevel;
            Logger.MinimumLevel = LogLevel.Info;
            Logger.Info("[Live] smoke-test-entry");
            try
            {
                WpfTestHost.Invoke(() =>
                {
                    var window = new DebugWindow();
                    try
                    {
                        var combo = window.FindName("CmbLogLevel") as ComboBox;
                        Assert.IsNotNull(combo, "level selector must exist");
                        Assert.AreEqual(7, combo!.Items.Count, "All + TRACE/DEBUG/INFO/WARN/ERROR/FATAL");
                        Assert.IsNotNull(combo.SelectedItem, "a level must be selected");

                        var list = window.FindName("LstLog") as ListBox;
                        Assert.IsNotNull(list, "log list must exist");
                        var rows = ((IEnumerable<object>)list!.ItemsSource).OfType<DebugLogRow>().ToList();
                        Assert.IsTrue(rows.Any(r => r.Message.Contains("smoke-test-entry")),
                            "the window must load the newest buffered entries");
                        Assert.IsTrue(rows.Count <= DebugWindow.MaxVisibleEntries,
                            "the window must never load more than the configured maximum");
                    }
                    finally
                    {
                        try { window.Close(); } catch { }
                    }
                });
            }
            finally
            {
                Logger.MinimumLevel = previous;
            }
        }
    }
}
