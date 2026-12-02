using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.UI.Xaml.Media.Imaging;
using Lumia.Imaging;
using Lumia.Imaging.Adjustments;
using Lumia.Imaging.Transforms;

namespace YTMusicWP.Services
{
    internal static class LumiaBlurHelper
    {
        private static int MaxCacheSize => MemoryHelper.IsLowMemoryDevice ? 2 : 6;

        // LRU cache: max 6 entries keyed by canonical URL
        private static readonly string[] _cacheKeys = new string[6];
        private static readonly WriteableBitmap[] _cacheValues = new WriteableBitmap[6];

        // Faded artwork cache: max 6 entries
        private static readonly string[] _fadedCacheKeys = new string[6];
        private static readonly WriteableBitmap[] _fadedCacheValues = new WriteableBitmap[6];

        // Mesh backdrop cache: max 6 entries (tiny ~16KB bitmaps + topLuminance)
        private static readonly string[] _meshCacheKeys = new string[6];
        private static readonly WriteableBitmap[] _meshCacheValues = new WriteableBitmap[6];
        private static readonly float[] _meshTopLuminances = new float[6];

        public static void ClearCache()
        {
            Array.Clear(_cacheKeys, 0, _cacheKeys.Length);
            Array.Clear(_cacheValues, 0, _cacheValues.Length);
            Array.Clear(_fadedCacheKeys, 0, _fadedCacheKeys.Length);
            Array.Clear(_fadedCacheValues, 0, _fadedCacheValues.Length);
            Array.Clear(_meshCacheKeys, 0, _meshCacheKeys.Length);
            Array.Clear(_meshCacheValues, 0, _meshCacheValues.Length);
            Array.Clear(_meshTopLuminances, 0, _meshTopLuminances.Length);
        }

        private static string NormalizeKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            try
            {
                return MainPage.GetAppleMusicThumbnail(key);
            }
            catch
            {
                return key;
            }
        }

        public static WriteableBitmap GetCached(string key)
        {
            string normKey = NormalizeKey(key);
            int max = MaxCacheSize;
            for (int i = 0; i < max; i++)
            {
                if (_cacheKeys[i] == normKey && _cacheValues[i] != null)
                {
                    var val = _cacheValues[i];
                    if (i > 0)
                    {
                        for (int j = i; j > 0; j--)
                        {
                            _cacheKeys[j] = _cacheKeys[j - 1];
                            _cacheValues[j] = _cacheValues[j - 1];
                        }
                        _cacheKeys[0] = normKey;
                        _cacheValues[0] = val;
                    }
                    return val;
                }
            }
            return null;
        }

        public static void PutCache(string key, WriteableBitmap bitmap)
        {
            if (string.IsNullOrEmpty(key) || bitmap == null) return;
            string normKey = NormalizeKey(key);
            int max = MaxCacheSize;

            int existingIdx = -1;
            for (int i = 0; i < max; i++)
            {
                if (_cacheKeys[i] == normKey)
                {
                    existingIdx = i;
                    break;
                }
            }

            int end = (existingIdx != -1) ? existingIdx : Math.Min(max - 1, _cacheKeys.Length - 1);
            for (int j = end; j > 0; j--)
            {
                _cacheKeys[j] = _cacheKeys[j - 1];
                _cacheValues[j] = _cacheValues[j - 1];
            }
            _cacheKeys[0] = normKey;
            _cacheValues[0] = bitmap;
        }

        public static WriteableBitmap GetCachedFaded(string key)
        {
            string normKey = NormalizeKey(key);
            int max = MaxCacheSize;
            for (int i = 0; i < max; i++)
            {
                if (_fadedCacheKeys[i] == normKey && _fadedCacheValues[i] != null)
                {
                    var val = _fadedCacheValues[i];
                    if (i > 0)
                    {
                        for (int j = i; j > 0; j--)
                        {
                            _fadedCacheKeys[j] = _fadedCacheKeys[j - 1];
                            _fadedCacheValues[j] = _fadedCacheValues[j - 1];
                        }
                        _fadedCacheKeys[0] = normKey;
                        _fadedCacheValues[0] = val;
                    }
                    return val;
                }
            }
            return null;
        }

