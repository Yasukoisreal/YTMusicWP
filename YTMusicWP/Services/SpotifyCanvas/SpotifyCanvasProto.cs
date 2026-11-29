using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace YTMusicWP.Services.SpotifyCanvas
{
    internal sealed class SpotifyCanvasItem
    {
        public string Id { get; set; }
        public string CanvasUrl { get; set; }
        public string TrackUri { get; set; }
        public string ArtistName { get; set; }
        public string CanvasUri { get; set; }
    }

    /// <summary>
    /// Zero-dependency protobuf wire-format encoder/decoder for Spotify's
    /// /canvaz-cache/v0/canvases CanvasRequest and CanvasResponse messages.
    /// </summary>
    internal static class SpotifyCanvasProto
    {
        public static byte[] EncodeCanvasRequest(string trackId)
        {
            if (string.IsNullOrEmpty(trackId))
                throw new ArgumentException("trackId must not be empty");

            byte[] uriBytes = Encoding.UTF8.GetBytes("spotify:track:" + trackId);
            using (var trackMs = new MemoryStream())
            using (var rootMs = new MemoryStream())
            {
                WriteTag(trackMs, 1, 2);
                WriteVarint(trackMs, (ulong)uriBytes.Length);
                trackMs.Write(uriBytes, 0, uriBytes.Length);
                byte[] trackBytes = trackMs.ToArray();

                WriteTag(rootMs, 1, 2);
                WriteVarint(rootMs, (ulong)trackBytes.Length);
                rootMs.Write(trackBytes, 0, trackBytes.Length);
                return rootMs.ToArray();
            }
        }

        public static List<SpotifyCanvasItem> DecodeCanvasResponse(byte[] data)
        {
            var result = new List<SpotifyCanvasItem>();
            if (data == null || data.Length == 0) return result;

            int pos = 0;
            while (pos < data.Length)
            {
                ulong tag = ReadVarint(data, ref pos);
                int field = (int)(tag >> 3);
                int wire = (int)(tag & 0x07);

                if (field == 1 && wire == 2)
                {
                    int len = (int)ReadVarint(data, ref pos);
                    int end = Math.Min(data.Length, pos + len);
                    SpotifyCanvasItem item = DecodeCanvasItem(data, pos, end);
                    if (item != null && !string.IsNullOrEmpty(item.CanvasUrl))
                        result.Add(item);
                    pos = end;
                }
                else
                {
                    SkipField(data, ref pos, data.Length, wire);
                }
            }
            return result;
        }

        private static SpotifyCanvasItem DecodeCanvasItem(byte[] data, int pos, int end)
        {
            var item = new SpotifyCanvasItem();
            while (pos < end)
            {
                ulong tag = ReadVarint(data, ref pos);
                int field = (int)(tag >> 3);
                int wire = (int)(tag & 0x07);

                if (wire == 2)
                {
                    int len = (int)ReadVarint(data, ref pos);
                    int fieldEnd = Math.Min(end, pos + len);
                    int actualLen = Math.Max(0, fieldEnd - pos);

                    if (field == 1) item.Id = Encoding.UTF8.GetString(data, pos, actualLen);
                    else if (field == 2) item.CanvasUrl = Encoding.UTF8.GetString(data, pos, actualLen);
                    else if (field == 5) item.TrackUri = Encoding.UTF8.GetString(data, pos, actualLen);
                    else if (field == 6) item.ArtistName = DecodeArtistName(data, pos, fieldEnd);
                    else if (field == 11) item.CanvasUri = Encoding.UTF8.GetString(data, pos, actualLen);

                    pos = fieldEnd;
                }
                else
                {
                    SkipField(data, ref pos, end, wire);
                }
            }
            return item;
        }

        private static string DecodeArtistName(byte[] data, int pos, int end)
        {
            while (pos < end)
            {
                ulong tag = ReadVarint(data, ref pos);
                int field = (int)(tag >> 3);
                int wire = (int)(tag & 0x07);

                if (wire == 2)
                {
                    int len = (int)ReadVarint(data, ref pos);
                    int fieldEnd = Math.Min(end, pos + len);
                    if (field == 2)
                        return Encoding.UTF8.GetString(data, pos, Math.Max(0, fieldEnd - pos));
                    pos = fieldEnd;
                }
                else
                {
                    SkipField(data, ref pos, end, wire);
                }
            }
            return null;
        }

        private static void WriteTag(Stream s, int field, int wire)
        {
            WriteVarint(s, (ulong)((field << 3) | (wire & 0x07)));
        }

        private static void WriteVarint(Stream s, ulong value)
        {
            while (value >= 0x80UL)
            {
                s.WriteByte((byte)((value & 0x7FUL) | 0x80UL));
                value >>= 7;
            }
            s.WriteByte((byte)(value & 0x7FUL));
        }

        private static ulong ReadVarint(byte[] data, ref int pos)
        {
            ulong result = 0;
            int shift = 0;
            while (pos < data.Length)
            {
                byte b = data[pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
                if (shift >= 64) break;
            }
            return result;
        }

        private static void SkipField(byte[] data, ref int pos, int limit, int wire)
        {
            if (wire == 0)
            {
                ReadVarint(data, ref pos);
            }
            else if (wire == 1)
            {
                pos = Math.Min(limit, pos + 8);
            }
            else if (wire == 2)
            {
                int len = (int)ReadVarint(data, ref pos);
                pos = Math.Min(limit, pos + Math.Max(0, len));
            }
            else if (wire == 5)
            {
                pos = Math.Min(limit, pos + 4);
            }
            else
            {
                pos = limit;
            }
        }
    }
}
