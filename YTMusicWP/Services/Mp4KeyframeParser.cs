using System;
using System.Collections.Generic;
using System.IO;

namespace YTMusicWP.Services
{
    /// <summary>
    /// Minimal ISO-BMFF (MP4) reader for the Samples tab: finds the presentation times of the video keyframes
    /// so a clip can start exactly on a keyframe. Seeking a progressive MP4 in MediaElement to a time between two
    /// keyframes makes the decoder start mid-GOP (grey macroblocks until the next keyframe).
    /// Pure logic (no WinRT) so it can be unit tested.
    /// </summary>
    public static class Mp4KeyframeParser
    {
        public sealed class VideoTrackInfo
        {
            /// <summary>Movie duration in seconds (mvhd).</summary>
            public double DurationSeconds;
            /// <summary>Keyframe presentation times in seconds, ascending.</summary>
            public List<double> KeyframeSeconds = new List<double>();
        }

        /// <summary>
        /// Highest H.264 level (level_idc x10) Windows Phone 8.1 decodes. Above it the decoder refuses the video track:
        /// MediaElement opens and plays the sound over a black picture. Seen on a YouTube itag 18 file declaring
        /// Level 6.2 for a 640x360 stream (an encoder mislabel; the chart feed is otherwise 3.0 / 2.1).
        /// </summary>
        public const int MaxDecodableAvcLevel = 51;

        /// <summary>
        /// level_idc of the first 'avcC' (H.264 decoder configuration) in <paramref name="moov"/>, e.g. 30 for Level 3.0;
        /// -1 when there is none (not H.264, or not within these bytes).
        /// </summary>
        public static int ReadAvcLevel(byte[] moov)
        {
            if (moov == null) return -1;
            // avcC body: configurationVersion, AVCProfileIndication, profile_compatibility, AVCLevelIndication
            for (int i = 4; i + 8 <= moov.Length; i++)
            {
                if (moov[i] == (byte)'a' && moov[i + 1] == (byte)'v' && moov[i + 2] == (byte)'c' && moov[i + 3] == (byte)'C')
                    return moov[i + 7];
            }
            return -1;
        }

        /// <summary>
        /// Locates the top-level 'moov' box in the first bytes of a file.
        /// Returns false if the header bytes end before 'moov' starts (e.g. moov stored at the end of the file).
        /// </summary>
        public static bool TryFindMoov(byte[] head, int length, out long offset, out long size)
        {
            offset = 0; size = 0;
            long pos = 0;
            while (pos + 8 <= length)
            {
                long boxSize = ReadUInt32(head, (int)pos);
                string type = ReadType(head, (int)pos + 4);
                int header = 8;
                if (boxSize == 1)
                {
                    if (pos + 16 > length) return false;
                    boxSize = (long)ReadUInt64(head, (int)pos + 8);
                    header = 16;
                }
                if (boxSize < header) return false; // size 0 (to end of file) or corrupt: not a usable moov
                if (type == "moov")
                {
                    offset = pos;
                    size = boxSize;
                    return true;
                }
                pos += boxSize;
            }
            return false;
        }

        /// <summary>Parses a complete 'moov' box (including its 8-byte header). Returns null if there is no video track.</summary>
        public static VideoTrackInfo ParseMoov(byte[] moov)
        {
            if (moov == null || moov.Length < 8 || ReadType(moov, 4) != "moov") return null;
            var info = new VideoTrackInfo();

            foreach (var box in Children(moov, 8, moov.Length))
            {
                if (box.Type == "mvhd")
                {
                    int p = box.Body;
                    if (p < box.End)
                    {
                        int version = moov[p];
                        int needed = version == 1 ? 32 : 20;
                        if (p + needed <= box.End)
                        {
                            long timescale = version == 1 ? ReadUInt32(moov, p + 20) : ReadUInt32(moov, p + 12);
                            long duration = version == 1 ? (long)ReadUInt64(moov, p + 24) : ReadUInt32(moov, p + 16);
                            if (timescale > 0) info.DurationSeconds = (double)duration / timescale;
                        }
                    }
                }
                else if (box.Type == "trak" && info.KeyframeSeconds.Count == 0)
                {
                    var keyframes = ParseVideoTrak(moov, box);
                    if (keyframes != null) info.KeyframeSeconds = keyframes;
                }
            }
            return info.KeyframeSeconds.Count > 0 ? info : null;
        }

        /// <summary>
        /// Rewrites any 'soun' (audio) track box inside 'moov' as a 'free' box in-place so Media Foundation sees
        /// only video tracks while keeping file length and video chunk offsets intact. Returns true if modified.
        /// </summary>
        public static bool StripAudioTracksInPlace(byte[] mp4)
        {
            if (mp4 == null || mp4.Length < 16) return false;
            bool modified = false;
            foreach (var top in Children(mp4, 0, mp4.Length))
            {
                if (top.Type != "moov") continue;
                foreach (var box in Children(mp4, top.Body, top.End))
                {
                    if (box.Type != "trak") continue;
                    Box mdia = Find(mp4, box, "mdia");
                    Box hdlr = mdia != null ? Find(mp4, mdia, "hdlr") : null;
                    if (hdlr != null && hdlr.Body + 12 <= hdlr.End && ReadType(mp4, hdlr.Body + 8) == "soun")
                    {
                        mp4[box.Start + 4] = (byte)'f';
                        mp4[box.Start + 5] = (byte)'r';
                        mp4[box.Start + 6] = (byte)'e';
                        mp4[box.Start + 7] = (byte)'e';
                        modified = true;
                    }
                }
            }
            return modified;
        }

