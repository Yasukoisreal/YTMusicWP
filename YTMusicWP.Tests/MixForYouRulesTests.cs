using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class MixForYouRulesTests
    {
        [TestMethod]
        public void IsVideoRadioPlaylistId_SeparatesMixPlaylistsFromVideoRadios()
        {
            // Dynamic video/playlist radios -> true (/next)
            Assert.IsTrue(MixForYouRules.IsVideoRadioPlaylistId("RDAMVMdQw4w9WgXcQ"));
            Assert.IsTrue(MixForYouRules.IsVideoRadioPlaylistId("VLRDAMVMdQw4w9WgXcQ"));
            Assert.IsTrue(MixForYouRules.IsVideoRadioPlaylistId("RDAMPLPL12345"));
            Assert.IsTrue(MixForYouRules.IsVideoRadioPlaylistId("RDdQw4w9WgXcQ"));
            Assert.IsTrue(MixForYouRules.IsVideoRadioPlaylistId("VLRDdQw4w9WgXcQ"));

            // Curated/personal mixes -> false (/browse)
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("RDTMAK5uy_kset8DisdE7LSD4TNjEVvrKRTmG7a56sY"));
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("VLRDTMAK5uy_kset8DisdE7LSD4TNjEVvrKRTmG7a56sY"));
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("RDCLAK5uy_mXSZ6uWtp8W7PC7QnwF2cY9RyD8zNd7DY"));
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("VLRDCLAK5uy_mXSZ6uWtp8W7PC7QnwF2cY9RyD8zNd7DY"));
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("RDATg1234567890"));
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("LM"));
            Assert.IsFalse(MixForYouRules.IsVideoRadioPlaylistId("VLLM"));
        }

        [TestMethod]
        public void ComputeGridMetrics_ProducesThreeEqualColumnsWithPositiveCover()
        {
            var metrics = MixForYouRules.ComputeGridMetrics(360.0);
            Assert.AreEqual(114.0, metrics.CellWidth, 0.01);
            Assert.AreEqual(102.0, metrics.CoverSize, 0.01);
            Assert.IsTrue(metrics.CellWidth * 3.0 <= 360.0 - 16.0);
            Assert.IsTrue(metrics.CellHeight > metrics.CoverSize);
        }

        [TestMethod]
        public void ComputeAmbientGlowRgb_FavorsVibrantPixelsAndAttenuatesBrightness()
        {
            // 2 pixels: one dark gray, one bright cyan-blue
            byte[] bgra = new byte[]
            {
                40, 40, 40, 255,     // BGRA dark gray
                240, 180, 30, 255    // BGRA rich cyan-blue (R=30, G=180, B=240)
            };

            var glow = MixForYouRules.ComputeAmbientGlowRgb(bgra, 2, 1);
            Assert.IsTrue(glow.B > glow.R);
            Assert.IsTrue(glow.B <= 105);
            Assert.IsTrue(glow.G >= 12);
        }
    }
}
