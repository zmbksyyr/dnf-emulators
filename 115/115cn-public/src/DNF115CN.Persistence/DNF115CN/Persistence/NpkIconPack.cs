using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class NpkIconPack
{
	private readonly record struct FrameInfo(
		bool IsLink, int LinkIndex, int Type, int Compressed, int Width, int Height,
		int PixelOffset, int Size, int KeyX, int KeyY, int MaxWidth, int MaxHeight,
		int DdsIndex = -1, int Left = 0, int Top = 0, int Right = 0, int Bottom = 0, int Rotated = 0);

	private readonly record struct DdsInfo(int Format, int DataOffset, int CompressedSize, int RawSize, int Width, int Height);

	private const int TypeArgb1555 = 14;

	private const int TypeArgb4444 = 15;

	private const int TypeArgb8888 = 16;

	private const int TypeLink = 17;

	private const int TypeDxt1 = 18;

	private const int TypeDxt3 = 19;

	private const int TypeDxt5 = 20;

	private const int MaxCanvas = 512;

	private readonly string _connectionString;

	private static ReadOnlySpan<byte> ImgMagic => "Neople Img File"u8;

	public int Sheets { get; }

	public NpkIconPack(string path)
	{
		if (!File.Exists(path))
		{
			throw new FileNotFoundException("Missing CN115 icon pack", path);
		}
		_connectionString = new SqliteConnectionStringBuilder
		{
			DataSource = Path.GetFullPath(path),
			Mode = SqliteOpenMode.ReadOnly,
			Pooling = true
		}.ToString();
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='complete'";
		if (sqliteCommand.ExecuteScalar() as string != "true")
		{
			throw new InvalidDataException("CN115 icon pack is incomplete");
		}
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='sheets'";
		Sheets = (int.TryParse(sqliteCommand.ExecuteScalar() as string, out var result) ? result : 0);
	}

	private SqliteConnection Open()
	{
		SqliteConnection sqliteConnection = new SqliteConnection(_connectionString);
		sqliteConnection.Open();
		return sqliteConnection;
	}

	public byte[]? Sheet(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.Length > 300)
		{
			return null;
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT bytes FROM sheet WHERE path=$path";
		sqliteCommand.Parameters.AddWithValue("$path", path.Replace('\\', '/').ToLowerInvariant());
		return sqliteCommand.ExecuteScalar() as byte[];
	}

	public byte[]? Render(string path, int frame)
	{
		byte[] array = Sheet(path);
		if (array == null)
		{
			return null;
		}
		if (!TryDecode(array, frame, new HashSet<int>(), out int width, out int height, out byte[] rgba))
		{
			return null;
		}
		return PngWriter.Write(width, height, rgba);
	}

	private static bool TryDecode(byte[] blob, int frame, HashSet<int> visiting, out int width, out int height, out byte[] rgba)
	{
		width = (height = 0);
		rgba = Array.Empty<byte>();
		if (blob.Length < 32 || frame < 0 || !((ReadOnlySpan<byte>)blob.AsSpan(0, ImgMagic.Length)).SequenceEqual(ImgMagic))
		{
			return false;
		}
		int indexSize = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(16));
		int version = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(24));
		int count = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(28));
		if (count <= 0 || count > 100000 || frame >= count || indexSize <= 0)
		{
			return false;
		}
		if (version == 2)
		{
			if (32L + indexSize > blob.Length) return false;
			return DecodeV2OrV4(blob, 32, 32L + indexSize, count, null, frame, visiting, out width, out height, out rgba);
		}
		if (version == 4)
		{
			if (blob.Length < 36) return false;
			int colorCount = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(32));
			if (colorCount < 0 || colorCount > 4096) return false;
			int frameStart = 36 + colorCount * 4;
			if ((long)frameStart + indexSize > blob.Length) return false;
			byte[] palette = blob.AsSpan(36, colorCount * 4).ToArray();
			return DecodeV2OrV4(blob, frameStart, (long)frameStart + indexSize, count, palette, frame, visiting, out width, out height, out rgba);
		}
		if (version == 5)
		{
			if (blob.Length < 44) return false;
			int ddsCount = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(32));
			int colorCount = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(40));
			if (ddsCount < 0 || ddsCount > 4096 || colorCount < 0 || colorCount > 4096) return false;
			int ddsHeaderStart = 44 + colorCount * 4;
			int frameStart = ddsHeaderStart + ddsCount * 28;
			if ((long)frameStart + indexSize > blob.Length) return false;
			byte[]? palette = colorCount > 0 ? blob.AsSpan(44, colorCount * 4).ToArray() : null;

			DdsInfo[] ddsList = new DdsInfo[ddsCount];
			long dataCursor = (long)frameStart + indexSize;
			for (int d = 0; d < ddsCount; d++)
			{
				int p = ddsHeaderStart + d * 28;
				int fmt = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p + 4));
				int compSz = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p + 12));
				int rawSz = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p + 16));
				int dw = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p + 20));
				int dh = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(p + 24));
				if (compSz < 0 || dataCursor + compSz > blob.Length) return false;
				ddsList[d] = new DdsInfo(fmt, (int)dataCursor, compSz, rawSz, dw, dh);
				dataCursor += compSz;
			}

			FrameInfo[] frames = new FrameInfo[count];
			int pos = frameStart;
			for (int i = 0; i < count; i++)
			{
				if (pos + 4 > blob.Length) return false;
				int t = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos));
				if (t == TypeLink)
				{
					if (pos + 8 > blob.Length) return false;
					frames[i] = new FrameInfo(true, BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 4)), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
					pos += 8;
				}
				else if (t is TypeDxt1 or TypeDxt3 or TypeDxt5)
				{
					if (pos + 64 > blob.Length) return false;
					int comp = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 4));
					int w = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 8));
					int h = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 12));
					int sz = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 16));
					int kx = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 20));
					int ky = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 24));
					int mw = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 28));
					int mh = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 32));
					int ddsIdx = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 40));
					int left = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 44));
					int top = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 48));
					int right = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 52));
					int bottom = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 56));
					int rot = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 60));
					frames[i] = new FrameInfo(false, 0, t, comp, w, h, 0, sz, kx, ky, mw, mh, ddsIdx, left, top, right, bottom, rot);
					pos += 64;
				}
				else
				{
					if (pos + 36 > blob.Length) return false;
					int comp = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 4));
					int w = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 8));
					int h = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 12));
					int sz = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 16));
					int kx = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 20));
					int ky = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 24));
					int mw = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 28));
					int mh = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(pos + 32));
					if (sz < 0 || dataCursor + sz > blob.Length) return false;
					frames[i] = new FrameInfo(false, 0, t, comp, w, h, (int)dataCursor, sz, kx, ky, mw, mh);
					pos += 36;
					dataCursor += sz;
				}
			}
			return Materialize(blob, frames, frame, visiting, palette, ddsList, out width, out height, out rgba);
		}
		return false;
	}

	private static bool DecodeV2OrV4(byte[] blob, int frameStart, long dataStart, int count, byte[]? palette, int frame, HashSet<int> visiting, out int width, out int height, out byte[] rgba)
	{
		width = (height = 0);
		rgba = Array.Empty<byte>();
		FrameInfo[] array = new FrameInfo[count];
		int position = frameStart;
		long num4 = dataStart;
		for (int i = 0; i < count; i++)
		{
			if (position + 4 > blob.Length)
			{
				return false;
			}
			int num5 = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position));
			if (num5 == TypeLink)
			{
				if (position + 8 > blob.Length)
				{
					return false;
				}
				array[i] = new FrameInfo(IsLink: true, BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 4)), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
				position += 8;
				continue;
			}
			if (position + 36 > blob.Length)
			{
				return false;
			}
			int num6 = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 16));
			if (num6 < 0 || num4 + num6 > blob.Length)
			{
				return false;
			}
			array[i] = new FrameInfo(IsLink: false, 0, num5,
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 4)),
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 8)),
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 12)),
				(int)num4, num6,
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 20)),
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 24)),
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 28)),
				BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + 32)));
			position += 36;
			num4 += num6;
		}
		return Materialize(blob, array, frame, visiting, palette, null, out width, out height, out rgba);
	}

	private static bool Materialize(byte[] blob, FrameInfo[] frames, int index, HashSet<int> visiting, byte[]? palette, DdsInfo[]? ddsList, out int width, out int height, out byte[] rgba)
	{
		width = (height = 0);
		rgba = Array.Empty<byte>();
		if (index < 0 || index >= frames.Length || !visiting.Add(index))
		{
			return false;
		}
		FrameInfo frame = frames[index];
		if (frame.IsLink)
		{
			return Materialize(blob, frames, frame.LinkIndex, visiting, palette, ddsList, out width, out height, out rgba);
		}
		if (frame.Width <= 0 || frame.Height <= 0)
		{
			return false;
		}
		byte[]? array = frame.DdsIndex >= 0 ? PixelsFromDds(blob, frame, ddsList) : (frame.Size > 0 ? Pixels(blob, frame, palette) : null);
		if (array == null)
		{
			return false;
		}
		int num = ((frame.MaxWidth > 0) ? frame.MaxWidth : frame.Width);
		int num2 = ((frame.MaxHeight > 0) ? frame.MaxHeight : frame.Height);
		if (num <= 0 || num > MaxCanvas || num2 <= 0 || num2 > MaxCanvas)
		{
			num = frame.Width;
			num2 = frame.Height;
		}
		if (frame.KeyX == 0 && frame.KeyY == 0 && num == frame.Width && num2 == frame.Height)
		{
			width = frame.Width;
			height = frame.Height;
			rgba = array;
			return true;
		}
		byte[] array2 = new byte[num * num2 * 4];
		for (int i = 0; i < frame.Height; i++)
		{
			int num3 = frame.KeyY + i;
			if (num3 < 0 || num3 >= num2)
			{
				continue;
			}
			for (int j = 0; j < frame.Width; j++)
			{
				int num4 = frame.KeyX + j;
				if (num4 >= 0 && num4 < num)
				{
					array.AsSpan((i * frame.Width + j) * 4, 4).CopyTo(array2.AsSpan((num3 * num + num4) * 4));
				}
			}
		}
		width = num;
		height = num2;
		rgba = array2;
		return true;
	}

	private static byte[]? PixelsFromDds(byte[] blob, FrameInfo frame, DdsInfo[]? ddsList)
	{
		if (ddsList == null || frame.DdsIndex < 0 || frame.DdsIndex >= ddsList.Length) return null;
		DdsInfo dds = ddsList[frame.DdsIndex];
		if (dds.Width <= 0 || dds.Height <= 0 || dds.CompressedSize <= 0) return null;
		byte[] slice = blob.AsSpan(dds.DataOffset, dds.CompressedSize).ToArray();
		byte[] raw = Inflate(slice) ?? slice;
		byte[]? atlas = DecodeSurface(raw, dds.Format, dds.Width, dds.Height);
		if (atlas == null) return null;

		int w = frame.Width;
		int h = frame.Height;
		byte[] dst = new byte[w * h * 4];
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				int sx = frame.Rotated != 0 ? (frame.Left + y) : (frame.Left + x);
				int sy = frame.Rotated != 0 ? (frame.Top + (w - 1 - x)) : (frame.Top + y);
				if (sx >= 0 && sx < dds.Width && sy >= 0 && sy < dds.Height)
				{
					atlas.AsSpan((sy * dds.Width + sx) * 4, 4).CopyTo(dst.AsSpan((y * w + x) * 4));
				}
			}
		}
		return dst;
	}

	private static byte[]? DecodeSurface(byte[] data, int format, int w, int h)
	{
		int pixels = w * h;
		if (format == TypeArgb8888)
		{
			if (data.Length < pixels * 4) return null;
			byte[] o = new byte[pixels * 4];
			for (int i = 0; i < pixels; i++) { o[i * 4] = data[i * 4 + 2]; o[i * 4 + 1] = data[i * 4 + 1]; o[i * 4 + 2] = data[i * 4]; o[i * 4 + 3] = data[i * 4 + 3]; }
			return o;
		}
		if (format == TypeArgb1555)
		{
			if (data.Length < pixels * 2) return null;
			byte[] o = new byte[pixels * 4];
			for (int i = 0; i < pixels; i++)
			{
				ushort v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i * 2));
				o[i * 4] = (byte)(((v >> 10) & 0x1F) * 255 / 31);
				o[i * 4 + 1] = (byte)(((v >> 5) & 0x1F) * 255 / 31);
				o[i * 4 + 2] = (byte)((v & 0x1F) * 255 / 31);
				o[i * 4 + 3] = (byte)((v & 0x8000) != 0 ? 255 : 0);
			}
			return o;
		}
		if (format == TypeArgb4444)
		{
			if (data.Length < pixels * 2) return null;
			byte[] o = new byte[pixels * 4];
			for (int i = 0; i < pixels; i++)
			{
				ushort v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i * 2));
				o[i * 4] = (byte)(((v >> 8) & 0xF) * 17);
				o[i * 4 + 1] = (byte)(((v >> 4) & 0xF) * 17);
				o[i * 4 + 2] = (byte)((v & 0xF) * 17);
				o[i * 4 + 3] = (byte)(((v >> 12) & 0xF) * 17);
			}
			return o;
		}
		if (format is TypeDxt1 or TypeDxt3 or TypeDxt5)
		{
			return DecodeDxt(data, format, w, h);
		}
		return null;
	}

	private static byte[]? DecodeDxt(byte[] data, int format, int w, int h)
	{
		int bw = (w + 3) / 4;
		int bh = (h + 3) / 4;
		int blockSize = format == TypeDxt1 ? 8 : 16;
		if (data.Length < bw * bh * blockSize) return null;
		byte[] rgba = new byte[w * h * 4];
		byte[] colors = new byte[16];
		byte[] alphas = new byte[8];
		int offset = 0;
		for (int by = 0; by < bh; by++)
		{
			for (int bx = 0; bx < bw; bx++)
			{
				ulong alphaBits = 0;
				if (format == TypeDxt3)
				{
					alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
					offset += 8;
				}
				else if (format == TypeDxt5)
				{
					byte a0 = data[offset], a1 = data[offset + 1];
					alphas[0] = a0; alphas[1] = a1;
					if (a0 > a1)
					{
						for (int k = 1; k <= 6; k++) alphas[k + 1] = (byte)(((7 - k) * a0 + k * a1) / 7);
					}
					else
					{
						for (int k = 1; k <= 4; k++) alphas[k + 1] = (byte)(((5 - k) * a0 + k * a1) / 5);
						alphas[6] = 0; alphas[7] = 255;
					}
					alphaBits = (ulong)data[offset + 2] | ((ulong)data[offset + 3] << 8) | ((ulong)data[offset + 4] << 16)
						| ((ulong)data[offset + 5] << 24) | ((ulong)data[offset + 6] << 32) | ((ulong)data[offset + 7] << 40);
					offset += 8;
				}

				ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
				ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2));
				uint code = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
				offset += 8;

				byte r0 = (byte)(((c0 >> 11) & 0x1F) * 255 / 31), g0 = (byte)(((c0 >> 5) & 0x3F) * 255 / 63), b0 = (byte)((c0 & 0x1F) * 255 / 31);
				byte r1 = (byte)(((c1 >> 11) & 0x1F) * 255 / 31), g1 = (byte)(((c1 >> 5) & 0x3F) * 255 / 63), b1 = (byte)((c1 & 0x1F) * 255 / 31);
				colors[0] = r0; colors[1] = g0; colors[2] = b0; colors[3] = 255;
				colors[4] = r1; colors[5] = g1; colors[6] = b1; colors[7] = 255;
				if (format != TypeDxt1 || c0 > c1)
				{
					colors[8] = (byte)((2 * r0 + r1) / 3); colors[9] = (byte)((2 * g0 + g1) / 3); colors[10] = (byte)((2 * b0 + b1) / 3); colors[11] = 255;
					colors[12] = (byte)((r0 + 2 * r1) / 3); colors[13] = (byte)((g0 + 2 * g1) / 3); colors[14] = (byte)((b0 + 2 * b1) / 3); colors[15] = 255;
				}
				else
				{
					colors[8] = (byte)((r0 + r1) / 2); colors[9] = (byte)((g0 + g1) / 2); colors[10] = (byte)((b0 + b1) / 2); colors[11] = 255;
					colors[12] = 0; colors[13] = 0; colors[14] = 0; colors[15] = 0;
				}

				for (int py = 0; py < 4; py++)
				{
					int y = by * 4 + py;
					if (y >= h) continue;
					for (int px = 0; px < 4; px++)
					{
						int x = bx * 4 + px;
						if (x >= w) continue;
						int pIdx = py * 4 + px;
						int cIdx = (int)((code >> (pIdx * 2)) & 3) * 4;
						byte a = format == TypeDxt3
							? (byte)(((alphaBits >> (pIdx * 4)) & 0xF) * 17)
							: format == TypeDxt5
								? alphas[(int)((alphaBits >> (pIdx * 3)) & 7)]
								: colors[cIdx + 3];
						int dstIdx = (y * w + x) * 4;
						rgba[dstIdx] = colors[cIdx];
						rgba[dstIdx + 1] = colors[cIdx + 1];
						rgba[dstIdx + 2] = colors[cIdx + 2];
						rgba[dstIdx + 3] = a;
					}
				}
			}
		}
		return rgba;
	}

	private static byte[]? Pixels(byte[] blob, FrameInfo frame, byte[]? palette)
	{
		byte[] array = blob.AsSpan(frame.PixelOffset, frame.Size).ToArray();
		byte[] array2 = ((frame.Compressed != 0) ? (Inflate(array) ?? array) : array);
		int num = frame.Width * frame.Height;
		if (palette != null && palette.Length >= 4 && frame.Type == TypeArgb1555 && array2.Length >= num && array2.Length < num * 2)
		{
			byte[] palRgba = new byte[num * 4];
			int palEntries = palette.Length / 4;
			for (int p = 0; p < num; p++)
			{
				int ci = array2[p];
				if (ci < palEntries)
				{
					palRgba[p * 4] = palette[ci * 4];
					palRgba[p * 4 + 1] = palette[ci * 4 + 1];
					palRgba[p * 4 + 2] = palette[ci * 4 + 2];
					palRgba[p * 4 + 3] = palette[ci * 4 + 3];
				}
			}
			return palRgba;
		}
		return DecodeSurface(array2, frame.Type, frame.Width, frame.Height);
	}

	private static byte[]? Inflate(byte[] raw)
	{
		try
		{
			using MemoryStream stream = new MemoryStream(raw);
			using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
			using MemoryStream memoryStream = new MemoryStream();
			zLibStream.CopyTo(memoryStream);
			return memoryStream.ToArray();
		}
		catch (InvalidDataException)
		{
			return null;
		}
	}
}