        public static void PutCachedFaded(string key, WriteableBitmap bitmap)
        {
            if (string.IsNullOrEmpty(key) || bitmap == null) return;
            string normKey = NormalizeKey(key);
            int max = MaxCacheSize;

            int existingIdx = -1;
            for (int i = 0; i < max; i++)
            {
                if (_fadedCacheKeys[i] == normKey)
                {
                    existingIdx = i;
                    break;
                }
            }

            int end = (existingIdx != -1) ? existingIdx : Math.Min(max - 1, _fadedCacheKeys.Length - 1);
            for (int j = end; j > 0; j--)
            {
                _fadedCacheKeys[j] = _fadedCacheKeys[j - 1];
                _fadedCacheValues[j] = _fadedCacheValues[j - 1];
            }
            _fadedCacheKeys[0] = normKey;
            _fadedCacheValues[0] = bitmap;
        }

        public static WriteableBitmap GetCachedMesh(string key, out float topLuminance)
        {
            topLuminance = 0.5f;
            string normKey = NormalizeKey(key);
            int max = MaxCacheSize;
            for (int i = 0; i < max; i++)
            {
                if (_meshCacheKeys[i] == normKey && _meshCacheValues[i] != null)
                {
                    var val = _meshCacheValues[i];
                    float lum = _meshTopLuminances[i];
                    if (i > 0)
                    {
                        for (int j = i; j > 0; j--)
                        {
                            _meshCacheKeys[j] = _meshCacheKeys[j - 1];
                            _meshCacheValues[j] = _meshCacheValues[j - 1];
                            _meshTopLuminances[j] = _meshTopLuminances[j - 1];
                        }
                        _meshCacheKeys[0] = normKey;
                        _meshCacheValues[0] = val;
                        _meshTopLuminances[0] = lum;
                    }
                    topLuminance = lum;
                    return val;
                }
            }
            return null;
        }

        public static void PutCachedMesh(string key, WriteableBitmap bitmap, float topLuminance)
        {
            if (string.IsNullOrEmpty(key) || bitmap == null) return;
            string normKey = NormalizeKey(key);
            int max = MaxCacheSize;

            int existingIdx = -1;
            for (int i = 0; i < max; i++)
            {
                if (_meshCacheKeys[i] == normKey)
                {
                    existingIdx = i;
                    break;
                }
            }

            int end = (existingIdx != -1) ? existingIdx : Math.Min(max - 1, _meshCacheKeys.Length - 1);
            for (int j = end; j > 0; j--)
            {
                _meshCacheKeys[j] = _meshCacheKeys[j - 1];
                _meshCacheValues[j] = _meshCacheValues[j - 1];
                _meshTopLuminances[j] = _meshTopLuminances[j - 1];
            }
            _meshCacheKeys[0] = normKey;
            _meshCacheValues[0] = bitmap;
            _meshTopLuminances[0] = topLuminance;
        }

        private static CropFilter GetCenterCropFilter(double srcW, double srcH)
        {
            if (srcW <= 0 || srcH <= 0 || Math.Abs(srcW - srcH) <= 2)
            {
                return null;
            }

            double ratio = srcW / srcH;
            double cropX, cropY, cropSize;

            if (Math.Abs(ratio - (4.0 / 3.0)) < 0.08)
            {
                // 4:3 YouTube letterboxed thumbnail (e.g. hqdefault.jpg 480x360 or sddefault.jpg 640x480).
                // Active 16:9 video height is srcW * 9 / 16.
                // Center-cropping removes the top & bottom black bars and yields a clean 1:1 square.
                cropSize = srcW * 9.0 / 16.0;
                cropX = (srcW - cropSize) / 2.0;
                cropY = (srcH - cropSize) / 2.0;
            }
            else if (ratio > 1.0)
            {
                // Landscape / 16:9 image (e.g. mqdefault.jpg 320x180, maxresdefault 1280x720, or Google CDN video).
                // Center-crop to 1:1 square using full height.
                cropSize = srcH;
                cropX = (srcW - cropSize) / 2.0;
                cropY = 0;
            }
            else
            {
                // Portrait image: crop to 1:1 square from top.
                cropSize = srcW;
                cropX = 0;
                cropY = 0;
            }

            return new CropFilter(new Windows.Foundation.Rect(cropX, cropY, cropSize, cropSize));
        }

