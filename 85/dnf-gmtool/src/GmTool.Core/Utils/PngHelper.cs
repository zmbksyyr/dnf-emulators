using System;
using System.IO;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// Minimal pure .NET 3.5 RGBA->PNG encoder (matches backend/npk/png.py).
    /// </summary>
    public static class PngHelper
    {
        public static byte[] EncodeRgba(int width, int height, byte[] rgba)
        {
            if (width <= 0 || height <= 0) throw new ArgumentException("Invalid PNG dimensions");
            int expected = width * height * 4;
            if (rgba == null || rgba.Length != expected)
            {
                throw new ArgumentException(string.Format("Expected {0} RGBA bytes, got {1}", expected, rgba == null ? 0 : rgba.Length));
            }

            int stride = width * 4;
            byte[] scanlines = new byte[height * (stride + 1)];
            for (int y = 0; y < height; y++)
            {
                int dstOff = y * (stride + 1);
                scanlines[dstOff] = 0; // filter None
                Buffer.BlockCopy(rgba, y * stride, scanlines, dstOff + 1, stride);
            }

            byte[] ihdr = new byte[13];
            WriteBE32(ihdr, 0, (uint)width);
            WriteBE32(ihdr, 4, (uint)height);
            ihdr[8] = 8; // bit depth
            ihdr[9] = 6; // RGBA
            ihdr[10] = 0;
            ihdr[11] = 0;
            ihdr[12] = 0;

            byte[] idat = ZlibHelper.Compress(scanlines);

            using (var ms = new MemoryStream())
            {
                byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
                ms.Write(sig, 0, sig.Length);
                WriteChunk(ms, new byte[] { (byte)'I', (byte)'H', (byte)'D', (byte)'R' }, ihdr);
                WriteChunk(ms, new byte[] { (byte)'I', (byte)'D', (byte)'A', (byte)'T' }, idat);
                WriteChunk(ms, new byte[] { (byte)'I', (byte)'E', (byte)'N', (byte)'D' }, new byte[0]);
                return ms.ToArray();
            }
        }

        private static void WriteChunk(Stream s, byte[] kind, byte[] payload)
        {
            byte[] len = new byte[4];
            WriteBE32(len, 0, (uint)payload.Length);
            s.Write(len, 0, 4);
            s.Write(kind, 0, 4);
            if (payload.Length > 0) s.Write(payload, 0, payload.Length);

            byte[] crcInput = new byte[4 + payload.Length];
            Buffer.BlockCopy(kind, 0, crcInput, 0, 4);
            if (payload.Length > 0) Buffer.BlockCopy(payload, 0, crcInput, 4, payload.Length);
            uint crc = ZlibHelper.ComputeCrc32(crcInput);
            byte[] crcBytes = new byte[4];
            WriteBE32(crcBytes, 0, crc);
            s.Write(crcBytes, 0, 4);
        }

        private static void WriteBE32(byte[] b, int off, uint v)
        {
            b[off] = (byte)((v >> 24) & 0xFF);
            b[off + 1] = (byte)((v >> 16) & 0xFF);
            b[off + 2] = (byte)((v >> 8) & 0xFF);
            b[off + 3] = (byte)(v & 0xFF);
        }
    }
}
