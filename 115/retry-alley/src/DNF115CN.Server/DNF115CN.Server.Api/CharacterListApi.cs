using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Server.Api;

/// <summary>
/// 客户端「角色列表」不是协议包，而是 HTTP + JSON：
///   请求 body 形如 {"api": "...", "req_type": 3, "member_name": [ "..." ]}
///   响应必须是 {"character_info":[ { 16 个字段 } ]}
/// 字段名、类型取自客户端二进制里的明文键（character_info / member_name /
/// server_group / avatar_color1 / avatar_color2 / avatar_index / growth_type /
/// state_message / weapon_index / weapon_skin_index / expert_job /
/// expert_job_exp / fame_value / level / reputation / grow_avatar_visible_option）。
/// 注意：ServerConfig.JsonOptions 使用 CamelCase 命名策略，所以这里不能用
/// Results.Json(匿名对象)，只能手写 Utf8JsonWriter 保证键名逐字一致。
/// </summary>
public static class CharacterListApi
{
	/// <summary>显式注册的候选路径（GET/POST 都收）。</summary>
	private static readonly string[] Paths = new string[16]
	{
		"/character_info", "/character-info", "/characterinfo", "/character",
		"/api/character_info", "/api/character-info", "/api/character", "/api/characterinfo",
		"/character/list", "/character_list", "/api/character/list", "/api/character_list",
		"/roster", "/api/roster", "/get_character_info", "/api/get_character_info"
	};

	private static readonly string[] Methods = new string[2] { "GET", "POST" };

	public static void Map(WebApplication app, ServerComposition composition)
	{
		Map(app, composition.Log, composition.Database);
	}

	/// <summary>测试宿主用：只要日志与数据库两个依赖就能挂载同一批路由。</summary>
	public static void Map(WebApplication app, ServerLog log, SqliteConnectionFactory database)
	{
		foreach (string path in Paths)
		{
			string captured = path;
			app.MapMethods(captured, Methods, (Func<HttpContext, Task<IResult>>)((HttpContext http) => ServeAsync(http, log, database)));
		}
		// 登录接口已占用 GET /，这里只加 POST /（客户端可能就把 JSON 打到 base url 根上）。
		app.MapPost("/", (Func<HttpContext, Task<IResult>>)((HttpContext http) => ServeAsync(http, log, database)));
		app.MapPost("/api", (Func<HttpContext, Task<IResult>>)((HttpContext http) => ServeAsync(http, log, database)));
	}

