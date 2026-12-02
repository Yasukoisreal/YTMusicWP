using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class AppUpdateRulesTests
    {
        [TestMethod]
        public void FormatAppVersion_OmitsZeroRevision()
        {
            Assert.AreEqual("2.4.0", AppUpdateRules.FormatAppVersion(2, 4, 0, 0));
            Assert.AreEqual("2.4.0.1", AppUpdateRules.FormatAppVersion(2, 4, 0, 1));
        }

        [TestMethod]
        public void CompareVersions_ComparesNumericSegments()
        {
            Assert.IsTrue(AppUpdateRules.CompareVersions("2.9.0", "2.10.0") < 0);
            Assert.AreEqual(0, AppUpdateRules.CompareVersions("2.4.0.0", "v2.4.0"));
            Assert.IsTrue(AppUpdateRules.CompareVersions("2.5.0-dev", "2.4.0") > 0);
        }

        [TestMethod]
        public void IsNewerRelease_MatchesSimpMusicRules()
        {
            Assert.IsFalse(AppUpdateRules.IsNewerRelease("2.4.0", "v2.4.0"));
            Assert.IsFalse(AppUpdateRules.IsNewerRelease("2.4.0.0", "v2.4.0"));
            Assert.IsFalse(AppUpdateRules.IsNewerRelease("2.5.0-dev", "v2.4.0"));
            Assert.IsFalse(AppUpdateRules.IsNewerRelease("2.5.0", "v2.4.9"));

            Assert.IsTrue(AppUpdateRules.IsNewerRelease("2.4.0", "v2.4.1"));
            Assert.IsTrue(AppUpdateRules.IsNewerRelease("2.4.0", "v2.10.0"));
            Assert.IsTrue(AppUpdateRules.IsNewerRelease("2.4.0", "v2.4.0-hf"));
            Assert.IsTrue(AppUpdateRules.IsNewerRelease("2.4.0-beta1", "v2.4.0"));
        }

        [TestMethod]
        public void FormatTimestampAndReleaseNotes_ProduceReadableText()
        {
            Assert.AreEqual(string.Empty, AppUpdateRules.FormatTimestampMs(0L));
            string formatted = AppUpdateRules.FormatTimestampMs(1700000000000L);
            Assert.IsFalse(string.IsNullOrEmpty(formatted));
            Assert.IsTrue(formatted.Contains(":"));

            string notes = AppUpdateRules.CleanReleaseNotes("## What's New\r\n- **Canvas** localization\r\n* [Release](https://github.com)");
            Assert.IsTrue(notes.Contains("What's New"));
            Assert.IsTrue(notes.Contains("• Canvas localization"));
            Assert.IsTrue(notes.Contains("• Release"));
            Assert.IsFalse(notes.Contains("**"));
            Assert.IsFalse(notes.Contains("https://"));
        }
    }
}
