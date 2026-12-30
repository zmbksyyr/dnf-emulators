using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

#nullable enable

namespace DNF115CN.Game.Protocol;
























public static class Cn115ServerClock
{
	/// <summary>server103/config/server.json 的 fatigue.utcOffsetMinutes 实测值。</summary>
	public const int DefaultUtcOffsetMinutes = 480;

	private const string EnvOffset = "DFO_UTC_OFFSET_MINUTES";

	private static readonly object Gate = new object();

	private static int minutes = DefaultUtcOffsetMinutes;

	private static string? located;

	private static long stamp = -1L;

	private static bool warning;

	/// <summary>游戏时区偏移（分钟）。</summary>
	public static int UtcOffsetMinutes
	{
		get
		{
			lock (Gate)
			{
				Load();
				return minutes;
			}
		}
	}

	/// <summary>最近一次读到的 server.json 路径；走环境变量或默认值时返回 null。</summary>
	public static string? LocatedPath
	{
		get
		{
			lock (Gate)
			{
				Load();
				return located;
			}
		}
	}

	/// <summary>一次性诊断串（启动日志/GM 面板用）。</summary>
	public static string Describe()
	{
		lock (Gate)
		{
			Load();
			return string.Create(CultureInfo.InvariantCulture, $"game clock: utcOffsetMinutes={minutes}; server.json={located ?? "<none>"}");
		}
	}

	private static void Load()
	{
		string? forced = Environment.GetEnvironmentVariable(EnvOffset);
		if (int.TryParse(forced, NumberStyles.Integer, CultureInfo.InvariantCulture, out int overridden))
		{
			if (overridden >= -840 && overridden <= 840)
			{
				minutes = overridden;
				located = null;
				stamp = -1L;
				return;
			}
		}
		string? candidate = Locate();
		if (candidate == null)
		{
			if (!warning)
			{
				warning = true;
				Console.Error.WriteLine($"[clock] server.json not found; falling back to utcOffsetMinutes={DefaultUtcOffsetMinutes}");
			}
			minutes = DefaultUtcOffsetMinutes;
			located = null;
			stamp = -1L;
			return;
		}
		long ticks;
		try
		{
			ticks = File.GetLastWriteTimeUtc(candidate).Ticks;
		}
		catch (IOException)
		{
			ticks = 0L;
		}
		catch (UnauthorizedAccessException)
		{
			ticks = 0L;
		}
		if (located == candidate && ticks == stamp)
		{
			return;
		}
		int value = DefaultUtcOffsetMinutes;
		try
		{
			using JsonDocument document = JsonDocument.Parse(File.ReadAllText(candidate));
			if (document.RootElement.TryGetProperty("game", out JsonElement game)
				&& game.TryGetProperty("bootstrap", out JsonElement bootstrap)
				&& bootstrap.TryGetProperty("fatigue", out JsonElement fatigue)
				&& fatigue.TryGetProperty("utcOffsetMinutes", out JsonElement offset)
				&& offset.TryGetInt32(out int parsed)
				&& parsed >= -840 && parsed <= 840)
			{
				value = parsed;
			}
		}
		catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException || ex is NotSupportedException)
		{
			value = DefaultUtcOffsetMinutes;
		}
		minutes = value;
		located = candidate;
		stamp = ticks;
	}

	private static string? Locate()
	{
		string? env = Environment.GetEnvironmentVariable("DFO_SERVER_JSON");
		if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
		{
			return env;
		}
		string[] candidates = new string[]
		{
			Path.Combine(AppContext.BaseDirectory, "config", "server.json"),
			Path.Combine(Directory.GetCurrentDirectory(), "config", "server.json"),
			Path.Combine(Directory.GetCurrentDirectory(), "server.json"),
		};
		foreach (string path in candidates)
		{
			try
			{
				if (File.Exists(path))
				{
					return path;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException)
			{
			}
		}
		return null;
	}
}
