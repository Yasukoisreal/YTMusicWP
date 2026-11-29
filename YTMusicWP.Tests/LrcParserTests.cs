using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class LrcParserTests
    {
        [TestMethod]
        public void TryParseLrcTime_StandardTwoDigitMilliseconds_ParsesCorrectly()
        {
            TimeSpan result;
            bool success = LrcParser.TryParseLrcTime("01:23.45", out result);

            Assert.IsTrue(success);
            Assert.AreEqual(0, result.Hours);
            Assert.AreEqual(1, result.Minutes);
            Assert.AreEqual(23, result.Seconds);
            Assert.AreEqual(450, result.Milliseconds);
        }

        [TestMethod]
        public void TryParseLrcTime_ThreeDigitMilliseconds_ParsesCorrectly()
        {
            TimeSpan result;
            bool success = LrcParser.TryParseLrcTime("02:15.890", out result);

            Assert.IsTrue(success);
            Assert.AreEqual(2, result.Minutes);
            Assert.AreEqual(15, result.Seconds);
            Assert.AreEqual(890, result.Milliseconds);
        }

        [TestMethod]
        public void TryParseLrcTime_NoMilliseconds_ParsesSecondsAccurately()
        {
            TimeSpan result;
            bool success = LrcParser.TryParseLrcTime("00:45", out result);

            Assert.IsTrue(success);
            Assert.AreEqual(0, result.Minutes);
            Assert.AreEqual(45, result.Seconds);
            Assert.AreEqual(0, result.Milliseconds);
        }

        [TestMethod]
        public void TryParseLrcTime_SurroundingWhitespace_TrimsAndParses()
        {
            TimeSpan result;
            bool success = LrcParser.TryParseLrcTime("  03:10.50  ", out result);

            Assert.IsTrue(success);
            Assert.AreEqual(3, result.Minutes);
            Assert.AreEqual(10, result.Seconds);
            Assert.AreEqual(500, result.Milliseconds);
        }

        [TestMethod]
        public void TryParseLrcTime_InvalidInputs_ReturnsFalseSafely()
        {
            TimeSpan result;
            Assert.IsFalse(LrcParser.TryParseLrcTime(null, out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime("", out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime("   ", out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime("invalid", out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime(":30", out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime("01:", out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime("aa:bb", out result));
            Assert.IsFalse(LrcParser.TryParseLrcTime("01.2:30", out result));
        }

        [TestMethod]
        public void ParseLrcTime_ValidInput_ReturnsTimeSpan()
        {
            TimeSpan result = LrcParser.ParseLrcTime("01:10.00");
            Assert.AreEqual(TimeSpan.FromSeconds(70), result);
        }

        [TestMethod]
        public void TryParseEnhancedWords_ValidEnhancedLrc_ParsesWordsAndTimestamps()
        {
            string raw = "<00:10.00> Never <00:10.50> gonna <00:11.00> give <00:11.50> you <00:12.00> up";
            string plainText;
            System.Collections.Generic.List<YTMusicWP.LyricWord> words;

            bool ok = LrcParser.TryParseEnhancedWords(raw, TimeSpan.FromSeconds(10), out plainText, out words);

            Assert.IsTrue(ok);
            Assert.IsNotNull(words);
            Assert.AreEqual(5, words.Count);
            Assert.AreEqual("Never gonna give you up", plainText);

            Assert.AreEqual("Never ", words[0].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(10.0), words[0].StartTime);
            Assert.AreEqual(TimeSpan.FromSeconds(10.5), words[0].EndTime);

            Assert.AreEqual("gonna ", words[1].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(10.5), words[1].StartTime);
            Assert.AreEqual(TimeSpan.FromSeconds(11.0), words[1].EndTime);

            Assert.AreEqual("up", words[4].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(12.0), words[4].StartTime);
            Assert.AreEqual(TimeSpan.FromSeconds(12.5), words[4].EndTime);
        }

        [TestMethod]
        public void TryParseEnhancedWords_PlainLineWithoutTags_ReturnsFalse()
        {
            string raw = "Just a normal lyric line without word sync";
            string plainText;
            System.Collections.Generic.List<YTMusicWP.LyricWord> words;

            bool ok = LrcParser.TryParseEnhancedWords(raw, TimeSpan.FromSeconds(5), out plainText, out words);

            Assert.IsFalse(ok);
            Assert.IsNull(words);
            Assert.AreEqual(raw, plainText);
        }

        [TestMethod]
        public void TryParseEnhancedWords_InvalidOrEmpty_ReturnsFalseSafely()
        {
            string plainText;
            System.Collections.Generic.List<YTMusicWP.LyricWord> words;

            Assert.IsFalse(LrcParser.TryParseEnhancedWords(null, TimeSpan.Zero, out plainText, out words));
            Assert.IsFalse(LrcParser.TryParseEnhancedWords("", TimeSpan.Zero, out plainText, out words));
            Assert.IsFalse(LrcParser.TryParseEnhancedWords("   ", TimeSpan.Zero, out plainText, out words));
            Assert.IsFalse(LrcParser.TryParseEnhancedWords("<invalid> word", TimeSpan.Zero, out plainText, out words));
        }

        [TestMethod]
        public void TryParseEnhancedWords_InterludeDots_ParsesCorrectly()
        {
            string raw = "<00:05.00>•   <00:07.00>•   <00:09.00>•";
            string plainText;
            System.Collections.Generic.List<YTMusicWP.LyricWord> words;

            bool ok = LrcParser.TryParseEnhancedWords(raw, TimeSpan.FromSeconds(5), out plainText, out words);

            Assert.IsTrue(ok);
            Assert.AreEqual(3, words.Count);
            Assert.AreEqual("•   •   •", plainText);
            Assert.AreEqual(TimeSpan.FromSeconds(5), words[0].StartTime);
            Assert.AreEqual(TimeSpan.FromSeconds(7), words[0].EndTime);
            Assert.AreEqual(TimeSpan.FromSeconds(7), words[1].StartTime);
            Assert.AreEqual(TimeSpan.FromSeconds(9), words[1].EndTime);
            Assert.AreEqual(TimeSpan.FromSeconds(9), words[2].StartTime);
        }

        [TestMethod]
        public void TryParseEnhancedWords_LeadingWordBeforeFirstTag_PreservesPrefixAtLineStartTime()
        {
            string raw = "Hello <00:10.50>world";
            string plainText;
            System.Collections.Generic.List<YTMusicWP.LyricWord> words;

            bool ok = LrcParser.TryParseEnhancedWords(raw, TimeSpan.FromSeconds(10), out plainText, out words);

            Assert.IsTrue(ok);
            Assert.IsNotNull(words);
            Assert.AreEqual(2, words.Count);
            Assert.AreEqual("Hello world", plainText);
            Assert.AreEqual("Hello ", words[0].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(10), words[0].StartTime);
            Assert.AreEqual(TimeSpan.FromSeconds(10.5), words[0].EndTime);
            Assert.AreEqual("world", words[1].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(10.5), words[1].StartTime);
        }

        [TestMethod]
        public void TryParseLyricsfile_WordSyncedYaml_ParsesLinesAndWords()
        {
            string yaml =
                "version: \"1.0\"\n" +
                "metadata:\n" +
                "  title: \"Test Song\"\n" +
                "  artist: \"Test Artist\"\n" +
                "  instrumental: false\n" +
                "lines:\n" +
                "  - text: \"Hello world\"\n" +
                "    start_ms: 1000\n" +
                "    end_ms: 2500\n" +
                "    words:\n" +
                "      - text: \"Hello \"\n" +
                "        start_ms: 1000\n" +
                "        end_ms: 1700\n" +
                "      - text: \"world\"\n" +
                "        start_ms: 1700\n" +
                "        end_ms: 2500\n";

            System.Collections.Generic.List<ParsedLrcLine> lines;
            string plain;
            bool hasWordSync;

            bool ok = LrcParser.TryParseLyricsfile(yaml, out lines, out plain, out hasWordSync);

            Assert.IsTrue(ok);
            Assert.IsTrue(hasWordSync);
            Assert.IsNotNull(lines);
            Assert.AreEqual(1, lines.Count);
            Assert.AreEqual("Hello world", lines[0].Text);
            Assert.AreEqual(2, lines[0].Words.Count);
            Assert.AreEqual("Hello ", lines[0].Words[0].Text);
            Assert.AreEqual(TimeSpan.FromMilliseconds(1700), lines[0].Words[0].EndTime);
        }

        [TestMethod]
        public void TryParseLyricsfile_InstrumentalTrue_ReturnsFalse()
        {
            string yaml = "version: \"1.0\"\nmetadata:\n  instrumental: true\nlines:\n  - text: \"No\"\n    start_ms: 0\n";
            System.Collections.Generic.List<ParsedLrcLine> lines;
            string plain;
            bool hasWordSync;

            bool ok = LrcParser.TryParseLyricsfile(yaml, out lines, out plain, out hasWordSync);

            Assert.IsFalse(ok);
            Assert.IsNull(lines);
        }

        [TestMethod]
        public void ParseSyncedLrc_BlankBreakLineInPlainLrc_BecomesInterludeDots()
        {
            string lrc =
                "[00:02.00] thần tiên\n" +
                "[00:05.50] \n" +
                "[00:19.50] Cảm ơn từng khoảnh khắc bên em\n" +
                "[99:99.99] Lyrics provided by LRCLIB";

            var lines = LrcParser.ParseSyncedLrc(lrc);

            Assert.AreEqual(4, lines.Count);
            Assert.AreEqual("thần tiên", lines[0].Text);
            Assert.IsFalse(lines[0].IsInterlude);

            Assert.IsTrue(lines[1].IsInterlude);
            Assert.AreEqual("• • •", lines[1].Text);
            Assert.AreEqual(TimeSpan.FromSeconds(5.5), lines[1].Time);
            Assert.AreEqual(TimeSpan.FromSeconds(19.5), lines[1].EndTime);
            Assert.AreEqual(3, lines[1].Words.Count);

            Assert.AreEqual("Cảm ơn từng khoảnh khắc bên em", lines[2].Text);
            Assert.AreEqual("Lyrics provided by LRCLIB", lines[3].Text);
        }

        [TestMethod]
        public void ParseSyncedLrc_TrailingAndDuplicateBlankBreaks_DroppedOrCollapsedWithoutCreditInterlude()
        {
            string lrc =
                "[00:01.00] \n" +
                "[00:12.00] Intro xong\n" +
                "[00:15.00] \n" +
                "[00:16.00]   \n" +
                "[00:25.00] Tiếp tục\n" +
                "[00:28.00] \n" +
                "[99:99.99] Lyrics provided by KuGou";

            var lines = LrcParser.ParseSyncedLrc(lrc);

            Assert.AreEqual(5, lines.Count);
            Assert.IsTrue(lines[0].IsInterlude);
            Assert.AreEqual(TimeSpan.FromSeconds(1), lines[0].Time);
            Assert.AreEqual(TimeSpan.FromSeconds(12), lines[0].EndTime);

            Assert.AreEqual("Intro xong", lines[1].Text);

            Assert.IsTrue(lines[2].IsInterlude);
            Assert.AreEqual(TimeSpan.FromSeconds(15), lines[2].Time);
            Assert.AreEqual(TimeSpan.FromSeconds(25), lines[2].EndTime);

            Assert.AreEqual("Tiếp tục", lines[3].Text);
            Assert.AreEqual("Lyrics provided by KuGou", lines[4].Text);
        }

        [TestMethod]
        public void ParseSyncedLrc_PlainLrcLongGapWithoutBlankLine_InjectsInterludeSafely()
        {
            string lrc =
                "[00:10.00] Line one\n" +
                "[00:15.50] Normal pace line two\n" +
                "[00:32.00] After instrumental break";

            var lines = LrcParser.ParseSyncedLrc(lrc);

            Assert.AreEqual(5, lines.Count);
            Assert.IsTrue(lines[0].IsInterlude); // >= 5s intro
            Assert.AreEqual("Line one", lines[1].Text);
            Assert.AreEqual("Normal pace line two", lines[2].Text); // 5.5s gap does NOT falsely trigger dots
            Assert.IsTrue(lines[3].IsInterlude); // 16.5s break triggers dots
            Assert.AreEqual("After instrumental break", lines[4].Text);
        }
    }
}
