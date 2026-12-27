#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Pvf;

public sealed class PvfContentSource : IDisposable
{
	public const string CacheVersion = "cn115-pvf-tokens-v2";

	/// <summary>
	/// 打开内容源时是否在后台预热归档（打开 Script.pvf + 建路径索引）。
	/// 只有常驻服务端需要；一次性工具（--build-pvf-cache、GM 重建资源）保持关闭，避免抢 CPU。
	/// </summary>
	public static bool WarmOnOpen { get; set; }

	private readonly FileStream[] _files;

	private readonly SqliteConnection _cache;

	private readonly Lock _gate = new Lock();

	private PvfArchive? _archive;

	private bool _disposed;

	public string Fingerprint { get; }

	public string ClientDirectory { get; }

	public string CachePath { get; }

	public TimeSpan FingerprintTime { get; }

	public bool ArchiveOpened
	{
		get
		{
			using (_gate.EnterScope())
			{
				return _archive != null;
			}
		}
	}

	public long CacheHits { get; private set; }

	public long CacheMisses { get; private set; }

	private PvfContentSource(string directory, string cacheDirectory, FileStream[] files, string fingerprint, TimeSpan elapsed)
	{
		ClientDirectory = directory;
		_files = files;
		Fingerprint = fingerprint;
		FingerprintTime = elapsed;
		Directory.CreateDirectory(cacheDirectory);
		CachePath = Path.Combine(cacheDirectory, fingerprint + ".db");
		_cache = OpenCache(CachePath);
		if (WarmOnOpen)
		{
			Task.Run(WarmArchive);
		}
	}

	private static SqliteConnection OpenCache(string path, bool rebuild = true)
	{
		SqliteConnection sqliteConnection = new SqliteConnection(new SqliteConnectionStringBuilder
		{
			DataSource = path,
			Mode = SqliteOpenMode.ReadWriteCreate,
			Pooling = false
		}.ToString());
		try
		{
			sqliteConnection.Open();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.CommandText = "PRAGMA journal_mode=WAL;\r\nPRAGMA synchronous=OFF;\r\nPRAGMA temp_store=MEMORY;\r\nPRAGMA cache_size=-32000;\r\nCREATE TABLE IF NOT EXISTS scripts(path TEXT PRIMARY KEY, payload BLOB NOT NULL, sha256 BLOB NOT NULL);\r\nCREATE TABLE IF NOT EXISTS artifacts(name TEXT PRIMARY KEY, payload BLOB NOT NULL, sha256 BLOB NOT NULL);";
			sqliteCommand.ExecuteNonQuery();
			return sqliteConnection;
		}
		catch (SqliteException ex) when (rebuild && (ex.SqliteErrorCode == 11 || ex.SqliteErrorCode == 26))
		{
			sqliteConnection.Dispose();
			string text = ".corrupt-" + Guid.NewGuid().ToString("N");
			string[] array = new string[3] { "", "-wal", "-shm" };
			foreach (string text2 in array)
			{
				if (File.Exists(path + text2))
				{
					File.Move(path + text2, path + text + text2);
				}
			}
			return OpenCache(path, rebuild: false);
		}
		catch
		{
			sqliteConnection.Dispose();
			throw;
		}
	}

