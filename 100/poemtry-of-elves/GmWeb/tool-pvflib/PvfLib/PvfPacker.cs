using System;

using System.Collections.Generic;

using System.Globalization;

using System.IO;

using System.Runtime.CompilerServices;

using System.Runtime.InteropServices;

using System.Security.Cryptography;

using System.Text;



namespace PvfLib;



public static class PvfPacker

{

	public class Progress

	{

		public int Current { get; set; }



		public int Total { get; set; }



		public string Phase { get; set; }

	}



	public class PackResult

	{

		public int TotalFiles { get; set; }



		public int Replaced { get; set; }



		public int Added { get; set; }



		public int Unchanged { get; set; }



		public int SkippedChunks { get; set; }



		public int RebuiltChunks { get; set; }



		public int OutputSize { get; set; }

	}



	private struct FileUpdate

	{

		public int FileIndex;



		public byte[] NewData;



		public bool Changed;

	}



	private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();



	private static readonly HashSet<char> InvalidCharSet = new HashSet<char>(InvalidFileNameChars);



	public static PackResult Pack(string templatePvfPath, string inputDir, string outputPvfPath, Action<Progress> onProgress = null)

	{

		if (!File.Exists(templatePvfPath))

		{

			throw new FileNotFoundException("模板 PVF 文件不存在", templatePvfPath);

		}

		if (!Directory.Exists(inputDir))

		{

			throw new DirectoryNotFoundException("输入目录不存在: " + inputDir);

		}

		using PvfArchive pvfArchive = PvfArchive.Open(templatePvfPath);

		return A(pvfArchive, inputDir, outputPvfPath, false, onProgress);

	}



	public static PackResult Pack(PvfArchive archive, string inputDir, string outputPvfPath, Action<Progress> onProgress = null)

	{

		if (archive == null)

		{

			throw new ArgumentNullException("archive");

		}

		if (!Directory.Exists(inputDir))

		{

			throw new DirectoryNotFoundException("输入目录不存在: " + inputDir);

		}

		return A(archive, inputDir, outputPvfPath, false, onProgress);

	}



	public static PackResult PackFull(string templatePvfPath, string inputDir, string outputPvfPath, Action<Progress> onProgress = null)

	{

		if (!File.Exists(templatePvfPath))

		{

			throw new FileNotFoundException("Template PVF file not found.", templatePvfPath);

		}

		if (!Directory.Exists(inputDir))

		{

			throw new DirectoryNotFoundException("Input directory not found: " + inputDir);

		}

		using PvfArchive archive = PvfArchive.Open(templatePvfPath);

		return PackFull(archive, inputDir, outputPvfPath, onProgress);

	}



	public static PackResult PackFull(PvfArchive archive, string inputDir, string outputPvfPath, Action<Progress> onProgress = null)

	{

		return A(archive, inputDir, outputPvfPath, false, onProgress);

	}



	public static PackResult PackText(string templatePvfPath, string inputDir, string outputPvfPath, Action<Progress> onProgress = null)

	{

		if (!File.Exists(templatePvfPath))

		{

			throw new FileNotFoundException("Template PVF file not found.", templatePvfPath);

		}

		if (!Directory.Exists(inputDir))

		{

			throw new DirectoryNotFoundException("Input directory not found: " + inputDir);

		}

		using PvfArchive archive = PvfArchive.Open(templatePvfPath);

		return PackText(archive, inputDir, outputPvfPath, onProgress);

	}



	public static PackResult PackText(PvfArchive archive, string inputDir, string outputPvfPath, Action<Progress> onProgress = null)

	{

		return A(archive, inputDir, outputPvfPath, true, onProgress);

	}



	private static PackResult A(PvfArchive P_0, string P_1, string P_2, bool P_3, Action<Progress> P_4)

