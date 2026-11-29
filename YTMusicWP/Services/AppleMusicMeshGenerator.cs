using System;

namespace YTMusicWP.Services
{
    public sealed class AppleMusicMeshData
    {
        public byte[] MeshBgraPixels { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public float TopLuminance { get; set; }
    }

    /// <summary>
    /// SimpMusic 2.6.0 Apple Music mesh backdrop generator in pure C# 6.0:
    /// averages the artwork bottom-up into a 6x6 grid, lifts saturation/lightness via HSL,
    /// applies a seeded cyclic row rotation/mirror above the seam row, resamples with smoothstep,
    /// and softens in-place with a separable blur pass. Zero native allocations.
    /// </summary>
    public static class AppleMusicMeshGenerator
    {
        public const int MeshGrid = 6;
        public const int MeshTexSize = 32;
        public const float MeshVibrance = 1.12f;
        public const float MeshFloor = 0.045f;

        public static AppleMusicMeshData BuildMeshFromBgraPixels(
            byte[] srcBgraPixels, int srcWidth, int srcHeight, int seed,
            int outWidth = 48, int outHeight = 84, int seamRow = 38)
        {
            if (srcBgraPixels == null || srcWidth < 1 || srcHeight < 1 ||
                srcBgraPixels.Length < srcWidth * srcHeight * 4 || outWidth < 1 || outHeight < 1)
            {
                return null;
            }

            const int cols = MeshGrid;
            const int rows = MeshGrid;
            const int cells = cols * rows;

            long[] red = new long[cells];
            long[] green = new long[cells];
            long[] blue = new long[cells];
            int[] count = new int[cells];

            for (int y = 0; y < srcHeight; y++)
            {
                int flippedRow = (srcHeight - 1 - y) * rows / srcHeight;
                if (flippedRow < 0) flippedRow = 0;
                if (flippedRow >= rows) flippedRow = rows - 1;
                int rowBase = flippedRow * cols;
                int yOff = y * srcWidth * 4;

                for (int x = 0; x < srcWidth; x++)
                {
                    int col = x * cols / srcWidth;
                    if (col >= cols) col = cols - 1;
                    int cell = rowBase + col;
                    int pxIdx = yOff + x * 4;

                    blue[cell] += srcBgraPixels[pxIdx];
                    green[cell] += srcBgraPixels[pxIdx + 1];
                    red[cell] += srcBgraPixels[pxIdx + 2];
                    count[cell]++;
                }
            }

            // Top band of the artwork (rows - 1 before bottom-up rotation/lifting) drives top status bar wash opacity.
            double topLumSum = 0.0;
            long topPixels = 0;
            int topStart = (rows - 1) * cols;
            for (int c = topStart; c < cells; c++)
            {
                topPixels += count[c];
                topLumSum += 0.2126 * red[c] + 0.7152 * green[c] + 0.0722 * blue[c];
            }
            if (topPixels < 1) topPixels = 1;
            float topLuminance = Clamp01((float)(topLumSum / topPixels / 255.0));

            int[] grid = new int[cells];
            for (int c = 0; c < cells; c++)
            {
                int n = count[c] > 0 ? count[c] : 1;
                int r = (int)(red[c] / n);
                int g = (int)(green[c] / n);
                int b = (int)(blue[c] / n);
                grid[c] = LiftHslArgb(r, g, b);
            }

            int[] rotated = RotateBelowSeam(grid, cols, rows, seed);
            int[] meshTex = ResampleSmoothstep(rotated, cols, rows, MeshTexSize, MeshTexSize);

            if (seamRow < 0) seamRow = 0;
            if (seamRow >= outHeight) seamRow = outHeight - 1;

            byte[] outBgra = new byte[outWidth * outHeight * 4];
            int meshSpan = Math.Max(1, outHeight - seamRow);

            for (int y = 0; y < outHeight; y++)
            {
                int texY = (y <= seamRow)
                    ? 0
                    : Math.Min(MeshTexSize - 1, (y - seamRow) * (MeshTexSize - 1) / meshSpan);
                int texRowBase = texY * MeshTexSize;
                int dstRowBase = y * outWidth * 4;

                for (int x = 0; x < outWidth; x++)
                {
                    int texX = Math.Min(MeshTexSize - 1, x * MeshTexSize / outWidth);
                    int argb = meshTex[texRowBase + texX];
                    int k = dstRowBase + x * 4;
                    outBgra[k] = (byte)(argb & 0xFF);
                    outBgra[k + 1] = (byte)((argb >> 8) & 0xFF);
                    outBgra[k + 2] = (byte)((argb >> 16) & 0xFF);
                    outBgra[k + 3] = 255;
                }
            }

            BoxBlurBgraInPlace(outBgra, outWidth, outHeight, radius: 4, passes: 2);

            // Subtle dark scrim matching SimpMusic smoothScrimBrush (0.06 -> 0.30) baked into texture at zero extra runtime cost
            for (int y = 0; y < outHeight; y++)
            {
                float t = outHeight > 1 ? (float)y / (outHeight - 1) : 0f;
                float s = Smoothstep(t);
                float dim = 1f - (0.06f + 0.24f * s);
                int rowBase = y * outWidth * 4;
                for (int x = 0; x < outWidth; x++)
                {
                    int k = rowBase + x * 4;
                    outBgra[k] = (byte)(outBgra[k] * dim);
                    outBgra[k + 1] = (byte)(outBgra[k + 1] * dim);
                    outBgra[k + 2] = (byte)(outBgra[k + 2] * dim);
                }
            }

            return new AppleMusicMeshData
            {
                MeshBgraPixels = outBgra,
                Width = outWidth,
                Height = outHeight,
                TopLuminance = topLuminance
            };
        }

