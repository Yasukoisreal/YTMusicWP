using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;

namespace YTMusicWP.Services
{
    /// <summary>
    /// Pure C# MP4/M4A ISO Base Media File Format metadata tagger.
    /// Injects an iTunes-compatible 'udta' box (moov -> udta -> meta -> ilst)
    /// containing Title (©nam), Artist (©ART), Album (©alb), and Cover Art (covr).
    /// Dynamically shifts sample chunk offsets in 'stco' and 'co64' when 'moov' precedes 'mdat'.
    /// </summary>
    public static class M4aMetadataWriter
    {
        public static async Task<bool> WriteMetadataAsync(
            StorageFile targetFile,
            string title,
            string artist,
            string album,
            byte[] coverBytes)
        {
            if (targetFile == null) return false;

            StorageFile tempFile = null;
            try
            {
                // 1. Build udta box in memory
                byte[] udtaBox = BuildUdtaBox(title, artist, album, coverBytes);
                if (udtaBox == null || udtaBox.Length == 0) return false;

                // 2. Open source file stream
                using (var winrtSrcStream = await targetFile.OpenReadAsync())
                using (var srcStream = winrtSrcStream.AsStreamForRead())
                {
                    long fileSize = srcStream.Length;
                    if (fileSize < 64) return false;

                    long moovOffset = -1;
                    long moovSize = 0;
                    long mdatOffset = -1;
                    long mdatSize = 0;

                    byte[] headerBuf = new byte[8];
                    while (srcStream.Position + 8 <= fileSize)
                    {
                        long curPos = srcStream.Position;
                        int read = await srcStream.ReadAsync(headerBuf, 0, 8);
                        if (read < 8) break;

                        uint bSize = ReadUInt32BE(headerBuf, 0);
                        long actualBoxSize = bSize;

                        if (bSize == 1) // 64-bit box size
                        {
                            byte[] extBuf = new byte[8];
                            if (await srcStream.ReadAsync(extBuf, 0, 8) < 8) break;
                            actualBoxSize = (long)ReadUInt64BE(extBuf, 0);
                        }
                        else if (bSize == 0) // Box extends to end of file
                        {
                            actualBoxSize = fileSize - curPos;
                        }

                        if (actualBoxSize < 8) break;

                        // Check fourcc
                        if (headerBuf[4] == 'm' && headerBuf[5] == 'o' && headerBuf[6] == 'o' && headerBuf[7] == 'v')
                        {
                            moovOffset = curPos;
                            moovSize = actualBoxSize;
                        }
                        else if (headerBuf[4] == 'm' && headerBuf[5] == 'd' && headerBuf[6] == 'a' && headerBuf[7] == 't')
                        {
                            mdatOffset = curPos;
                            mdatSize = actualBoxSize;
                        }

                        long nextPos = curPos + actualBoxSize;
                        if (nextPos >= fileSize || nextPos <= curPos) break;
                        srcStream.Seek(nextPos, SeekOrigin.Begin);
                    }

                    if (moovOffset < 0 || moovSize <= 8 || moovSize > 2 * 1024 * 1024)
                    {
                        // moov not found or unreasonably large for audio metadata
                        return false;
                    }

                    // 3. Read moov box into memory
                    srcStream.Seek(moovOffset, SeekOrigin.Begin);
                    byte[] moovBytes = new byte[moovSize];
                    int moovRead = 0;
                    while (moovRead < moovSize)
                    {
                        int r = await srcStream.ReadAsync(moovBytes, moovRead, (int)moovSize - moovRead);
                        if (r <= 0) break;
                        moovRead += r;
                    }
                    if (moovRead < moovSize) return false;

                    // 4. Check if moov already contains an existing udta box
                    int oldUdtaOffsetInMoov = -1;
                    int oldUdtaSize = 0;
                    int subPos = 8; // skip moov header (size + 'moov')
                    while (subPos + 8 <= moovBytes.Length)
                    {
                        uint subSize = ReadUInt32BE(moovBytes, subPos);
                        if (subSize < 8 || subPos + subSize > moovBytes.Length) break;

                        if (moovBytes[subPos + 4] == 'u' && moovBytes[subPos + 5] == 'd' &&
                            moovBytes[subPos + 6] == 't' && moovBytes[subPos + 7] == 'a')
                        {
                            oldUdtaOffsetInMoov = subPos;
                            oldUdtaSize = (int)subSize;
                            break;
                        }
                        subPos += (int)subSize;
                    }

                    long delta = (long)udtaBox.Length - oldUdtaSize;

                    // 5. If moov comes before mdat, shift stco/co64 sample chunk offsets
                    if (moovOffset < mdatOffset && delta != 0)
                    {
                        ShiftSampleOffsets(moovBytes, mdatOffset, delta);
                    }

                    // 6. Update moov 4-byte size (stco/co64 offsets were shifted above)
                    uint newMoovSize = (uint)(moovSize + delta);
                    WriteUInt32BE(moovBytes, 0, newMoovSize);

                    // 7. Write updated file to temporary file without allocating a second multi-MB moov buffer on LOH
                    string tempName = targetFile.Name + ".tagging";
                    tempFile = await ApplicationData.Current.LocalFolder.CreateFileAsync(tempName, CreationCollisionOption.ReplaceExisting);

                    using (var winrtDstStream = await tempFile.OpenAsync(FileAccessMode.ReadWrite))
                    using (var dstStream = winrtDstStream.AsStreamForWrite())
                    {
                        // Write everything before moov
                        srcStream.Seek(0, SeekOrigin.Begin);
                        byte[] copyBuf = new byte[64 * 1024];
                        long bytesBeforeMoov = moovOffset;
                        while (bytesBeforeMoov > 0)
                        {
                            int toRead = (int)Math.Min(copyBuf.Length, bytesBeforeMoov);
                            int r = await srcStream.ReadAsync(copyBuf, 0, toRead);
                            if (r <= 0) break;
                            await dstStream.WriteAsync(copyBuf, 0, r);
                            bytesBeforeMoov -= r;
                        }

                        // Write updated moov + udta directly in segments
                        if (oldUdtaOffsetInMoov >= 0)
                        {
                            if (oldUdtaOffsetInMoov > 0)
                            {
                                await dstStream.WriteAsync(moovBytes, 0, oldUdtaOffsetInMoov);
                            }
                            await dstStream.WriteAsync(udtaBox, 0, udtaBox.Length);
                            int postOldUdtaOffset = oldUdtaOffsetInMoov + oldUdtaSize;
                            int tailLen = (int)moovSize - postOldUdtaOffset;
                            if (tailLen > 0)
                            {
                                await dstStream.WriteAsync(moovBytes, postOldUdtaOffset, tailLen);
                            }
                        }
                        else
                        {
                            await dstStream.WriteAsync(moovBytes, 0, (int)moovSize);
                            await dstStream.WriteAsync(udtaBox, 0, udtaBox.Length);
                        }
                        moovBytes = null;

                        // Write everything after moov
                        srcStream.Seek(moovOffset + moovSize, SeekOrigin.Begin);
                        long bytesAfterMoov = fileSize - (moovOffset + moovSize);
                        while (bytesAfterMoov > 0)
                        {
                            int toRead = (int)Math.Min(copyBuf.Length, bytesAfterMoov);
                            int r = await srcStream.ReadAsync(copyBuf, 0, toRead);
                            if (r <= 0) break;
                            await dstStream.WriteAsync(copyBuf, 0, r);
                            bytesAfterMoov -= r;
                        }
                        await dstStream.FlushAsync();
                    }
                }

                // 9. Atomic replace
                await tempFile.MoveAndReplaceAsync(targetFile);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[M4aMetadataWriter] WriteMetadataAsync error: " + ex.Message);
                if (tempFile != null)
                {
                    try { await tempFile.DeleteAsync(); } catch { }
                }
                return false;
            }
        }