	public static async Task<PvfContentSource> OpenAsync(string directory, string cacheDirectory, CancellationToken cancellationToken = default(CancellationToken))
	{
		directory = Path.GetFullPath(directory);
		List<FileStream> files = new List<FileStream>();
		Stopwatch timer = Stopwatch.StartNew();
		try
		{
			string[] array = new string[3] { "Script.pvf", "DNF.exe", "sk.dat" };
			foreach (string path in array)
			{
				string resolved = Path.Combine(directory, path);
				if (!File.Exists(resolved) && Directory.Exists(directory))
				{
					resolved = Directory.EnumerateFiles(directory)
						.FirstOrDefault(f => string.Equals(Path.GetFileName(f), path, StringComparison.OrdinalIgnoreCase)) ?? resolved;
				}
				files.Add(new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan));
			}
			using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			digest.AppendData(Encoding.UTF8.GetBytes("cn115-pvf-tokens-v2"));
			foreach (FileStream file in files)
			{
				digest.AppendData(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(continueOnCapturedContext: false));
				file.Position = 0L;
			}
			return new PvfContentSource(directory, cacheDirectory, files.ToArray(), Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant(), timer.Elapsed);
		}
		catch
		{
			foreach (FileStream item in files)
			{
				item.Dispose();
			}
			throw;
		}
	}

	public IReadOnlyList<PvfToken> Read(string path)
	{
		path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
		using (_gate.EnterScope())
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			using SqliteCommand sqliteCommand = _cache.CreateCommand();
			sqliteCommand.CommandText = "SELECT payload,sha256 FROM scripts WHERE path=$path";
			sqliteCommand.Parameters.AddWithValue("$path", path);
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader.Read())
				{
					byte[] array = (byte[])sqliteDataReader[0];
					if (((ReadOnlySpan<byte>)SHA256.HashData(array).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[1]))
					{
						try
						{
							PvfToken[] result = Deserialize(array);
							CacheHits++;
							return result;
						}
						catch (Exception ex) when (ex is IOException || ex is FormatException || ex is ArgumentException)
						{
						}
					}
				}
			}
			_archive ??= OpenArchive();
			int num = _archive.FindIndex(path);
			if (num < 0)
			{
				throw new FileNotFoundException("PVF script not found: " + path, path);
			}
			int dataType = _archive.GetItem(num).DataType;
			PvfToken[] array2 = dataType switch
			{
				1 => PvfTokens.Decode(_archive.ReadRaw(num), _archive.Strings),
				3 => PvfTokens.ParseText(Encoding.Unicode.GetString(_archive.ReadRaw(num))),
				_ => throw new PvfFormatException($"Unsupported PVF script type {dataType}: {path}"),
			};
			byte[] array3 = Serialize(array2);
			using SqliteCommand sqliteCommand2 = _cache.CreateCommand();
			sqliteCommand2.CommandText = "INSERT OR REPLACE INTO scripts(path,payload,sha256) VALUES($path,$payload,$hash)";
			sqliteCommand2.Parameters.AddWithValue("$path", path);
			sqliteCommand2.Parameters.AddWithValue("$payload", array3);
			sqliteCommand2.Parameters.AddWithValue("$hash", SHA256.HashData(array3));
			sqliteCommand2.ExecuteNonQuery();
			CacheMisses++;
			return array2;
		}
	}

	public string ReadText(string path)
	{
		path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
		byte[] bytes = Derived("text-v1:" + path, () =>
		{
			_archive ??= OpenArchive();
			int num = _archive.FindIndex(path);
			if (num < 0)
			{
				throw new FileNotFoundException("PVF text not found: " + path, path);
			}
			return _archive.ReadRaw(num);
		}, (byte[] data) => data.Length % 2 == 0);
		return Encoding.Unicode.GetString(bytes).TrimStart('\ufeff');
	}

	public byte[] ReadRaw(string path)
	{
		path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
		return Derived("raw-v1:" + path, () =>
		{
			_archive ??= OpenArchive();
			int num = _archive.FindIndex(path);
			if (num < 0)
			{
				throw new FileNotFoundException("PVF resource not found: " + path, path);
			}
			return _archive.ReadRaw(num);
		}, (byte[] data) => data.Length != 0);
	}

	public string ScriptSha256(string path)
	{
		return Convert.ToHexString(Derived("raw-sha256-v1:" + path, () =>
		{
			_archive ??= OpenArchive();
			int num = _archive.FindIndex(path);
			if (num < 0)
			{
				throw new FileNotFoundException("PVF script not found: " + path);
			}
			return SHA256.HashData(_archive.ReadRaw(num));
		}, (byte[] data) => data.Length == 32)).ToLowerInvariant();
	}

	public PvfCompiledTable ReadCompiledTable(string path)
	{
		path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
		byte[] array = Derived("compiled-table-raw-v1:" + path, () =>
		{
			_archive ??= OpenArchive();
			int num = _archive.FindIndex(path);
			if (num < 0)
			{
				throw new FileNotFoundException("PVF compiled table not found: " + path, path);
			}
			if (_archive.GetItem(num).DataType != 4)
			{
				throw new PvfFormatException("Not a compiled-table entry: " + path);
			}
			return _archive.ReadRaw(num);
		}, (byte[] data) => data.Length >= 36);
		return PvfCompiledTable.Decode(path, array);
	}

	public bool Contains(string path)
	{
		path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
		using (_gate.EnterScope())
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (_archive != null)
			{
				return _archive.FindIndex(path) >= 0;
			}
			using (SqliteCommand scriptCheck = _cache.CreateCommand())
			{
				scriptCheck.CommandText = "SELECT 1 FROM scripts WHERE path=$path LIMIT 1";
				scriptCheck.Parameters.AddWithValue("$path", path);
				if (scriptCheck.ExecuteScalar() != null)
				{
					CacheHits++;
					return true;
				}
			}
			using (SqliteCommand artifactCheck = _cache.CreateCommand())
			{
				artifactCheck.CommandText = "SELECT 1 FROM artifacts WHERE name IN ($a,$b,$c,$d) LIMIT 1";
				artifactCheck.Parameters.AddWithValue("$a", "compiled-table-raw-v1:" + path);
				artifactCheck.Parameters.AddWithValue("$b", "raw-v1:" + path);
				artifactCheck.Parameters.AddWithValue("$c", "text-v1:" + path);
				artifactCheck.Parameters.AddWithValue("$d", "raw-sha256-v1:" + path);
				if (artifactCheck.ExecuteScalar() != null)
				{
					CacheHits++;
					return true;
				}
			}
			_archive = OpenArchive();
			return _archive.FindIndex(path) >= 0;
		}
	}

	public IReadOnlyList<string> Paths(string prefix, string suffix)
	{
		using MemoryStream memoryStream = new MemoryStream(Derived("paths-v1:" + prefix + ":" + suffix, () =>
		{
			_archive ??= OpenArchive();
			using MemoryStream memoryStream2 = new MemoryStream();
			using BinaryWriter binaryWriter = new BinaryWriter(memoryStream2, Encoding.UTF8, leaveOpen: true);
			foreach (string item in _archive.EnumeratePaths())
			{
				if (item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && item.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
				{
					binaryWriter.Write(item.Replace('\\', '/').ToLowerInvariant());
				}
			}
			return memoryStream2.ToArray();
		}, (byte[] data) => data.Length != 0), writable: false);
		using BinaryReader binaryReader = new BinaryReader(memoryStream, Encoding.UTF8);
		List<string> list = new List<string>();
		while (memoryStream.Position < memoryStream.Length)
		{
			list.Add(binaryReader.ReadString());
		}
		return list;
	}

	private PvfArchive OpenArchive()
	{
		return PvfArchive.OpenClient115Mapped(_files[0], _files[1].Name, _files[2].Name, out _);
	}

	/// <summary>
	/// 打开归档并建好路径索引；与所有读写共享 <see cref="_gate"/>，
	/// 防止与 <see cref="Read"/> / <see cref="ReleaseArchive"/> / <see cref="Dispose"/> 并发竞态导致双开内存映射或释放后访问。
	/// </summary>
	public void WarmArchive()
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			int fileCount;
			using (_gate.EnterScope())
			{
				if (_disposed)
				{
					return;
				}
				_archive ??= OpenArchive();
				_archive.WarmPathIndex();
				fileCount = _archive.FileCount;
			}
			Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] INFO  PVF            归档预热完成：路径索引 {fileCount} 条，用时 {stopwatch.ElapsedMilliseconds}ms");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] WARN  PVF            归档预热失败：{ex.GetType().Name} {ex.Message}");
		}
	}

	public byte[] Derived(string versionedName, Func<byte[]> build, Func<byte[], bool> valid)
	{
		using (_gate.EnterScope())
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			using SqliteCommand sqliteCommand = _cache.CreateCommand();
			sqliteCommand.CommandText = "SELECT payload,sha256 FROM artifacts WHERE name=$name";
			sqliteCommand.Parameters.AddWithValue("$name", versionedName);
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader.Read())
				{
					byte[] array = (byte[])sqliteDataReader[0];
					if (((ReadOnlySpan<byte>)SHA256.HashData(array).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[1]) && valid(array))
					{
						CacheHits++;
						return array;
					}
				}
			}
			byte[] array2 = build();
			if (!valid(array2))
			{
				throw new InvalidDataException("Invalid derived PVF data: " + versionedName);
			}
			using SqliteCommand sqliteCommand2 = _cache.CreateCommand();
			sqliteCommand2.CommandText = "INSERT OR REPLACE INTO artifacts(name,payload,sha256) VALUES($name,$payload,$hash)";
			sqliteCommand2.Parameters.AddWithValue("$name", versionedName);
			sqliteCommand2.Parameters.AddWithValue("$payload", array2);
			sqliteCommand2.Parameters.AddWithValue("$hash", SHA256.HashData(array2));
			sqliteCommand2.ExecuteNonQuery();
			CacheMisses++;
			return array2;
		}
	}

	public static PvfToken[] DecodeCachedPayload(byte[] payload)
	{
		return Deserialize(payload);
	}

	private static byte[] Serialize(IReadOnlyList<PvfToken> tokens)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream, Encoding.UTF8, leaveOpen: true);
		binaryWriter.Write(tokens.Count);
		foreach (PvfToken token in tokens)
		{
			binaryWriter.Write(token.Kind);
			binaryWriter.Write(token.Bits);
			bool flag = token.Kind is 3 or 6 or 8 or 10;
			if (flag)
			{
				binaryWriter.Write(token.Text ?? string.Empty);
			}
		}
		return memoryStream.ToArray();
	}

	private static PvfToken[] Deserialize(byte[] bytes)
	{
		using MemoryStream memoryStream = new MemoryStream(bytes, writable: false);
		using BinaryReader binaryReader = new BinaryReader(memoryStream, Encoding.UTF8);
		int num = binaryReader.ReadInt32();
		if (num < 0 || num > (bytes.Length - 4) / 5)
		{
			throw new InvalidDataException("Invalid token count.");
		}
		PvfToken[] array = new PvfToken[num];
		for (int i = 0; i < num; i++)
		{
			byte b = binaryReader.ReadByte();
			int num2 = binaryReader.ReadInt32();
			bool flag = b is 3 or 6 or 8 or 10;
			array[i] = new PvfToken(b, num2, flag ? binaryReader.ReadString() : null);
		}
		if (memoryStream.Position != memoryStream.Length)
		{
			throw new InvalidDataException("Trailing token cache bytes.");
		}
		return array;
	}

	/// <summary>
	/// Releases the mapped Script.pvf archive and string pools once startup catalogs are hydrated.
	/// Any subsequent uncached read transparently reopens the archive on demand.
	/// </summary>
	public void ReleaseArchive()
	{
		using (_gate.EnterScope())
		{
			_archive?.Dispose();
			_archive = null;
		}
	}

	public void Dispose()
	{
		using (_gate.EnterScope())
		{
			if (!_disposed)
			{
				_disposed = true;
				_cache.Dispose();
				_archive?.Dispose();
				_archive = null;
				FileStream[] files = _files;
				for (int i = 0; i < files.Length; i++)
				{
					files[i].Dispose();
				}
			}
		}
	}
}