        /// <summary>
        /// Renders a blurred version of the source image at the specified dimensions.
        /// Uses Lumia Imaging SDK BlurFilter for ARM NEON-accelerated blur.
        /// Typical usage: 120×200 target with kernelSize=80 for frosted backdrop.
        /// </summary>
        public static async Task<WriteableBitmap> RenderBlurredAsync(
            Stream source, int targetWidth, int targetHeight, int kernelSize)
        {
            if (source == null || targetWidth <= 0 || targetHeight <= 0) return null;
            if (source.CanSeek) source.Position = 0;
            var bitmap = new WriteableBitmap(targetWidth, targetHeight);
            using (var imageSource = new StreamImageSource(source))
            {
                var info = await imageSource.GetInfoAsync();
                var cropFilter = GetCenterCropFilter(info.ImageSize.Width, info.ImageSize.Height);

                using (var filterEffect = new FilterEffect(imageSource))
                {
                    if (cropFilter != null)
                    {
                        filterEffect.Filters = new IFilter[]
                        {
                            cropFilter,
                            new BlurFilter(kernelSize),
                            new BlurFilter(kernelSize),
                            new BlurFilter(kernelSize)
                        };
                    }
                    else
                    {
                        filterEffect.Filters = new IFilter[]
                        {
                            new BlurFilter(kernelSize),
                            new BlurFilter(kernelSize),
                            new BlurFilter(kernelSize)
                        };
                    }

                    using (var renderer = new WriteableBitmapRenderer(filterEffect, bitmap, OutputOption.Stretch))
                    {
                        await renderer.RenderAsync();
                    }
                }
            }
            bitmap.Invalidate();
            return bitmap;
        }

        /// <summary>
        /// Renders the source image with the bottom portion dissolved using a smooth cosine alpha fade.
        /// This allows the sharp album artwork to seamlessly blend into the blurred backdrop behind it.
        /// </summary>
        public static async Task<WriteableBitmap> RenderFadedArtworkAsync(
            Stream source, int targetWidth, int targetHeight, int fadeHeight, int fadeEndY = 0)
        {
            if (source == null || targetWidth <= 0 || targetHeight <= 0) return null;
            if (source.CanSeek) source.Position = 0;
            var bitmap = new WriteableBitmap(targetWidth, targetHeight);
            using (var imageSource = new StreamImageSource(source))
            {
                var info = await imageSource.GetInfoAsync();
                var cropFilter = GetCenterCropFilter(info.ImageSize.Width, info.ImageSize.Height);

                if (cropFilter != null)
                {
                    using (var filterEffect = new FilterEffect(imageSource))
                    {
                        filterEffect.Filters = new IFilter[] { cropFilter };
                        using (var renderer = new WriteableBitmapRenderer(filterEffect, bitmap, OutputOption.Stretch))
                        {
                            await renderer.RenderAsync();
                        }
                    }
                }
                else
                {
                    using (var renderer = new WriteableBitmapRenderer(imageSource, bitmap, OutputOption.Stretch))
                    {
                        await renderer.RenderAsync();
                    }
                }
            }

            try
            {
                using (var pixelStream = bitmap.PixelBuffer.AsStream())
                {
                    int rowBytes = targetWidth * 4;
                    byte[] rowBuffer = new byte[rowBytes];
                    if (fadeEndY <= 0 || fadeEndY > targetHeight) fadeEndY = targetHeight;
                    int fadeStartY = Math.Max(0, fadeEndY - fadeHeight);
                    double fadeSpan = Math.Max(1.0, (double)(fadeEndY - fadeStartY));

                    for (int y = fadeStartY; y < targetHeight; y++)
                    {
                        long rowOffset = (long)y * rowBytes;
                        pixelStream.Seek(rowOffset, SeekOrigin.Begin);
                        int read = 0;
                        while (read < rowBytes)
                        {
                            int r = pixelStream.Read(rowBuffer, read, rowBytes - read);
                            if (r <= 0) break;
                            read += r;
                        }

                        if (read == rowBytes)
                        {
                            if (y < fadeEndY)
                            {
                                double progress = (double)(y - fadeStartY) / fadeSpan;
                                // Cosine ease: starts flat at 1.0, ends flat at 0.0 with 0 derivative at edges
                                double alpha = 0.5 * (1.0 + Math.Cos(progress * Math.PI));
                                int alphaI = (int)(alpha * 256.0);

                                for (int x = 0; x < targetWidth; x++)
                                {
                                    int idx = x * 4;
                                    // BGRA premultiplied alpha with integer shift
                                    rowBuffer[idx]     = (byte)((rowBuffer[idx] * alphaI) >> 8);     // B
                                    rowBuffer[idx + 1] = (byte)((rowBuffer[idx + 1] * alphaI) >> 8); // G
                                    rowBuffer[idx + 2] = (byte)((rowBuffer[idx + 2] * alphaI) >> 8); // R
                                    rowBuffer[idx + 3] = (byte)((rowBuffer[idx + 3] * alphaI) >> 8); // A
                                }
                            }
                            else
                            {
                                // Beyond fadeEndY: 100% transparent so bottom cutoff never reveals a sharp edge
                                Array.Clear(rowBuffer, 0, rowBytes);
                            }

                            pixelStream.Seek(rowOffset, SeekOrigin.Begin);
                            pixelStream.Write(rowBuffer, 0, rowBytes);
                        }
                    }
                    pixelStream.Flush();
                }
                bitmap.Invalidate();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[RenderFadedArtworkAsync] Pixel manipulation error: " + ex.Message);
            }

            return bitmap;
        }