        private static void ShiftSampleOffsets(byte[] moovBytes, long mdatOffset, long delta)
        {
            if (moovBytes == null || moovBytes.Length < 8) return;
            // Walk only container boxes along moov -> trak -> mdia -> minf -> stbl so random bytes
            // in metadata/udta matching "stco"/"co64" are never misinterpreted as sample tables.
            ShiftOffsetsInContainer(moovBytes, 8, moovBytes.Length, mdatOffset, delta, false);
        }

        private static string ReadAscii4(byte[] buf, int offset)
        {
            return new string(new[]
            {
                (char)buf[offset],
                (char)buf[offset + 1],
                (char)buf[offset + 2],
                (char)buf[offset + 3]
            });
        }

        private static void ShiftOffsetsInContainer(byte[] buf, int start, int end, long mdatOffset, long delta, bool inStbl)
        {
            int pos = start;
            while (pos + 8 <= end)
            {
                uint boxSize = ReadUInt32BE(buf, pos);
                string boxType = ReadAscii4(buf, pos + 4);
                int headerSize = 8;
                long actualSize;

                if (boxSize == 1)
                {
                    if (pos + 16 > end) break;
                    ulong extSize = ReadUInt64BE(buf, pos + 8);
                    if (extSize < 16 || extSize > (ulong)(end - pos)) break;
                    actualSize = (long)extSize;
                    headerSize = 16;
                }
                else if (boxSize == 0)
                {
                    actualSize = end - pos;
                }
                else
                {
                    if (boxSize < 8 || pos + (long)boxSize > end) break;
                    actualSize = boxSize;
                }

                int childStart = pos + headerSize;
                int childEnd = pos + (int)actualSize;

                if (boxType == "trak" || boxType == "mdia" || boxType == "minf")
                {
                    ShiftOffsetsInContainer(buf, childStart, childEnd, mdatOffset, delta, false);
                }
                else if (boxType == "stbl")
                {
                    ShiftOffsetsInContainer(buf, childStart, childEnd, mdatOffset, delta, true);
                }
                else if (inStbl && boxType == "stco" && childStart + 8 <= childEnd)
                {
                    uint entryCount = ReadUInt32BE(buf, childStart + 4);
                    int offsetStart = childStart + 8;
                    long tableBytes = (long)entryCount * 4L;
                    if (offsetStart + tableBytes <= childEnd)
                    {
                        for (uint e = 0; e < entryCount; e++)
                        {
                            int curOffPos = offsetStart + (int)(e * 4);
                            uint offsetVal = ReadUInt32BE(buf, curOffPos);
                            if (offsetVal >= (uint)mdatOffset)
                            {
                                offsetVal = (uint)((long)offsetVal + delta);
                                WriteUInt32BE(buf, curOffPos, offsetVal);
                            }
                        }
                    }
                }
                else if (inStbl && boxType == "co64" && childStart + 8 <= childEnd)
                {
                    uint entryCount = ReadUInt32BE(buf, childStart + 4);
                    int offsetStart = childStart + 8;
                    long tableBytes = (long)entryCount * 8L;
                    if (offsetStart + tableBytes <= childEnd)
                    {
                        for (uint e = 0; e < entryCount; e++)
                        {
                            int curOffPos = offsetStart + (int)(e * 8);
                            ulong offsetVal = ReadUInt64BE(buf, curOffPos);
                            if (offsetVal >= (ulong)mdatOffset)
                            {
                                offsetVal = (ulong)((long)offsetVal + delta);
                                WriteUInt64BE(buf, curOffPos, offsetVal);
                            }
                        }
                    }
                }

                pos = childEnd;
            }
        }

