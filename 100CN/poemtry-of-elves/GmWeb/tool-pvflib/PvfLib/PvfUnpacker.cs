using System;

using System.Collections.Generic;

using System.IO;

using System.Text;



namespace PvfLib;



public static class PvfUnpacker

{

	public class Progress

	{

		public int Current { get; set; }



		public int Total { get; set; }



		public string CurrentFile { get; set; }



		public int Errors { get; set; }

	}



	private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();



	public static UnpackResult Unpack(PvfArchive archive, string outputDir, Action<Progress> onProgress = null)

	{

		return A(archive, outputDir, false, onProgress);

	}



	public static UnpackResult UnpackText(PvfArchive archive, string outputDir, Action<Progress> onProgress = null)

	{

		return A(archive, outputDir, true, onProgress);

	}



	private static UnpackResult A(PvfArchive P_0, string P_1, bool P_2, Action<Progress> P_3)

	{

		if (P_0 == null)

		{

			throw new ArgumentNullException("archive");

		}

		if (string.IsNullOrEmpty(P_1))

		{

			throw new ArgumentException("输出目录不能为空", "outputDir");

		}

		UnpackResult unpackResult = new UnpackResult

		{

			Total = P_0.FileCount

		};

		Progress progress = new Progress

		{

			Total = P_0.FileCount

		};

		HashSet<string> hashSet = A(P_0);

		int num = -1;

		byte[] array = null;

		for (int i = 0; i < P_0.FileCount; i++)

		{

			PvfFileData pvfFileData = P_0.Files[i];

			progress.Current = i + 1;

			progress.CurrentFile = pvfFileData.Path + "/" + pvfFileData.Name;

			try

			{

				if (pvfFileData.Name.EndsWith("/") || pvfFileData.Name.EndsWith("\\"))

				{

					string path = A(pvfFileData.Path, pvfFileData.Name);

					string path2 = Path.Combine(P_1, path);

					if (!Directory.Exists(path2))

					{

						Directory.CreateDirectory(path2);

					}

					unpackResult.Extracted++;

					continue;

				}

				string text = A(pvfFileData.Path, pvfFileData.Name);

				if (hashSet.Contains(text.ToLowerInvariant()))

				{

					text += "._file";

				}

				string text2 = Path.Combine(P_1, text);

				string directoryName = Path.GetDirectoryName(text2);

				if (!Directory.Exists(directoryName))

				{

					Directory.CreateDirectory(directoryName);

				}

				if (pvfFileData.Entry.ChunkIndex != num)

				{

					array = P_0.GetChunkData(pvfFileData.Entry.ChunkIndex);

					num = pvfFileData.Entry.ChunkIndex;

				}

				if (pvfFileData.Entry.DataSize <= 0)

				{

					if (P_2 && (pvfFileData.Entry.DataType == 1 || pvfFileData.Entry.DataType == 3))

					{

						File.WriteAllText(text2, string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

					}

					else

					{

						File.WriteAllBytes(text2, Array.Empty<byte>());

					}

					unpackResult.Extracted++;

					continue;

				}

				if (array == null || pvfFileData.Entry.DataOffset < 0 || pvfFileData.Entry.DataOffset + pvfFileData.Entry.DataSize > array.Length)

				{

					unpackResult.Skipped++;

					continue;

				}

				if (P_2 && (pvfFileData.Entry.DataType == 1 || pvfFileData.Entry.DataType == 3))

				{

					File.WriteAllText(text2, P_0.GetFileContent(i), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

				}

				else

				{

					switch (pvfFileData.Entry.DataType)

					{

					case 1:

						A(text2, array, pvfFileData.Entry);

						break;

					case 3:

						a(text2, array, pvfFileData.Entry);

						break;

					default:

						B(text2, array, pvfFileData.Entry);

						break;

					}

				}

				unpackResult.Extracted++;

			}

			catch (Exception ex)

			{

				unpackResult.Errors++;

				progress.Errors = unpackResult.Errors;

				unpackResult.LastError = ex.Message;

			}

			if (P_3 != null && (i % 1000 == 0 || i == P_0.FileCount - 1))

			{

				P_3(progress);

			}

		}

		return unpackResult;

	}



	private static void A(string P_0, byte[] P_1, PvfFileItem P_2)

	{

		byte[] array = new byte[P_2.DataSize];

		Array.Copy(P_1, P_2.DataOffset, array, 0, P_2.DataSize);

		File.WriteAllBytes(P_0, array);

	}



	private static void a(string P_0, byte[] P_1, PvfFileItem P_2)

	{

		byte[] array = new byte[P_2.DataSize];

		Array.Copy(P_1, P_2.DataOffset, array, 0, P_2.DataSize);

		File.WriteAllBytes(P_0, array);

	}



	private static void B(string P_0, byte[] P_1, PvfFileItem P_2)

	{

		byte[] array = new byte[P_2.DataSize];

		Array.Copy(P_1, P_2.DataOffset, array, 0, P_2.DataSize);

		File.WriteAllBytes(P_0, array);

	}



	private static string A(string P_0, string P_1)

	{

		string text = (P_0 + "/" + P_1).Replace('/', Path.DirectorySeparatorChar);

		text = text.TrimEnd(Path.DirectorySeparatorChar);

		while (text.Length > 0 && (text[0] == Path.DirectorySeparatorChar || text[0] == '.'))

		{

			if (text.Length > 1 && text[0] == '.' && text[1] == Path.DirectorySeparatorChar)

			{

				text = text.Substring(2);

				continue;

			}

			if (text[0] != Path.DirectorySeparatorChar)

			{

				break;

			}

			text = text.Substring(1);

		}

		string[] array = text.Split(Path.DirectorySeparatorChar);

		for (int i = 0; i < array.Length; i++)

		{

			StringBuilder stringBuilder = new StringBuilder(array[i]);

			for (int j = 0; j < stringBuilder.Length; j++)

			{

				if (Array.IndexOf(InvalidChars, stringBuilder[j]) >= 0)

				{

					stringBuilder[j] = '_';

				}

			}

			array[i] = stringBuilder.ToString();

		}

		return string.Join(Path.DirectorySeparatorChar.ToString(), array);

	}



	private static HashSet<string> A(PvfArchive P_0)

	{

		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		for (int i = 0; i < P_0.FileCount; i++)

		{

			string text = A(P_0.Files[i].Path, P_0.Files[i].Name);

			hashSet.Add(text.ToLowerInvariant());

			string directoryName = Path.GetDirectoryName(text);

			while (!string.IsNullOrEmpty(directoryName))

			{

				hashSet2.Add(directoryName.ToLowerInvariant());

				directoryName = Path.GetDirectoryName(directoryName);

			}

		}

		HashSet<string> hashSet3 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (string item in hashSet2)

		{

			if (hashSet.Contains(item))

			{

				hashSet3.Add(item);

			}

		}

		return hashSet3;

	}

}