        /// <summary>
        /// Rewrites any 'soun' (audio) track box inside 'moov' as a 'free' box directly on a seekable/readable/writable
        /// stream without loading 'mdat' into memory. Returns true if modified.
        /// </summary>
        public static bool StripAudioTracksInStream(Stream stream)
        {
            if (stream == null || !stream.CanRead || !stream.CanWrite || !stream.CanSeek) return false;
            long length = stream.Length;
            if (length < 16) return false;

            var hdr = new byte[16];
            byte[] freeTag = new[] { (byte)'f', (byte)'r', (byte)'e', (byte)'e' };
            long pos = 0;
            bool modified = false;

            while (pos + 8 <= length)
            {
                stream.Position = pos;
                if (ReadExact(stream, hdr, 0, 8) < 8) break;

                long size32 = ReadUInt32(hdr, 0);
                string type = ReadType(hdr, 4);
                long headerLen = 8;
                long boxSize = size32;

                if (size32 == 1)
                {
                    if (pos + 16 > length) break;
                    if (ReadExact(stream, hdr, 8, 8) < 8) break;
                    ulong s64 = ReadUInt64(hdr, 8);
                    if (s64 > (ulong)(length - pos)) break;
                    boxSize = (long)s64;
                    headerLen = 16;
                }
                else if (size32 == 0)
                {
                    boxSize = length - pos;
                }

                if (boxSize < headerLen || pos + boxSize > length) break;

                if (type == "moov" && boxSize - headerLen <= 2 * 1024 * 1024)
                {
                    int moovBodyLen = (int)(boxSize - headerLen);
                    long moovBodyPos = pos + headerLen;
                    var moovBuf = new byte[moovBodyLen];
                    stream.Position = moovBodyPos;
                    if (ReadExact(stream, moovBuf, 0, moovBodyLen) == moovBodyLen)
                    {
                        foreach (var box in Children(moovBuf, 0, moovBodyLen))
                        {
                            if (box.Type != "trak") continue;
                            Box mdia = Find(moovBuf, box, "mdia");
                            Box hdlr = mdia != null ? Find(moovBuf, mdia, "hdlr") : null;
                            if (hdlr != null && hdlr.Body + 12 <= hdlr.End && ReadType(moovBuf, hdlr.Body + 8) == "soun")
                            {
                                stream.Position = moovBodyPos + box.Start + 4;
                                stream.Write(freeTag, 0, 4);
                                modified = true;
                            }
                        }
                    }
                    break;
                }

                pos += boxSize;
            }
            return modified;
        }

