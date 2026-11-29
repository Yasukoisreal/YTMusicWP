using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class CommentTextTokenizerTests
    {
        [TestMethod]
        public void Tokenize_EmptyOrNull_ReturnsEmpty()
        {
            Assert.AreEqual(0, CommentTextTokenizer.Tokenize(null).Count);
            Assert.AreEqual(0, CommentTextTokenizer.Tokenize("").Count);
        }

        [TestMethod]
        public void Tokenize_TimestampsAndUrls_SplitsInOrder()
        {
            var spans = CommentTextTokenizer.Tokenize(
                "Best drop at 1:23 and outro 1:02:05! See https://youtu.be/abc?t=83_(test) thanks");

            Assert.AreEqual(7, spans.Count);
            Assert.AreEqual(CommentSpanKind.Text, spans[0].Kind);
            Assert.AreEqual("Best drop at ", spans[0].Text);

            Assert.AreEqual(CommentSpanKind.Timestamp, spans[1].Kind);
            Assert.AreEqual("1:23", spans[1].Text);

            Assert.AreEqual(CommentSpanKind.Text, spans[2].Kind);
            Assert.AreEqual(" and outro ", spans[2].Text);

            Assert.AreEqual(CommentSpanKind.Timestamp, spans[3].Kind);
            Assert.AreEqual("1:02:05", spans[3].Text);

            Assert.AreEqual(CommentSpanKind.Text, spans[4].Kind);
            Assert.AreEqual("! See ", spans[4].Text);

            Assert.AreEqual(CommentSpanKind.Url, spans[5].Kind);
            Assert.AreEqual("https://youtu.be/abc?t=83_(test)", spans[5].Text);

            Assert.AreEqual(CommentSpanKind.Text, spans[6].Kind);
            Assert.AreEqual(" thanks", spans[6].Text);
        }

        [TestMethod]
        public void Tokenize_InvalidSeconds_TreatedAsPlainText()
        {
            var spans = CommentTextTokenizer.Tokenize("Ratio 1:65 or 9:99");
            Assert.AreEqual(1, spans.Count);
            Assert.AreEqual(CommentSpanKind.Text, spans[0].Kind);
        }

        [TestMethod]
        public void NeedsExpandToggle_ShortVsLongComments()
        {
            Assert.IsFalse(CommentTextTokenizer.NeedsExpandToggle("Line 1\nLine 2\nLine 3\nLine 4"));
            Assert.IsTrue(CommentTextTokenizer.NeedsExpandToggle("Line 1\nLine 2\nLine 3\nLine 4\nLine 5"));
            Assert.IsTrue(CommentTextTokenizer.NeedsExpandToggle(new string('a', 180)));
        }
    }
}
