using System;
using System.CodeDom.Compiler;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.RegularExpressions.Generated;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class PvfStringTable
{
	private readonly string? _connectionString;

	private readonly PvfDocuments? runtime;

	private readonly ConcurrentDictionary<int, Lazy<Dictionary<string, string>>> loaded = new ConcurrentDictionary<int, Lazy<Dictionary<string, string>>>();

	public int Tables { get; }

	public int Entries { get; }
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex ReferencePattern()
	{
		return _003CRegexGenerator_g_003EFD1598E13FB0E1A803F39FDBD86BE060876D47BE0A3007CC223856A92634B9F65__ReferencePattern_0.Instance;
	}

	public PvfStringTable(string path)
	{
		if (!File.Exists(path))
		{
			throw new FileNotFoundException("Missing CN115 string table database", path);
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
			throw new InvalidDataException("CN115 string table extraction is incomplete");
		}
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM string_table";
		Tables = Convert.ToInt32(sqliteCommand.ExecuteScalar());
		sqliteCommand.CommandText = "SELECT value FROM metadata WHERE key='total'";
		Entries = (int.TryParse(sqliteCommand.ExecuteScalar() as string, out var result) ? result : 0);
	}

	private SqliteConnection Open()
	{
		SqliteConnection sqliteConnection = new SqliteConnection(_connectionString);
		sqliteConnection.Open();
		return sqliteConnection;
	}

	public string? Find(int table, string key)
	{
		if (string.IsNullOrEmpty(key) || key.Length > 200)
		{
			return null;
		}
		if (runtime != null)
		{
			return Table(table).GetValueOrDefault(key);
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT value FROM string_entry WHERE table_id=$table AND key=$key";
		sqliteCommand.Parameters.AddWithValue("$table", table);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		return sqliteCommand.ExecuteScalar() as string;
	}

	public string Expand(string? text)
	{
		if (string.IsNullOrEmpty(text) || !text.Contains("::", StringComparison.Ordinal))
		{
			return text ?? string.Empty;
		}
		return ReferencePattern().Replace(text, (Match match) => (!int.TryParse(match.Groups[1].ValueSpan, out var result)) ? match.Value : (Find(result, match.Groups[2].Value) ?? match.Value));
	}

	public IReadOnlyList<StringTableHit> FindByValue(string query, IReadOnlyList<int> tables, int limit)
	{
		if (string.IsNullOrWhiteSpace(query) || query.Length > 80 || tables.Count == 0 || limit <= 0)
		{
			return Array.Empty<StringTableHit>();
		}
		if (runtime != null)
		{
			return (from p in tables.Distinct().SelectMany((int id) => from p in Table(id)
					where p.Value.Contains(query.Trim(), StringComparison.Ordinal)
					select new StringTableHit(id, p.Key, p.Value))
				orderby p.Value.Length, p.Table
				select p).ThenBy<StringTableHit, string>((StringTableHit p) => p.Key, StringComparer.Ordinal).Take(Math.Min(limit, 500)).ToArray();
		}
		using SqliteConnection sqliteConnection = Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		string text = string.Join(',', tables.Select((int _, int index) => "$t" + index));
		sqliteCommand.CommandText = "SELECT table_id,key,value FROM string_entry\nWHERE table_id IN (" + text + ") AND instr(value,$query)>0\nORDER BY length(value),table_id,key LIMIT $limit";
		for (int num = 0; num < tables.Count; num++)
		{
			sqliteCommand.Parameters.AddWithValue("$t" + num, tables[num]);
		}
		sqliteCommand.Parameters.AddWithValue("$query", query.Trim());
		sqliteCommand.Parameters.AddWithValue("$limit", Math.Min(limit, 500));
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<StringTableHit> list = new List<StringTableHit>();
		while (sqliteDataReader.Read())
		{
			list.Add(new StringTableHit(sqliteDataReader.GetInt32(0), sqliteDataReader.GetString(1), sqliteDataReader.GetString(2)));
		}
		return list;
	}

	public PvfStringTable(PvfDocuments documents)
	{
		runtime = documents;
		Tables = documents.Index("n_string").Count;
	}

	private Dictionary<string, string> Table(int id)
	{
		return loaded.GetOrAdd(id, (int key) => new Lazy<Dictionary<string, string>>(() => (!runtime.Index("n_string").TryGetValue(key, out var path)) ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(runtime.Source.Derived("cn115-strings-v1:" + id, delegate
		{
			Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
			string[] array = runtime.Source.ReadText(path).Split('\n');
			for (int i = 0; i < array.Length; i++)
			{
				string text = array[i].Trim().TrimStart('\ufeff');
				if (text.Length != 0 && !text.StartsWith("//", StringComparison.Ordinal))
				{
					int num = text.IndexOf('>');
					if (num > 0)
					{
						string text2 = text.Substring(0, num).Trim();
						string text3 = text.Substring(num + 1).Trim();
						if (dictionary.TryGetValue(text2, out var value) && value != text3)
						{
							throw new InvalidDataException("Conflicting string key: " + path + "/" + text2);
						}
						dictionary[text2] = text3;
					}
				}
			}
			return JsonSerializer.SerializeToUtf8Bytes(dictionary);
		}, delegate(byte[] bytes)
		{
			try
			{
				return JsonSerializer.Deserialize<Dictionary<string, string>>(bytes) != null;
			}
			catch (JsonException)
			{
				return false;
			}
		})))).Value;
	}
}