        private static byte[] BuildUdtaBox(string title, string artist, string album, byte[] coverBytes)
        {
            byte[] titleBytes = !string.IsNullOrEmpty(title) ? Encoding.UTF8.GetBytes(title) : null;
            byte[] artistBytes = !string.IsNullOrEmpty(artist) ? Encoding.UTF8.GetBytes(artist) : null;
            string albumName = string.IsNullOrEmpty(album) ? "YTMusicWP" : album;
            byte[] albumBytes = Encoding.UTF8.GetBytes(albumName);

            // Each tag atom = 8 (tag header) + 16 (data box header) + payload length = 24 + payload.Length
            int ilstPayloadSize = 0;
            if (titleBytes != null) ilstPayloadSize += 24 + titleBytes.Length;
            if (artistBytes != null) ilstPayloadSize += 24 + artistBytes.Length;
            ilstPayloadSize += 24 + albumBytes.Length;
            if (coverBytes != null && coverBytes.Length > 0) ilstPayloadSize += 24 + coverBytes.Length;

            int ilstSize = 8 + ilstPayloadSize;
            const int hdlrSize = 33;
            int metaSize = 12 + hdlrSize + ilstSize;
            int udtaSize = 8 + metaSize;

            // Single allocation instead of 6-7 chained LOH copies when coverBytes > 85 KB
            byte[] udtaBox = new byte[udtaSize];
            int pos = 0;

            WriteBoxHeader(udtaBox, ref pos, udtaSize, (byte)'u', (byte)'d', (byte)'t', (byte)'a');
            WriteBoxHeader(udtaBox, ref pos, metaSize, (byte)'m', (byte)'e', (byte)'t', (byte)'a');
            pos += 4; // FullBox version + flags = 0

            // hdlr box (33 bytes)
            WriteBoxHeader(udtaBox, ref pos, hdlrSize, (byte)'h', (byte)'d', (byte)'l', (byte)'r');
            pos += 8; // version/flags (4) + pre_defined (4) = 0
            udtaBox[pos++] = (byte)'m'; udtaBox[pos++] = (byte)'d'; udtaBox[pos++] = (byte)'i'; udtaBox[pos++] = (byte)'r';
            udtaBox[pos++] = (byte)'a'; udtaBox[pos++] = (byte)'p'; udtaBox[pos++] = (byte)'p'; udtaBox[pos++] = (byte)'l';
            pos += 9; // reserved (8) + name (1) = 0

            // ilst box
            WriteBoxHeader(udtaBox, ref pos, ilstSize, (byte)'i', (byte)'l', (byte)'s', (byte)'t');
            if (titleBytes != null)
                WriteTagAtom(udtaBox, ref pos, 0xA9, (byte)'n', (byte)'a', (byte)'m', titleBytes, 1u);
            if (artistBytes != null)
                WriteTagAtom(udtaBox, ref pos, 0xA9, (byte)'A', (byte)'R', (byte)'T', artistBytes, 1u);
            WriteTagAtom(udtaBox, ref pos, 0xA9, (byte)'a', (byte)'l', (byte)'b', albumBytes, 1u);
            if (coverBytes != null && coverBytes.Length > 0)
            {
                bool isPng = coverBytes.Length > 4 && coverBytes[0] == 0x89 && coverBytes[1] == 0x50 && coverBytes[2] == 0x4E && coverBytes[3] == 0x47;
                WriteTagAtom(udtaBox, ref pos, (byte)'c', (byte)'o', (byte)'v', (byte)'r', coverBytes, isPng ? 14u : 13u);
            }

            return udtaBox;
        }

