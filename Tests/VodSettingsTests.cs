using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Locks down the contract of the 点播 (VOD) settings block: an old user_settings.json without the
    /// node must not break loading, and saving/loading must not lose site order, the single-primary
    /// invariant or the enum values that are persisted as numbers.
    /// </summary>
    [TestClass]
    public class VodSettingsTests
    {
        [TestMethod]
        public void PlaybackSettings_WithoutVodNode_LeavesVodNull()
        {
            var loaded = JsonSerializer.Deserialize<PlaybackSettings>("{\"Volume\": 42}");
            Assert.IsNotNull(loaded);
            Assert.IsNull(loaded!.Vod);
            Assert.AreEqual(42, loaded.Volume);
        }

        [TestMethod]
        public void VodSettings_RoundTripsThroughJson()
        {
            var source = new VodSettings
            {
                Enabled = true,
                DockPosition = VodDockPosition.Drawer,
                PageSize = 40,
                Sort = VodSortMode.Relevance,
                DefaultPlayMode = VodPlayMode.PlayerPage,
                FallbackEnabled = false,
                TimeoutSeconds = 12,
                Sites =
                {
                    new VodSite { Id = "a", Name = "Site A", Api = "https://a.example/api.php/provide/vod", Format = VodSiteFormat.Json, Primary = true, Order = 0 },
                    new VodSite { Id = "b", Name = "Site B", Api = "https://b.example/feed", Format = VodSiteFormat.Rss, Enabled = false, Order = 1 }
                }
            };
            source.PrimarySiteId = "a";

            var json = JsonSerializer.Serialize(source);
            var copy = JsonSerializer.Deserialize<VodSettings>(json);

            Assert.IsNotNull(copy);
            Assert.IsTrue(copy!.Enabled);
            Assert.AreEqual(VodDockPosition.Drawer, copy.DockPosition);
            Assert.AreEqual(40, copy.PageSize);
            Assert.AreEqual(VodSortMode.Relevance, copy.Sort);
            Assert.AreEqual(VodPlayMode.PlayerPage, copy.DefaultPlayMode);
            Assert.IsFalse(copy.FallbackEnabled);
            Assert.AreEqual(12, copy.TimeoutSeconds);
            Assert.AreEqual(2, copy.Sites.Count);
            Assert.AreEqual("a", copy.PrimarySiteId);
            Assert.AreEqual(VodSiteFormat.Rss, copy.Sites[1].Format);
            Assert.IsFalse(copy.Sites[1].Enabled);
            Assert.AreEqual(1, copy.GetEnabledSites().Count);
        }

        [TestMethod]
        public void VodSettings_DefaultsAreSafeAndConsentIsExplicit()
        {
            var defaults = new VodSettings();
            Assert.AreEqual(VodPlayMode.PlayerPage, defaults.DefaultPlayMode);
            Assert.IsFalse(defaults.ShowPrimaryWhenEmpty);
            Assert.IsFalse(defaults.AutoNextEpisode);
            Assert.AreEqual(0, defaults.LegalConsentVersion);
            Assert.IsFalse(defaults.HasLegalConsent);
            Assert.AreEqual(DoubanDataProxy.Direct, defaults.DoubanDataProxy);
            Assert.AreEqual(DoubanImageProxy.Direct, defaults.DoubanImageProxy);

            defaults.LegalConsentVersion = VodSettings.CurrentLegalConsentVersion;
            Assert.IsTrue(defaults.HasLegalConsent);
        }

        [TestMethod]
        public void SettingsVodViewModel_RequiresConsentAndRemapsLegacyProxyValues()
        {
            var settings = new VodSettings
            {
                Enabled = true,
                DoubanDataProxy = DoubanDataProxy.CmliusssTencent,
                DoubanImageProxy = DoubanImageProxy.Img3
            };
            settings.Sites.Add(new VodSite
            {
                Id = "a", Name = "Site", Api = "https://a.example/api.php/provide/vod", Primary = true
            });

            var viewModel = new SettingsVodViewModel();
            viewModel.LoadFrom(settings);

            Assert.AreEqual(0, viewModel.DoubanDataProxyIndex, "legacy public presets map to Direct");
            Assert.AreEqual(0, viewModel.DoubanImageProxyIndex);
            Assert.IsFalse(viewModel.LegalConsentAccepted);
            Assert.IsNotNull(viewModel.Validate(), "an enabled VOD setup requires explicit consent");

            viewModel.LegalConsentAccepted = true;
            Assert.IsNull(viewModel.Validate());

            var saved = viewModel.BuildSaveConfig();
            Assert.IsTrue(saved.HasLegalConsent);
            Assert.AreEqual(VodSettings.CurrentLegalConsentVersion, saved.LegalConsentVersion);
            Assert.AreEqual(DoubanDataProxy.Direct, saved.DoubanDataProxy);
            Assert.AreEqual(DoubanImageProxy.Direct, saved.DoubanImageProxy);
            Assert.AreEqual(VodPlayMode.PlayerPage, saved.DefaultPlayMode);
        }

        [TestMethod]
        public void Normalize_RepairsIdsSinglePrimaryAndClampsValues()
        {
            var settings = new VodSettings
            {
                PageSize = 999,
                TimeoutSeconds = 1,
                Sites =
                {
                    new VodSite { Id = "dup", Name = " one ", Api = "  https://x.example/api  ", Primary = true },
                    new VodSite { Id = "dup", Name = "two", Api = "", Primary = true },
                    new VodSite { Id = "", Name = "three", Api = "" }
                }
            };

            settings.Normalize();

            Assert.AreEqual(VodSettings.MaxPageSize, settings.PageSize);
            Assert.AreEqual(VodSettings.MinTimeoutSeconds, settings.TimeoutSeconds);
            Assert.AreNotEqual(settings.Sites[0].Id, settings.Sites[1].Id, "duplicate ids must be regenerated");
            Assert.IsFalse(string.IsNullOrEmpty(settings.Sites[2].Id));
            Assert.AreEqual("one", settings.Sites[0].Name);
            Assert.AreEqual("https://x.example/api", settings.Sites[0].Api);
            Assert.AreEqual(1, settings.Sites.Count(s => s.Primary));
            Assert.AreEqual(settings.Sites[0].Id, settings.PrimarySiteId);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, settings.Sites.Select(s => s.Order).ToArray());
        }

        [TestMethod]
        public void SettingsVodViewModel_RoundTripsSitesThroughSaveConfig()
        {
            var settings = new VodSettings
            {
                Enabled = true,
                Sites =
                {
                    new VodSite { Id = "first", Name = "First", Api = "https://first.example/api", Order = 0 },
                    new VodSite { Id = "second", Name = "Second", Api = "https://second.example/api", Order = 1 }
                }
            };
            settings.PrimarySiteId = "second";
            settings.Normalize();

            var viewModel = new SettingsVodViewModel();
            viewModel.LoadFrom(settings);

            Assert.AreEqual(2, viewModel.Sites.Count);
            Assert.IsTrue(viewModel.Sites[1].Primary, "the persisted primary must be checked");

            viewModel.SetPrimary(viewModel.Sites[0]);
            viewModel.Sites[0].Api = "https://changed.example/api";
            var saved = viewModel.BuildSaveConfig();

            Assert.IsTrue(saved.Enabled);
            Assert.AreEqual(2, saved.Sites.Count);
            Assert.AreEqual("changed.example", new Uri(saved.Sites[0].Api).Host);
            Assert.AreEqual(saved.Sites[0].Id, saved.PrimarySiteId);
            Assert.AreEqual(1, saved.Sites.Count(s => s.Primary));
            Assert.AreEqual("second", saved.Sites[1].Id);
        }

        [TestMethod]
        public void Validate_RejectsEnabledSiteWithoutHttpUrl()
        {
            var viewModel = new SettingsVodViewModel();
            viewModel.AddSite();
            viewModel.Sites[0].Name = "Bad";
            viewModel.Sites[0].Api = "not-a-url";
            Assert.IsNotNull(viewModel.Validate());

            viewModel.Sites[0].Api = "https://ok.example/api";
            Assert.IsNull(viewModel.Validate());
        }

        /// <summary>
        /// Loads the settings control for real (BAML) so a broken XAML or a renamed field fails the
        /// build's test step instead of blowing up when the user first opens the 点播 tab.
        /// </summary>
        [TestMethod]
        public void VodSettingsView_LoadsXamlAndRoundTripsTheDraft()
        {
            Exception? failure = null;
            using var done = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    var view = new VodSettingsView();
                    view.LoadSettings(new VodSettings
                    {
                        Enabled = true,
                        Sites =
                        {
                            new VodSite { Id = "s1", Name = "Site", Api = "https://x.example/api", Primary = true }
                        }
                    });

                    Assert.AreEqual(1, view.ViewModel.Sites.Count);
                    var built = view.BuildSaveConfig();
                    Assert.IsTrue(built.Enabled);
                    Assert.AreEqual("Site", built.Sites[0].Name);
                    Assert.AreEqual("s1", built.PrimarySiteId);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    done.Set();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(30)), "the settings control did not finish loading");
            thread.Join();
            Assert.IsNull(failure, failure?.ToString());
        }
    }
}