        private static int[] RotateBelowSeam(int[] grid, int cols, int rows, int seed)
        {
            int[] result = new int[grid.Length];
            Array.Copy(grid, result, grid.Length);
            if (rows <= 1 || cols <= 1) return result;

            var rng = new Random(seed);
            bool mirror = rng.Next(2) == 1;
            int shift = rng.Next(cols);

            for (int row = 1; row < rows; row++)
            {
                int rowBase = row * cols;
                for (int x = 0; x < cols; x++)
                {
                    int src = mirror ? (cols - 1 - x) : x;
                    result[rowBase + x] = grid[rowBase + (src + shift) % cols];
                }
            }
            return result;
        }

        private static int[] ResampleSmoothstep(int[] grid, int cols, int rows, int outW, int outH)
        {
            int[] output = new int[outW * outH];
            for (int ty = 0; ty < outH; ty++)
            {
                float fy = (ty + 0.5f) / outH * rows - 0.5f;
                int y0 = (int)Math.Floor(fy);
                if (y0 < 0) y0 = 0;
                if (y0 >= rows) y0 = rows - 1;
                int y1 = Math.Min(y0 + 1, rows - 1);
                float wy = Smoothstep(fy - y0);

                for (int tx = 0; tx < outW; tx++)
                {
                    float fx = (tx + 0.5f) / outW * cols - 0.5f;
                    int x0 = (int)Math.Floor(fx);
                    if (x0 < 0) x0 = 0;
                    if (x0 >= cols) x0 = cols - 1;
                    int x1 = Math.Min(x0 + 1, cols - 1);
                    float wx = Smoothstep(fx - x0);

                    int top = LerpArgb(grid[y0 * cols + x0], grid[y0 * cols + x1], wx);
                    int bot = LerpArgb(grid[y1 * cols + x0], grid[y1 * cols + x1], wx);
                    output[ty * outW + tx] = LerpArgb(top, bot, wy);
                }
            }
            return output;
        }

        private static void BoxBlurBgraInPlace(byte[] px, int w, int h, int radius, int passes)
        {
            byte[] tmp = new byte[px.Length];
            int window = radius * 2 + 1;

            for (int p = 0; p < passes; p++)
            {
                // Horizontal pass
                for (int y = 0; y < h; y++)
                {
                    int rowBase = y * w * 4;
                    int sumB = 0, sumG = 0, sumR = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int cx = ClampInt(k, 0, w - 1);
                        int idx = rowBase + cx * 4;
                        sumB += px[idx];
                        sumG += px[idx + 1];
                        sumR += px[idx + 2];
                    }

                    for (int x = 0; x < w; x++)
                    {
                        int dst = rowBase + x * 4;
                        tmp[dst] = (byte)(sumB / window);
                        tmp[dst + 1] = (byte)(sumG / window);
                        tmp[dst + 2] = (byte)(sumR / window);
                        tmp[dst + 3] = 255;

                        int addX = ClampInt(x + radius + 1, 0, w - 1);
                        int remX = ClampInt(x - radius, 0, w - 1);
                        int addIdx = rowBase + addX * 4;
                        int remIdx = rowBase + remX * 4;
                        sumB += px[addIdx] - px[remIdx];
                        sumG += px[addIdx + 1] - px[remIdx + 1];
                        sumR += px[addIdx + 2] - px[remIdx + 2];
                    }
                }

                // Vertical pass back to px
                for (int x = 0; x < w; x++)
                {
                    int xOff = x * 4;
                    int sumB = 0, sumG = 0, sumR = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int cy = ClampInt(k, 0, h - 1);
                        int idx = cy * w * 4 + xOff;
                        sumB += tmp[idx];
                        sumG += tmp[idx + 1];
                        sumR += tmp[idx + 2];
                    }

                    for (int y = 0; y < h; y++)
                    {
                        int dst = y * w * 4 + xOff;
                        px[dst] = (byte)(sumB / window);
                        px[dst + 1] = (byte)(sumG / window);
                        px[dst + 2] = (byte)(sumR / window);
                        px[dst + 3] = 255;

                        int addY = ClampInt(y + radius + 1, 0, h - 1);
                        int remY = ClampInt(y - radius, 0, h - 1);
                        int addIdx = addY * w * 4 + xOff;
                        int remIdx = remY * w * 4 + xOff;
                        sumB += tmp[addIdx] - tmp[remIdx];
                        sumG += tmp[addIdx + 1] - tmp[remIdx + 1];
                        sumR += tmp[addIdx + 2] - tmp[remIdx + 2];
                    }
                }
            }
        }

