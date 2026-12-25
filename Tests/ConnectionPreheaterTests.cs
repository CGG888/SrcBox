using System;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ConnectionPreheaterTests
    {
        static string UniqueUrl(string path = "live")
            => $"http://preheat.test/{Guid.NewGuid():N}/{path}";

        [TestMethod]
        public void TryBeginPreheat_RepeatsOnlyAfterCooldown()
        {
            var url = UniqueUrl();
            var t0 = new DateTime(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc);

            Assert.IsTrue(ConnectionPreheater.TryBeginPreheat(url, t0));
            Assert.IsFalse(ConnectionPreheater.TryBeginPreheat(url, t0.AddSeconds(1)));
            Assert.IsFalse(ConnectionPreheater.TryBeginPreheat(url, t0.AddSeconds(59)));
            Assert.IsTrue(ConnectionPreheater.TryBeginPreheat(url, t0 + ConnectionPreheater.PreheatCooldown),
                "cooldown must release the URL so a long session can re-warm it later");
        }

        [TestMethod]
        public void TryBeginPreheat_IsCaseInsensitiveAndIndependentPerUrl()
        {
            var url = UniqueUrl();
            var t0 = new DateTime(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc);

            Assert.IsTrue(ConnectionPreheater.TryBeginPreheat(url, t0));
            Assert.IsFalse(ConnectionPreheater.TryBeginPreheat(url.ToUpperInvariant(), t0.AddSeconds(5)));
            Assert.IsTrue(ConnectionPreheater.TryBeginPreheat(UniqueUrl("other"), t0.AddSeconds(5)));
        }

        [TestMethod]
        public void TryBeginPreheat_RejectsBlankUrl()
        {
            Assert.IsFalse(ConnectionPreheater.TryBeginPreheat("", DateTime.UtcNow));
            Assert.IsFalse(ConnectionPreheater.TryBeginPreheat("   ", DateTime.UtcNow));
        }
    }
}