        public sealed class MeshRenderResult
        {
            public WriteableBitmap Bitmap { get; set; }
            public float TopLuminance { get; set; }
        }

        /// <summary>
        /// Renders SimpMusic 2.6.0's 6x6 smoothstep HSL-lifted mesh backdrop into a compact 48x84 WriteableBitmap (~16 KB)
        /// and returns the un-lifted top band luminance (0..1) for adaptive status bar scrim opacity.
        /// </summary>
        public static async Task<MeshRenderResult> RenderMeshBackdropAsync(Stream source, int seed)
        {
            if (source == null) return null;
            if (source.CanSeek) source.Position = 0;

            const int sampleSize = 120;
            var sampleBmp = new WriteableBitmap(sampleSize, sampleSize);
            using (var imageSource = new StreamImageSource(source))
            {
                var info = await imageSource.GetInfoAsync();
                var cropFilter = GetCenterCropFilter(info.ImageSize.Width, info.ImageSize.Height);
                if (cropFilter != null)
                {
                    using (var filterEffect = new FilterEffect(imageSource))
                    {
                        filterEffect.Filters = new IFilter[] { cropFilter };
                        using (var renderer = new WriteableBitmapRenderer(filterEffect, sampleBmp, OutputOption.Stretch))
                        {
                            await renderer.RenderAsync();
                        }
                    }
                }
                else
                {
                    using (var renderer = new WriteableBitmapRenderer(imageSource, sampleBmp, OutputOption.Stretch))
                    {
                        await renderer.RenderAsync();
                    }
                }
            }

            if (sampleBmp.PixelBuffer == null) return null;
            byte[] srcPx = sampleBmp.PixelBuffer.ToArray();
            var mesh = AppleMusicMeshGenerator.BuildMeshFromBgraPixels(srcPx, sampleSize, sampleSize, seed);
            if (mesh == null) return null;

            var outBmp = new WriteableBitmap(mesh.Width, mesh.Height);
            using (var outStream = outBmp.PixelBuffer.AsStream())
            {
                outStream.Write(mesh.MeshBgraPixels, 0, mesh.MeshBgraPixels.Length);
            }
            outBmp.Invalidate();

            return new MeshRenderResult
            {
                Bitmap = outBmp,
                TopLuminance = mesh.TopLuminance
            };
        }

        /// <summary>
        /// Decodes an image stream into a 24x24 buffer (~2.3 KB) and extracts an attenuated ambient header tint.
        /// Safe for UI-thread or background execution with explicit disposal of Lumia Imaging objects.
        /// </summary>
        public static async Task<MixRgb> SampleAmbientColorAsync(Stream source)
        {
            if (source == null) return null;
            if (source.CanSeek) source.Position = 0;

            const int sampleSize = 24;
            var sampleBmp = new WriteableBitmap(sampleSize, sampleSize);
            using (var imageSource = new StreamImageSource(source))
            {
                var info = await imageSource.GetInfoAsync();
                var cropFilter = GetCenterCropFilter(info.ImageSize.Width, info.ImageSize.Height);
                if (cropFilter != null)
                {
                    using (var filterEffect = new FilterEffect(imageSource))
                    {
                        filterEffect.Filters = new IFilter[] { cropFilter };
                        using (var renderer = new WriteableBitmapRenderer(filterEffect, sampleBmp, OutputOption.Stretch))
                        {
                            await renderer.RenderAsync();
                        }
                    }
                }
                else
                {
                    using (var renderer = new WriteableBitmapRenderer(imageSource, sampleBmp, OutputOption.Stretch))
                    {
                        await renderer.RenderAsync();
                    }
                }
            }

            if (sampleBmp.PixelBuffer == null) return null;
            byte[] srcPx = sampleBmp.PixelBuffer.ToArray();
            return MixForYouRules.ComputeAmbientGlowRgb(srcPx, sampleSize, sampleSize);
        }
    }
}
