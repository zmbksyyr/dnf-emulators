using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class PvfItemIndex
{
	private const int MaxLimit = 200;

	private const string BaseColumns = "id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script";

	private const string Columns = "id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script,EXISTS(SELECT 1 FROM package_entry p WHERE p.container_id=item.id),EXISTS(SELECT 1 FROM package_entry p WHERE p.item_id=item.id)";

	private readonly string? _connectionString;

	private readonly int fixtureTotal;

	private readonly int fixtureResolvedNames;

	private readonly Lazy<string>? runtimeConnection;

	public int Total
	{
		get
		{
			if (runtimeConnection != null)
			{
				return MetadataCount("total");
			}
			return fixtureTotal;
		}
		private init
		{
			fixtureTotal = value;
		}
	}

	public int ResolvedNames
	{
		get
		{
			if (runtimeConnection != null)
			{
				return MetadataCount("names_resolved");
			}
			return fixtureResolvedNames;
		}
		private init
		{
			fixtureResolvedNames = value;
		}
	}

	public PvfItemIndex(string path)
	{
		if (!File.Exists(path))
		{
			throw new FileNotFoundException("Missing CN115 item index", path);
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
			throw new InvalidDataException("CN115 item index is incomplete");
		}
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='total'";
		Total = (int.TryParse(sqliteCommand.ExecuteScalar() as string, out var result) ? result : 0);
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='names_resolved'";
		ResolvedNames = (int.TryParse(sqliteCommand.ExecuteScalar() as string, out var result2) ? result2 : 0);
	}

	private SqliteConnection Open()
	{
		SqliteConnection sqliteConnection = new SqliteConnection(runtimeConnection?.Value ?? _connectionString);
		sqliteConnection.Open();
		return sqliteConnection;
	}

	private static ItemIndexRow Read(SqliteDataReader reader, int offset = 0)
	{
		return new ItemIndexRow(checked((uint)reader.GetInt64(offset)), reader.GetString(offset + 1), reader.GetString(offset + 2), reader.IsDBNull(offset + 3) ? ((int?)null) : new int?(reader.GetInt32(offset + 3)), reader.GetInt32(offset + 4), reader.IsDBNull(offset + 5) ? ((int?)null) : new int?(reader.GetInt32(offset + 5)), reader.GetString(offset + 6), reader.GetString(offset + 7), reader.GetString(offset + 8), reader.IsDBNull(offset + 9) ? ((int?)null) : new int?(reader.GetInt32(offset + 9)), reader.IsDBNull(offset + 10) ? ((int?)null) : new int?(reader.GetInt32(offset + 10)), reader.IsDBNull(offset + 11) ? null : reader.GetString(offset + 11), reader.IsDBNull(offset + 12) ? ((int?)null) : new int?(reader.GetInt32(offset + 12)), reader.GetInt32(offset + 13) != 0, reader.GetInt32(offset + 14) != 0, reader.GetInt32(offset + 15) != 0);
	}

	public IReadOnlyList<ItemIndexCategory> Categories()
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT kind,type,COUNT(*) FROM item GROUP BY kind,type ORDER BY kind,COUNT(*) DESC";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<ItemIndexCategory> list = new List<ItemIndexCategory>();
		while (sqliteDataReader.Read())
		{
			list.Add(new ItemIndexCategory(sqliteDataReader.GetString(0), sqliteDataReader.GetString(1), sqliteDataReader.GetInt32(2)));
		}
		return list;
	}

	public IReadOnlyList<ItemIndexJob> Jobs()
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT jobs,COUNT(*) FROM item WHERE jobs<>'[all]' AND jobs<>'' GROUP BY jobs";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		Dictionary<string, int> dictionary = new Dictionary<string, int>();
		while (sqliteDataReader.Read())
		{
			string[] array = sqliteDataReader.GetString(0).Split(',', StringSplitOptions.RemoveEmptyEntries);
			for (int i = 0; i < array.Length; i++)
			{
				string text = array[i].Trim();
				if (text.Length != 0)
				{
					dictionary[text] = dictionary.GetValueOrDefault(text) + sqliteDataReader.GetInt32(1);
				}
			}
		}
		List<ItemIndexJob> list = new List<ItemIndexJob>();
		list.AddRange(from pair in dictionary
			orderby pair.Value descending
			select new ItemIndexJob(pair.Key, pair.Value));
		return new _003C_003Ez__ReadOnlyList<ItemIndexJob>(list);
	}

	public IReadOnlyList<int> Rarities()
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT DISTINCT rarity FROM item WHERE rarity IS NOT NULL ORDER BY rarity";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<int> list = new List<int>();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetInt32(0));
		}
		return list;
	}

	public ItemIndexRow? Find(uint id)
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script,EXISTS(SELECT 1 FROM package_entry p WHERE p.container_id=item.id),EXISTS(SELECT 1 FROM package_entry p WHERE p.item_id=item.id) FROM item WHERE item.id=$id";
		sqliteCommand.Parameters.AddWithValue("$id", id);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? Read(sqliteDataReader) : null;
	}

	public IReadOnlyList<ItemIndexRow> Names(IReadOnlyCollection<uint> ids)
	{
		if (ids.Count == 0)
		{
			return Array.Empty<ItemIndexRow>();
		}
		List<ItemIndexRow> list = new List<ItemIndexRow>();
		using SqliteConnection sqliteConnection = Open();
		foreach (uint[] item in ids.Distinct().Chunk(400))
		{
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			string value = string.Join(',', item.Select((uint _, int index) => "$i" + index));
			sqliteCommand.CommandText = $"SELECT {"id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script,EXISTS(SELECT 1 FROM package_entry p WHERE p.container_id=item.id),EXISTS(SELECT 1 FROM package_entry p WHERE p.item_id=item.id)"} FROM item WHERE item.id IN ({value})";
			for (int num = 0; num < item.Length; num++)
			{
				sqliteCommand.Parameters.AddWithValue("$i" + num, item[num]);
			}
			using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
			while (sqliteDataReader.Read())
			{
				list.Add(Read(sqliteDataReader));
			}
		}
		return list;
	}

	public IReadOnlyList<PackageGroup> Package(uint container)
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT p.source,p.group_index,p.item_id,p.count,p.extra,id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script,EXISTS(SELECT 1 FROM package_entry p WHERE p.container_id=item.id),EXISTS(SELECT 1 FROM package_entry p WHERE p.item_id=item.id)\nFROM package_entry p LEFT JOIN item ON item.id=p.item_id\nWHERE p.container_id=$container ORDER BY p.source,p.group_index,p.ordinal";
		sqliteCommand.Parameters.AddWithValue("$container", container);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<PackageGroup> list = new List<PackageGroup>();
		List<PackageMember> list2 = new List<PackageMember>();
		string text = null;
		int num = -1;
		while (sqliteDataReader.Read())
		{
			string text2 = sqliteDataReader.GetString(0);
			int @int = sqliteDataReader.GetInt32(1);
			if (text != text2 || num != @int)
			{
				if (text != null)
				{
					list.Add(new PackageGroup(text, num, list2.ToArray()));
				}
				text = text2;
				num = @int;
				list2.Clear();
			}
			list2.Add(new PackageMember(checked((uint)sqliteDataReader.GetInt64(2)), sqliteDataReader.GetInt32(3), sqliteDataReader.GetString(4), sqliteDataReader.IsDBNull(5) ? null : Read(sqliteDataReader, 5)));
		}
		if (text != null)
		{
			list.Add(new PackageGroup(text, num, list2.ToArray()));
		}
		return list;
	}

	public IReadOnlyList<ItemIndexRow> Containers(uint item, int limit = 20)
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script,EXISTS(SELECT 1 FROM package_entry p WHERE p.container_id=item.id),EXISTS(SELECT 1 FROM package_entry p WHERE p.item_id=item.id) FROM item WHERE item.id IN\n    (SELECT DISTINCT container_id FROM package_entry WHERE item_id=$item)\nORDER BY item.id LIMIT $limit";
		sqliteCommand.Parameters.AddWithValue("$item", item);
		sqliteCommand.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<ItemIndexRow> list = new List<ItemIndexRow>();
		while (sqliteDataReader.Read())
		{
			list.Add(Read(sqliteDataReader));
		}
		return list;
	}

	public ItemIndexPage Browse(ItemIndexFilter filter, int limit, int offset)
	{
		limit = Math.Clamp(limit, 1, 200);
		offset = Math.Max(offset, 0);
		List<string> list = new List<string>();
		List<(string, object)> list2 = new List<(string, object)>();
		if (!string.IsNullOrWhiteSpace(filter.Kind))
		{
			list.Add("kind=$kind");
			list2.Add(("$kind", filter.Kind.Trim()));
		}
		if (!string.IsNullOrWhiteSpace(filter.Type))
		{
			list.Add("type=$type");
			list2.Add(("$type", filter.Type.Trim()));
		}
		int? rarity = filter.Rarity;
		if (rarity.HasValue)
		{
			int valueOrDefault = rarity.GetValueOrDefault();
			list.Add("rarity=$rarity");
			list2.Add(("$rarity", valueOrDefault));
		}
		rarity = filter.SetIndex;
		if (rarity.HasValue)
		{
			int valueOrDefault2 = rarity.GetValueOrDefault();
			list.Add("set_index=$set");
			list2.Add(("$set", valueOrDefault2));
		}
		if (filter.Jobs != null)
		{
			list.Add("jobs=$jobs");
			list2.Add(("$jobs", filter.Jobs));
		}
		if (!string.IsNullOrWhiteSpace(filter.Job))
		{
			list.Add("(jobs='[all]' OR instr(jobs,$job)>0)");
			list2.Add(("$job", filter.Job.Trim()));
		}
		if (filter.MinLevel > 0)
		{
			list.Add("level>=$minLevel");
			list2.Add(("$minLevel", filter.MinLevel));
		}
		if (filter.MaxLevel > 0)
		{
			list.Add("level<=$maxLevel");
			list2.Add(("$maxLevel", filter.MaxLevel));
		}
		string text = filter.Query?.Trim();
		if (!string.IsNullOrEmpty(text) && text.Length <= 80)
		{
			if (uint.TryParse(text, out var result))
			{
				list.Add("(id=$id OR instr(name,$query)>0)");
				list2.Add(("$id", result));
			}
			else
			{
				list.Add("(instr(name,$query)>0 OR instr(reference,$query)>0)");
			}
			list2.Add(("$query", text));
		}
		string text2 = ((list.Count == 0) ? string.Empty : (" WHERE " + string.Join(" AND ", list)));
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM item" + text2;
		foreach (var (parameterName, value) in list2)
		{
			sqliteCommand.Parameters.AddWithValue(parameterName, value);
		}
		int total = Convert.ToInt32(sqliteCommand.ExecuteScalar());
		using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
		sqliteCommand2.CommandText = $"SELECT {"id,kind,type,rarity,level,grade,name,reference,jobs,set_index,stack_limit,icon_path,icon_index,import_script,EXISTS(SELECT 1 FROM package_entry p WHERE p.container_id=item.id),EXISTS(SELECT 1 FROM package_entry p WHERE p.item_id=item.id)"} FROM item{text2} ORDER BY type,id LIMIT $limit OFFSET $offset";
		foreach (var (parameterName2, value2) in list2)
		{
			sqliteCommand2.Parameters.AddWithValue(parameterName2, value2);
		}
		sqliteCommand2.Parameters.AddWithValue("$limit", limit);
		sqliteCommand2.Parameters.AddWithValue("$offset", offset);
		using SqliteDataReader sqliteDataReader = sqliteCommand2.ExecuteReader();
		List<ItemIndexRow> list3 = new List<ItemIndexRow>();
		while (sqliteDataReader.Read())
		{
			list3.Add(Read(sqliteDataReader));
		}
		return new ItemIndexPage(list3, total, offset, limit);
	}

	public PvfItemIndex(PvfDocuments documents, PvfStringTable strings, Action<int, int>? progress = null)
	{
		runtimeConnection = new Lazy<string>(() => BuildRuntimeIndex(documents, strings, progress));
	}

	public static bool IsRuntimeComplete(PvfContentSource source)
	{
		if (File.Exists(RuntimePath(source)))
		{
			return IsValidRuntime(RuntimePath(source), RuntimeStamp(source));
		}
		return false;
	}

	private static string RuntimePath(PvfContentSource source)
	{
		return source.CachePath + ".items-v2.db";
	}

	private static string RuntimeStamp(PvfContentSource source)
	{
		return source.Fingerprint + ":items-v2";
	}

	private static string Connection(string file, SqliteOpenMode mode)
	{
		return new SqliteConnectionStringBuilder
		{
			DataSource = file,
			Mode = mode,
			Pooling = false
		}.ToString();
	}

	private static bool IsValidRuntime(string path, string stamp)
	{
		try
		{
			using SqliteConnection sqliteConnection = new SqliteConnection(Connection(path, SqliteOpenMode.ReadOnly));
			sqliteConnection.Open();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.CommandText = "PRAGMA quick_check";
			bool flag = sqliteCommand.ExecuteScalar() as string == "ok";
			using (FileStream source = File.OpenRead(path))
			{
				flag &= File.Exists(path + ".sha256") && File.ReadAllText(path + ".sha256").Trim() == Convert.ToHexString(SHA256.HashData(source));
			}
			sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='source'";
			flag &= sqliteCommand.ExecuteScalar() as string == stamp;
			sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='complete'";
			return flag & (sqliteCommand.ExecuteScalar() as string == "true");
		}
		catch (Exception ex) when (((ex is SqliteException || ex is IOException) ? 1 : 0) != 0)
		{
			return false;
		}
	}

	private int MetadataCount(string key)
	{
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key=$key";
		sqliteCommand.Parameters.AddWithValue("$key", key);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar());
	}

	private static string BuildRuntimeIndex(PvfDocuments documents, PvfStringTable strings, Action<int, int>? progress)
	{
		string text = RuntimePath(documents.Source);
		string text2 = RuntimeStamp(documents.Source);
		if (File.Exists(text))
		{
			if (IsValidRuntime(text, text2))
			{
				return Connection(text, SqliteOpenMode.ReadOnly);
			}
			File.Move(text, text + ".invalid-" + Guid.NewGuid().ToString("N"));
		}
		string text3 = text + ".building-" + Guid.NewGuid().ToString("N");
		Dictionary<string, JsonElement> fields;
		try
		{
			using (SqliteConnection sqliteConnection = new SqliteConnection(Connection(text3, SqliteOpenMode.ReadWriteCreate)))
			{
				sqliteConnection.Open();
				using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
				sqliteCommand.CommandText = "CREATE TABLE metadata(key TEXT PRIMARY KEY,value TEXT NOT NULL);\r\nCREATE TABLE item(id INTEGER PRIMARY KEY,kind TEXT NOT NULL,type TEXT NOT NULL,rarity INTEGER,\r\n  level INTEGER NOT NULL,grade INTEGER,name TEXT NOT NULL,reference TEXT NOT NULL,jobs TEXT NOT NULL,\r\n  set_index INTEGER,stack_limit INTEGER,icon_path TEXT,icon_index INTEGER,import_script INTEGER NOT NULL);\r\nCREATE TABLE package_entry(container_id INTEGER NOT NULL,source TEXT NOT NULL,group_index INTEGER NOT NULL,\r\n  ordinal INTEGER NOT NULL,item_id INTEGER NOT NULL,count INTEGER NOT NULL,extra TEXT NOT NULL,\r\n  PRIMARY KEY(container_id,source,group_index,ordinal)) WITHOUT ROWID;\r\nCREATE INDEX item_browse ON item(kind,type,rarity,level);\r\nCREATE INDEX item_level ON item(level);\r\nCREATE INDEX item_set ON item(set_index) WHERE set_index IS NOT NULL;\r\nCREATE INDEX package_member ON package_entry(item_id);";
				sqliteCommand.ExecuteNonQuery();
				using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
				using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
				sqliteCommand2.Transaction = sqliteTransaction;
				sqliteCommand2.CommandText = "INSERT INTO item VALUES(" + string.Join(',', from i in Enumerable.Range(0, 14)
					select "$p" + i) + ")";
				for (int num = 0; num < 14; num++)
				{
					sqliteCommand2.Parameters.Add(new SqliteParameter("$p" + num, DBNull.Value));
				}
				using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
				sqliteCommand3.Transaction = sqliteTransaction;
				sqliteCommand3.CommandText = "INSERT INTO package_entry VALUES($id,$source,$group,$ordinal,$item,$count,$extra)";
				string[] array = new string[7] { "$id", "$source", "$group", "$ordinal", "$item", "$count", "$extra" };
				foreach (string name in array)
				{
					sqliteCommand3.Parameters.Add(new SqliteParameter(name, DBNull.Value));
				}
				int num3 = 0;
				int num4 = 0;
				int num5 = documents.Index("equipment").Count + documents.Index("stackable").Count;
				array = new string[2] { "equipment", "stackable" };
				foreach (string text4 in array)
				{
					foreach (KeyValuePair<int, string> item in from p in documents.Index(text4)
						orderby p.Key
						select p)
					{
						item.Deconstruct(out var key, out var value);
						int num6 = key;
						string relative = value;
						if (num3 % 1000 == 0)
						{
							progress?.Invoke(num3, num5);
						}
						fields = PvfDocuments.Sections(documents.Tokens(documents.Resolve(text4, relative))).EnumerateObject().ToDictionary<JsonProperty, string, JsonElement>((JsonProperty p) => p.Name, (JsonProperty p) => p.Value, StringComparer.Ordinal);
						string tag = ((text4 == "equipment") ? "[equipment type]" : "[stackable type]");
						bool flag = Text(tag) == null;
						if (flag)
						{
							string relative2 = Text("[import script]") ?? throw new InvalidDataException($"PVF item {num6} has no type");
							foreach (JsonProperty item2 in PvfDocuments.Sections(documents.Tokens(documents.Resolve(text4, relative2))).EnumerateObject())
							{
								fields.TryAdd(item2.Name, item2.Value);
							}
						}
						string text5 = Text(tag) ?? throw new InvalidDataException($"PVF item {num6} has an unresolved import");
						string text6 = Text("[name]") ?? num6.ToString();
						string text7 = strings.Expand(text6);
						string text8 = ((fields.TryGetValue("[usable job]", out var value2) && value2.GetArrayLength() > 0) ? string.Join(',', from v in value2[0].EnumerateArray()
							where v.ValueKind == JsonValueKind.String
							select v.GetString()) : "");
						string text9 = null;
						int? num7 = null;
						if (fields.TryGetValue("[icon]", out var value3) && value3.GetArrayLength() > 0 && value3[0].GetArrayLength() >= 2 && value3[0][0].ValueKind == JsonValueKind.String && value3[0][1].TryGetInt32(out var value4))
						{
							text9 = value3[0][0].GetString().Replace('\\', '/').ToLowerInvariant();
							num7 = value4;
						}
						object[] array2 = new object[14]
						{
							num6,
							text4,
							text5,
							Int("[rarity]"),
							Int("[minimum level]").GetValueOrDefault(),
							Int("[grade]"),
							text7,
							text6,
							text8,
							Int("[part set index]"),
							Int("[stack limit]"),
							text9,
							num7,
							flag ? 1 : 0
						};
						for (int num8 = 0; num8 < array2.Length; num8++)
						{
							sqliteCommand2.Parameters[num8].Value = array2[num8] ?? DBNull.Value;
						}
						sqliteCommand2.ExecuteNonQuery();
						num3++;
						if (text7 != text6)
						{
							num4++;
						}
						if ((text4 != "stackable") | flag)
						{
							continue;
						}
						(string, string, int)[] array3 = new(string, string, int)[2]
						{
							("[package data]", "package", 2),
							("[avatar]", "avatar", 4)
						};
						for (key = 0; key < array3.Length; key++)
						{
							var (text10, text11, num9) = array3[key];
							if ((text11 == "avatar" && text5 != "[booster selection]") || !fields.TryGetValue(text10, out var value5))
							{
								continue;
							}
							for (int num10 = 0; num10 < value5.GetArrayLength(); num10++)
							{
								JsonElement[] array4 = value5[num10].EnumerateArray().ToArray();
								if (array4.Length % num9 != 0 || array4.Any((JsonElement v) => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var _)))
								{
									throw new InvalidDataException($"Malformed package {num6}/{text10}");
								}
								for (int num11 = 0; num11 < array4.Length; num11 += num9)
								{
									if (!(text11 == "avatar") || array4[num11].GetInt32() != 0)
									{
										object[] array5 = new object[7]
										{
											num6,
											text11,
											num10,
											num11 / num9,
											array4[num11].GetInt32(),
											array4[num11 + 1].GetInt32(),
											(num9 == 4) ? (array4[num11 + 2].ToString() + "," + array4[num11 + 3]) : ""
										};
										for (int num12 = 0; num12 < array5.Length; num12++)
										{
											sqliteCommand3.Parameters[num12].Value = array5[num12];
										}
										sqliteCommand3.ExecuteNonQuery();
									}
								}
							}
						}
						int? Int(string tag2)
						{
							JsonElement? jsonElement = First(tag2);
							if (jsonElement.HasValue)
							{
								JsonElement valueOrDefault = jsonElement.GetValueOrDefault();
								if (valueOrDefault.ValueKind == JsonValueKind.Number && valueOrDefault.TryGetInt32(out var value6))
								{
									return value6;
								}
							}
							return null;
						}
						string? Text(string tag2)
						{
							JsonElement? jsonElement = First(tag2);
							if (jsonElement.HasValue)
							{
								JsonElement valueOrDefault = jsonElement.GetValueOrDefault();
								if (valueOrDefault.ValueKind == JsonValueKind.String)
								{
									return valueOrDefault.GetString();
								}
							}
							return null;
						}
					}
				}
				using SqliteCommand sqliteCommand4 = sqliteConnection.CreateCommand();
				sqliteCommand4.Transaction = sqliteTransaction;
				sqliteCommand4.CommandText = "INSERT INTO metadata VALUES('source',$source),('total',$total),('names_resolved',$names),('complete','true')";
				sqliteCommand4.Parameters.AddWithValue("$source", text2);
				sqliteCommand4.Parameters.AddWithValue("$total", num3.ToString());
				sqliteCommand4.Parameters.AddWithValue("$names", num4.ToString());
				sqliteCommand4.ExecuteNonQuery();
				sqliteTransaction.Commit();
				progress?.Invoke(num5, num5);
			}
			try
			{
				File.Move(text3, text);
			}
			catch (IOException) when (File.Exists(text))
			{
				File.Delete(text3);
			}
			using (FileStream source = File.OpenRead(text))
			{
				File.WriteAllText(text + ".sha256", Convert.ToHexString(SHA256.HashData(source)));
			}
			return Connection(text, SqliteOpenMode.ReadOnly);
		}
		finally
		{
			if (File.Exists(text3))
			{
				File.Delete(text3);
			}
		}
		JsonElement? First(string key2)
		{
			if (!fields.TryGetValue(key2, out var value6) || value6.GetArrayLength() <= 0 || value6[0].GetArrayLength() <= 0)
			{
				return null;
			}
			return value6[0][0];
		}
	}
}