	{

		if (P_0 == null)

		{

			throw new ArgumentNullException("archive");

		}

		if (!Directory.Exists(P_1))

		{

			throw new DirectoryNotFoundException("Input directory not found: " + P_1);

		}

		PackResult packResult = new PackResult

		{

			TotalFiles = P_0.FileCount

		};

		Progress progress = new Progress

		{

			Phase = "Indexing disk files"

		};

		Dictionary<string, string> dictionary = c(P_1);

		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		for (int i = 0; i < P_0.FileCount; i++)

		{

			PvfFileData pvfFileData = P_0.Files[i];

			if (pvfFileData.Name.EndsWith("/") || pvfFileData.Name.EndsWith("\\"))

			{

				continue;

			}

			string text = C(pvfFileData.Path, pvfFileData.Name);

			if (!dictionary.TryGetValue(text, out var value))

			{

				continue;

			}

			hashSet.Add(text);

			if (P_3 && (pvfFileData.Entry.DataType == 1 || pvfFileData.Entry.DataType == 3))

			{

				string text2 = File.ReadAllText(value, Encoding.UTF8);

				string fileContent = P_0.GetFileContent(i);

				if (!string.Equals(text2, fileContent, StringComparison.Ordinal))

				{

					P_0.SetFileRawData(i, P_0.A(pvfFileData.Entry.DataType, text2));

					packResult.Replaced++;

				}

				else

				{

					packResult.Unchanged++;

				}

			}

			else

			{

				byte[] array = File.ReadAllBytes(value);

				byte[] array2 = P_0.GetFileRawData(i) ?? Array.Empty<byte>();

				if (!A(array, array2))

				{

					P_0.SetFileRawData(i, array);

					packResult.Replaced++;

				}

				else

				{

					packResult.Unchanged++;

				}

			}

			if (P_4 != null && (i % 1000 == 0 || i == P_0.FileCount - 1))

			{

				progress.Phase = "Comparing files";

				progress.Current = i + 1;

				progress.Total = P_0.FileCount;

				P_4(progress);

			}

		}

		foreach (KeyValuePair<string, string> item in dictionary)

		{

			string text3 = a(item.Key);

			if (!hashSet.Contains(text3) && P_0.FindFileIndex(text3) < 0)

			{

				int num = A(text3);

				byte[] data = A(P_0, num, item.Value, P_3);

				P_0.AddFileRawData(text3, data, num);

				packResult.Added++;

			}

		}

		packResult.TotalFiles = P_0.FileCount;

		P_0.SaveAs(P_2, (int current2, int total) =>

		{

			if (P_4 != null)

			{

				P_4(new Progress

				{

					Phase = "Writing PVF",

					Current = current2,

					Total = total

				});

			}

		});

		packResult.OutputSize = (int)(File.Exists(P_2) ? Math.Min(2147483647L, new FileInfo(P_2).Length) : 0);

		return packResult;

	}



	public static PackResult PackAndSync(string templatePvfPath, string inputDir, string outputPvfPath, string clientDir, IEnumerable<string> serverPvfPaths, Action<Progress> onProgress = null)

	{

		PackResult result = PackFull(templatePvfPath, inputDir, outputPvfPath, onProgress);

		SyncScriptPvf(outputPvfPath, clientDir, serverPvfPaths);

		return result;

	}



	public static PackResult PackTextAndSync(string templatePvfPath, string inputDir, string outputPvfPath, string clientDir, IEnumerable<string> serverPvfPaths, Action<Progress> onProgress = null)

	{

		PackResult result = PackText(templatePvfPath, inputDir, outputPvfPath, onProgress);

		SyncScriptPvf(outputPvfPath, clientDir, serverPvfPaths);

		return result;

	}



	public static void SyncScriptPvf(string pvfPath, string clientDir, IEnumerable<string> serverPvfPaths = null, bool updateFileVerJson = true)

	{

		if (!File.Exists(pvfPath))

		{

			throw new FileNotFoundException("PVF file not found.", pvfPath);

		}

		if (!string.IsNullOrWhiteSpace(clientDir))

		{

			if (!Directory.Exists(clientDir))

			{

				Directory.CreateDirectory(clientDir);

			}

			string text = Path.Combine(clientDir, "Script.pvf");

			A(pvfPath, text);

			if (updateFileVerJson)

			{

				UpdateFileVerJson(clientDir, "Script.pvf");

			}

		}

		if (serverPvfPaths == null)

		{

			return;

		}

		foreach (string serverPvfPath in serverPvfPaths)

		{

			if (!string.IsNullOrWhiteSpace(serverPvfPath))

			{

				string directoryName = Path.GetDirectoryName(serverPvfPath);

				if (!string.IsNullOrEmpty(directoryName) && !Directory.Exists(directoryName))

				{

					Directory.CreateDirectory(directoryName);

				}

				A(pvfPath, serverPvfPath);

			}

		}

	}