        private static int ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = s.Read(buf, offset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        /// <summary>
        /// The keyframe to start a clip at: the last keyframe at or before <paramref name="targetSeconds"/>
        /// (or the first one after it), nudged 1 ms earlier so rounding can never land just past the keyframe.
        /// </summary>
        public static double ChooseStart(IList<double> keyframes, double targetSeconds)
        {
            if (keyframes == null || keyframes.Count == 0) return 0;
            double best = keyframes[0];
            foreach (double k in keyframes)
            {
                if (k <= targetSeconds) best = k;
                else break;
            }
            return Math.Max(0, best - 0.001);
        }

        // ---------------------------------------------------------------------------------------------

        private static List<double> ParseVideoTrak(byte[] d, Box trak)
        {
            Box mdia = Find(d, trak, "mdia");
            if (mdia == null) return null;
            Box hdlr = Find(d, mdia, "hdlr");
            if (hdlr == null || hdlr.Body + 12 > hdlr.End || ReadType(d, hdlr.Body + 8) != "vide") return null;

            Box mdhd = Find(d, mdia, "mdhd");
            if (mdhd == null || mdhd.Body >= mdhd.End) return null;
            int mv = d[mdhd.Body];
            int neededMdhd = mv == 1 ? 24 : 16;
            if (mdhd.Body + neededMdhd > mdhd.End) return null;
            long timescale = mv == 1 ? ReadUInt32(d, mdhd.Body + 20) : ReadUInt32(d, mdhd.Body + 12);
            if (timescale <= 0) return null;

            Box stbl = Find(d, Find(d, mdia, "minf"), "stbl");
            if (stbl == null) return null;
            Box stts = Find(d, stbl, "stts");
            if (stts == null || stts.Body + 8 > stts.End) return null;
            Box stss = Find(d, stbl, "stss");
            Box ctts = Find(d, stbl, "ctts");

            // Edit list: presentation time 0 corresponds to media time 'mediaTime' of the first non-empty edit
            long mediaTime = 0;
            Box edts = Find(d, trak, "edts");
            Box elst = edts != null ? Find(d, edts, "elst") : null;
            if (elst != null && elst.Body + 8 <= elst.End)
            {
                int ev = d[elst.Body];
                long count = ReadUInt32(d, elst.Body + 4);
                int entryBytes = ev == 1 ? 20 : 12;
                long availEntries = (elst.End - (elst.Body + 8)) / entryBytes;
                if (count > availEntries) count = availEntries;
                int p = elst.Body + 8;
                for (long i = 0; i < count; i++)
                {
                    long mt = ev == 1 ? (long)ReadUInt64(d, p + 8) : (int)ReadUInt32(d, p + 4);
                    p += entryBytes;
                    if (mt >= 0) { mediaTime = mt; break; }
                }
            }

            // Sync sample numbers (1-based). No stss box = every sample is a keyframe.
            HashSet<long> sync = null;
            if (stss != null && stss.Body + 8 <= stss.End)
            {
                long count = ReadUInt32(d, stss.Body + 4);
                long avail = (stss.End - (stss.Body + 8)) / 4;
                if (count > avail) count = avail;
                sync = new HashSet<long>();
                for (long i = 0; i < count; i++) sync.Add(ReadUInt32(d, stss.Body + 8 + (int)(i * 4)));
            }

            // Composition offsets per sample (run-length encoded)
            var cttsRuns = new List<KeyValuePair<long, long>>();
            if (ctts != null && ctts.Body + 8 <= ctts.End)
            {
                int cv = d[ctts.Body];
                long count = ReadUInt32(d, ctts.Body + 4);
                long avail = (ctts.End - (ctts.Body + 8)) / 8;
                if (count > avail) count = avail;
                for (long i = 0; i < count; i++)
                {
                    int p = ctts.Body + 8 + (int)(i * 8);
                    long n = ReadUInt32(d, p);
                    long off = cv == 1 ? (int)ReadUInt32(d, p + 4) : ReadUInt32(d, p + 4);
                    cttsRuns.Add(new KeyValuePair<long, long>(n, off));
                }
            }

            var result = new List<double>();
            long sttsCount = ReadUInt32(d, stts.Body + 4);
            long sttsAvail = (stts.End - (stts.Body + 8)) / 8;
            if (sttsCount > sttsAvail) sttsCount = sttsAvail;
            const long MaxSamples = 2000000;
            long sample = 1, dts = 0;
            int cttsRun = 0; long cttsLeft = cttsRuns.Count > 0 ? cttsRuns[0].Key : 0;
            for (long i = 0; i < sttsCount && sample <= MaxSamples; i++)
            {
                int p = stts.Body + 8 + (int)(i * 8);
                long n = ReadUInt32(d, p);
                long delta = ReadUInt32(d, p + 4);
                if (n > MaxSamples - sample + 1) n = MaxSamples - sample + 1;
                for (long j = 0; j < n; j++, sample++)
                {
                    long offset = 0;
                    if (cttsRun < cttsRuns.Count)
                    {
                        offset = cttsRuns[cttsRun].Value;
                        if (--cttsLeft <= 0 && ++cttsRun < cttsRuns.Count) cttsLeft = cttsRuns[cttsRun].Key;
                    }
                    if (sync == null || sync.Contains(sample))
                        result.Add(Math.Max(0, (double)(dts + offset - mediaTime) / timescale));
                    dts += delta;
                }
            }
            result.Sort();
            return result;
        }

        private sealed class Box
        {
            public string Type;
            public int Start;   // offset of the size field
            public int Body;    // offset of the payload
            public int End;     // offset just past the box
        }

        private static IEnumerable<Box> Children(byte[] d, int start, int end)
        {
            int pos = start;
            while (pos + 8 <= end)
            {
                long size = ReadUInt32(d, pos);
                int header = 8;
                if (size == 1)
                {
                    if (pos + 16 > end) yield break;
                    ulong ext = ReadUInt64(d, pos + 8);
                    if (ext < 16 || ext > (ulong)(end - pos)) yield break;
                    size = (long)ext;
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - pos;
                }
                if (size < header || pos + size > end) yield break;
                yield return new Box { Type = ReadType(d, pos + 4), Start = pos, Body = pos + header, End = (int)(pos + size) };
                pos += (int)size;
            }
        }

        private static Box Find(byte[] d, Box parent, string type)
        {
            if (parent == null || type == null) return null;
            foreach (var b in Children(d, parent.Body, parent.End))
                if (b.Type == type) return b;
            return null;
        }

        private static long ReadUInt32(byte[] d, int p)
        {
            return ((long)d[p] << 24) | ((long)d[p + 1] << 16) | ((long)d[p + 2] << 8) | d[p + 3];
        }

        private static ulong ReadUInt64(byte[] d, int p)
        {
            return ((ulong)ReadUInt32(d, p) << 32) | (ulong)ReadUInt32(d, p + 4);
        }

        private static string ReadType(byte[] d, int p)
        {
            if (p + 4 > d.Length) return "";
            return new string(new[] { (char)d[p], (char)d[p + 1], (char)d[p + 2], (char)d[p + 3] });
        }
    }
}
