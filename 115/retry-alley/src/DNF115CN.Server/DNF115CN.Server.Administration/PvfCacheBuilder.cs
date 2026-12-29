using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using DNF115CN.Server.Configuration;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Server.Administration;

public static class PvfCacheBuilder
{
	private const int IndexStart = 25;

	public static async Task<int> BuildAsync(ServerConfig config, TextWriter output)
	{
		try
		{
			Progress(output, 0, "校验客户端文件");
			using PvfGameContent pvfGameContent = new PvfGameContent(await PvfContentSource.OpenAsync(config.RequireClientDirectory(), config.ResolvePvfCacheDirectory()));
			Progress(output, 8, "读取物品与任务目录");
			pvfGameContent.Documents.Index("equipment");
			pvfGameContent.Documents.Index("stackable");
			pvfGameContent.Documents.Index("quest");
			Progress(output, 15, "读取角色与装备数据");
			pvfGameContent.GetPvfCharacterStats();
			pvfGameContent.GetPvfEquipmentArmory();
			pvfGameContent.GetPvfEquipment115();
			Progress(output, 22, "读取客户端串表");
			PvfStringTable strings = new PvfStringTable(pvfGameContent.Documents);
			int reported = -1;
			PvfItemIndex pvfItemIndex = new PvfItemIndex(pvfGameContent.Documents, strings, delegate(int done, int num2)
			{
				int num = 25 + (int)(75L * (long)done / Math.Max(1, num2));
				if (num != reported)
				{
					reported = num;
					Progress(output, Math.Min(99, num), $"建立物品索引 {done:N0} / {num2:N0}");
				}
			});
			Progress(output, 25, "建立物品索引");
			int total = pvfItemIndex.Total;
			Progress(output, 100, "PVF 缓存已建立");
			Result(output, pvfGameContent.Source, complete: true, total);
			return 0;
		}
		catch (Exception ex) when (((ex is IOException || ex is InvalidDataException || ex is ConfigException || ex is UnauthorizedAccessException || ex is SqliteException || ex is CryptographicException || ex is PvfFormatException) ? 1 : 0) != 0)
		{
			output.WriteLine("ERROR " + ex.Message.ReplaceLineEndings(" "));
			return 2;
		}
	}

	public static async Task<int> StatusAsync(ServerConfig config, TextWriter output)
	{
		try
		{
			using PvfContentSource source = await PvfContentSource.OpenAsync(config.RequireClientDirectory(), config.ResolvePvfCacheDirectory());
			Result(output, source, PvfItemIndex.IsRuntimeComplete(source), null);
			return 0;
		}
		catch (Exception ex) when (((ex is IOException || ex is InvalidDataException || ex is ConfigException || ex is UnauthorizedAccessException || ex is SqliteException || ex is CryptographicException) ? 1 : 0) != 0)
		{
			output.WriteLine("ERROR " + ex.Message.ReplaceLineEndings(" "));
			return 2;
		}
	}

	private static void Progress(TextWriter output, int percent, string message)
	{
		IFormatProvider invariantCulture = CultureInfo.InvariantCulture;
		DefaultInterpolatedStringHandler handler = new DefaultInterpolatedStringHandler(10, 2, invariantCulture);
		handler.AppendLiteral("PROGRESS ");
		handler.AppendFormatted(percent);
		handler.AppendLiteral(" ");
		handler.AppendFormatted(message);
		output.WriteLine(string.Create(invariantCulture, ref handler));
	}

	private static void Result(TextWriter output, PvfContentSource source, bool complete, int? items)
	{
		output.WriteLine("RESULT " + JsonSerializer.Serialize(new
		{
			complete = complete,
			fingerprint = source.Fingerprint,
			cache = source.CachePath,
			items = items
		}));
	}
}