	public static void UpdateFileVerJson(string clientDir, string filename = "Script.pvf")

	{

		if (string.IsNullOrWhiteSpace(clientDir))

		{

			throw new ArgumentException("Client directory cannot be empty.", "clientDir");

		}

		string text = Path.Combine(clientDir, filename);

		string text2 = Path.Combine(clientDir, "file_ver.json");

		if (!File.Exists(text))

		{

			throw new FileNotFoundException("Client file not found.", text);

		}

		if (!File.Exists(text2))

		{

			throw new FileNotFoundException("file_ver.json not found.", text2);

		}

		string text3 = B(text);

		long length = new FileInfo(text).Length;

		string text4 = File.ReadAllText(text2, Encoding.UTF8);

		string text5 = A(text4, filename, "hash", text3);

		text5 = A(text5, filename, "file_size", length);

		if (!string.Equals(text5, text4, StringComparison.Ordinal))

		{

			File.WriteAllText(text2, text5, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

		}

	}



	private static byte[] A(PvfArchive P_0, int P_1, string P_2, bool P_3)

	{

		if (P_3 && (P_1 == 1 || P_1 == 3))

		{

			return P_0.A(P_1, File.ReadAllText(P_2, Encoding.UTF8));

		}

		return File.ReadAllBytes(P_2);

	}



	private static bool A(byte[] P_0, byte[] P_1)

	{

		if (P_0 == P_1)

		{

			return true;

		}

		if (P_0 == null || P_1 == null || P_0.Length != P_1.Length)

		{

			return false;

		}

		for (int i = 0; i < P_0.Length; i++)

		{

			if (P_0[i] != P_1[i])

			{

				return false;

			}

		}

		return true;

	}



	private static int A(string P_0)

	{

		string text = Path.GetExtension(P_0 ?? string.Empty).ToLowerInvariant();

		if (text == ".txt" || text == ".tbl" || text == ".inc")

		{

			return 3;

		}

		return 1;

	}



	private static string a(string P_0)

	{

		return (P_0 ?? string.Empty).Replace('\\', '/').TrimStart('/').TrimEnd('/');

	}



	private static void A(string P_0, string P_1)

	{

		if (!B(P_0, P_1) && (!File.Exists(P_1) || !a(P_0, P_1)))

		{

			File.Copy(P_0, P_1, overwrite: true);

		}

	}



	private static bool a(string P_0, string P_1)

	{

		FileInfo fileInfo = new FileInfo(P_0);

		FileInfo fileInfo2 = new FileInfo(P_1);

		if (!fileInfo.Exists || !fileInfo2.Exists || fileInfo.Length != fileInfo2.Length)

		{

			return false;

		}

		return string.Equals(B(P_0), B(P_1), StringComparison.OrdinalIgnoreCase);

	}



	private static bool B(string P_0, string P_1)

	{

		try

		{

			return string.Equals(Path.GetFullPath(P_0).TrimEnd(new char[2]

			{

				Path.DirectorySeparatorChar,

				Path.AltDirectorySeparatorChar

			}), Path.GetFullPath(P_1).TrimEnd(new char[2]

			{

				Path.DirectorySeparatorChar,

				Path.AltDirectorySeparatorChar

			}), StringComparison.OrdinalIgnoreCase);

		}

		catch

		{

			return string.Equals(P_0, P_1, StringComparison.OrdinalIgnoreCase);

		}

	}



	private static string B(string P_0)

	{

		using SHA1 sHA = SHA1.Create();

		using FileStream inputStream = File.OpenRead(P_0);

		byte[] array = sHA.ComputeHash(inputStream);

		StringBuilder stringBuilder = new StringBuilder(array.Length * 2);

		for (int i = 0; i < array.Length; i++)

		{

			stringBuilder.Append(array[i].ToString("x2"));

		}

		return stringBuilder.ToString();

	}



	private static string A(string P_0, string P_1, string P_2, string P_3)

	{

		if (!A(P_0, P_1, out var num, out var num2))

		{

			throw new InvalidDataException("Cannot find entry in file_ver.json: " + P_1);

		}

		string text = P_0.Substring(num, num2 - num + 1);

		string text2 = "\"" + P_2 + "\": \"" + b(P_3) + "\"";

		int num3 = b(text, P_2);

		if (num3 >= 0)

		{

			int i;

			for (i = text.IndexOf(':', num3) + 1; i < text.Length && char.IsWhiteSpace(text[i]); i++)

			{

			}

			int startIndex = A(text, i);

			text = text.Substring(0, num3) + text2 + text.Substring(startIndex);

		}

		else

		{

			int num4 = text.LastIndexOf('}');

			string text3 = ((text.IndexOf(':') >= 0) ? ",\n    " : "\n    ");

			text = text.Substring(0, num4) + text3 + text2 + "\n  " + text.Substring(num4);

		}

		return P_0.Substring(0, num) + text + P_0.Substring(num2 + 1);

	}



	private static string A(string P_0, string P_1, string P_2, long P_3)

	{

		if (!A(P_0, P_1, out var num, out var num2))

		{

			throw new InvalidDataException("Cannot find entry in file_ver.json: " + P_1);

		}

		string text = P_0.Substring(num, num2 - num + 1);

		string text2 = "\"" + P_2 + "\": " + P_3.ToString(CultureInfo.InvariantCulture);

		int num3 = b(text, P_2);

		if (num3 >= 0)

		{

			int i;

			for (i = text.IndexOf(':', num3) + 1; i < text.Length && char.IsWhiteSpace(text[i]); i++)

			{

			}

			int startIndex = A(text, i);

			text = text.Substring(0, num3) + text2 + text.Substring(startIndex);

		}

		else

		{

			int num4 = text.LastIndexOf('}');

			string text3 = ((text.IndexOf(':') >= 0) ? ",\n    " : "\n    ");

			text = text.Substring(0, num4) + text3 + text2 + "\n  " + text.Substring(num4);

		}

		return P_0.Substring(0, num) + text + P_0.Substring(num2 + 1);

	}



	private static bool A(string P_0, string P_1, out int P_2, out int P_3)

	{

		P_2 = -1;

		P_3 = -1;

		string text = "\"filename\"";

		int startIndex = 0;

		while ((startIndex = P_0.IndexOf(text, startIndex, StringComparison.OrdinalIgnoreCase)) >= 0)

		{

			int num = P_0.IndexOf(':', startIndex + text.Length);

			if (num < 0)

			{

				break;

			}

			int i;

			for (i = num + 1; i < P_0.Length && char.IsWhiteSpace(P_0[i]); i++)

			{

			}

			if (i >= P_0.Length || P_0[i] != '"')

			{

				startIndex += text.Length;

				continue;

			}

			int num2 = a(P_0, i + 1);

			if (num2 < 0)

			{

				break;

			}

			if (string.Equals(C(P_0.Substring(i + 1, num2 - i - 1)), P_1, StringComparison.OrdinalIgnoreCase))

			{

				P_2 = P_0.LastIndexOf('{', startIndex);

				P_3 = B(P_0, P_2);

				if (P_2 >= 0)

				{

					return P_3 >= P_2;

				}

				return false;

			}

			startIndex = num2 + 1;

		}

		return false;

	}



	private static int b(string P_0, string P_1)

	{

		return P_0.IndexOf("\"" + P_1 + "\"", StringComparison.OrdinalIgnoreCase);

	}



	private static int A(string P_0, int P_1)

	{

		if (P_1 >= P_0.Length)

		{

			return P_1;

		}

		if (P_0[P_1] == '"')

		{

			int num = a(P_0, P_1 + 1);

			if (num < 0)

			{

				return P_0.Length;

			}

			return num + 1;

		}

		int i;

		for (i = P_1; i < P_0.Length && P_0[i] != ',' && P_0[i] != '}' && P_0[i] != '\r' && P_0[i] != '\n'; i++)

		{

		}

		return i;

	}



	private static int a(string P_0, int P_1)

	{

		bool flag = false;

		for (int i = P_1; i < P_0.Length; i++)

		{

			if (flag)

			{

				flag = false;

			}

			else if (P_0[i] == '\\')

			{

				flag = true;

			}

			else if (P_0[i] == '"')

			{

				return i;

			}

		}

		return -1;

	}



	private static int B(string P_0, int P_1)

	{

		if (P_1 < 0)

		{

			return -1;

		}

		bool flag = false;

		bool flag2 = false;

		int num = 0;

		for (int i = P_1; i < P_0.Length; i++)

		{

			char c = P_0[i];

			if (flag)

			{

				if (flag2)

				{

					flag2 = false;

					continue;

				}

				switch (c)

				{

				case '\\':

					flag2 = true;

					break;

				case '"':

					flag = false;

					break;

				}

				continue;

			}

			switch (c)

			{

			case '"':

				flag = true;

				break;

			case '{':

				num++;

				break;

			case '}':

				num--;

				if (num == 0)

				{

					return i;

				}

				break;

			}

		}

		return -1;

	}



	private static string b(string P_0)

	{

		if (P_0 == null)

		{

			return string.Empty;

		}

		return P_0.Replace("\\", "\\\\").Replace("\"", "\\\"");

	}



	private static string C(string P_0)

	{

		return P_0.Replace("\\\"", "\"").Replace("\\\\", "\\");

	}



	private static PackResult A(PvfArchive P_0, string P_1, string P_2, Action<Progress> P_3)

	{

		PackResult packResult = new PackResult

		{

			TotalFiles = P_0.FileCount

		};

		Progress progress = new Progress

		{

			Total = P_0.FileCount,

			Phase = "Building index"

		};

		Dictionary<string, string> dictionary = c(P_1);

		int num = 0;

		SortedDictionary<int, List<int>> sortedDictionary = new SortedDictionary<int, List<int>>();

		string[] array = new string[P_0.FileCount];

		progress.Phase = "Matching files";

		for (int i = 0; i < P_0.FileCount; i++)

		{

			PvfFileData pvfFileData = P_0.Files[i];

			int chunkIndex = pvfFileData.Entry.ChunkIndex;

			if (chunkIndex >= num)

			{

				num = chunkIndex + 1;

			}

			if (!sortedDictionary.TryGetValue(chunkIndex, out var value))

			{

				value = (sortedDictionary[chunkIndex] = new List<int>());

			}

			value.Add(i);

			if (pvfFileData.Entry.DataSize > 0 && !pvfFileData.Name.EndsWith("/") && !pvfFileData.Name.EndsWith("\\"))

			{

				string text = C(pvfFileData.Path, pvfFileData.Name);

				if (dictionary.TryGetValue(text.ToLowerInvariant(), out var value2))

				{

					array[i] = value2;

				}

			}

		}

		if (P_3 != null)

		{

			progress.Phase = "Matching files";

			progress.Current = P_0.FileCount;

			P_3(progress);

		}

		Dictionary<string, long> dictionary2 = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

		foreach (string text2 in array)

		{

			if (text2 != null && !dictionary2.ContainsKey(text2))

			{

				FileInfo fileInfo = new FileInfo(text2);

				dictionary2[text2] = (fileInfo.Exists ? fileInfo.Length : (-1));

			}

		}

		PvfFileItem[] array2 = new PvfFileItem[P_0.FileCount];

		for (int k = 0; k < P_0.FileCount; k++)

		{

			array2[k] = P_0.Files[k].Entry;

		}

		bool[] array3 = new bool[num];

		for (int l = 0; l < P_0.FileCount; l++)

		{

			string text3 = array[l];

			if (text3 != null)

			{

				PvfFileItem entry = P_0.Files[l].Entry;

				if (dictionary2.TryGetValue(text3, out var value3) && value3 != entry.DataSize)

				{

					array3[entry.ChunkIndex] = true;

				}

			}

		}

		string directoryName = Path.GetDirectoryName(P_2);

		if (!string.IsNullOrEmpty(directoryName) && !Directory.Exists(directoryName))

		{

			Directory.CreateDirectory(directoryName);

		}

		string path = P_2 + ".body.tmp";

		List<GrpiItem> list2 = new List<GrpiItem>(num);

		int num2 = 0;

		try

		{

			using (FileStream fileStream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 262144))

			{

				for (int m = 0; m < num; m++)

				{

					if (!sortedDictionary.TryGetValue(m, out var value4))

					{

						value4 = null;

					}

					if (!array3[m] || value4 == null || value4.Count <= 0)

					{

						byte[] chunkRawEncrypted = P_0.GetChunkRawEncrypted(m);

						if (chunkRawEncrypted != null)

						{

							fileStream.Write(chunkRawEncrypted, 0, chunkRawEncrypted.Length);

							num2 += chunkRawEncrypted.Length;

							IReadOnlyList<GrpiItem> groups = P_0.Groups;

							list2.Add(new GrpiItem

							{

								CompressedSize = num2,

								OriginalSize = groups[m].OriginalSize

							});

							packResult.SkippedChunks++;

						}

					}

					else

					{

						byte[] chunkData = P_0.GetChunkData(m);

						List<FileUpdate> list3 = new List<FileUpdate>(value4.Count);

						foreach (int item in value4)

						{

							string text4 = array[item];

							PvfFileItem pvfFileItem = array2[item];

							if (text4 == null || pvfFileItem.DataSize <= 0)

							{

								list3.Add(new FileUpdate

								{

									FileIndex = item,

									NewData = null,

									Changed = false

								});

								continue;

							}

							dictionary2.TryGetValue(text4, out var value5);

							if (value5 != pvfFileItem.DataSize)

							{

								byte[] newData = File.ReadAllBytes(text4);

								packResult.Replaced++;

								list3.Add(new FileUpdate

								{

									FileIndex = item,

									NewData = newData,

									Changed = true

								});

							}

							else

							{

								packResult.Unchanged++;

								list3.Add(new FileUpdate

								{

									FileIndex = item,

									NewData = null,

									Changed = false

								});

							}

						}

						byte[] array4 = A(chunkData, list3, array2);

						packResult.RebuiltChunks++;

						byte[] array5 = (byte[])PvfDecryptor.ZlibCompress(array4).Clone();

						PvfDecryptor.Decrypt("BodY", array5);

						fileStream.Write(array5, 0, array5.Length);

						num2 += array5.Length;

						list2.Add(new GrpiItem

						{

							CompressedSize = num2,

							OriginalSize = array4.Length

						});

					}

					if (P_3 != null && (m % 50 == 0 || m == num - 1))

					{

						DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(15, 2);

						defaultInterpolatedStringHandler.AppendLiteral("Packing chunk ");

						defaultInterpolatedStringHandler.AppendFormatted(m + 1);

						defaultInterpolatedStringHandler.AppendLiteral("/");

						defaultInterpolatedStringHandler.AppendFormatted(num);

						progress.Phase = defaultInterpolatedStringHandler.ToStringAndClear();

						progress.Current = m + 1;

						progress.Total = num;

						P_3(progress);

					}

				}

			}

			byte[] array6 = new byte[P_0.FileCount * 24];

			for (int n = 0; n < P_0.FileCount; n++)

			{

				Array.Copy(A(array2[n]), 0, array6, n * 24, 24);

			}

			byte[] rawHashBytes = P_0.GetRawHashBytes();

			PvfDecryptor.Decrypt("HASH", rawHashBytes);

			byte[] rawNameBytes = P_0.GetRawNameBytes();

			byte[] array7 = new byte[list2.Count * 8];

			for (int num3 = 0; num3 < list2.Count; num3++)

			{

				Array.Copy(A(list2[num3]), 0, array7, num3 * 8, 8);

			}

			PvfDecryptor.Decrypt("GRPI", array7);

			PvfHeader header = P_0.GetHeader();

			header.BodySize = num2;

			header.GroupCount = list2.Count;

			header.HashTableSize = rawHashBytes.Length;

			header.NameTableSize = rawNameBytes.Length;

			byte[] array8 = A(header);

			PvfDecryptor.Decrypt("HeaD", array8);

			int outputSize = 48 + array6.Length + rawHashBytes.Length + rawNameBytes.Length + array7.Length + num2;

			packResult.OutputSize = outputSize;

			using (FileStream fileStream2 = new FileStream(P_2, FileMode.Create, FileAccess.Write, FileShare.None, 1048576))

			{

				fileStream2.Write(array8, 0, 48);

				fileStream2.Write(array6, 0, array6.Length);

				fileStream2.Write(rawHashBytes, 0, rawHashBytes.Length);

				fileStream2.Write(rawNameBytes, 0, rawNameBytes.Length);

				fileStream2.Write(array7, 0, array7.Length);

				using FileStream fileStream3 = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 262144);

				byte[] array9 = new byte[262144];

				int count;

				while ((count = fileStream3.Read(array9, 0, array9.Length)) > 0)

				{

					fileStream2.Write(array9, 0, count);

				}

			}

			return packResult;

		}