        private static void WriteBoxHeader(byte[] buf, ref int pos, int size, byte b0, byte b1, byte b2, byte b3)
        {
            WriteUInt32BE(buf, pos, (uint)size);
            buf[pos + 4] = b0;
            buf[pos + 5] = b1;
            buf[pos + 6] = b2;
            buf[pos + 7] = b3;
            pos += 8;
        }

        private static void WriteTagAtom(byte[] buf, ref int pos, byte t0, byte t1, byte t2, byte t3, byte[] payload, uint typeFlags)
        {
            int dataSize = 16 + payload.Length;
            int tagSize = 8 + dataSize;
            WriteBoxHeader(buf, ref pos, tagSize, t0, t1, t2, t3);
            WriteBoxHeader(buf, ref pos, dataSize, (byte)'d', (byte)'a', (byte)'t', (byte)'a');
            buf[pos] = 0;
            buf[pos + 1] = (byte)((typeFlags >> 16) & 0xFF);
            buf[pos + 2] = (byte)((typeFlags >> 8) & 0xFF);
            buf[pos + 3] = (byte)(typeFlags & 0xFF);
            // pos+4..pos+7 locale = 0
            pos += 8;
            Buffer.BlockCopy(payload, 0, buf, pos, payload.Length);
            pos += payload.Length;
        }

        private static uint ReadUInt32BE(byte[] data, int offset)
        {
            return (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
        }

        private static void WriteUInt32BE(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)((value >> 24) & 0xFF);
            data[offset + 1] = (byte)((value >> 16) & 0xFF);
            data[offset + 2] = (byte)((value >> 8) & 0xFF);
            data[offset + 3] = (byte)(value & 0xFF);
        }

        private static ulong ReadUInt64BE(byte[] data, int offset)
        {
            return ((ulong)data[offset] << 56) |
                   ((ulong)data[offset + 1] << 48) |
                   ((ulong)data[offset + 2] << 40) |
                   ((ulong)data[offset + 3] << 32) |
                   ((ulong)data[offset + 4] << 24) |
                   ((ulong)data[offset + 5] << 16) |
                   ((ulong)data[offset + 6] << 8) |
                   (ulong)data[offset + 7];
        }

        private static void WriteUInt64BE(byte[] data, int offset, ulong value)
        {
            data[offset] = (byte)((value >> 56) & 0xFF);
            data[offset + 1] = (byte)((value >> 48) & 0xFF);
            data[offset + 2] = (byte)((value >> 40) & 0xFF);
            data[offset + 3] = (byte)((value >> 32) & 0xFF);
            data[offset + 4] = (byte)((value >> 24) & 0xFF);
            data[offset + 5] = (byte)((value >> 16) & 0xFF);
            data[offset + 6] = (byte)((value >> 8) & 0xFF);
            data[offset + 7] = (byte)(value & 0xFF);
        }
    }
}
