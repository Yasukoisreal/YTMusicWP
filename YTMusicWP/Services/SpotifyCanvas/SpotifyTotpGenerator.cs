using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace YTMusicWP.Services.SpotifyCanvas
{
    /// <summary>
    /// Spotify Web Player TOTP secret decoder and RFC 6238 HMAC-SHA1 OTP generator.
    /// Uses BouncyCastle HMac so the identical implementation runs on both WP8.1 and desktop .NET 4.5.2 tests.
    /// </summary>
    internal static class SpotifyTotpGenerator
    {
        public static readonly int DefaultVersion = 22;
        public static readonly int[] DefaultCipherBytes = new int[]
        {
            99, 101, 119, 123, 69, 120, 91, 123, 97, 74, 53, 48, 76, 102, 55, 69, 110, 54
        };

        /// <summary>
        /// Derives the HMAC-SHA1 key bytes from Spotify's obfuscated secret integer array.
        /// Mirrors SimpMusic SpotifyTotp: xor each element with ((index % 33) + 9), concatenate decimal digits,
        /// and use its ASCII bytes (Base32-encode + Base32-decode cancels back to the decimal ASCII bytes).
        /// </summary>
        public static byte[] DeriveKeyBytes(IList<int> cipherBytes)
        {
            if (cipherBytes == null || cipherBytes.Count == 0)
                throw new ArgumentException("cipherBytes must not be empty");

            var sb = new StringBuilder(cipherBytes.Count * 3);
            for (int i = 0; i < cipherBytes.Count; i++)
            {
                int transformed = cipherBytes[i] ^ ((i % 33) + 9);
                sb.Append(transformed.ToString(CultureInfo.InvariantCulture));
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Generates a 6-digit TOTP string for <paramref name="serverTimeSeconds"/> (30-second step).
        /// </summary>
        public static string GenerateAtServerSeconds(IList<int> cipherBytes, long serverTimeSeconds)
        {
            byte[] key = DeriveKeyBytes(cipherBytes);
            long counter = (serverTimeSeconds * 1000L) / 30000L;

            var counterBytes = new byte[8];
            ulong c = (ulong)counter;
            for (int i = 7; i >= 0; i--)
            {
                counterBytes[i] = (byte)(c & 0xFFUL);
                c >>= 8;
            }

            var hmac = new HMac(new Sha1Digest());
            hmac.Init(new KeyParameter(key));
            hmac.BlockUpdate(counterBytes, 0, counterBytes.Length);
            var hash = new byte[hmac.GetMacSize()];
            hmac.DoFinal(hash, 0);

            int offset = hash[hash.Length - 1] & 0x0F;
            int binary = ((hash[offset] & 0x7F) << 24)
                | ((hash[offset + 1] & 0xFF) << 16)
                | ((hash[offset + 2] & 0xFF) << 8)
                | (hash[offset + 3] & 0xFF);
            int otp = binary % 1000000;
            return otp.ToString("D6", CultureInfo.InvariantCulture);
        }
    }
}