        private static int LiftHslArgb(int redByte, int greenByte, int blueByte)
        {
            float r = redByte / 255f;
            float g = greenByte / 255f;
            float b = blueByte / 255f;

            float maxC = Math.Max(r, Math.Max(g, b));
            float minC = Math.Min(r, Math.Min(g, b));
            float lightness = (maxC + minC) * 0.5f;
            float delta = maxC - minC;

            if (delta <= 1e-6f)
            {
                float lFloor = Math.Max(lightness, MeshFloor);
                int grey = ClampByte((int)Math.Round(lFloor * 255f));
                return PackArgb(grey, grey, grey);
            }

            float denom = 1f - Math.Abs(2f * lightness - 1f);
            float sat = denom > 1e-6f ? (delta / denom) : 0f;
            float liftedSat = Clamp01(sat * MeshVibrance);
            float liftedLight = ClampRange(lightness, MeshFloor, 1f);

            float hUnit;
            if (maxC == r)
            {
                hUnit = ((g - b) / delta) % 6f;
                if (hUnit < 0f) hUnit += 6f;
            }
            else if (maxC == g)
            {
                hUnit = (b - r) / delta + 2f;
            }
            else
            {
                hUnit = (r - g) / delta + 4f;
            }

            float c = (1f - Math.Abs(2f * liftedLight - 1f)) * liftedSat;
            float x = c * (1f - Math.Abs((hUnit % 2f) - 1f));
            float m = liftedLight - c * 0.5f;

            float rf, gf, bf;
            if (hUnit < 1f) { rf = c; gf = x; bf = 0f; }
            else if (hUnit < 2f) { rf = x; gf = c; bf = 0f; }
            else if (hUnit < 3f) { rf = 0f; gf = c; bf = x; }
            else if (hUnit < 4f) { rf = 0f; gf = x; bf = c; }
            else if (hUnit < 5f) { rf = x; gf = 0f; bf = c; }
            else { rf = c; gf = 0f; bf = x; }

            return PackArgb(
                ClampByte((int)Math.Round((rf + m) * 255f)),
                ClampByte((int)Math.Round((gf + m) * 255f)),
                ClampByte((int)Math.Round((bf + m) * 255f)));
        }

        private static int LerpArgb(int from, int to, float t)
        {
            if (t <= 0f) return from;
            if (t >= 1f) return to;
            int r0 = (from >> 16) & 0xFF, r1 = (to >> 16) & 0xFF;
            int g0 = (from >> 8) & 0xFF, g1 = (to >> 8) & 0xFF;
            int b0 = from & 0xFF, b1 = to & 0xFF;
            return PackArgb(
                ClampByte((int)Math.Round(r0 + (r1 - r0) * t)),
                ClampByte((int)Math.Round(g0 + (g1 - g0) * t)),
                ClampByte((int)Math.Round(b0 + (b1 - b0) * t)));
        }

        private static int PackArgb(int r, int g, int b)
        {
            return (0xFF << 24) | (r << 16) | (g << 8) | b;
        }

        private static float Smoothstep(float t)
        {
            float x = Clamp01(t);
            return x * x * (3f - 2f * x);
        }

        private static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
        private static float ClampRange(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }
        private static int ClampInt(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }
        private static int ClampByte(int v) { return v < 0 ? 0 : (v > 255 ? 255 : v); }
    }
}
