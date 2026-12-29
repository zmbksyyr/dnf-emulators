using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Server.Configuration;

public static class LocalLoginSecret
{
	public static byte[] LoadOrCreate()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("DNF115CN_LOGIN_JWT_SECRET");
		if (!string.IsNullOrEmpty(environmentVariable))
		{
			return Encoding.UTF8.GetBytes(environmentVariable);
		}
		string baseFolder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		if (string.IsNullOrWhiteSpace(baseFolder))
		{
			baseFolder = Path.Combine(AppContext.BaseDirectory, "data");
		}
		string text = Path.Combine(baseFolder, "DNF115CN");
		Directory.CreateDirectory(text);
		string path = Path.Combine(text, "local-login.key");
		if (!File.Exists(path))
		{
			byte[] bytes = Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant());
			try
			{
				using FileStream fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
				fileStream.Write(bytes);
				fileStream.Flush(flushToDisk: true);
			}
			catch (IOException) when (File.Exists(path))
			{
			}
		}
		byte[] array = File.ReadAllBytes(path);
		int num = array.Length;
		if ((num < 32 || num > 64) ? true : false)
		{
			throw new ConfigException("Invalid local login key file");
		}
		return array;
	}
}
