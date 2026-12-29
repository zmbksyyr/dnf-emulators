#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

[assembly: InternalsVisibleTo("DNF115CN.Persistence.Tests")]

namespace DNF115CN.Persistence;

/// <summary>
/// 批量并行构建 CN115 物品索引（items-v2.db）。
/// 旧实现逐条 Resolve+Tokens+Sections（每条两次 SQLite 查询 + 两次 JSON 往返），
/// 单核约 150-230 条/秒；这里改为顺序扫描 scripts 表、多线程直接解析 token、
/// 预编译语句写入。
/// </summary>
internal static class PvfItemIndexBuilder
{
	private sealed class Meta
	{
		public int Id;

		public string Kind = "";

		public string Path = "";

		public string Alt = "";
	}

	private sealed class ItemRow
	{
		public int Id;

		public string Kind = "";

		public string Type = "";

		public int? Rarity;

		public int Level;

		public int? Grade;

		public string Name = "";

		public string Reference = "";

		public string Jobs = "";

		public int? SetIndex;

		public int? StackLimit;

		public string? IconPath;

		public int? IconIndex;

		public int ImportScript;

		public List<PackageRow>? Packages;
	}

	private readonly record struct PackageRow(int Container, string Source, int Group, int Ordinal, int ItemId, int Count, string Extra);

	private const string Schema = "CREATE TABLE metadata(key TEXT PRIMARY KEY,value TEXT NOT NULL);CREATE TABLE item(id INTEGER PRIMARY KEY,kind TEXT NOT NULL,type TEXT NOT NULL,rarity INTEGER,level INTEGER NOT NULL,grade INTEGER,name TEXT NOT NULL,reference TEXT NOT NULL,jobs TEXT NOT NULL,set_index INTEGER,stack_limit INTEGER,icon_path TEXT,icon_index INTEGER,import_script INTEGER NOT NULL);CREATE TABLE package_entry(container_id INTEGER NOT NULL,source TEXT NOT NULL,group_index INTEGER NOT NULL,ordinal INTEGER NOT NULL,item_id INTEGER NOT NULL,count INTEGER NOT NULL,extra TEXT NOT NULL,PRIMARY KEY(container_id,source,group_index,ordinal)) WITHOUT ROWID;";

	private const string Indexes = "CREATE INDEX item_browse ON item(kind,type,rarity,level);CREATE INDEX item_level ON item(level);CREATE INDEX item_set ON item(set_index) WHERE set_index IS NOT NULL;CREATE INDEX package_member ON package_entry(item_id);";

