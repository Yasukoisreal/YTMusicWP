using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace YTMusicWP.Services
{
    public enum CommentSpanKind
    {
        Text = 0,
        Timestamp = 1,
        Url = 2
    }

    public sealed class CommentTextSpan
    {
        public CommentSpanKind Kind { get; set; }
        public string Text { get; set; }
    }

    /// <summary>
    /// Tokenizes YouTube comment bodies into plain text, seekable timestamps (m:ss / h:mm:ss),
    /// and clickable http/https URLs — matching SimpMusic's DescriptionView rules.
    /// </summary>
    public static class CommentTextTokenizer
    {
        private static readonly Regex UrlRegex = new Regex(
            @"https?://(?:[^\s()]|\([^\s()]*\))+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex TimestampRegex = new Regex(
            @"(?<!\d)(\d+):([0-5]\d)(?::([0-5]\d))?(?!\d)",
            RegexOptions.CultureInvariant);

        private static readonly Regex CombinedRegex = new Regex(
            @"(https?://(?:[^\s()]|\([^\s()]*\))+)|((?<!\d)\d+:[0-5]\d(?::[0-5]\d)?(?!\d))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<CommentTextSpan> Tokenize(string text)
        {
            var result = new List<CommentTextSpan>();
            if (string.IsNullOrEmpty(text)) return result;

            int currentIndex = 0;
            var matches = CombinedRegex.Matches(text);
            for (int i = 0; i < matches.Count; i++)
            {
                var m = matches[i];
                if (m.Index > currentIndex)
                {
                    result.Add(new CommentTextSpan
                    {
                        Kind = CommentSpanKind.Text,
                        Text = text.Substring(currentIndex, m.Index - currentIndex)
                    });
                }

                string val = m.Value;
                if (m.Groups[1].Success || UrlRegex.IsMatch(val))
                {
                    result.Add(new CommentTextSpan { Kind = CommentSpanKind.Url, Text = val });
                }
                else if (m.Groups[2].Success || TimestampRegex.IsMatch(val))
                {
                    result.Add(new CommentTextSpan { Kind = CommentSpanKind.Timestamp, Text = val });
                }
                else
                {
                    result.Add(new CommentTextSpan { Kind = CommentSpanKind.Text, Text = val });
                }

                currentIndex = m.Index + m.Length;
            }

            if (currentIndex < text.Length)
            {
                result.Add(new CommentTextSpan
                {
                    Kind = CommentSpanKind.Text,
                    Text = text.Substring(currentIndex)
                });
            }

            return result;
        }

        public static bool NeedsExpandToggle(string text, int maxLines = 4, int approxCharsPerLine = 38)
        {
            if (string.IsNullOrEmpty(text)) return false;

            int lineCount = 1;
            int lineChars = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r') continue;
                if (c == '\n')
                {
                    lineCount++;
                    lineChars = 0;
                    if (lineCount > maxLines) return true;
                }
                else
                {
                    lineChars++;
                    if (lineChars > approxCharsPerLine)
                    {
                        lineCount++;
                        lineChars = 1;
                        if (lineCount > maxLines) return true;
                    }
                }
            }
            return false;
        }
    }
}
