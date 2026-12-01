using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class PlaybackTrackingHelperTests
    {
        [TestMethod]
        public void GenerateCpn_Returns16ValidCharacters()
        {
            const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_";
            string cpn1 = PlaybackTrackingHelper.GenerateCpn();
            string cpn2 = PlaybackTrackingHelper.GenerateCpn();

            Assert.IsNotNull(cpn1);
            Assert.AreEqual(16, cpn1.Length);
            Assert.AreEqual(16, cpn2.Length);
            for (int i = 0; i < cpn1.Length; i++)
            {
                Assert.IsTrue(alphabet.IndexOf(cpn1[i]) >= 0, "Unexpected CPN character: " + cpn1[i]);
            }
        }

        [TestMethod]
        public void ComputeSignatureTimestamp_ReturnsDaysSinceUnixEpoch()
        {
            var date = new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Utc);
            int days = PlaybackTrackingHelper.ComputeSignatureTimestamp(date);
            Assert.AreEqual(20788, days);
        }

        [TestMethod]
        public void ExtractFexp_ExtractsFromSabrUrlQueryString()
        {
            string url = "https://rr3---sn.googlevideo.com/videoplayback?expire=123&fexp=51234567%2C9405963&sparams=expire";
            Assert.AreEqual("51234567,9405963", PlaybackTrackingHelper.ExtractFexp(url));
            Assert.IsNull(PlaybackTrackingHelper.ExtractFexp("https://example.com/videoplayback?expire=123"));
            Assert.IsNull(PlaybackTrackingHelper.ExtractFexp(null));
        }

        [TestMethod]
        public void NormalizeStatsUrl_RewritesHostAndAppendsFexpOnce()
        {
            string raw = "https://s.youtube.com/api/stats/playback?ns=yt&el=detailpage&docid=abc";
            string normalized = PlaybackTrackingHelper.NormalizeStatsUrl(raw, "123,456");

            Assert.IsTrue(normalized.StartsWith("https://music.youtube.com/api/stats/playback?", StringComparison.Ordinal));
            Assert.IsTrue(normalized.Contains("fexp=123%2C456"));

            string alreadyHasFexp = "https://s.youtube.com/api/stats/watchtime?ns=yt&fexp=999";
            string normalized2 = PlaybackTrackingHelper.NormalizeStatsUrl(alreadyHasFexp, "123");
            Assert.AreEqual("https://music.youtube.com/api/stats/watchtime?ns=yt&fexp=999", normalized2);

            Assert.IsNull(PlaybackTrackingHelper.NormalizeStatsUrl("javascript:alert(1)", "123"));
        }

        [TestMethod]
        public void IsTrackablePlaylistId_FiltersSyntheticAndLocalIds()
        {
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId(null));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId(""));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("LOCAL_123"));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("CHANNEL:UC123"));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("DOWNLOADS"));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("HISTORY"));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("REPLAY_MIX"));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("MPREb_abc123"));
            Assert.IsFalse(PlaybackTrackingHelper.IsTrackablePlaylistId("VLMPREb_abc123"));

            Assert.IsTrue(PlaybackTrackingHelper.IsTrackablePlaylistId("VLPLabc123"));
            Assert.IsTrue(PlaybackTrackingHelper.IsTrackablePlaylistId("RDCLAK5uy_xyz"));
            Assert.AreEqual("PLabc123", PlaybackTrackingHelper.ExtractTrackablePlaylistId("VLPLabc123"));
            Assert.IsNull(PlaybackTrackingHelper.ExtractTrackablePlaylistId("MPREb_abc123"));
        }

        [TestMethod]
        public void BuildStatsUrl_AddsClientParamsAndStripsVlPlaylistPrefix()
        {
            string baseUrl = "https://music.youtube.com/api/stats/watchtime?ns=yt&len=200";
            var extra = new Dictionary<string, string>
            {
                { "st", "0,5.54" },
                { "et", "5.54,12.35" }
            };

            string built = PlaybackTrackingHelper.BuildStatsUrl(baseUrl, "AbCdEfGh12345678", extra, "VLPLxyz", true);

            Assert.IsTrue(built.Contains("ver=2"));
            Assert.IsTrue(built.Contains("c=WEB_REMIX"));
            Assert.IsTrue(built.Contains("cpn=AbCdEfGh12345678"));
            Assert.IsTrue(built.Contains("st=0%2C5.54"));
            Assert.IsTrue(built.Contains("et=5.54%2C12.35"));
            Assert.IsTrue(built.Contains("list=PLxyz"));
            Assert.IsTrue(built.Contains("referrer=" + Uri.EscapeDataString("https://music.youtube.com/playlist?list=PLxyz")));

            string atr = PlaybackTrackingHelper.BuildStatsUrl("https://music.youtube.com/api/stats/atr?ns=yt", "AbCdEfGh12345678", null, "MPREb_album1", false);
            Assert.IsFalse(atr.Contains("ver="));
            Assert.IsFalse(atr.Contains("c=WEB_REMIX"));
            Assert.IsFalse(atr.Contains("list="));
            Assert.IsTrue(atr.Contains("cpn=AbCdEfGh12345678"));
        }

        [TestMethod]
        public void TryBuildWatchtimeStAndEt_FormatsTwoAndThreePlusCheckpoints()
        {
            string st;
            string et;

            Assert.IsFalse(PlaybackTrackingHelper.TryBuildWatchtimeStAndEt(new[] { 0.0 }, out st, out et));

            Assert.IsTrue(PlaybackTrackingHelper.TryBuildWatchtimeStAndEt(new[] { 0.0, 5.54 }, out st, out et));
            Assert.AreEqual("0", st);
            Assert.AreEqual("5.54", et);

            Assert.IsTrue(PlaybackTrackingHelper.TryBuildWatchtimeStAndEt(new[] { 0.0, 5.54, 12.35 }, out st, out et));
            Assert.AreEqual("0,5.54", st);
            Assert.AreEqual("5.54,12.35", et);
        }

        [TestMethod]
        public void ExtractLenParam_ReturnsLengthOrZero()
        {
            Assert.AreEqual("214", PlaybackTrackingHelper.ExtractLenParam("https://music.youtube.com/api/stats/watchtime?ns=yt&len=214&docid=abc"));
            Assert.AreEqual("0", PlaybackTrackingHelper.ExtractLenParam("https://music.youtube.com/api/stats/watchtime?ns=yt&docid=abc"));
            Assert.AreEqual("0", PlaybackTrackingHelper.ExtractLenParam(null));
        }

        [TestMethod]
        public void TryComputeMoveBeforeTarget_HandlesUpDownAndEndOfList()
        {
            var ids = new[] { "sv1", "sv2", "sv3" };
            string movedId;
            string successorId;

            // Move index 1 up -> before index 0 ("sv1")
            Assert.IsTrue(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(ids, 1, -1, out movedId, out successorId));
            Assert.AreEqual("sv2", movedId);
            Assert.AreEqual("sv1", successorId);

            // Move index 0 down -> before index 2 ("sv3")
            Assert.IsTrue(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(ids, 0, 1, out movedId, out successorId));
            Assert.AreEqual("sv1", movedId);
            Assert.AreEqual("sv3", successorId);

            // Move index 1 down -> end of list (successor == null)
            Assert.IsTrue(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(ids, 1, 1, out movedId, out successorId));
            Assert.AreEqual("sv2", movedId);
            Assert.IsNull(successorId);

            // Out of bounds
            Assert.IsFalse(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(ids, 0, -1, out movedId, out successorId));
            Assert.IsFalse(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(ids, 2, 1, out movedId, out successorId));

            // Missing SetVideoId
            Assert.IsFalse(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(new[] { "sv1", "", "sv3" }, 1, -1, out movedId, out successorId));
            Assert.IsFalse(PlaybackTrackingHelper.TryComputeMoveBeforeTarget(new[] { "", "sv2", "sv3" }, 1, -1, out movedId, out successorId));
        }
    }
}
