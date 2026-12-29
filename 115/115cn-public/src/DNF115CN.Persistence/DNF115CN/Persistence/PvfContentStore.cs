using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class PvfContentStore
{
	private readonly string? _connectionString;

	private readonly PvfDocuments? runtime;

	private readonly ConcurrentDictionary<(string Kind, long Id), PvfContentRecord> records = new ConcurrentDictionary<(string, long), PvfContentRecord>();

	private readonly ConcurrentDictionary<long, PvfContentRecord> resolvedEquipment = new ConcurrentDictionary<long, PvfContentRecord>();

	private readonly ConcurrentDictionary<string, PvfContentRecord> equipmentImportPaths = new ConcurrentDictionary<string, PvfContentRecord>(StringComparer.Ordinal);

	private const int RecordCacheLimit = 4096;

	public PvfDocuments? Runtime => runtime;

	public PvfContentStore(string path)
	{
		if (!File.Exists(path))
		{
			throw new FileNotFoundException("Missing CN115 content database", path);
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
			throw new InvalidDataException("CN115 content extraction is incomplete");
		}
	}

	private SqliteConnection Open()
	{
		SqliteConnection sqliteConnection = new SqliteConnection(_connectionString);
		sqliteConnection.Open();
		return sqliteConnection;
	}

	public PvfContentRecord? FindQuest(long id)
	{
		return Find("quest", id);
	}

	public PvfContentRecord? FindEquipment(long id)
	{
		PvfContentRecord resolved;
		if (resolvedEquipment.TryGetValue(id, out resolved))
		{
			return resolved;
		}
		PvfContentRecord pvfContentRecord = Find("equipment", id);
		if ((object)pvfContentRecord == null)
		{
			return null;
		}
		resolved = PvfEquipmentImports.Resolve(pvfContentRecord, FindEquipmentPath);
		if (resolvedEquipment.Count < RecordCacheLimit)
		{
			resolvedEquipment.TryAdd(id, resolved);
		}
		return resolved;
	}

	public PvfContentRecord? FindStackable(long id)
	{
		return Find("stackable", id);
	}

	public IReadOnlyList<(long Id, string Name)> SearchItems(string query)
	{
		if (runtime != null)
		{
			return RuntimeSearch(query);
		}
		if (string.IsNullOrWhiteSpace(query) || query.Length > 80)
		{
			return Array.Empty<(long, string)>();
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id,COALESCE(json_extract(sections,'$.\"[name]\"[0][0]'),path) FROM content\r\nWHERE kind IN ('equipment','stackable') AND\r\n(id=$id OR instr(COALESCE(json_extract(sections,'$.\"[name]\"[0][0]'),path),$query)>0)\r\nORDER BY id LIMIT 40";
		sqliteCommand.Parameters.AddWithValue("$id", long.TryParse(query, out var result) ? result : (-1));
		sqliteCommand.Parameters.AddWithValue("$query", query);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<(long, string)> list = new List<(long, string)>();
		while (sqliteDataReader.Read())
		{
			list.Add((sqliteDataReader.GetInt64(0), sqliteDataReader.GetString(1)));
		}
		return list;
	}

	public IReadOnlyDictionary<long, (string Name, string Kind)> ItemNames(IReadOnlyCollection<long> ids)
	{
		if (runtime != null)
		{
			return RuntimeItemNames(ids);
		}
		Dictionary<long, (string, string)> dictionary = new Dictionary<long, (string, string)>();
		if (ids.Count == 0)
		{
			return dictionary;
		}
		using SqliteConnection sqliteConnection = Open();
		foreach (long[] item in ids.Distinct().Chunk(400))
		{
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			string text = string.Join(',', item.Select((long _, int index) => "$i" + index));
			sqliteCommand.CommandText = "SELECT id,COALESCE(json_extract(sections,'$.\"[name]\"[0][0]'),path),kind FROM content\r\nWHERE kind IN ('equipment','stackable') AND id IN (" + text + ")";
			for (int num = 0; num < item.Length; num++)
			{
				sqliteCommand.Parameters.AddWithValue("$i" + num, item[num]);
			}
			using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
			while (sqliteDataReader.Read())
			{
				dictionary[sqliteDataReader.GetInt64(0)] = (sqliteDataReader.GetString(1), sqliteDataReader.GetString(2));
			}
		}
		return dictionary;
	}

	public IReadOnlyList<(long Id, string Name, string Kind)> FindItemsByNameReference(IReadOnlyList<string> references, int limit)
	{
		if (runtime != null)
		{
			return RuntimeReferences(references, limit);
		}
		if (references.Count == 0 || limit <= 0)
		{
			return Array.Empty<(long, string, string)>();
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		string text = string.Join(',', references.Take(400).Select((string _, int index) => "$r" + index));
		sqliteCommand.CommandText = "SELECT id,json_extract(sections,'$.\"[name]\"[0][0]'),kind FROM content\r\nWHERE kind IN ('equipment','stackable') AND json_extract(sections,'$.\"[name]\"[0][0]') IN (" + text + ")\r\nORDER BY id LIMIT $limit";
		for (int num = 0; num < Math.Min(references.Count, 400); num++)
		{
			sqliteCommand.Parameters.AddWithValue("$r" + num, references[num]);
		}
		sqliteCommand.Parameters.AddWithValue("$limit", limit);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<(long, string, string)> list = new List<(long, string, string)>();
		while (sqliteDataReader.Read())
		{
			list.Add((sqliteDataReader.GetInt64(0), sqliteDataReader.GetString(1), sqliteDataReader.GetString(2)));
		}
		return list;
	}

	public JsonElement Metadata(string key)
	{
		if (runtime != null)
		{
			return runtime.Tokens(key);
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key=$key";
		sqliteCommand.Parameters.AddWithValue("$key", key);
		using JsonDocument jsonDocument = JsonDocument.Parse((sqliteCommand.ExecuteScalar() as string) ?? throw new InvalidDataException("Missing content metadata: " + key));
		return jsonDocument.RootElement.Clone();
	}

	public IReadOnlyList<long> QuestIds()
	{
		if (runtime != null)
		{
			return runtime.Index("quest").Keys.Select((Func<int, long>)((int i) => i)).Order().ToArray();
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id FROM content WHERE kind='quest' ORDER BY id";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<long> list = new List<long>();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetInt64(0));
		}
		return list;
	}

	public IReadOnlyList<PvfContentRecord> QuestRecords()
	{
		if (runtime != null)
		{
			return (from id in QuestIds()
				select FindQuest(id)).ToArray();
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id,path,sha256,sections,tokens FROM content WHERE kind='quest' ORDER BY id";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<PvfContentRecord> list = new List<PvfContentRecord>();
		while (sqliteDataReader.Read())
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(sqliteDataReader.GetString(3));
			using JsonDocument jsonDocument2 = JsonDocument.Parse(sqliteDataReader.GetString(4));
			list.Add(new PvfContentRecord(sqliteDataReader.GetInt64(0), sqliteDataReader.GetString(1), sqliteDataReader.GetString(2), jsonDocument.RootElement.Clone(), jsonDocument2.RootElement.Clone()));
		}
		return list;
	}

	public IReadOnlySet<long> EquipmentIds()
	{
		if (runtime != null)
		{
			return runtime.IndexWithExpire("equipment").Keys.Select((Func<int, long>)((int i) => i)).ToHashSet();
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id FROM content WHERE kind='equipment'";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		HashSet<long> hashSet = new HashSet<long>();
		while (sqliteDataReader.Read())
		{
			hashSet.Add(sqliteDataReader.GetInt64(0));
		}
		return hashSet;
	}

	private PvfContentRecord? Find(string kind, long id)
	{
		if (runtime != null)
		{
			return RuntimeFind(kind, id);
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT path,sha256,sections,tokens FROM content WHERE kind=$kind AND id=$id";
		sqliteCommand.Parameters.AddWithValue("$kind", kind);
		sqliteCommand.Parameters.AddWithValue("$id", id);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(sqliteDataReader.GetString(2));
		using JsonDocument jsonDocument2 = JsonDocument.Parse(sqliteDataReader.GetString(3));
		return new PvfContentRecord(id, sqliteDataReader.GetString(0), sqliteDataReader.GetString(1), jsonDocument.RootElement.Clone(), jsonDocument2.RootElement.Clone());
	}

	public PvfContentStore(PvfDocuments runtime)
	{
		this.runtime = runtime;
	}

	private PvfContentRecord? RuntimeFind(string kind, long id)
	{
		IReadOnlyDictionary<int, string> index = (kind is "equipment" or "stackable")
			? runtime.IndexWithExpire(kind)
			: runtime.Index(kind);
		bool flag = ((id < 0 || id > int.MaxValue) ? true : false);
		if (flag || !index.TryGetValue((int)id, out string path))
		{
			return null;
		}
		if (records.TryGetValue((kind, id), out PvfContentRecord value))
		{
			return value;
		}
		PvfContentRecord pvfContentRecord = Build();
		if (records.Count < 4096)
		{
			records.TryAdd((kind, id), pvfContentRecord);
		}
		return pvfContentRecord;
		PvfContentRecord Build()
		{
			string path2 = runtime.Resolve(kind, path);
			JsonElement jsonElement = runtime.Script(path2);
			JsonElement property = jsonElement.GetProperty("tokens");
			return new PvfContentRecord(id, path2, jsonElement.GetProperty("sha256").GetString(), PvfDocuments.Sections(property), property);
		}
	}

	private static string Name(PvfContentRecord record)
	{
		if (!record.Sections.TryGetProperty("[name]", out var value) || value.GetArrayLength() <= 0 || value[0].GetArrayLength() <= 0)
		{
			return record.Path;
		}
		return value[0][0].GetString();
	}

	private Dictionary<long, (string Name, string Kind)> RuntimeItemNames(IReadOnlyCollection<long> ids)
	{
		Dictionary<long, (string, string)> dictionary = new Dictionary<long, (string, string)>();
		foreach (long id in ids)
		{
			string[] array = new string[2] { "equipment", "stackable" };
			foreach (string text in array)
			{
				PvfContentRecord pvfContentRecord = RuntimeFind(text, id);
				if ((object)pvfContentRecord != null)
				{
					dictionary[id] = (Name(pvfContentRecord), text);
				}
			}
		}
		return dictionary;
	}

	private IEnumerable<(long Id, string Name, string Kind)> RuntimeNames()
	{
		string[] array = new string[2] { "equipment", "stackable" };
		foreach (string kind in array)
		{
			foreach (int item in runtime.IndexWithExpire(kind).Keys.Order())
			{
				PvfContentRecord pvfContentRecord = RuntimeFind(kind, item);
				if ((object)pvfContentRecord != null)
				{
					yield return (Id: item, Name: Name(pvfContentRecord), Kind: kind);
				}
			}
		}
	}

	private IReadOnlyList<(long Id, string Name)> RuntimeSearch(string query)
	{
		if (string.IsNullOrWhiteSpace(query) || query.Length > 80)
		{
			return Array.Empty<(long, string)>();
		}
		if (long.TryParse(query, out var result))
		{
			return (from r in RuntimeItemNames(new _003C_003Ez__ReadOnlySingleElementList<long>(result))
				select (Key: r.Key, Name: r.Value.Name)).ToArray();
		}
		return (from r in (from r in RuntimeNames()
				where r.Name.Contains(query, StringComparison.Ordinal)
				select r).Take(40)
			select (Id: r.Id, Name: r.Name)).ToArray();
	}

	private IReadOnlyList<(long Id, string Name, string Kind)> RuntimeReferences(IReadOnlyList<string> references, int limit)
	{
		HashSet<string> wanted = references.ToHashSet(StringComparer.Ordinal);
		if (limit > 0 && wanted.Count != 0)
		{
			return (from r in RuntimeNames()
				where wanted.Contains(r.Name)
				select r).Take(limit).ToArray();
		}
		return Array.Empty<(long, string, string)>();
	}

	private PvfContentRecord? FindEquipmentPath(string path)
	{
		if (runtime != null)
		{
			PvfContentRecord cachedPath;
			if (equipmentImportPaths.TryGetValue(path, out cachedPath))
			{
				return cachedPath;
			}
			string path2;
			try
			{
				path2 = runtime.Resolve("equipment", path);
			}
			catch (FileNotFoundException)
			{
				return null;
			}
			if (equipmentImportPaths.TryGetValue(path2, out cachedPath))
			{
				return cachedPath;
			}
			JsonElement jsonElement = runtime.Script(path2);
			JsonElement property = jsonElement.GetProperty("tokens");
			PvfContentRecord imported = new PvfContentRecord(0L, path2, jsonElement.GetProperty("sha256").GetString(), PvfDocuments.Sections(property), property);
			if (equipmentImportPaths.Count < RecordCacheLimit)
			{
				equipmentImportPaths.TryAdd(path, imported);
				equipmentImportPaths.TryAdd(path2, imported);
			}
			return imported;
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT id,path,sha256,sections,tokens FROM content WHERE kind='equipment' AND (path=$path OR path=$root)";
		sqliteCommand.Parameters.AddWithValue("$path", path);
		sqliteCommand.Parameters.AddWithValue("$root", "equipment/" + path);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(sqliteDataReader.GetString(3));
		using JsonDocument jsonDocument2 = JsonDocument.Parse(sqliteDataReader.GetString(4));
		PvfContentRecord pvfContentRecord = new PvfContentRecord(sqliteDataReader.GetInt64(0), sqliteDataReader.GetString(1), sqliteDataReader.GetString(2), jsonDocument.RootElement.Clone(), jsonDocument2.RootElement.Clone());
		return sqliteDataReader.Read() ? null : pvfContentRecord;
	}
}
