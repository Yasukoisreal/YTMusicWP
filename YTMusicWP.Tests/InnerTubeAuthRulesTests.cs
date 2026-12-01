using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class InnerTubeAuthRulesTests
    {
        [TestMethod]
        public void ResolvePlaylistEditTarget_WatchLaterWithCookies_UsesYouTubeWeb()
        {
            var target = InnerTubeAuthRules.ResolvePlaylistEditTarget("WL", hasCookieAuth: true);
            Assert.IsTrue(target.IsWatchLater);
            Assert.AreEqual("WL", target.PlaylistId);
            Assert.AreEqual("WEB", target.ClientName);
            Assert.AreEqual("www.youtube.com", target.Domain);
            Assert.AreEqual(InnerTubeAuthRules.WebClientVersion, target.ClientVersion);
        }

        [TestMethod]
        public void ResolvePlaylistEditTarget_VlWatchLaterWithCookies_StripsVlAndUsesYouTubeWeb()
        {
            var target = InnerTubeAuthRules.ResolvePlaylistEditTarget("VLWL", hasCookieAuth: true);
            Assert.IsTrue(target.IsWatchLater);
            Assert.AreEqual("WL", target.PlaylistId);
            Assert.AreEqual("WEB", target.ClientName);
            Assert.AreEqual("www.youtube.com", target.Domain);
        }

        [TestMethod]
        public void ResolvePlaylistEditTarget_RegularPlaylistWithCookies_UsesWebRemix()
        {
            var target = InnerTubeAuthRules.ResolvePlaylistEditTarget("VLPL12345", hasCookieAuth: true);
            Assert.IsFalse(target.IsWatchLater);
            Assert.AreEqual("PL12345", target.PlaylistId);
            Assert.AreEqual("WEB_REMIX", target.ClientName);
            Assert.AreEqual("music.youtube.com", target.Domain);
        }

        [TestMethod]
        public void ResolvePlaylistEditTarget_OAuthOnly_UsesTvHtml5()
        {
            var wlTarget = InnerTubeAuthRules.ResolvePlaylistEditTarget("WL", hasCookieAuth: false);
            Assert.AreEqual("TVHTML5", wlTarget.ClientName);
            Assert.AreEqual("www.youtube.com", wlTarget.Domain);

            var plTarget = InnerTubeAuthRules.ResolvePlaylistEditTarget("PL12345", hasCookieAuth: false);
            Assert.AreEqual("TVHTML5", plTarget.ClientName);
            Assert.AreEqual("music.youtube.com", plTarget.Domain);
        }

        [TestMethod]
        public void ExtractSapisidTokens_PrefersExactCookieNamesAndSupportsFallbacks()
        {
            var tokens = InnerTubeAuthRules.ExtractSapisidTokens(
                "__Secure-3PAPISID=threeP; SID=abc; SAPISID=primary; __Secure-1PAPISID=oneP",
                "threeP");

            Assert.AreEqual("primary", tokens.Sapisid);
            Assert.AreEqual("oneP", tokens.Sapisid1P);
            Assert.AreEqual("threeP", tokens.Sapisid3P);
        }

        [TestMethod]
        public void ExtractSapisidTokens_EmptyCookieString_UsesFallback()
        {
            var tokens = InnerTubeAuthRules.ExtractSapisidTokens("", "fallbackVal");
            Assert.AreEqual("fallbackVal", tokens.Sapisid);
            Assert.IsNull(tokens.Sapisid1P);
            Assert.IsNull(tokens.Sapisid3P);
        }
    }
}
