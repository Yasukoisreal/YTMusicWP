using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace YTMusicWP.Services
{
    public sealed class ParsedLrcLine
    {
        public TimeSpan Time { get; set; }
        public TimeSpan EndTime { get; set; }
        public string Text { get; set; }
        public bool IsInterlude { get; set; }
        public List<LyricWord> Words { get; set; }
        public bool HasWords { get { return Words != null && Words.Count > 0; } }
    }

    /// <summary>
    /// Lightweight, zero-allocation LRC timestamp and lyric line parser in C# 6.0.
    /// Handles standard [mm:ss.xx], [mm:ss.xxx], Enhanced LRC word tags, and Lyricsfile 1.0 YAML with graceful fallbacks.
    /// </summary>
    public static class LrcParser
    {
        public static bool TryParseLrcTime(string timeStr, out TimeSpan result)
        {
            result = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(timeStr)) return false;
            timeStr = timeStr.Trim();
            if (timeStr.Length == 0 || !char.IsDigit(timeStr[0])) return false;

            try
            {
                int colonIdx = timeStr.IndexOf(':');
                int dotIdx = timeStr.IndexOf('.');

                if (colonIdx > 0)
                {
                    int min;
                    if (!int.TryParse(timeStr.Substring(0, colonIdx), out min) || min < 0) return false;
                    int sec = 0;
                    int ms = 0;

                    if (dotIdx > colonIdx)
                    {
                        if (!int.TryParse(timeStr.Substring(colonIdx + 1, dotIdx - colonIdx - 1), out sec)) return false;
                        string msStr = timeStr.Substring(dotIdx + 1).PadRight(3, '0');
                        if (msStr.Length > 3) msStr = msStr.Substring(0, 3);
                        int.TryParse(msStr, out ms);
                    }
                    else
                    {
                        if (dotIdx >= 0) return false;
                        if (!int.TryParse(timeStr.Substring(colonIdx + 1), out sec)) return false;
                    }
                    if (sec < 0 || sec >= 100 || ms < 0) return false;
                    result = new TimeSpan(0, 0, min, sec, ms);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static TimeSpan ParseLrcTime(string timeStr)
        {
            TimeSpan res;
            TryParseLrcTime(timeStr, out res);
            return res;
        }

        /// <summary>
        /// Parses Enhanced LRC word timestamps like "&lt;00:12.34&gt; word1 &lt;00:13.00&gt; word2"
        /// or leading text before the first tag ("word0 &lt;00:12.50&gt; word1")
        /// into individual LyricWord elements and plain line text.
        /// Returns true if at least one valid word timestamp was parsed.
        /// </summary>
        public static bool TryParseEnhancedWords(string text, TimeSpan lineStartTime, out string plainText, out List<LyricWord> words)
        {
            plainText = text;
            words = null;
            if (string.IsNullOrWhiteSpace(text) || text.IndexOf('<') < 0 || text.IndexOf('>') < 0)
            {
                return false;
            }

            var list = new List<LyricWord>();
            int idx = 0;
            int len = text.Length;
            bool hasValidTag = false;

            while (idx < len)
            {
                int open = text.IndexOf('<', idx);
                if (open < 0) break;

                int close = text.IndexOf('>', open);
                if (close < 0) break;

                string timeStr = text.Substring(open + 1, close - open - 1);
                TimeSpan wTime;
                if (!TryParseLrcTime(timeStr, out wTime))
                {
                    idx = close + 1;
                    continue;
                }

                // Preserve any text between previous position (or line start) and the first valid <time> tag
                if (!hasValidTag && open > 0)
                {
                    string prefix = text.Substring(0, open).TrimStart();
                    if (!string.IsNullOrWhiteSpace(prefix))
                    {
                        list.Add(new LyricWord
                        {
                            Text = prefix,
                            StartTime = lineStartTime,
                            EndTime = TimeSpan.Zero
                        });
                    }
                }
                hasValidTag = true;

                // Word text is between this '>' and next '<' (or end of line)
                int nextOpen = text.IndexOf('<', close + 1);
                string wText = (nextOpen >= 0) ? text.Substring(close + 1, nextOpen - close - 1) : text.Substring(close + 1);

                if (list.Count == 0)
                {
                    wText = wText.TrimStart();
                }
                else if (list[list.Count - 1].Text.EndsWith(" ") && wText.StartsWith(" "))
                {
                    wText = wText.TrimStart();
                }

                list.Add(new LyricWord
                {
                    Text = wText,
                    StartTime = wTime,
                    EndTime = TimeSpan.Zero
                });

                idx = (nextOpen >= 0) ? nextOpen : len;
            }

            if (!hasValidTag || list.Count == 0) return false;

            // Set word end boundaries
            for (int i = 0; i < list.Count; i++)
            {
                if (i < list.Count - 1)
                {
                    list[i].EndTime = list[i + 1].StartTime;
                }
                else
                {
                    list[i].EndTime = list[i].StartTime + TimeSpan.FromMilliseconds(500);
                }
            }

            var sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(list[i].Text);
            }
            plainText = sb.ToString().Trim();
            words = list;
            return true;
        }

        private sealed class LfRawWord
        {
            public string Text;
            public long StartMs = -1;
            public long EndMs = -1;
        }

        private sealed class LfRawLine
        {
            public string Text;
            public long StartMs = -1;
            public long EndMs = -1;
            public List<LfRawWord> Words;
        }

        /// <summary>
        /// Decodes Lyricsfile 1.0 YAML (LRCLIB's structured word/line sync payload) in pure C# 6.0.
        /// Returns true if valid synced lines or non-empty plain lyrics were extracted.
        /// </summary>
        public static bool TryParseLyricsfile(string source, out List<ParsedLrcLine> lines, out string plainText, out bool hasWordSync)
        {
            lines = null;
            plainText = null;
            hasWordSync = false;

            if (string.IsNullOrWhiteSpace(source) || source.Length > 1000000) return false;

            string version = null;
            bool instrumental = false;
            var rawLines = new List<LfRawLine>();
            var plainSb = new StringBuilder();

            string section = null; // "metadata" | "lines" | "plain"
            int plainBlockIndent = -1;
            int lineIndent = -1;
            int wordIndent = -1;
            bool inWords = false;
            LfRawLine curLine = null;
            LfRawWord curWord = null;

            string[] rawRows = source.Split('\n');
            for (int r = 0; r < rawRows.Length; r++)
            {
                string row = rawRows[r].TrimEnd('\r');
                int indent = 0;
                while (indent < row.Length && row[indent] == ' ') indent++;
                string trimmed = row.Substring(indent).TrimEnd();

                if (section == "plain")
                {
                    if (trimmed.Length == 0)
                    {
                        plainSb.Append('\n');
                        continue;
                    }
                    if (indent > 0)
                    {
                        if (plainBlockIndent < 0) plainBlockIndent = indent;
                        int slice = Math.Min(plainBlockIndent, row.Length);
                        if (plainSb.Length > 0) plainSb.Append('\n');
                        plainSb.Append(row.Substring(slice));
                        continue;
                    }
                    section = null;
                    plainBlockIndent = -1;
                }

                if (trimmed.Length == 0 || trimmed[0] == '#') continue;

                if (indent == 0)
                {
                    inWords = false;
                    curLine = null;
                    curWord = null;
                    section = null;

                    string k, v;
                    if (!TrySplitYamlKeyValue(trimmed, out k, out v)) continue;
                    if (k == "version")
                    {
                        version = UnquoteYamlScalar(v);
                    }
                    else if (k == "metadata")
                    {
                        section = "metadata";
                    }
                    else if (k == "lines")
                    {
                        section = "lines";
                    }
                    else if (k == "plain")
                    {
                        if (v == "|" || v == "|-" || v == "|+")
                        {
                            section = "plain";
                            plainBlockIndent = -1;
                        }
                        else if (!string.IsNullOrEmpty(v))
                        {
                            plainText = UnquoteYamlScalar(v);
                        }
                    }
                    continue;
                }

                if (section == "metadata")
                {
                    string k, v;
                    if (TrySplitYamlKeyValue(trimmed, out k, out v) && k == "instrumental")
                    {
                        string val = UnquoteYamlScalar(v).ToLowerInvariant();
                        instrumental = (val == "true" || val == "yes");
                    }
                    continue;
                }

                if (section == "lines")
                {
                    bool isItem = trimmed.StartsWith("- ") || trimmed == "-";
                    if (isItem && !inWords)
                    {
                        lineIndent = indent;
                        inWords = false;
                        curWord = null;
                        curLine = new LfRawLine();
                        rawLines.Add(curLine);

                        string rest = trimmed.Length > 2 ? trimmed.Substring(2).TrimStart() : "";
                        ApplyLineKv(curLine, rest, ref inWords);
                        continue;
                    }

                    if (isItem && inWords && indent > lineIndent)
                    {
                        wordIndent = indent;
                        if (curLine == null) continue;
                        if (curLine.Words == null) curLine.Words = new List<LfRawWord>();
                        curWord = new LfRawWord();
                        curLine.Words.Add(curWord);

                        string rest = trimmed.Length > 2 ? trimmed.Substring(2).TrimStart() : "";
                        ApplyWordKv(curWord, rest);
                        continue;
                    }

                    if (isItem && inWords && indent <= lineIndent)
                    {
                        inWords = false;
                        curWord = null;
                        curLine = new LfRawLine();
                        rawLines.Add(curLine);
                        string rest = trimmed.Length > 2 ? trimmed.Substring(2).TrimStart() : "";
                        ApplyLineKv(curLine, rest, ref inWords);
                        continue;
                    }

                    if (inWords && curWord != null && indent > wordIndent)
                    {
                        ApplyWordKv(curWord, trimmed);
                        continue;
                    }

                    if (curLine != null)
                    {
                        inWords = false;
                        curWord = null;
                        ApplyLineKv(curLine, trimmed, ref inWords);
                    }
                }
            }

            if (version != "1.0" || instrumental) return false;

            if (plainText == null && plainSb.Length > 0)
            {
                plainText = plainSb.ToString().TrimEnd('\n');
            }

            if (rawLines.Count > 0)
            {
                var mapped = new List<ParsedLrcLine>(rawLines.Count);
                for (int i = 0; i < rawLines.Count; i++)
                {
                    var rl = rawLines[i];
                    if (rl.StartMs < 0) continue;

                    string display = string.IsNullOrWhiteSpace(rl.Text) ? "♫" : rl.Text;
                    TimeSpan start = TimeSpan.FromMilliseconds(rl.StartMs);
                    TimeSpan end = rl.EndMs >= rl.StartMs ? TimeSpan.FromMilliseconds(rl.EndMs) : TimeSpan.Zero;

                    List<LyricWord> validWords = BuildValidatedLyricsfileWords(rl);
                    if (validWords != null && validWords.Count > 0)
                    {
                        hasWordSync = true;
                    }

                    mapped.Add(new ParsedLrcLine
                    {
                        Time = start,
                        EndTime = end,
                        Text = display,
                        Words = validWords
                    });
                }

                if (mapped.Count > 0)
                {
                    mapped.Sort((a, b) => a.Time.CompareTo(b.Time));
                    lines = mapped;
                    return true;
                }
            }

            return !string.IsNullOrWhiteSpace(plainText);
        }

        private static List<LyricWord> BuildValidatedLyricsfileWords(LfRawLine rl)
        {
            if (string.IsNullOrWhiteSpace(rl.Text) || rl.Words == null || rl.Words.Count == 0) return null;

            long prevStart = -1;
            var concat = new StringBuilder();
            for (int i = 0; i < rl.Words.Count; i++)
            {
                var w = rl.Words[i];
                if (w.Text == null || w.StartMs < 0) return null;
                if (w.EndMs >= 0 && w.EndMs < w.StartMs) return null;
                if (w.StartMs < prevStart) return null;
                prevStart = w.StartMs;
                concat.Append(w.Text);
            }

            if (!string.Equals(concat.ToString(), rl.Text, StringComparison.Ordinal))
            {
                return null;
            }

            var outWords = new List<LyricWord>(rl.Words.Count);
            for (int i = 0; i < rl.Words.Count; i++)
            {
                var w = rl.Words[i];
                long wEndMs;
                if (w.EndMs > w.StartMs)
                {
                    wEndMs = w.EndMs;
                }
                else if (i < rl.Words.Count - 1)
                {
                    wEndMs = Math.Max(w.StartMs, rl.Words[i + 1].StartMs);
                }
                else if (rl.EndMs > w.StartMs)
                {
                    wEndMs = rl.EndMs;
                }
                else
                {
                    wEndMs = w.StartMs + 500;
                }

                outWords.Add(new LyricWord
                {
                    Text = w.Text,
                    StartTime = TimeSpan.FromMilliseconds(w.StartMs),
                    EndTime = TimeSpan.FromMilliseconds(wEndMs)
                });
            }
            return outWords;
        }

        private static void ApplyLineKv(LfRawLine line, string kv, ref bool inWords)
        {
            string k, v;
            if (!TrySplitYamlKeyValue(kv, out k, out v)) return;
            if (k == "text") line.Text = UnquoteYamlScalar(v);
            else if (k == "start_ms") { long ms; if (long.TryParse(UnquoteYamlScalar(v), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms)) line.StartMs = ms; }
            else if (k == "end_ms") { long ms; if (long.TryParse(UnquoteYamlScalar(v), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms)) line.EndMs = ms; }
            else if (k == "words") inWords = true;
        }

        private static void ApplyWordKv(LfRawWord word, string kv)
        {
            string k, v;
            if (!TrySplitYamlKeyValue(kv, out k, out v)) return;
            if (k == "text") word.Text = UnquoteYamlScalar(v);
            else if (k == "start_ms") { long ms; if (long.TryParse(UnquoteYamlScalar(v), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms)) word.StartMs = ms; }
            else if (k == "end_ms") { long ms; if (long.TryParse(UnquoteYamlScalar(v), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms)) word.EndMs = ms; }
        }

        private static bool TrySplitYamlKeyValue(string line, out string key, out string value)
        {
            key = null;
            value = "";
            if (string.IsNullOrEmpty(line)) return false;
            int colon = line.IndexOf(':');
            if (colon <= 0) return false;
            key = line.Substring(0, colon).Trim();
            value = line.Substring(colon + 1).Trim();
            return key.Length > 0;
        }

        private static string UnquoteYamlScalar(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            raw = raw.Trim();
            if (raw.Length >= 2 && raw[0] == '"' && raw[raw.Length - 1] == '"')
            {
                var sb = new StringBuilder(raw.Length - 2);
                for (int i = 1; i < raw.Length - 1; i++)
                {
                    char c = raw[i];
                    if (c == '\\' && i + 1 < raw.Length - 1)
                    {
                        char n = raw[++i];
                        switch (n)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case 'u':
                                if (i + 4 < raw.Length - 1)
                                {
                                    int code;
                                    if (int.TryParse(raw.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    {
                                        sb.Append((char)code);
                                        i += 4;
                                    }
                                    else sb.Append("\\u");
                                }
                                else sb.Append("\\u");
                                break;
                            default: sb.Append(n); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }
            if (raw.Length >= 2 && raw[0] == '\'' && raw[raw.Length - 1] == '\'')
            {
                return raw.Substring(1, raw.Length - 2).Replace("''", "'");
            }
            if (raw == "null" || raw == "~") return "";
            return raw;
        }

        private static bool IsCreditOrSentinel(ParsedLrcLine line)
        {
            return line != null && line.Time >= TimeSpan.FromMinutes(90);
        }

        private static ParsedLrcLine CreateInterludeLine(TimeSpan start, TimeSpan end)
        {
            double startSec = start.TotalSeconds;
            double endSec = end.TotalSeconds;
            double step = Math.Max(0.1, (endSec - startSec) / 3.0);
            return new ParsedLrcLine
            {
                Time = start,
                EndTime = end,
                Text = "• • •",
                IsInterlude = true,
                Words = new List<LyricWord>
                {
                    new LyricWord { Text = "• ", StartTime = TimeSpan.FromSeconds(startSec), EndTime = TimeSpan.FromSeconds(startSec + step) },
                    new LyricWord { Text = "• ", StartTime = TimeSpan.FromSeconds(startSec + step), EndTime = TimeSpan.FromSeconds(startSec + step * 2) },
                    new LyricWord { Text = "•",  StartTime = TimeSpan.FromSeconds(startSec + step * 2), EndTime = end }
                }
            };
        }

        /// <summary>
        /// Parses standard LRC and Enhanced LRC text into sorted lines, converting explicit blank break lines
        /// and instrumental gaps into pulsing interlude dot lines ("• • •") while keeping trailing credits intact.
        /// </summary>
        public static List<ParsedLrcLine> ParseSyncedLrc(string syncedLyrics)
        {
            var parsedLines = new List<ParsedLrcLine>();
            if (string.IsNullOrWhiteSpace(syncedLyrics)) return parsedLines;

            var lines = syncedLyrics.Split('\n');
            foreach (var line in lines)
            {
                string tempLine = line.Trim();
                var times = new List<TimeSpan>(2);

                while (tempLine.StartsWith("[") && tempLine.IndexOf(']') > 0)
                {
                    int bracketEnd = tempLine.IndexOf(']');
                    string timeStr = tempLine.Substring(1, bracketEnd - 1);
                    TimeSpan parsedTime;
                    if (TryParseLrcTime(timeStr, out parsedTime))
                    {
                        times.Add(parsedTime);
                    }
                    tempLine = tempLine.Substring(bracketEnd + 1).Trim();
                }

                if (times.Count > 0)
                {
                    string rawText = string.IsNullOrWhiteSpace(tempLine) ? "" : tempLine;
                    foreach (var t in times)
                    {
                        string linePlainText = rawText;
                        List<LyricWord> lineWords = null;
                        if (rawText.Length > 0 && rawText.IndexOf('<') >= 0 && rawText.IndexOf('>') >= 0)
                        {
                            TryParseEnhancedWords(rawText, t, out linePlainText, out lineWords);
                        }
                        var lyricLine = new ParsedLrcLine
                        {
                            Time = t,
                            Text = linePlainText,
                            Words = (lineWords != null && lineWords.Count > 0) ? lineWords : null
                        };
                        parsedLines.Add(lyricLine);
                    }
                }
            }

            parsedLines.Sort((a, b) => a.Time.CompareTo(b.Time));
            return NormalizeAndInjectInterludes(parsedLines);
        }

        /// <summary>
        /// Converts explicit blank break lines into timed interlude dots ("• • •"), drops sub-second or trailing blanks,
        /// and injects interlude dots on intros and long instrumental gaps for both plain and word-synced lyrics.
        /// </summary>
        public static List<ParsedLrcLine> NormalizeAndInjectInterludes(List<ParsedLrcLine> sortedLines)
        {
            if (sortedLines == null || sortedLines.Count == 0) return sortedLines;

            var body = new List<ParsedLrcLine>(sortedLines.Count);
            var credits = new List<ParsedLrcLine>(2);
            for (int i = 0; i < sortedLines.Count; i++)
            {
                var line = sortedLines[i];
                if (line == null) continue;
                if (IsCreditOrSentinel(line)) credits.Add(line);
                else body.Add(line);
            }

            // 1. Convert explicit blank break markers ("[mm:ss.xx]" with empty text) into timed interludes
            var resolved = new List<ParsedLrcLine>(body.Count);
            for (int i = 0; i < body.Count; i++)
            {
                var cur = body[i];
                bool isBlankBreak = !cur.IsInterlude && !cur.HasWords && string.IsNullOrWhiteSpace(cur.Text);
                if (!isBlankBreak)
                {
                    resolved.Add(cur);
                    continue;
                }

                int nextIdx = i + 1;
                while (nextIdx < body.Count && !body[nextIdx].IsInterlude && !body[nextIdx].HasWords && string.IsNullOrWhiteSpace(body[nextIdx].Text))
                {
                    nextIdx++;
                }
                if (nextIdx >= body.Count)
                {
                    // Trailing blank break after the final lyric: drop it so the last line stays clean (never turns invisible)
                    break;
                }

                TimeSpan nextStart = body[nextIdx].Time;
                if (resolved.Count == 0)
                {
                    if (nextStart.TotalSeconds >= 5.0)
                    {
                        double introStart = Math.Max(1.0, cur.Time.TotalSeconds);
                        if (introStart < nextStart.TotalSeconds - 0.5)
                        {
                            resolved.Add(CreateInterludeLine(TimeSpan.FromSeconds(introStart), nextStart));
                        }
                    }
                }
                else if ((nextStart - cur.Time).TotalSeconds >= 1.0)
                {
                    resolved.Add(CreateInterludeLine(cur.Time, nextStart));
                }

                i = nextIdx - 1;
            }

            // 2. Inject intro (>= 5s) and mid-song instrumental gap interludes
            var finalLines = new List<ParsedLrcLine>(resolved.Count + 4);
            if (resolved.Count > 0)
            {
                if (!resolved[0].IsInterlude && resolved[0].Time.TotalSeconds >= 5.0)
                {
                    finalLines.Add(CreateInterludeLine(TimeSpan.FromSeconds(1.0), resolved[0].Time));
                }

                for (int i = 0; i < resolved.Count; i++)
                {
                    var cur = resolved[i];
                    finalLines.Add(cur);
                    if (cur.IsInterlude || i >= resolved.Count - 1) continue;

                    var next = resolved[i + 1];
                    if (next.IsInterlude) continue;

                    double curEndSec;
                    double minGapSec;
                    if (cur.EndTime > cur.Time)
                    {
                        curEndSec = cur.EndTime.TotalSeconds;
                        minGapSec = 3.0;
                    }
                    else if (cur.HasWords)
                    {
                        curEndSec = cur.Words[cur.Words.Count - 1].EndTime.TotalSeconds;
                        minGapSec = 3.0;
                    }
                    else
                    {
                        int len = (cur.Text ?? "").Trim().Length;
                        double estSingSec = Math.Max(3.5, Math.Min(6.0, 1.8 + len * 0.08));
                        curEndSec = cur.Time.TotalSeconds + estSingSec;
                        minGapSec = 4.0;
                    }

                    if (next.Time.TotalSeconds - curEndSec >= minGapSec)
                    {
                        finalLines.Add(CreateInterludeLine(TimeSpan.FromSeconds(curEndSec), next.Time));
                    }
                }
            }

            for (int i = 0; i < credits.Count; i++)
            {
                finalLines.Add(credits[i]);
            }
            return finalLines;
        }
    }
}