	public static void Build(string path, PvfDocuments documents, PvfStringTable strings, Action<int, int>? progress)
	{
		IReadOnlyDictionary<int, string> equipment = documents.IndexWithExpire("equipment");
		IReadOnlyDictionary<int, string> stackable = documents.IndexWithExpire("stackable");
		Dictionary<string, List<Meta>> metas = new Dictionary<string, List<Meta>>((equipment.Count + stackable.Count) * 2, StringComparer.Ordinal);
		List<Meta> all = new List<Meta>(equipment.Count + stackable.Count);
		AddMetas(metas, all, "equipment", equipment);
		AddMetas(metas, all, "stackable", stackable, equipment);
		int num = all.Count;
		using SqliteConnection sqliteConnection = new SqliteConnection(new SqliteConnectionStringBuilder
		{
			DataSource = path,
			Mode = SqliteOpenMode.ReadWriteCreate,
			Pooling = false
		}.ToString());
		sqliteConnection.Open();
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.CommandText = "PRAGMA journal_mode=OFF;PRAGMA synchronous=OFF;PRAGMA cache_size=-262144;PRAGMA temp_store=MEMORY;";
			sqliteCommand.ExecuteNonQuery();
			sqliteCommand.CommandText = Schema;
			sqliteCommand.ExecuteNonQuery();
		}
		using SqliteTransaction transaction = sqliteConnection.BeginTransaction();
		using SqliteCommand itemCommand = PrepareItemCommand(sqliteConnection, transaction);
		using SqliteCommand packageCommand = PreparePackageCommand(sqliteConnection, transaction);
		object writeGate = new object();
		int done = 0;
		int named = 0;
		int skippedUntyped = 0;
		int reported = -1;
		ImportLoader imports = new ImportLoader(documents);
		Exception? failure = null;
		ConcurrentDictionary<int, byte> processed = new ConcurrentDictionary<int, byte>();
		using BlockingCollection<(string Path, byte[]? Payload, PvfToken[]? Tokens)> queue = new BlockingCollection<(string, byte[]?, PvfToken[]?)>(new ConcurrentQueue<(string, byte[]?, PvfToken[]?)>(), 4096);
		using BlockingCollection<ItemRow> results = new BlockingCollection<ItemRow>(new ConcurrentQueue<ItemRow>(), 8192);
		Thread writerThread = new Thread((ThreadStart)delegate
		{
			try
			{
				foreach (ItemRow item in results.GetConsumingEnumerable())
				{
					lock (writeGate)
					{
						WriteItem(itemCommand, packageCommand, item);
						done++;
						if (item.Name != item.Reference)
						{
							named++;
						}
					}
					if (done / 1000 != reported)
					{
						reported = done / 1000;
						progress?.Invoke(Math.Min(done, num), num);
					}
				}
			}
			catch (Exception ex)
			{
				Interlocked.CompareExchange(ref failure, ex, null);
				while (results.TryTake(out _))
				{
				}
			}
		})
		{
			IsBackground = true,
			Name = "item-writer"
		};
		writerThread.Start();
		int workerCount = Math.Clamp(Environment.ProcessorCount - 1, 3, 14);
		Thread[] workers = new Thread[workerCount];
		for (int i = 0; i < workerCount; i++)
		{
			workers[i] = new Thread((ThreadStart)delegate
			{
				try
				{
					using SqliteConnection connection = OpenCache(documents.Source.CachePath);
					foreach (var item2 in queue.GetConsumingEnumerable())
					{
						if (Volatile.Read(ref failure) != null)
						{
							continue;
						}
						if (!metas.TryGetValue(item2.Path, out List<Meta>? value))
						{
							continue;
						}
						PvfToken[] tokens;
						try
						{
							tokens = item2.Tokens ?? PvfContentSource.DecodeCachedPayload(item2.Payload!);
						}
						catch (Exception ex2)
						{
							Interlocked.CompareExchange(ref failure, ex2, null);
							continue;
						}
						foreach (Meta item3 in value)
						{
							if (!processed.TryAdd(item3.Id, 0))
							{
								continue;
							}
							ItemRow? itemRow;
							try
							{
								itemRow = Compute(item3, tokens, strings, imports, connection);
								if (itemRow == null)
								{
									Interlocked.Increment(ref skippedUntyped);
									continue;
								}
							}
							catch (Exception ex3)
							{
								Interlocked.CompareExchange(ref failure, new InvalidDataException(ex3.Message + " (" + item2.Path + ")", ex3), null);
								continue;
							}
							try
							{
								results.Add(itemRow);
							}
							catch (InvalidOperationException)
							{
								return;
							}
						}
					}
				}
				catch (Exception ex4)
				{
					Interlocked.CompareExchange(ref failure, ex4, null);
					while (queue.TryTake(out _))
					{
					}
				}
			})
			{
				IsBackground = true,
				Name = "item-parser-" + i.ToString(CultureInfo.InvariantCulture)
			};
			workers[i].Start();
		}
		try
		{
			using SqliteConnection cacheReader = OpenCache(documents.Source.CachePath);
			using SqliteCommand cacheCommand = cacheReader.CreateCommand();
			cacheCommand.CommandText = "SELECT path,payload FROM scripts";
			HashSet<string> seenPaths = new HashSet<string>(num, StringComparer.Ordinal);
			using (SqliteDataReader sqliteDataReader = cacheCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					if (Volatile.Read(ref failure) != null)
					{
						break;
					}
					string text = sqliteDataReader.GetString(0);
					if (metas.ContainsKey(text))
					{
						seenPaths.Add(text);
						queue.Add((text, (byte[])sqliteDataReader[1], null));
					}
				}
			}
			foreach (Meta item4 in all)
			{
				if (Volatile.Read(ref failure) != null)
				{
					break;
				}
				if (seenPaths.Contains(item4.Path) || seenPaths.Contains(item4.Alt))
				{
					continue;
				}
				PvfToken[] tokens2;
				string resolvedPath;
				try
				{
					tokens2 = documents.Source.Read(item4.Path).ToArray();
					resolvedPath = item4.Path;
				}
				catch (FileNotFoundException) when (item4.Alt != item4.Path)
				{
					tokens2 = documents.Source.Read(item4.Alt).ToArray();
					resolvedPath = item4.Alt;
				}
				seenPaths.Add(resolvedPath);
				queue.Add((resolvedPath, null, tokens2));
			}
		}
		catch (Exception ex5)
		{
			Interlocked.CompareExchange(ref failure, ex5, null);
		}
		finally
		{
			queue.CompleteAdding();
		}
		foreach (Thread thread in workers)
		{
			thread.Join();
		}
		results.CompleteAdding();
		writerThread.Join();
		if (failure != null)
		{
			transaction.Rollback();
			throw new InvalidDataException("物品索引构建失败: " + failure.Message, failure);
		}
		if (done + skippedUntyped != num)
		{
			transaction.Rollback();
			throw new InvalidDataException($"物品索引条目数不一致: {done} + {skippedUntyped} / {num}");
		}
		using (SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand())
		{
			sqliteCommand3.Transaction = transaction;
			sqliteCommand3.CommandText = Indexes;
			sqliteCommand3.ExecuteNonQuery();
			sqliteCommand3.CommandText = "INSERT INTO metadata(key,value) VALUES('source',$source),('total',$total),('names_resolved',$names),('skipped_untyped',$skipped),('complete','true')";
			sqliteCommand3.Parameters.AddWithValue("$source", documents.Source.Fingerprint + ":items-v2");
			sqliteCommand3.Parameters.AddWithValue("$total", done.ToString(CultureInfo.InvariantCulture));
			sqliteCommand3.Parameters.AddWithValue("$names", named.ToString(CultureInfo.InvariantCulture));
			sqliteCommand3.Parameters.AddWithValue("$skipped", skippedUntyped.ToString(CultureInfo.InvariantCulture));
			sqliteCommand3.ExecuteNonQuery();
		}
		transaction.Commit();
		progress?.Invoke(num, num);
	}

	private static SqliteCommand PrepareItemCommand(SqliteConnection connection, SqliteTransaction transaction)
	{
		SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "INSERT OR REPLACE INTO item(id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script) VALUES($id,$kind,$type,$rarity,$level,$grade,$name,$reference,$jobs,$set_index,$stack_limit,$icon_path,$icon_index,$import_script)";
		foreach (string name in new string[14] { "$id", "$kind", "$type", "$rarity", "$level", "$grade", "$name", "$reference", "$jobs", "$set_index", "$stack_limit", "$icon_path", "$icon_index", "$import_script" })
		{
			sqliteCommand.Parameters.AddWithValue(name, DBNull.Value);
		}
		sqliteCommand.Prepare();
		return sqliteCommand;
	}

	private static SqliteCommand PreparePackageCommand(SqliteConnection connection, SqliteTransaction transaction)
	{
		SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "INSERT OR REPLACE INTO package_entry(container_id,source,group_index,ordinal,item_id,count,extra) VALUES($container,$source,$group_index,$ordinal,$item_id,$count,$extra)";
		foreach (string name in new string[7] { "$container", "$source", "$group_index", "$ordinal", "$item_id", "$count", "$extra" })
		{
			sqliteCommand.Parameters.AddWithValue(name, DBNull.Value);
		}
		sqliteCommand.Prepare();
		return sqliteCommand;
	}

	private static void WriteItem(SqliteCommand item, SqliteCommand package, ItemRow row)
	{
		item.Parameters["$id"].Value = row.Id;
		item.Parameters["$kind"].Value = row.Kind;
		item.Parameters["$type"].Value = row.Type;
		item.Parameters["$rarity"].Value = ((object?)row.Rarity) ?? DBNull.Value;
		item.Parameters["$level"].Value = row.Level;
		item.Parameters["$grade"].Value = ((object?)row.Grade) ?? DBNull.Value;
		item.Parameters["$name"].Value = row.Name;
		item.Parameters["$reference"].Value = row.Reference;
		item.Parameters["$jobs"].Value = row.Jobs;
		item.Parameters["$set_index"].Value = ((object?)row.SetIndex) ?? DBNull.Value;
		item.Parameters["$stack_limit"].Value = ((object?)row.StackLimit) ?? DBNull.Value;
		item.Parameters["$icon_path"].Value = (object?)row.IconPath ?? DBNull.Value;
		item.Parameters["$icon_index"].Value = ((object?)row.IconIndex) ?? DBNull.Value;
		item.Parameters["$import_script"].Value = row.ImportScript;
		item.ExecuteNonQuery();
		if (row.Packages == null)
		{
			return;
		}
		foreach (PackageRow packageRow in row.Packages)
		{
			package.Parameters["$container"].Value = packageRow.Container;
			package.Parameters["$source"].Value = packageRow.Source;
			package.Parameters["$group_index"].Value = packageRow.Group;
			package.Parameters["$ordinal"].Value = packageRow.Ordinal;
			package.Parameters["$item_id"].Value = packageRow.ItemId;
			package.Parameters["$count"].Value = packageRow.Count;
			package.Parameters["$extra"].Value = packageRow.Extra;
			package.ExecuteNonQuery();
		}
	}

	private sealed class ImportLoader
	{
		private readonly ConcurrentDictionary<string, PvfToken[]> cache = new ConcurrentDictionary<string, PvfToken[]>(StringComparer.Ordinal);

		private readonly PvfDocuments documents;

		public ImportLoader(PvfDocuments documents)
		{
			this.documents = documents;
		}

		public PvfToken[] Load(string path, string alt, SqliteConnection connection)
		{
			return cache.GetOrAdd(path, delegate(string p)
			{
				PvfToken[]? array = TryRead(connection, p) ?? TryRead(connection, alt);
				if (array != null)
				{
					return array;
				}
				try
				{
					return documents.Source.Read(p).ToArray();
				}
				catch (FileNotFoundException) when (alt != p)
				{
					return documents.Source.Read(alt).ToArray();
				}
			});
		}

		private static PvfToken[]? TryRead(SqliteConnection connection, string path)
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.CommandText = "SELECT payload FROM scripts WHERE path=$path";
			sqliteCommand.Parameters.AddWithValue("$path", path);
			if (sqliteCommand.ExecuteScalar() is byte[] payload)
			{
				return PvfContentSource.DecodeCachedPayload(payload);
			}
			return null;
		}
	}

	private static ItemRow? Compute(Meta meta, PvfToken[] tokens, PvfStringTable strings, ImportLoader imports, SqliteConnection connection)
	{
		Dictionary<string, List<List<object>>> dictionary = ParseSections(tokens);
		string text = ((meta.Kind == "equipment") ? "[equipment type]" : "[stackable type]");
		bool flag = Text(dictionary, text) == null;
		if (flag)
		{
			// 部分失效的堆叠物没有类型或可继承的脚本，不向 GM 目录提供虚构的发放类型。
			string? relative = Text(dictionary, "[import script]");
			if (relative == null && meta.Kind == "stackable")
				return null;
			if (relative == null)
				throw new InvalidDataException($"PVF item {meta.Id} has no type");
			(string, string) tuple = Resolve(meta.Kind, relative);
			foreach (KeyValuePair<string, List<List<object>>> item in ParseSections(imports.Load(tuple.Item1, tuple.Item2, connection)))
			{
				if (!dictionary.ContainsKey(item.Key))
				{
					dictionary[item.Key] = item.Value;
				}
			}
		}
		string text2 = Text(dictionary, text) ?? throw new InvalidDataException($"PVF item {meta.Id} has an unresolved import");
		string text3 = Text(dictionary, "[name]") ?? meta.Id.ToString(CultureInfo.InvariantCulture);
		ItemRow itemRow = new ItemRow
		{
			Id = meta.Id,
			Kind = meta.Kind,
			Type = text2,
			Rarity = Int(dictionary, "[rarity]"),
			Level = Int(dictionary, "[minimum level]").GetValueOrDefault(),
			Grade = Int(dictionary, "[grade]"),
			Name = strings.Expand(text3),
			Reference = text3,
			Jobs = Jobs(dictionary),
			SetIndex = Int(dictionary, "[part set index]"),
			StackLimit = Int(dictionary, "[stack limit]"),
			ImportScript = (flag ? 1 : 0)
		};
		if (dictionary.TryGetValue("[icon]", out List<List<object>>? value) && value.Count > 0 && value[0].Count >= 2 && value[0][0] is string text4 && IntOf(value[0][1]) is int value2)
		{
			itemRow.IconPath = text4.Replace('\\', '/').ToLowerInvariant();
			itemRow.IconIndex = value2;
		}
		if (meta.Kind == "stackable" && !flag)
		{
			if (text2 == "[booster selection]")
			{
				AddPackages(dictionary, "[avatar]", "avatar", 4, meta.Id, ref itemRow.Packages);
			}
			AddPackages(dictionary, "[package data]", "package", 2, meta.Id, ref itemRow.Packages);
		}
		return itemRow;
	}

	private static void AddPackages(Dictionary<string, List<List<object>>> sections, string tag, string source, int groupSize, int id, ref List<PackageRow>? output)
	{
		if (!sections.TryGetValue(tag, out List<List<object>>? value))
		{
			return;
		}
		for (int i = 0; i < value.Count; i++)
		{
			List<object> list = value[i];
			if (list.Count % groupSize != 0)
			{
				throw new InvalidDataException($"Malformed package {id}/{tag}");
			}
			for (int j = 0; j < list.Count; j += groupSize)
			{
				int? num = IntOf(list[j]);
				int? num2 = IntOf(list[j + 1]);
				int? extra0 = groupSize == 4 ? IntOf(list[j + 2]) : null;
				int? extra1 = groupSize == 4 ? IntOf(list[j + 3]) : null;
				if (!num.HasValue || !num2.HasValue || (groupSize == 4 && (!extra0.HasValue || !extra1.HasValue)))
				{
					throw new InvalidDataException($"Malformed package {id}/{tag}");
				}
				if (source == "avatar" && num.Value == 0)
				{
					continue;
				}
				string extra = groupSize == 4
					? extra0!.Value.ToString(CultureInfo.InvariantCulture) + "," + extra1!.Value.ToString(CultureInfo.InvariantCulture)
					: "";
				(output ??= new List<PackageRow>()).Add(new PackageRow(id, source, i, j / groupSize, num.Value, num2.Value, extra));
			}
		}
	}

	private static Dictionary<string, List<List<object>>> ParseSections(PvfToken[] tokens)
	{
		Dictionary<string, List<List<object>>> dictionary = new Dictionary<string, List<List<object>>>(StringComparer.Ordinal);
		List<object>? list = null;
		foreach (PvfToken token in tokens)
		{
			if (token.Kind == 3)
			{
				string text = token.Text ?? "";
				list = null;
				if (!text.StartsWith("[/", StringComparison.Ordinal))
				{
					if (!dictionary.TryGetValue(text, out List<List<object>>? value))
					{
						dictionary[text] = (value = new List<List<object>>());
					}
					value.Add(list = new List<object>());
				}
				continue;
			}
			if (list == null)
			{
				continue;
			}
			switch (token.Kind)
			{
			case 2:
				list.Add(token.Single);
				break;
			case 3:
			case 6:
			case 8:
			case 10:
				list.Add(token.Text ?? "");
				break;
			default:
				list.Add(token.Bits);
				break;
			}
		}
		return dictionary;
	}

	private static string? Text(Dictionary<string, List<List<object>>> sections, string tag)
	{
		if (sections.TryGetValue(tag, out List<List<object>>? value) && value.Count > 0 && value[0].Count > 0 && value[0][0] is string result)
		{
			return result;
		}
		return null;
	}

	private static int? Int(Dictionary<string, List<List<object>>> sections, string tag)
	{
		if (sections.TryGetValue(tag, out List<List<object>>? value) && value.Count > 0 && value[0].Count > 0)
		{
			return IntOf(value[0][0]);
		}
		return null;
	}

	internal static int? IntOf(object cell)
	{
		switch (cell)
		{
		case int num:
			return num;
		case float f:
			if (float.IsFinite(f))
			{
				double fd = f;
				if (fd >= -2147483648.0 && fd <= 2147483647.0 && fd == Math.Floor(fd))
				{
					return (int)fd;
				}
			}
			return null;
		case double d:
			if (double.IsFinite(d) && d >= -2147483648.0 && d <= 2147483647.0 && d == Math.Floor(d))
			{
				return (int)d;
			}
			return null;
		default:
			return null;
		}
	}

	private static string Jobs(Dictionary<string, List<List<object>>> sections)
	{
		if (!sections.TryGetValue("[usable job]", out List<List<object>>? value) || value.Count == 0)
		{
			return "";
		}
		StringBuilder stringBuilder = new StringBuilder();
		foreach (object item in value[0])
		{
			if (item is string text)
			{
				if (stringBuilder.Length > 0)
				{
					stringBuilder.Append(',');
				}
				stringBuilder.Append(text);
			}
		}
		return stringBuilder.ToString();
	}

	private static void AddMetas(Dictionary<string, List<Meta>> metas, List<Meta> all, string kind, IReadOnlyDictionary<int, string> index, IReadOnlyDictionary<int, string>? excludeIds = null)
	{
		foreach (KeyValuePair<int, string> item in from p in index
			orderby p.Key
			select p)
		{
			if (excludeIds != null && excludeIds.ContainsKey(item.Key))
			{
				continue;
			}
			(string, string) tuple = Resolve(kind, item.Value);
			Meta meta = new Meta
			{
				Id = item.Key,
				Kind = kind,
				Path = tuple.Item1,
				Alt = tuple.Item2
			};
			all.Add(meta);
			if (!metas.TryGetValue(tuple.Item1, out List<Meta>? value))
			{
				metas[tuple.Item1] = (value = new List<Meta>(1));
			}
			value.Add(meta);
			if (tuple.Item2 != tuple.Item1)
			{
				if (!metas.TryGetValue(tuple.Item2, out List<Meta>? value2))
				{
					metas[tuple.Item2] = (value2 = new List<Meta>(1));
				}
				value2.Add(meta);
			}
		}
	}

	private static (string Primary, string Alt) Resolve(string kind, string relative)
	{
		relative = relative.Replace('\\', '/').Trim('/').ToLowerInvariant();
		string text = ((kind == "quest") ? "n_quest" : kind) + "/";
		string item = (relative.StartsWith(text, StringComparison.Ordinal) ? relative : (text + relative));
		return (item, relative);
	}

	private static SqliteConnection OpenCache(string cachePath)
	{
		SqliteConnection sqliteConnection = new SqliteConnection(new SqliteConnectionStringBuilder
		{
			DataSource = cachePath,
			Mode = SqliteOpenMode.ReadOnly,
			Pooling = false
		}.ToString());
		try
		{
			sqliteConnection.Open();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.CommandText = "PRAGMA cache_size=-65536;PRAGMA temp_store=MEMORY;";
			sqliteCommand.ExecuteNonQuery();
			return sqliteConnection;
		}
		catch
		{
			sqliteConnection.Dispose();
			throw;
		}
	}
}
