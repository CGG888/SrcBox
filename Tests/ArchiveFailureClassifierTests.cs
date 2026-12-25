using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveFailureClassifierTests
    {
        [TestMethod]
        public void Http409_IsSourceUnsupported()
        {
            var result = ArchiveFailureClassifier.Classify("409 Conflict");
            Assert.AreEqual(ArchiveFailureKind.SourceUnsupported, result.Kind);
            Assert.AreEqual("http-409", result.Reason);
        }

        [TestMethod]
        public void Http502WithRedirectLimitBody_IsOutOfRangeOrNoArchive()
        {
            var result = ArchiveFailureClassifier.Classify("502 Bad Gateway [still redirected after 3 hops]");
            Assert.AreEqual(ArchiveFailureKind.OutOfRangeOrNoArchive, result.Kind);
            Assert.AreEqual("http-502-redirect-limit", result.Reason);
        }

        [TestMethod]
        public void Http502WithoutLimitEvidence_StaysGenericGatewayError()
        {
            var result = ArchiveFailureClassifier.Classify("502 Bad Gateway [upstream timeout]");
            Assert.AreEqual(ArchiveFailureKind.GatewayError, result.Kind);
        }

        [TestMethod]
        public void RedirectChain_UsesFinalStatusAndNotFoundMapping()
        {
            Assert.AreEqual(ArchiveFailureKind.OutOfRangeOrNoArchive,
                ArchiveFailureClassifier.Classify("302 Found → http://relay/final → 502 Bad Gateway [after 3 hops]").Kind);
            Assert.AreEqual(ArchiveFailureKind.NotFound,
                ArchiveFailureClassifier.Classify("404 Not Found").Kind);
            Assert.AreEqual(ArchiveFailureKind.NotFound,
                ArchiveFailureClassifier.Classify("410 Gone").Kind);
        }

        [TestMethod]
        public void UnrelatedNumbersOrEmptyInput_DoNotMatchStatusCodes()
        {
            Assert.AreEqual(ArchiveFailureKind.Unknown, ArchiveFailureClassifier.Classify("").Kind);
            Assert.AreEqual(ArchiveFailureKind.Unknown, ArchiveFailureClassifier.Classify(null).Kind);
            Assert.AreEqual(ArchiveFailureKind.Unknown, ArchiveFailureClassifier.Classify("timeout after 1409 days").Kind);
            Assert.AreEqual(ArchiveFailureKind.Unknown, ArchiveFailureClassifier.Classify("HttpRequestException").Kind);
        }
    }
}
