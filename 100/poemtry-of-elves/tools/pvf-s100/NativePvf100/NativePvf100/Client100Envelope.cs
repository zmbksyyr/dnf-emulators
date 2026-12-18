using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PvfSupport;

namespace Serve100.GameWorld.NativePvf100.NativePvf100;

internal sealed class Client100Envelope
{
	internal const int RegionSize = 10485760;

	internal const int PrefixSize = 10240;

	private readonly byte[] _keys;

	internal Client100Envelope(string sourcePath)
	{
		_keys = ClientPvfKeys.Load(sourcePath);
	}

	internal Client100Envelope(byte[] sidecar, string sourcePath)
	{
		_keys = ClientPvfKeys.Load(sidecar, sourcePath);
	}

	internal void Decode(byte[] data)
	{
		CheckLength(data.Length);
		for (int i = 0; i < _keys.Length / 32; i++)
		{
			int num = checked(i * 10485760);
			using Aes aes = CreateAes(i);
			aes.DecryptCbc(data.AsSpan(num, 10240), new byte[16], PaddingMode.None).CopyTo(data, num);
		}
	}

	internal void EncodeFile(string path)
	{
		using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		CheckLength(fileStream.Length);
		byte[] array = new byte[10240];
		for (int i = 0; i < _keys.Length / 32; i++)
		{
			long position = (fileStream.Position = (long)i * 10485760L);
			fileStream.ReadExactly(array);
			using Aes aes = CreateAes(i);
			byte[] array2 = aes.EncryptCbc(array, new byte[16], PaddingMode.None);
			fileStream.Position = position;
			fileStream.Write(array2);
		}
		fileStream.Flush(flushToDisk: true);
	}

	internal void DecodeFile(string source, string destination)
	{
		using FileStream fileStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576);
		CheckLength(fileStream.Length);
		using FileStream fileStream2 = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1048576);
		fileStream.CopyTo(fileStream2, 1048576);
		byte[] array = new byte[10240];
		for (int i = 0; i < _keys.Length / 32; i++)
		{
			long position = (fileStream2.Position = (long)i * 10485760L);
			fileStream2.ReadExactly(array);
			using Aes aes = CreateAes(i);
			byte[] array2 = aes.DecryptCbc(array, new byte[16], PaddingMode.None);
			fileStream2.Position = position;
			fileStream2.Write(array2);
		}
		fileStream2.Flush(flushToDisk: true);
	}

	internal void DecodeRange(byte[] data, long offset, SafeFileHandle handle, long fileLength)
	{
		CheckLength(fileLength);
		long num = offset + data.Length;
		for (int i = (int)(offset / 10485760); i < _keys.Length / 32 && (long)i * 10485760L < num; i++)
		{
			long num2 = (long)i * 10485760L;
			if (offset >= num2 + 10240)
			{
				continue;
			}
			byte[] array = new byte[10240];
			int num3;
			for (int j = 0; j < array.Length; j += num3)
			{
				num3 = RandomAccess.Read(handle, array.AsSpan(j), num2 + j);
				if (num3 == 0)
				{
					throw new EndOfStreamException("PVF envelope prefix truncated");
				}
			}
			using Aes aes = CreateAes(i);
			byte[] array2 = aes.DecryptCbc(array, new byte[16], PaddingMode.None);
			long num4 = Math.Max(offset, num2);
			long num5 = Math.Min(num, num2 + 10240);
			array2.AsSpan((int)(num4 - num2), (int)(num5 - num4)).CopyTo(data.AsSpan((int)(num4 - offset)));
		}
	}

	private Aes CreateAes(int i)
	{
		Aes aes = Aes.Create();
		aes.Key = _keys.AsSpan(i * 32, 32).ToArray();
		return aes;
	}

	private void CheckLength(long length)
	{
		long num = (long)(_keys.Length / 32 - 1) * 10485760L;
		if (length < num + 10240 || length > num + 10485760)
		{
			throw new InvalidDataException("修改后的大小跨越 sk.dat 的分段范围。请拆分本次大幅增减内容；当前工具保留原配套 sk.dat。");
		}
	}
}