	/// <summary>兜底 catch-all 用：这些路径一定是角色列表请求。</summary>
	public static bool IsCharacterPath(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return false;
		}
		string text = path.ToLowerInvariant();
		return text.Contains("charac", StringComparison.Ordinal) || text.Contains("roster", StringComparison.Ordinal) || text.Contains("character_info", StringComparison.Ordinal);
	}

	/// <summary>兜底 catch-all 用：从 body 的 "api" 值判断是不是角色列表请求。</summary>
	public static bool IsCharacterRequest(string path, string body)
	{
		if (IsCharacterPath(path))
		{
			return true;
		}
		string api = Api(body);
		if (api.Length == 0)
		{
			return false;
		}
		string text = api.ToLowerInvariant();
		return text.Contains("charac", StringComparison.Ordinal) || text.Contains("roster", StringComparison.Ordinal) || text.Contains("member", StringComparison.Ordinal);
	}

	public static Task<IResult> ServeAsync(HttpContext http, ServerComposition composition)
	{
		return ServeAsync(http, composition.Log, composition.Database);
	}

	public static async Task<IResult> ServeAsync(HttpContext http, ServerLog log, SqliteConnectionFactory database)
	{
		string body = await ReadBodyAsync(http).ConfigureAwait(continueOnCapturedContext: false);
		string api = Api(body);
		List<string> names = Names(body);
		string account = Account(body);
		try
		{
			byte[] payload = BuildPayload(database, account, names);
			int count = Count(payload);
			log.Write(LogLevel.Info, "CHARINFO", $"{http.Request.Method} {http.Request.Path} api={(api.Length == 0 ? "-" : api)} req_type={ReqType(body)} 账号={(account.Length == 0 ? "-" : account)} member_name=[{string.Join(",", names)}] → 返回 {count} 个角色");
			return Results.Bytes(payload, "application/json; charset=utf-8");
		}
		catch (Exception ex) when (((ex is SqliteException || ex is InvalidOperationException || ex is IOException) ? 1 : 0) != 0)
		{
			log.Write(LogLevel.Error, "CHARINFO", "角色列表查询失败：" + ex.Message);
			return Results.Json(new
			{
				ok = false,
				error = ex.Message
			}, statusCode: 500);
		}
	}

	internal static byte[] BuildPayload(SqliteConnectionFactory database, string account, List<string> names)
	{
		List<CharacterRow> rows = Query(database, account);
		if (names.Count > 0)
		{
			List<CharacterRow> list = new List<CharacterRow>(rows.Count);
			foreach (CharacterRow row in rows)
			{
				foreach (string name in names)
				{
					if (string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase))
					{
						list.Add(row);
						break;
					}
				}
			}
			// 客户端给了名字却一个都对不上（可能是缓存/别的账号）时退回全量，
			// 否则登录界面的副职业按钮拿不到任何数据。
			if (list.Count > 0)
			{
				rows = list;
			}
		}
		using MemoryStream memoryStream = new MemoryStream();
		using (Utf8JsonWriter utf8JsonWriter = new Utf8JsonWriter(memoryStream, new JsonWriterOptions
		{
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
		}))
		{
			utf8JsonWriter.WriteStartObject();
			utf8JsonWriter.WriteStartArray("character_info");
			foreach (CharacterRow item in rows)
			{
				utf8JsonWriter.WriteStartObject();
				utf8JsonWriter.WriteString("member_name", item.Name);
				utf8JsonWriter.WriteNumber("server_group", 0);
				utf8JsonWriter.WriteNumber("growth_type", item.Growth);
				utf8JsonWriter.WriteNumber("job", item.Job);
				utf8JsonWriter.WriteNumber("level", item.Level);
				utf8JsonWriter.WriteNumber("expert_job", item.ExpertJob);
				utf8JsonWriter.WriteNumber("expert_job_exp", item.ExpertJobExp);
				utf8JsonWriter.WriteNumber("fame_value", 0);
				utf8JsonWriter.WriteNumber("reputation", 0);
				utf8JsonWriter.WriteString("state_message", string.Empty);
				utf8JsonWriter.WriteNumber("weapon_index", 0);
				utf8JsonWriter.WriteNumber("weapon_skin_index", 0);
				utf8JsonWriter.WriteNumber("grow_avatar_visible_option", 0);
				utf8JsonWriter.WriteStartArray("avatar_color1");
				utf8JsonWriter.WriteEndArray();
				utf8JsonWriter.WriteStartArray("avatar_color2");
				utf8JsonWriter.WriteEndArray();
				utf8JsonWriter.WriteStartArray("avatar_index");
				utf8JsonWriter.WriteEndArray();
				utf8JsonWriter.WriteEndObject();
			}
			utf8JsonWriter.WriteEndArray();
			utf8JsonWriter.WriteEndObject();
		}
		return memoryStream.ToArray();
	}

	private static List<CharacterRow> Query(SqliteConnectionFactory database, string account)
	{
		List<CharacterRow> list = new List<CharacterRow>();
		using SqliteConnection sqliteConnection = database.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT c.name,c.level,c.job,c.growth,COALESCE(e.job,0),COALESCE(e.experience,0) FROM character c JOIN account a ON a.account_id=c.account_id LEFT JOIN character_expert_job e ON e.character_id=c.character_id" + ((account.Length == 0) ? "" : " WHERE a.account_name=$account COLLATE NOCASE") + " ORDER BY c.account_id,c.slot";
		if (account.Length != 0)
		{
			sqliteCommand.Parameters.AddWithValue("$account", account);
		}
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		while (sqliteDataReader.Read())
		{
			list.Add(new CharacterRow(sqliteDataReader.GetString(0), sqliteDataReader.GetInt32(1), sqliteDataReader.GetInt32(2), sqliteDataReader.GetInt32(3), sqliteDataReader.GetInt32(4), checked((int)sqliteDataReader.GetInt64(5))));
		}
		return list;
	}

	private static int Count(byte[] payload)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(payload);
		if (!jsonDocument.RootElement.TryGetProperty("character_info", out JsonElement value))
		{
			return 0;
		}
		return value.GetArrayLength();
	}

	private static async Task<string> ReadBodyAsync(HttpContext http)
	{
		if (!(http.Request.ContentLength > 0) && !http.Request.Headers.ContainsKey("Transfer-Encoding"))
		{
			return string.Empty;
		}
		http.Request.EnableBuffering();
		using StreamReader streamReader = new StreamReader(http.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, -1, leaveOpen: true);
		string text = await streamReader.ReadToEndAsync().ConfigureAwait(continueOnCapturedContext: false);
		http.Request.Body.Position = 0L;
		if (text.Length > 4096)
		{
			text = text.Substring(0, 4096);
		}
		return text;
	}

	/// <summary>兜底 catch-all 用：读 body 判断来意，读完把流复位，随后 ServeAsync 还能再读一次。</summary>
	internal static Task<string> PeekBodyAsync(HttpContext http)
	{
		return ReadBodyAsync(http);
	}

	private static JsonElement? Root(string body)
	{
		if (body.Length == 0 || body.TrimStart().Length == 0 || body.TrimStart()[0] != '{')
		{
			return null;
		}
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(body, new JsonDocumentOptions
			{
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip
			});
			return jsonDocument.RootElement.Clone();
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static string Api(string body)
	{
		return Text(body, "api");
	}

	private static string ReqType(string body)
	{
		JsonElement? jsonElement = Root(body);
		if (!jsonElement.HasValue)
		{
			return "-";
		}
		foreach (JsonProperty item in jsonElement.GetValueOrDefault().EnumerateObject())
		{
			if (item.Name.Equals("req_type", StringComparison.OrdinalIgnoreCase))
			{
				return item.Value.ValueKind switch
				{
					JsonValueKind.Number => item.Value.GetRawText(),
					JsonValueKind.String => item.Value.GetString() ?? "-",
					_ => "-"
				};
			}
		}
		return "-";
	}

	private static string Account(string body)
	{
		string text = Text(body, "user_account");
		if (text.Length == 0)
		{
			text = Text(body, "account");
		}
		if (text.Length == 0)
		{
			text = Text(body, "account_name");
		}
		return text;
	}

	private static string Text(string body, string key)
	{
		JsonElement? jsonElement = Root(body);
		if (!jsonElement.HasValue)
		{
			return string.Empty;
		}
		foreach (JsonProperty item in jsonElement.GetValueOrDefault().EnumerateObject())
		{
			if (item.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
			{
				if (item.Value.ValueKind == JsonValueKind.String)
				{
					return item.Value.GetString() ?? string.Empty;
				}
				if (item.Value.ValueKind == JsonValueKind.Number)
				{
					return item.Value.GetRawText();
				}
			}
		}
		return string.Empty;
	}

	private static List<string> Names(string body)
	{
		List<string> list = new List<string>();
		JsonElement? jsonElement = Root(body);
		if (!jsonElement.HasValue)
		{
			return list;
		}
		foreach (JsonProperty item in jsonElement.GetValueOrDefault().EnumerateObject())
		{
			if (!item.Name.Equals("member_name", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (item.Value.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item2 in item.Value.EnumerateArray())
				{
					if (item2.ValueKind == JsonValueKind.String)
					{
						string text = item2.GetString();
						if (!string.IsNullOrEmpty(text))
						{
							list.Add(text);
						}
					}
				}
			}
			else if (item.Value.ValueKind == JsonValueKind.String)
			{
				string text2 = item.Value.GetString();
				if (!string.IsNullOrEmpty(text2))
				{
					list.Add(text2);
				}
			}
		}
		return list;
	}

	private readonly struct CharacterRow
	{
		public string Name { get; }

		public int Level { get; }

		public int Job { get; }

		public int Growth { get; }

		public int ExpertJob { get; }

		public int ExpertJobExp { get; }

		public CharacterRow(string name, int level, int job, int growth, int expertJob, int expertJobExp)
		{
			Name = name;
			Level = level;
			Job = job;
			Growth = growth;
			ExpertJob = expertJob;
			ExpertJobExp = expertJobExp;
		}
	}
}