		finally

		{

			try

			{

				if (File.Exists(path))

				{

					File.Delete(path);

				}

			}

			catch

			{

			}

		}

	}



	private static byte[] A(byte[] P_0, List<FileUpdate> P_1, PvfFileItem[] P_2)

	{

		List<(int, int, int, byte[])> list = new List<(int, int, int, byte[])>();

		foreach (FileUpdate item in P_1)

		{

			PvfFileItem pvfFileItem = P_2[item.FileIndex];

			if (pvfFileItem.DataSize > 0)

			{

				list.Add((pvfFileItem.DataOffset, pvfFileItem.DataSize, item.FileIndex, item.Changed ? item.NewData : null));

			}

		}

		list.Sort(((int origOffset, int origSize, int fileIndex, byte[] newData) a, (int origOffset, int origSize, int fileIndex, byte[] newData) b) => a.origOffset.CompareTo(b.origOffset));

		MemoryStream memoryStream = new MemoryStream();

		int num = 0;

		foreach (var item2 in list)

		{

			if (item2.Item1 > num && P_0 != null)

			{

				memoryStream.Write(P_0, num, item2.Item1 - num);

			}

			PvfFileItem pvfFileItem2 = P_2[item2.Item3];

			pvfFileItem2.DataOffset = (int)memoryStream.Position;

			if (item2.Item4 != null)

			{

				memoryStream.Write(item2.Item4, 0, item2.Item4.Length);

				pvfFileItem2.DataSize = item2.Item4.Length;

			}

			else if (P_0 != null && item2.Item1 >= 0 && item2.Item1 + item2.Item2 <= P_0.Length)

			{

				memoryStream.Write(P_0, item2.Item1, item2.Item2);

			}

			P_2[item2.Item3] = pvfFileItem2;

			num = item2.Item1 + item2.Item2;

		}

		if (P_0 != null && num < P_0.Length)

		{

			memoryStream.Write(P_0, num, P_0.Length - num);

		}

		return memoryStream.ToArray();

	}



	private static Dictionary<string, string> c(string P_0)

	{

		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		string text = P_0.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

		foreach (string item in Directory.EnumerateFiles(P_0, "*", SearchOption.AllDirectories))

		{

			string key = a(item.Substring(text.Length));

			if (!dictionary.ContainsKey(key))

			{

				dictionary[key] = item;

			}

		}

		return dictionary;

	}



	private static string C(string P_0, string P_1)

	{

		string text = (P_0 + "/" + P_1).Replace('\\', '/');

		text = text.TrimEnd('/');

		while (text.Length > 0)

		{

			if (text.Length > 1 && text[0] == '.' && text[1] == '/')

			{

				text = text.Substring(2);

				continue;

			}

			if (text[0] != '/')

			{

				break;

			}

			text = text.Substring(1);

		}

		string[] array = text.Split('/');

		for (int i = 0; i < array.Length; i++)

		{

			bool flag = false;

			for (int j = 0; j < array[i].Length; j++)

			{

				if (InvalidCharSet.Contains(array[i][j]))

				{

					flag = true;

					break;

				}

			}

			if (!flag)

			{

				continue;

			}

			StringBuilder stringBuilder = new StringBuilder(array[i]);

			for (int k = 0; k < stringBuilder.Length; k++)

			{

				if (InvalidCharSet.Contains(stringBuilder[k]))

				{

					stringBuilder[k] = '_';

				}

			}

			array[i] = stringBuilder.ToString();

		}

		return string.Join("/", array);

	}



	private static byte[] A<A>(A P_0) where A : struct

	{

		byte[] array = new byte[Marshal.SizeOf<A>()];

		GCHandle gCHandle = GCHandle.Alloc(array, GCHandleType.Pinned);

		try

		{

			Marshal.StructureToPtr(P_0, gCHandle.AddrOfPinnedObject(), fDeleteOld: false);

			return array;

		}

		finally

		{

			gCHandle.Free();

		}

	}

}

