using System;

namespace YTMusicWP.Services
{
    public sealed class MixRgb
    {
        public byte R { get; set; }
        public byte G { get; set; }
        public byte B { get; set; }
    }

    public sealed class MixGridMetrics
    {
        public double CellWidth { get; set; }
        public double CoverSize { get; set; }
        public double CellHeight { get; set; }
    }

    /// <summary>
    /// Pure helper rules for the Mix For You view: playlist/radio ID classification,
    /// dominant ambient header color extraction, and 3-column grid sizing.
    /// </summary>
    public static class MixForYouRules
    {
        public const int GridColumns = 3;

        /// <summary>
        /// True only for track/playlist-seeded radio queue IDs (RDAMVM..., RDAMPL..., or RD + 11-char videoId)
        /// that are resolved via /next instead of /browse. Curated/personal mixes (RDTMAK..., RDCLAK..., RDAT...,
        /// RDMM..., VLLM) are browseable playlists and must NOT be intercepted as video radios.
        /// </summary>
        public static bool IsVideoRadioPlaylistId(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) return false;

            string clean = playlistId.StartsWith("VL", StringComparison.OrdinalIgnoreCase)
                ? playlistId.Substring(2)
                : playlistId;

            if (clean.StartsWith("RDAMVM", StringComparison.Ordinal) ||
                clean.StartsWith("RDAMPL", StringComparison.Ordinal))
            {
                return true;
            }

            if (!clean.StartsWith("RD", StringComparison.Ordinal))
                return false;

            if (clean.StartsWith("RDCLAK", StringComparison.Ordinal) ||
                clean.StartsWith("RDTMAK", StringComparison.Ordinal) ||
                clean.StartsWith("RDAT", StringComparison.Ordinal) ||
                clean.StartsWith("RDEM", StringComparison.Ordinal) ||
                clean.StartsWith("RDMM", StringComparison.Ordinal) ||
                clean.StartsWith("RDQM", StringComparison.Ordinal))
            {
                return false;
            }

            // Classic dynamic video radio ID is "RD" + 11-char videoId (length 13).
            return clean.Length == 13;
        }

        /// <summary>
        /// Computes 3 equal columns for the Mix grid from the GridView's viewport width.
        /// </summary>
        public static MixGridMetrics ComputeGridMetrics(double viewportWidth, double horizontalPadding = 16.0)
        {
            double avail = viewportWidth - horizontalPadding;
            if (avail < 210.0) avail = 210.0;

            double cellW = Math.Floor(avail / GridColumns);
            double coverSize = Math.Max(60.0, cellW - 12.0);
            double cellH = coverSize + 64.0;

            return new MixGridMetrics
            {
                CellWidth = cellW,
                CoverSize = coverSize,
                CellHeight = cellH
            };
        }

        /// <summary>
        /// Extracts an attenuated ambient glow color from BGRA pixels (weighting vibrant pixels above
        /// neutral gray/white/black) and scales down brightness (~0.34x) so white header text remains crisp.
        /// </summary>
        public static MixRgb ComputeAmbientGlowRgb(byte[] bgraPixels, int width, int height)
        {
            if (bgraPixels == null || width < 1 || height < 1 || bgraPixels.Length < width * height * 4)
            {
                return new MixRgb { R = 26, G = 35, B = 50 };
            }

            double sumR = 0.0;
            double sumG = 0.0;
            double sumB = 0.0;
            double totalWeight = 0.0;

            int pixelCount = width * height;
            for (int i = 0; i < pixelCount; i++)
            {
                int idx = i * 4;
                int b = bgraPixels[idx];
                int g = bgraPixels[idx + 1];
                int r = bgraPixels[idx + 2];
                int a = bgraPixels[idx + 3];
                if (a < 32) continue;

                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                int chroma = maxC - minC;

                // Weight vivid pixels higher while avoiding near-black/near-white washout
                double weight = 0.25 + (chroma / 255.0) * 3.0;
                if (maxC < 20 || minC > 235) weight *= 0.25;

                sumR += r * weight;
                sumG += g * weight;
                sumB += b * weight;
                totalWeight += weight;
            }

            if (totalWeight <= 0.001)
            {
                return new MixRgb { R = 26, G = 35, B = 50 };
            }

            double avgR = sumR / totalWeight;
            double avgG = sumG / totalWeight;
            double avgB = sumB / totalWeight;

            // Attenuate brightness matching SimpMusic's ~0.30-0.34 factor for subtle ambient top wash
            const double factor = 0.34;
            byte outR = ClampAmbientChannel(avgR * factor);
            byte outG = ClampAmbientChannel(avgG * factor);
            byte outB = ClampAmbientChannel(avgB * factor);

            return new MixRgb { R = outR, G = outG, B = outB };
        }

        private static byte ClampAmbientChannel(double val)
        {
            int iv = (int)Math.Round(val);
            if (iv < 12) iv = 12;
            if (iv > 105) iv = 105;
            return (byte)iv;
        }
    }
}
