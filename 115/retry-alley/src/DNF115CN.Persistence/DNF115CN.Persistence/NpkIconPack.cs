using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class NpkIconPack
{
	private readonly record struct FrameInfo(bool IsLink, int LinkIndex, int Type, int Compressed, int Width, int Height, int PixelOffset, int Size, int KeyX, int KeyY, int MaxWidth, int MaxHeight);

	private const int TypeArgb1555 = 14;

	private const int TypeArgb4444 = 15;

	private const int TypeArgb8888 = 16;

	private const int TypeLink = 17;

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
		int num = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(16));
		int num2 = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(24));
		int num3 = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(28));
		bool flag = num2 != 2;
		if (!flag)
		{
			bool flag2 = ((num3 <= 0 || num3 > 100000) ? true : false);
			flag = flag2;
		}
		if (flag || frame >= num3)
		{
			return false;
		}
		if (num <= 0 || 32L + (long)num > blob.Length)
		{
			return false;
		}
		FrameInfo[] array = new FrameInfo[num3];
		int position = 32;
		long num4 = 32L + (long)num;
		for (int i = 0; i < num3; i++)
		{
			if (position + 4 > blob.Length)
			{
				return false;
			}
			int num5 = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position));
			if (num5 == 17)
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
			int num6 = Field(4);
			if (num6 < 0 || num4 + num6 > blob.Length)
			{
				return false;
			}
			array[i] = new FrameInfo(IsLink: false, 0, num5, Field(1), Field(2), Field(3), (int)num4, num6, Field(5), Field(6), Field(7), Field(8));
			position += 36;
			num4 += num6;
		}
		return Materialize(blob, array, frame, visiting, out width, out height, out rgba);
		int Field(int index)
		{
			return BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(position + index * 4));
		}
	}

	private static bool Materialize(byte[] blob, FrameInfo[] frames, int index, HashSet<int> visiting, out int width, out int height, out byte[] rgba)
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
			return Materialize(blob, frames, frame.LinkIndex, visiting, out width, out height, out rgba);
		}
		if (frame.Width <= 0 || frame.Height <= 0 || frame.Size <= 0)
		{
			return false;
		}
		byte[] array = Pixels(blob, frame);
		if (array == null)
		{
			return false;
		}
		int num = ((frame.MaxWidth > 0) ? frame.MaxWidth : frame.Width);
		int num2 = ((frame.MaxHeight > 0) ? frame.MaxHeight : frame.Height);
		bool flag = ((num <= 0 || num > 512) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((num2 <= 0 || num2 > 512) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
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

	private static byte[]? Pixels(byte[] blob, FrameInfo frame)
	{
		byte[] array = blob.AsSpan(frame.PixelOffset, frame.Size).ToArray();
		byte[] array2 = ((frame.Compressed != 0) ? (Inflate(array) ?? array) : array);
		int num = frame.Width * frame.Height;
		byte[] array3 = new byte[num * 4];
		switch (frame.Type)
		{
		case 16:
		{
			if (array2.Length < num * 4)
			{
				return null;
			}
			for (int k = 0; k < num; k++)
			{
				array3[k * 4] = array2[k * 4 + 2];
				array3[k * 4 + 1] = array2[k * 4 + 1];
				array3[k * 4 + 2] = array2[k * 4];
				array3[k * 4 + 3] = array2[k * 4 + 3];
			}
			return array3;
		}
		case 14:
		{
			if (array2.Length < num * 2)
			{
				return null;
			}
			for (int j = 0; j < num; j++)
			{
				ushort num3 = BinaryPrimitives.ReadUInt16LittleEndian(array2.AsSpan(j * 2));
				array3[j * 4] = (byte)(((num3 >> 10) & 0x1F) * 255 / 31);
				array3[j * 4 + 1] = (byte)(((num3 >> 5) & 0x1F) * 255 / 31);
				array3[j * 4 + 2] = (byte)((num3 & 0x1F) * 255 / 31);
				array3[j * 4 + 3] = (byte)(((num3 & 0x8000) != 0) ? byte.MaxValue : 0);
			}
			return array3;
		}
		case 15:
		{
			if (array2.Length < num * 2)
			{
				return null;
			}
			for (int i = 0; i < num; i++)
			{
				ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(array2.AsSpan(i * 2));
				array3[i * 4] = (byte)(((num2 >> 8) & 0xF) * 17);
				array3[i * 4 + 1] = (byte)(((num2 >> 4) & 0xF) * 17);
				array3[i * 4 + 2] = (byte)((num2 & 0xF) * 17);
				array3[i * 4 + 3] = (byte)(((num2 >> 12) & 0xF) * 17);
			}
			return array3;
		}
		default:
			return null;
		}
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
