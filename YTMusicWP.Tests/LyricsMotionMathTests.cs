using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class LyricsMotionMathTests
    {
        [TestMethod]
        public void SpringProgress_BoundariesAndSmoothSettling()
        {
            Assert.AreEqual(0.0, LyricsMotionMath.SpringProgress(-10.0), 1e-6);
            Assert.AreEqual(0.0, LyricsMotionMath.SpringProgress(0.0), 1e-6);
            Assert.AreEqual(1.0, LyricsMotionMath.SpringProgress(LyricsMotionMath.SpringSettleMs), 1e-6);
            Assert.AreEqual(1.0, LyricsMotionMath.SpringProgress(1200.0), 1e-6);

            double prev = 0.0;
            for (double ms = 16.0; ms <= 500.0; ms += 16.0)
            {
                double cur = LyricsMotionMath.SpringProgress(ms);
                Assert.IsTrue(cur >= prev, "Spring progress should rise monotonically through t=" + ms);
                prev = cur;
            }
            Assert.IsTrue(LyricsMotionMath.SpringProgress(650.0) > 0.99);
        }

        [TestMethod]
        public void ComputeStaggerDelayMs_MatchesAmllFiftyMsDecayRule()
        {
            // SimpMusic UIExt.kt: firstOnPage = 5, targetIndex = 6
            // row 5 -> 0, row 6 -> 50, row 7 -> 100, row 8 -> 100 + 50 / 1.05
            Assert.AreEqual(0.0, LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 5), 1e-6);
            Assert.AreEqual(50.0, LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 6), 1e-6);
            Assert.AreEqual(100.0, LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 7), 1e-6);
            double expectedRow8 = 100.0 + (50.0 / 1.05);
            Assert.AreEqual(expectedRow8, LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 8), 1e-6);
        }

        [TestMethod]
        public void ComputeRowLagPx_LowerRowsNeverOvertakeUpperRows()
        {
            double scrollDelta = 120.0;
            double d1 = LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 6);
            double d2 = LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 7);
            double d3 = LyricsMotionMath.ComputeStaggerDelayMs(5, 6, 8);

            for (double ms = 0.0; ms <= 750.0; ms += 16.0)
            {
                double lag1 = LyricsMotionMath.ComputeRowLagPx(scrollDelta, ms, d1);
                double lag2 = LyricsMotionMath.ComputeRowLagPx(scrollDelta, ms, d2);
                double lag3 = LyricsMotionMath.ComputeRowLagPx(scrollDelta, ms, d3);

                // Underdamped zeta=0.9 has at most 0.15% (~0.2px) overshoot at the very tail;
                // lower rows must remain >= upper rows so adjacent lyrics never collide/overlap.
                Assert.IsTrue(lag2 >= lag1 - 0.5, "Row 7 overtook Row 6 at ms=" + ms);
                Assert.IsTrue(lag3 >= lag2 - 0.5, "Row 8 overtook Row 7 at ms=" + ms);
            }
        }

        [TestMethod]
        public void ComputeStripSlideOffsetPx_MatchesThirtyFivePercentRule()
        {
            Assert.AreEqual(0.0, LyricsMotionMath.ComputeStripSlideOffsetPx(0.0), 1e-6);
            Assert.AreEqual(0.0, LyricsMotionMath.ComputeStripSlideOffsetPx(-5.0), 1e-6);
            Assert.AreEqual(7.7, LyricsMotionMath.ComputeStripSlideOffsetPx(22.0), 1e-6);
            Assert.AreEqual(340.0, LyricsMotionMath.StripLineChangeMs, 1e-6);
            Assert.AreEqual(600.0, LyricsMotionMath.StripLastWordFallbackMs, 1e-6);
        }

        [TestMethod]
        public void ComputeStripWordSweepPx_ClampsAndInterpolatesPixelBounds()
        {
            Assert.AreEqual(26.0, LyricsMotionMath.ComputeStripWordSweepPx(26.0, 54.0, -50.0, 400.0), 1e-6);
            Assert.AreEqual(40.0, LyricsMotionMath.ComputeStripWordSweepPx(26.0, 54.0, 200.0, 400.0), 1e-6);
            Assert.AreEqual(54.0, LyricsMotionMath.ComputeStripWordSweepPx(26.0, 54.0, 900.0, 400.0), 1e-6);
            Assert.AreEqual(30.0, LyricsMotionMath.ComputeStripWordSweepPx(30.0, 30.0, 100.0, 400.0), 1e-6);
        }
    }
}
