using System;
using System.ComponentModel;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class GatewayDiscoveryItemStateTests
    {
        private static GatewayProbe Rtp(GatewayAuthState auth) => new GatewayProbe
        {
            Type = GatewayType.Rtp2Httpd,
            Host = "192.168.1.10",
            Port = 5140,
            DisplayName = "rtp2httpd @ 192.168.1.10:5140",
            PlaylistUri = new Uri("http://192.168.1.10:5140/playlist.m3u"),
            IsReachable = true,
            IsIdentityConfirmed = true,
            AuthState = auth,
            Issue = GatewayProbeIssue.None,
            ChannelCount = 3
        };

        private static GatewayProbe Omni() => new GatewayProbe
        {
            Type = GatewayType.OmniIptvEngine,
            Host = "192.168.1.20",
            Port = 8080,
            DisplayName = "OmniIPTV @ 192.168.1.20:8080",
            PlaylistUri = new Uri("http://192.168.1.20:8080/iptv.m3u"),
            IsReachable = true,
            IsIdentityConfirmed = true,
            AuthState = GatewayAuthState.NoAuthRequired,
            Issue = GatewayProbeIssue.None,
            ChannelCount = 12
        };

        private static T WithSettings<T>(Func<T> action)
        {
            var original = AppSettings.Current;
            AppSettings.Current = new PlaybackSettings();
            try { return action(); }
            finally { AppSettings.Current = original; }
        }

        [TestMethod]
        public void AuthenticatedRtp_StaysEditable_AndEditingRequiresFreshVerification()
        {
            WithSettings(() =>
            {
                var probe = Rtp(GatewayAuthState.NeedsToken);
                var item = new GatewayDiscoveryItem(probe);
                item.RtpToken = "accepted";
                item.ApplyProbe(Rtp(GatewayAuthState.Authenticated), "accepted");

                Assert.IsTrue(item.IsVerified);
                Assert.IsTrue(item.RequiresRtpCredential);
                Assert.IsTrue(item.CanImport);
                Assert.IsFalse(item.ShowStandaloneRetry);

                item.RtpToken = "rotated";

                Assert.IsFalse(item.IsVerified);
                Assert.IsTrue(item.RequiresRtpCredential);
                Assert.IsFalse(item.CanImport);
                Assert.IsFalse(item.ShowNameEditor);

                item.ApplyProbe(Rtp(GatewayAuthState.Authenticated), "rotated");
                Assert.IsTrue(item.IsVerified);
                Assert.IsTrue(item.CanImport);
                Assert.AreEqual("rotated", item.RtpToken);
                return true;
            });
        }

        [TestMethod]
        public void EditingVerifiedToken_NotifiesTheWholeCardState()
        {
            WithSettings(() =>
            {
                var item = new GatewayDiscoveryItem(Rtp(GatewayAuthState.NeedsToken));
                item.RtpToken = "accepted";
                item.ApplyProbe(Rtp(GatewayAuthState.Authenticated), "accepted");
                var changed = "";
                item.PropertyChanged += (_, e) => changed = e.PropertyName ?? "";

                item.RtpToken = "next";

                Assert.AreEqual(string.Empty, changed);
                Assert.IsFalse(item.CanImport);
                return true;
            });
        }

        [TestMethod]
        public void PreviouslyPublicRtp_CanEnterCredentialAfterAccessIsDenied()
        {
            WithSettings(() =>
            {
                var probe = Rtp(GatewayAuthState.NoAuthRequired);
                var item = new GatewayDiscoveryItem(probe);
                Assert.IsFalse(item.RequiresRtpCredential);
                Assert.IsTrue(item.IsVerified);

                item.InvalidateCredential();

                Assert.IsFalse(item.IsVerified);
                Assert.IsTrue(item.RequiresRtpCredential);
                Assert.IsFalse(item.CanImport);

                item.RtpToken = "new-secret";
                item.ApplyProbe(Rtp(GatewayAuthState.TokenInvalid));
                Assert.IsFalse(item.IsVerified);
                Assert.IsTrue(item.RequiresRtpCredential);
                Assert.IsFalse(item.CanImport);
                return true;
            });
        }

        [TestMethod]
        public void ImportedItem_ClearsTransientTokenAndDisablesActions()
        {
            WithSettings(() =>
            {
                var item = new GatewayDiscoveryItem(Rtp(GatewayAuthState.NeedsToken));
                item.RtpToken = "temporary";
                item.ApplyProbe(Rtp(GatewayAuthState.Authenticated), "temporary");
                item.MarkImported();

                Assert.IsTrue(item.IsImported);
                Assert.AreEqual("", item.RtpToken);
                Assert.IsFalse(item.RequiresRtpCredential);
                Assert.IsFalse(item.CanImport);
                Assert.IsFalse(item.CanIgnore);
                Assert.IsFalse(item.CanRetry);
                return true;
            });
        }

        [TestMethod]
        public void LateSuccessfulProbe_ForOldToken_CannotVerifyNewInput()
        {
            WithSettings(() =>
            {
                var item = new GatewayDiscoveryItem(Rtp(GatewayAuthState.NeedsToken));
                item.RtpToken = "old";
                item.RtpToken = "new";

                item.ApplyProbe(Rtp(GatewayAuthState.Authenticated), "old");

                Assert.IsFalse(item.IsVerified);
                Assert.IsFalse(item.CanImport);
                Assert.IsTrue(item.RequiresRtpCredential);
                Assert.AreEqual("new", item.RtpToken);

                item.ApplyProbe(Rtp(GatewayAuthState.Authenticated), "new");
                Assert.IsTrue(item.IsVerified);
                Assert.IsTrue(item.CanImport);
                return true;
            });
        }

        [TestMethod]
        public void Omni_IsNeverConvertedIntoATokenEntry()
        {
            WithSettings(() =>
            {
                var item = new GatewayDiscoveryItem(Omni());
                item.InvalidateCredential();

                Assert.IsTrue(item.IsVerified);
                Assert.IsTrue(item.CanImport);
                Assert.IsFalse(item.RequiresRtpCredential);
                Assert.IsFalse(item.OmniNeedsAdminAccess);
                return true;
            });
        }
    }
}
