using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class AppleMusicMeshGeneratorTests
    {
        private static byte[] MakeSolidBgra(int w, int h, byte b, byte g, byte r)
        {
            byte[] px = new byte[w * h * 4];
            for (int i = 0; i < px.Length; i += 4)
            {
                px[i] = b;
                px[i + 1] = g;
                px[i + 2] = r;
                px[i + 3] = 255;
            }
            return px;
        }

        [TestMethod]
        public void BuildMeshFromBgraPixels_InvalidInput_ReturnsNull()
        {
            Assert.IsNull(AppleMusicMeshGenerator.BuildMeshFromBgraPixels(null, 120, 120, 42));
            Assert.IsNull(AppleMusicMeshGenerator.BuildMeshFromBgraPixels(new byte[16], 0, 120, 42));
            Assert.IsNull(AppleMusicMeshGenerator.BuildMeshFromBgraPixels(new byte[16], 120, 120, 42));
        }

        [TestMethod]
        public void BuildMeshFromBgraPixels_TopLuminance_ReflectsTopBandBrightness()
        {
            int w = 24, h = 24;
            byte[] split = new byte[w * h * 4];
            // Top half pure white, bottom half pure black -> TopLuminance near 1.0
            for (int y = 0; y < h; y++)
            {
                byte c = (y < h / 2) ? (byte)255 : (byte)0;
                for (int x = 0; x < w; x++)
                {
                    int k = (y * w + x) * 4;
                    split[k] = c;
                    split[k + 1] = c;
                    split[k + 2] = c;
                    split[k + 3] = 255;
                }
            }

            var meshWhiteTop = AppleMusicMeshGenerator.BuildMeshFromBgraPixels(split, w, h, 123);
            Assert.IsNotNull(meshWhiteTop);
            Assert.IsTrue(meshWhiteTop.TopLuminance > 0.9f, "Expected bright top band luminance, got " + meshWhiteTop.TopLuminance);

            byte[] darkTop = MakeSolidBgra(w, h, 0, 0, 0);
            var meshDarkTop = AppleMusicMeshGenerator.BuildMeshFromBgraPixels(darkTop, w, h, 123);
            Assert.IsNotNull(meshDarkTop);
            Assert.IsTrue(meshDarkTop.TopLuminance < 0.05f);
            // Black still lifts above MESH_FLOOR (~0.045 -> byte ~11)
            Assert.IsTrue(meshDarkTop.MeshBgraPixels[0] >= 8);
        }

        [TestMethod]
        public void BuildMeshFromBgraPixels_SameSeedIsDeterministic_AndHasExpectedDimensions()
        {
            int w = 48, h = 48;
            byte[] grad = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int k = (y * w + x) * 4;
                    grad[k] = (byte)(x * 4);
                    grad[k + 1] = (byte)(y * 5);
                    grad[k + 2] = 180;
                    grad[k + 3] = 255;
                }
            }

            var m1 = AppleMusicMeshGenerator.BuildMeshFromBgraPixels(grad, w, h, 999);
            var m2 = AppleMusicMeshGenerator.BuildMeshFromBgraPixels(grad, w, h, 999);
            Assert.AreEqual(48, m1.Width);
            Assert.AreEqual(84, m1.Height);
            Assert.AreEqual(48 * 84 * 4, m1.MeshBgraPixels.Length);
            CollectionAssert.AreEqual(m1.MeshBgraPixels, m2.MeshBgraPixels);
        }
    }
}
