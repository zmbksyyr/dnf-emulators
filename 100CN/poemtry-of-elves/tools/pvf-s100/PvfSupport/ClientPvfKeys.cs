using System;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PvfSupport;

internal static class ClientPvfKeys
{
	private const string ResourceKeyHash = "345CA44524F9B738EC07F37DA96807C5BC5A0B910ABD77D0FA5C802B05B3B5ED";

	internal static byte[] Load(string pvfPath)
	{
		string directoryName = Path.GetDirectoryName(Path.GetFullPath(pvfPath));
		string path = Path.Combine(directoryName, "sk.dat");
		if (File.Exists(path))
		{
			return Load(File.ReadAllBytes(path), pvfPath);
		}
		string path2 = Path.Combine(directoryName, "ResourceProfile.json");
		if (!File.Exists(path2))
		{
			throw new InvalidDataException("封装PVF需要 ResourceProfile.json；请运行资源初始化。");
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path2));
		return ReadEnvelopeKeys(jsonDocument.RootElement);
	}

	internal static void ExportProfile(string pvfPath, string destination)
	{
		byte[] inArray = Load(pvfPath);
		File.WriteAllText(destination, JsonSerializer.Serialize(new
		{
			schema = 2,
			format = "client100-envelope",
			envelopeKeys = Convert.ToBase64String(inArray)
		}), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
	}

	private static byte[] ReadEnvelopeKeys(JsonElement profile)
	{
		if (!profile.TryGetProperty("schema", out var value) || value.GetInt32() != 2 || !profile.TryGetProperty("format", out var value2) || value2.GetString() != "client100-envelope" || !profile.TryGetProperty("envelopeKeys", out var value3))
		{
			throw new InvalidDataException("资源读取配置格式无效，请重新初始化。");
		}
		byte[] array;
		try
		{
			array = Convert.FromBase64String(value3.GetString() ?? "");
		}
		catch (FormatException innerException)
		{
			throw new InvalidDataException("资源读取配置编码无效。", innerException);
		}
		if (array.Length == 0 || array.Length % 32 != 0)
		{
			throw new InvalidDataException("资源读取配置密钥表无效。");
		}
		return array;
	}

	internal static byte[] Load(byte[] sidecar, string pvfPath)
	{
		string directoryName = Path.GetDirectoryName(Path.GetFullPath(pvfPath));
		string path = Path.Combine(directoryName, "ResourceProfile.json");
		string text;
		string text2;
		if (File.Exists(path))
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path));
			text = jsonDocument.RootElement.GetProperty("rsaPem").GetString() ?? "";
			text2 = jsonDocument.RootElement.GetProperty("masterKey").GetString() ?? "";
		}
		else
		{
			string path2 = Path.Combine(directoryName, "DNF.exe");
			if (!File.Exists(path2))
			{
				throw new InvalidDataException("封装PVF需要同目录 ResourceProfile.json；请运行资源初始化。原始资源目录也可提供配套 DNF.exe。");
			}
			using FileStream fileStream = File.OpenRead(path2);
			PEReader pe = new PEReader(fileStream, PEStreamOptions.LeaveOpen);
			try
			{
				byte[] array = new byte[915];
				byte[] array2 = new byte[64];
				fileStream.Position = Offset(123361376);
				fileStream.ReadExactly(array);
				fileStream.Position = Offset(123362304);
				fileStream.ReadExactly(array2);
				text = Encoding.ASCII.GetString(array);
				text2 = Encoding.ASCII.GetString(array2);
			}
			finally
			{
				if (pe != null)
				{
					((IDisposable)pe).Dispose();
				}
			}
			long Offset(int rva)
			{
				foreach (SectionHeader sectionHeader in pe.PEHeaders.SectionHeaders)
				{
					if (rva >= sectionHeader.VirtualAddress && rva - sectionHeader.VirtualAddress < sectionHeader.SizeOfRawData)
					{
						return sectionHeader.PointerToRawData + (rva - sectionHeader.VirtualAddress);
					}
				}
				throw new InvalidDataException("DNF.exe资源密钥区域不完整。");
			}
		}
		if (Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text + text2))) != "345CA44524F9B738EC07F37DA96807C5BC5A0B910ABD77D0FA5C802B05B3B5ED")
		{
			throw new InvalidDataException("资源密钥不是已核对的100资源来源；不能使用其他版本配置。");
		}
		try
		{
			return Unwrap(sidecar, text, Convert.FromHexString(text2));
		}
		catch (CryptographicException innerException)
		{
			throw new InvalidDataException("PVF、sk.dat与资源配置不匹配。", innerException);
		}
	}

	internal static byte[] Unwrap(byte[] sidecar, string rsaPem, byte[] masterKey)
	{
		using RSA rSA = RSA.Create();
		rSA.ImportFromPem(rsaPem);
		int num = rSA.KeySize / 8;
		if (sidecar.Length == 0 || sidecar.Length % num != 0)
		{
			throw new InvalidDataException("sk.dat 的长度无效，请使用这个 PVF 配套的文件。");
		}
		using MemoryStream memoryStream = new MemoryStream();
		for (int i = 0; i < sidecar.Length; i += num)
		{
			memoryStream.Write(rSA.Decrypt(sidecar.AsSpan(i, num).ToArray(), RSAEncryptionPadding.Pkcs1));
		}
		byte[] array = memoryStream.ToArray();
		using Aes aes = Aes.Create();
		aes.Key = masterKey;
		int num2 = array.Length / 256 * 256;
		if (num2 > 0)
		{
			aes.DecryptCbc(array.AsSpan(0, num2), new byte[16], PaddingMode.None).CopyTo(array, 0);
		}
		if (array.Length == 0 || array.Length % 32 != 0)
		{
			throw new InvalidDataException("sk.dat 中的资源密钥表无效。");
		}
		return array;
	}
}
