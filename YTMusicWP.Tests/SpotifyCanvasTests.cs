using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services.SpotifyCanvas;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class SpotifyCanvasTests
    {
        [TestMethod]
        public void TotpGenerator_DerivesExpectedKeyAndGeneratesSixDigitCode()
        {
            byte[] key = SpotifyTotpGenerator.DeriveKeyBytes(SpotifyTotpGenerator.DefaultCipherBytes);
            Assert.IsTrue(key.Length > 0);

            string otp = SpotifyTotpGenerator.GenerateAtServerSeconds(SpotifyTotpGenerator.DefaultCipherBytes, 1740000000L);
            Assert.AreEqual(6, otp.Length);
            int parsed;
            Assert.IsTrue(int.TryParse(otp, out parsed));
        }

        [TestMethod]
        public void CanvasProto_EncodesTrackRequestAndDecodesCanvasResponse()
        {
            byte[] req = SpotifyCanvasProto.EncodeCanvasRequest("0VjIjW4GlUZAMYd2vXMi3b");
            Assert.IsTrue(req.Length > 20);
            Assert.AreEqual(0x0A, req[0]);

            // Build synthetic CanvasResponse:
            // field 1 (Canvas) -> id="id1", canvas_url="https://canvaz.scdn.co/a.cnvs.mp4",
            //   track_uri="spotify:track:123", artist(field 6 -> name(2)="The Weeknd"),
            //   unknown field 2 (varint expires=3600) at root to verify unknown-field skipping.
            var canvasBytes = new List<byte>();
            AddProtoString(canvasBytes, 1, "id1");
            AddProtoString(canvasBytes, 2, "https://canvaz.scdn.co/a.cnvs.mp4");
            AddProtoString(canvasBytes, 5, "spotify:track:123");

            var artistBytes = new List<byte>();
            AddProtoString(artistBytes, 1, "spotify:artist:1");
            AddProtoString(artistBytes, 2, "The Weeknd");
            AddProtoLengthDelimited(canvasBytes, 6, artistBytes.ToArray());

            AddProtoString(canvasBytes, 11, "spotify:canvas:xyz");

            var root = new List<byte>();
            AddProtoLengthDelimited(root, 1, canvasBytes.ToArray());
            // Root field 2 varint = 3600 (0x10 0x90 0x1C)
            root.Add(0x10);
            root.Add(0x90);
            root.Add(0x1C);

            List<SpotifyCanvasItem> items = SpotifyCanvasProto.DecodeCanvasResponse(root.ToArray());
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("id1", items[0].Id);
            Assert.AreEqual("https://canvaz.scdn.co/a.cnvs.mp4", items[0].CanvasUrl);
            Assert.AreEqual("spotify:track:123", items[0].TrackUri);
            Assert.AreEqual("The Weeknd", items[0].ArtistName);
            Assert.AreEqual("spotify:canvas:xyz", items[0].CanvasUri);
        }

        [TestMethod]
        public void CanvasProto_DecodesGuestEmptyResponseWithoutThrowing()
        {
            // Observed guest response from spclient.wg.spotify.com/canvaz-cache/v0/canvases: 10 90 1C
            byte[] guestResp = new byte[] { 0x10, 0x90, 0x1C };
            List<SpotifyCanvasItem> items = SpotifyCanvasProto.DecodeCanvasResponse(guestResp);
            Assert.AreEqual(0, items.Count);
        }

        [TestMethod]
        [TestCategory("LiveNetwork")]
        public void BouncyCastleTlsHttpClient_CanHandshakeOpenSpotifyServerTime()
        {
            var headers = new Dictionary<string, string>
            {
                { "Origin", "https://open.spotify.com" },
                { "Referer", "https://open.spotify.com/" }
            };
            TlsHttpResponse resp = BouncyCastleTlsHttpClient.GetAsync(
                "https://open.spotify.com/api/server-time",
                headers,
                CancellationToken.None,
                10000).GetAwaiter().GetResult();

            Assert.AreEqual(200, resp.StatusCode);
            string body = resp.GetBodyString();
            Assert.IsTrue(body.Contains("serverTime"), "Expected serverTime in body: " + body);
        }

        [TestMethod]
        [TestCategory("LiveNetwork")]
        public void BouncyCastleTlsHttpClient_CanCompleteFullGuestSpotifyPipeline()
        {
            var webHeaders = new Dictionary<string, string>
            {
                { "Origin", "https://open.spotify.com" },
                { "Referer", "https://open.spotify.com/" }
            };

            // 1. secretDict + server-time + guest /api/token
            TlsHttpResponse sdResp = BouncyCastleTlsHttpClient.GetAsync(
                "https://raw.githubusercontent.com/xyloflake/spot-secrets-go/refs/heads/main/secrets/secretDict.json",
                webHeaders, CancellationToken.None, 10000).GetAwaiter().GetResult();
            Assert.AreEqual(200, sdResp.StatusCode);
            Assert.IsTrue(sdResp.GetBodyString().Contains("61"));

            TlsHttpResponse stResp = BouncyCastleTlsHttpClient.GetAsync(
                "https://open.spotify.com/api/server-time",
                webHeaders, CancellationToken.None, 10000).GetAwaiter().GetResult();
            Assert.AreEqual(200, stResp.StatusCode);

            // 2. clienttoken.spotify.com (the host that previously dropped TCP without close_notify)
            byte[] ctBody = System.Text.Encoding.UTF8.GetBytes(
                "{\"client_data\":{\"client_version\":\"1.2.62.476.g2ad6e7f3\",\"client_id\":\"d8a5ed958d274c2e8ee717e6a4b0971d\",\"js_sdk_data\":{\"device_brand\":\"Apple\",\"device_model\":\"unknown\",\"os\":\"macos\",\"os_version\":\"10.15.7\",\"device_id\":\"4fd0c748-b282-4927-9658-6d51a24e58b7\",\"device_type\":\"computer\"}}}");
            TlsHttpResponse ctResp = BouncyCastleTlsHttpClient.PostAsync(
                "https://clienttoken.spotify.com/v1/clienttoken",
                new Dictionary<string, string> { { "Accept", "application/json" } },
                ctBody, "application/json", CancellationToken.None, 10000).GetAwaiter().GetResult();
            Assert.AreEqual(200, ctResp.StatusCode);
            Assert.IsTrue(ctResp.GetBodyString().Contains("granted_token"));

            // 3. api-partner.spotify.com searchTracks
            string varsJson = "{\"searchTerm\":\"Are You Lonely Steve Aoki\",\"offset\":0,\"limit\":5,\"numberOfTopResults\":5,\"includeAudiobooks\":false,\"includePreReleases\":false}";
            string extJson = "{\"persistedQuery\":{\"version\":1,\"sha256Hash\":\"bc1ca2fcd0ba1013a0fc88e6cc4f190af501851e3dafd3e1ef85840297694428\"}}";
            string searchUrl = "https://api-partner.spotify.com/pathfinder/v1/query?operationName=searchTracks&variables="
                + Uri.EscapeDataString(varsJson) + "&extensions=" + Uri.EscapeDataString(extJson);

            // Parse guest token + granted client token quickly without adding Newtonsoft to Tests
            string stText = stResp.GetBodyString();
            int stIdx = stText.IndexOf(":");
            long stSec = long.Parse(stText.Substring(stIdx + 1).Trim(' ', '}', '\r', '\n'));
            string otp = SpotifyTotpGenerator.GenerateAtServerSeconds(SpotifyTotpGenerator.DefaultCipherBytes, stSec);
            // Parse latest ver 61 cipher bytes cleanly from secretDict text or just extract granted_token & accessToken via simple substring
            string ctText = ctResp.GetBodyString();
            int ctTokStart = ctText.IndexOf("\"token\":\"") + 9;
            int ctTokEnd = ctText.IndexOf("\"", ctTokStart);
            string clientToken = ctText.Substring(ctTokStart, ctTokEnd - ctTokStart);

            // Extract accessToken using /api/token with latest version from secretDict
            string sdText = sdResp.GetBodyString();
            int lastBrace = sdText.LastIndexOf(']');
            int prevBracket = sdText.LastIndexOf('[', lastBrace);
            int keyEndQuote = sdText.LastIndexOf('"', prevBracket);
            int keyStartQuote = sdText.LastIndexOf('"', keyEndQuote - 1);
            int latestVer = int.Parse(sdText.Substring(keyStartQuote + 1, keyEndQuote - keyStartQuote - 1));
            string[] numStrs = sdText.Substring(prevBracket + 1, lastBrace - prevBracket - 1).Split(',');
            var cipherList = new int[numStrs.Length];
            for (int i = 0; i < numStrs.Length; i++) cipherList[i] = int.Parse(numStrs[i].Trim());
            string liveOtp = SpotifyTotpGenerator.GenerateAtServerSeconds(cipherList, stSec);

            TlsHttpResponse tokResp = BouncyCastleTlsHttpClient.GetAsync(
                "https://open.spotify.com/api/token?reason=init&productType=mobile-web-player&totp=" + liveOtp + "&totpServer=" + liveOtp + "&totpVer=" + latestVer,
                webHeaders, CancellationToken.None, 10000).GetAwaiter().GetResult();
            Assert.AreEqual(200, tokResp.StatusCode);
            string tokText = tokResp.GetBodyString();
            int accStart = tokText.IndexOf("\"accessToken\":\"") + 15;
            int accEnd = tokText.IndexOf("\"", accStart);
            string accessToken = tokText.Substring(accStart, accEnd - accStart);

            TlsHttpResponse sResp = BouncyCastleTlsHttpClient.GetAsync(
                searchUrl,
                new Dictionary<string, string>
                {
                    { "Authorization", "Bearer " + accessToken },
                    { "Client-Token", clientToken },
                    { "Accept", "application/json" }
                },
                CancellationToken.None, 10000).GetAwaiter().GetResult();
            Assert.AreEqual(200, sResp.StatusCode, "searchTracks body=" + sResp.GetBodyString() + " | url=" + searchUrl);
            Assert.IsTrue(sResp.GetBodyString().Contains("Are You Lonely"));

            // 4. spclient.wg.spotify.com/canvaz-cache/v0/canvases (protobuf)
            byte[] pbReq = SpotifyCanvasProto.EncodeCanvasRequest("0VjIjW4GlUZAMYd2vXMi3b");
            TlsHttpResponse cvResp = BouncyCastleTlsHttpClient.PostAsync(
                "https://spclient.wg.spotify.com/canvaz-cache/v0/canvases",
                new Dictionary<string, string>
                {
                    { "Authorization", "Bearer " + accessToken },
                    { "Client-Token", clientToken },
                    { "Accept", "application/protobuf" }
                },
                pbReq, "application/protobuf", CancellationToken.None, 10000).GetAwaiter().GetResult();
            Assert.AreEqual(200, cvResp.StatusCode);
            List<SpotifyCanvasItem> items = SpotifyCanvasProto.DecodeCanvasResponse(cvResp.Body);
            Assert.IsNotNull(items);
        }

        [TestMethod]
        public void TrackMatcher_BuildsSimpMusicQuery_AndRejectsWrongVersionOrDuration()
        {
            string query = SpotifyTrackMatcher.BuildSearchQuery("MONTAGEM BAILÃO (feat. Mc Jhey)", "Repsaj, MXZI, ATLXS");
            Assert.AreEqual("MONTAGEM BAILÃO Mc Jhey Repsaj", query);

            var artists = SpotifyTrackMatcher.SplitArtists("Repsaj, MXZI, ATLXS");
            var candidates = new List<SpotifyTrackCandidate>
            {
                new SpotifyTrackCandidate
                {
                    Id = "slowed_cut",
                    Name = "MONTAGEM BAILÃO (Slowed)",
                    Artists = new[] { "Repsaj", "MXZI", "ATLXS" },
                    DurationMs = 95000
                },
                new SpotifyTrackCandidate
                {
                    Id = "wrong_length",
                    Name = "MONTAGEM BAILÃO",
                    Artists = new[] { "Repsaj", "MXZI", "ATLXS" },
                    DurationMs = 110000
                },
                new SpotifyTrackCandidate
                {
                    Id = "exact_match",
                    Name = "MONTAGEM BAILÃO",
                    Artists = new[] { "Repsaj", "MXZI", "ATLXS" },
                    DurationMs = 95000
                }
            };

            string best = SpotifyTrackMatcher.PickBestMatch(candidates, "MONTAGEM BAILÃO (feat. Mc Jhey)", artists, 95500);
            Assert.AreEqual("exact_match", best);

            // When YouTube track duration is missing (0 ms), PickBestMatch still rejects Sped Up / Slowed
            // and selects the normal track even if Sped Up appears first in Spotify search results.
            var realOrder = new List<SpotifyTrackCandidate>
            {
                new SpotifyTrackCandidate
                {
                    Id = "2slPrx2NgsjkkhNwEMmhDq",
                    Name = "MONTAGEM BAILÃO - Sped Up",
                    Artists = new[] { "Repsaj", "MXZI", "ATLXS", "Mc Jhey" },
                    DurationMs = 97933
                },
                new SpotifyTrackCandidate
                {
                    Id = "1RnPdd7EKKhKN3E4o4DRsh",
                    Name = "MONTAGEM BAILÃO",
                    Artists = new[] { "Repsaj", "MXZI", "ATLXS", "Mc Jhey" },
                    DurationMs = 103727
                },
                new SpotifyTrackCandidate
                {
                    Id = "78sepVck6zdrdCYyIY4M1p",
                    Name = "MONTAGEM BAILÃO - Slowed",
                    Artists = new[] { "Repsaj", "MXZI", "ATLXS", "Mc Jhey" },
                    DurationMs = 116575
                }
            };
            Assert.AreEqual("1RnPdd7EKKhKN3E4o4DRsh", SpotifyTrackMatcher.PickBestMatch(realOrder, "MONTAGEM BAILÃO (feat. Mc Jhey)", artists, 0L));
            Assert.AreEqual("1RnPdd7EKKhKN3E4o4DRsh", SpotifyTrackMatcher.PickBestMatch(realOrder, "MONTAGEM BAILÃO (feat. Mc Jhey)", artists, 104000L));
        }

        [TestMethod]
        public void TrackMatcher_HandlesLocalizedYouTubeTitlesAndChannels()
        {
            // Vietnamese YouTube Music localized featuring & connectors: "(cùng với ...)", " và ", "- Chủ đề"
            IList<string> viArtists = SpotifyTrackMatcher.SplitArtists("The Kid LAROI và Justin Bieber");
            Assert.AreEqual(2, viArtists.Count);
            Assert.AreEqual("The Kid LAROI", viArtists[0]);
            Assert.AreEqual("Justin Bieber", viArtists[1]);

            IList<string> topicArtists = SpotifyTrackMatcher.SplitArtists("Vicetone - Chủ đề");
            Assert.AreEqual(1, topicArtists.Count);
            Assert.AreEqual("Vicetone", topicArtists[0]);

            Assert.AreEqual("Stay Justin Bieber The Kid LAROI",
                SpotifyTrackMatcher.BuildSearchQuery("Stay (cùng với Justin Bieber)", "The Kid LAROI và Justin Bieber"));
            Assert.AreEqual("Shape of You Ed Sheeran",
                SpotifyTrackMatcher.BuildSearchQuery("Shape of You (Video âm nhạc chính thức)", "Ed Sheeran - Chủ đề"));
            Assert.AreEqual("Nevada Vicetone",
                SpotifyTrackMatcher.BuildSearchQuery("Nevada [Lời bài hát]", "Vicetone"));
            Assert.AreEqual("Canzone Artista",
                SpotifyTrackMatcher.BuildSearchQuery("Canzone (con testo) [Video Ufficiale]", "Artista - Argomento"));

            var stayCandidates = new List<SpotifyTrackCandidate>
            {
                new SpotifyTrackCandidate
                {
                    Id = "stay_id",
                    Name = "STAY (with Justin Bieber)",
                    Artists = new[] { "The Kid LAROI", "Justin Bieber" },
                    DurationMs = 141806
                }
            };
            Assert.AreEqual("stay_id", SpotifyTrackMatcher.PickBestMatch(stayCandidates, "Stay (cùng với Justin Bieber)", viArtists, 142000));
            Assert.AreEqual("stay_id", SpotifyTrackMatcher.PickBestMatch(stayCandidates, "Stay (với Justin Bieber) [Video chính thức]", viArtists, 142000));
            Assert.AreEqual("stay_id", SpotifyTrackMatcher.PickBestMatch(stayCandidates, "Stay (con Justin Bieber) (Video Ufficiale)", SpotifyTrackMatcher.SplitArtists("The Kid LAROI - Argomento"), 142000));

            // Localized version words (Acoustic / Live / Instrumental) still require matching versions
            var acousticCandidates = new List<SpotifyTrackCandidate>
            {
                new SpotifyTrackCandidate
                {
                    Id = "orig_id",
                    Name = "Nevada",
                    Artists = new[] { "Vicetone", "Cozi Zuehlsdorff" },
                    DurationMs = 200000
                },
                new SpotifyTrackCandidate
                {
                    Id = "acoustic_id",
                    Name = "Nevada - Acoustic",
                    Artists = new[] { "Vicetone", "Cozi Zuehlsdorff" },
                    DurationMs = 195000
                }
            };
            Assert.AreEqual("acoustic_id", SpotifyTrackMatcher.PickBestMatch(acousticCandidates, "Nevada (Phiên bản Acoustic)", topicArtists, 195000));
            Assert.AreEqual("orig_id", SpotifyTrackMatcher.PickBestMatch(acousticCandidates, "Nevada (Video âm nhạc chính thức)", topicArtists, 200000));

            // Genuine titles containing "với" / "with" / "lời" / "bài hát" outside brackets must NOT be stripped
            var viTitleCandidates = new List<SpotifyTrackCandidate>
            {
                new SpotifyTrackCandidate
                {
                    Id = "real_vi",
                    Name = "Chơi Với Lửa",
                    Artists = new[] { "Ca Sĩ" },
                    DurationMs = 210000
                },
                new SpotifyTrackCandidate
                {
                    Id = "other_vi",
                    Name = "Chơi Lửa",
                    Artists = new[] { "Ca Sĩ" },
                    DurationMs = 210000
                }
            };
            Assert.AreEqual("real_vi", SpotifyTrackMatcher.PickBestMatch(viTitleCandidates, "Chơi Với Lửa", new[] { "Ca Sĩ" }, 210000));

            var lyricsTitleCandidates = new List<SpotifyTrackCandidate>
            {
                new SpotifyTrackCandidate
                {
                    Id = "real_song_title",
                    Name = "Lời Bài Hát Cho Em",
                    Artists = new[] { "Ca Sĩ" },
                    DurationMs = 210000
                },
                new SpotifyTrackCandidate
                {
                    Id = "other_song_title",
                    Name = "Cho Em",
                    Artists = new[] { "Ca Sĩ" },
                    DurationMs = 210000
                }
            };
            Assert.AreEqual("real_song_title", SpotifyTrackMatcher.PickBestMatch(lyricsTitleCandidates, "Lời Bài Hát Cho Em", new[] { "Ca Sĩ" }, 210000));
            Assert.IsNull(SpotifyTrackMatcher.PickBestMatch(
                new[] { lyricsTitleCandidates[1] }, "Lời Bài Hát Cho Em", new[] { "Ca Sĩ" }, 210000));
        }

        private static void AddProtoString(List<byte> target, int field, string val)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(val);
            AddProtoLengthDelimited(target, field, bytes);
        }

        private static void AddProtoLengthDelimited(List<byte> target, int field, byte[] payload)
        {
            AddVarint(target, (ulong)((field << 3) | 2));
            AddVarint(target, (ulong)payload.Length);
            target.AddRange(payload);
        }

        private static void AddVarint(List<byte> target, ulong v)
        {
            while (v >= 0x80UL)
            {
                target.Add((byte)((v & 0x7FUL) | 0x80UL));
                v >>= 7;
            }
            target.Add((byte)(v & 0x7FUL));
        }
    }
}
