using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 积分商城（mileage shop）目录：解析 PVF <c>etc/mileageshop_chn.etc</c>（国服条目）与
/// <c>etc/mileageshop.etc</c>（通用条目）。
///
/// 行宽：只取数值 token，每行 8 列，与 <c>(r)cerashop.etc</c> 的 <c>[item]</c> 段同源：
/// <code>
/// [item]
///     1000532  490720165  1  0  500  0  `1个`  2  0
///     ^commodity ^item  ^count ^  ^points ^     ^显示文本（非数值，跳过）  ^  ^
/// </code>
/// 即 下标 0=commodity、1=item、2=count、4=积分单价；显示文本（<c>`1个`</c>、<c>{8=...}</c>）不参与对齐。
///
/// 说明：通用文件 <c>etc/mileageshop.etc</c> 的 <c>[item]</c> 行带有额外的名字子块
/// （<c>{8=...}</c> 之后还有 5 个数值），行宽为 13，与国服 8 列布局不同；本类对这种布局
/// 不做猜测，直接置 LayoutSupported 为 false 并给出 LayoutNote，
/// 不产出任何商品，避免用错列位放行购买。
/// </summary>
public sealed class Cn115PointShopCatalog
{
	public sealed record Offer(uint Commodity, uint Item, uint Count, uint Points);

	public const string ChinaScript = "etc/mileageshop_chn.etc";

	public const string CommonScript = "etc/mileageshop.etc";

	private const int RowWidth = 8;

	private const int ColumnCommodity = 0;

	private const int ColumnItem = 1;

	private const int ColumnCount = 2;

	private const int ColumnPoints = 4;

	private readonly Dictionary<uint, Offer> offers = new Dictionary<uint, Offer>();

	private readonly Dictionary<uint, uint> purchaseLimits = new Dictionary<uint, uint>();

	private readonly Dictionary<string, List<JsonElement>> sections = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);

	/// <summary>实际命中的脚本路径。</summary>
	public string ScriptPath { get; }

	/// <summary>商品表：commodity -> 商品。</summary>
	public IReadOnlyDictionary<uint, Offer> Offers => offers;

	/// <summary>账号/角色购买上限：commodity -> 次数（<c>[purchasing limit]</c> 第 2 列）。</summary>
	public IReadOnlyDictionary<uint, uint> PurchaseLimits => purchaseLimits;

	/// <summary>是否为受支持的行布局；false 时 <see cref="Offers"/> 必为空。</summary>
	public bool LayoutSupported { get; private set; }

	public string? LayoutNote { get; private set; }

	/// <summary><c>[mileage valid date]</c> 原文。</summary>
	public string? ValidUntil { get; }

	/// <summary><c>[mileage valid date]</c> 解析结果（按 UTC+08 解释）。</summary>
	public DateTimeOffset? ValidUntilTime { get; }

	public uint DungeonClearPoints { get; }

	public uint HigherDungeonClearPoints { get; }

	public uint LegionDungeonClearPoints { get; }

	public uint RaidClearPoints { get; }

	public uint PvpFinishPoints { get; }

	/// <summary><c>[daily contents mileage limit]</c>，仅通用文件有。</summary>
	public int DailyLimit { get; }

	/// <summary><c>[max gift count]</c>。</summary>
	public uint MaxGiftCount { get; }

	public IReadOnlyCollection<string> SectionNames => sections.Keys.ToArray();

	public Cn115PointShopCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public Cn115PointShopCatalog(JsonElement source)
	{
		JsonElement scripts = source.GetProperty("scripts");
		if (!TrySelectScript(scripts, out JsonElement script, out string path))
		{
			throw new InvalidDataException("Missing mileage shop script (" + ChinaScript + " / " + CommonScript + ")");
		}
		ScriptPath = path;
		JsonElement tokens = script.GetProperty("tokens");
		string? current = null;
		foreach (JsonElement token in tokens.EnumerateArray())
		{
			if (token[0].GetInt32() == 3)
			{
				string text = token[1].GetString() ?? throw new InvalidDataException("Invalid mileage shop section");
				if (text.StartsWith("[/", StringComparison.Ordinal))
				{
					current = null;
					continue;
				}
				current = text.Substring(1, text.Length - 2);
				if (!sections.ContainsKey(current))
				{
					sections.Add(current, new List<JsonElement>());
				}
				continue;
			}
			if (current != null)
			{
				sections[current].Add(token[1].Clone());
			}
		}
		ValidUntil = ScalarText("mileage valid date");
		ValidUntilTime = ParseValidUntil(ValidUntil);
		DungeonClearPoints = Scalar("mileage give dungeon clear");
		HigherDungeonClearPoints = Scalar("mileage give higher dungeon clear");
		LegionDungeonClearPoints = Scalar("mileage give legion dungeon clear");
		RaidClearPoints = Scalar("mileage give raid clear");
		PvpFinishPoints = Scalar("mileage give pvp finish");
		DailyLimit = checked((int)Scalar("daily contents mileage limit"));
		MaxGiftCount = Scalar("max gift count");
		ReadOffers();
		ReadPurchaseLimits();
	}

	/// <summary>按 commodity 取商品；行布局不受支持时恒为 null。</summary>
	public Offer? Find(uint commodity)
	{
		return offers.GetValueOrDefault(commodity);
	}

	/// <summary>积分商城是否在有效期内（无 [mileage valid date] 视为常开）。</summary>
	public bool IsOpen(long nowUnixSeconds)
	{
		if (!ValidUntilTime.HasValue)
		{
			return true;
		}
		return nowUnixSeconds < ValidUntilTime.Value.ToUnixTimeSeconds();
	}

	/// <summary>购买校验：商品存在 + 上限未超 + 积分足够。失败原因写入 <paramref name="reason"/>。</summary>
	public bool TryResolve(uint commodity, uint points, uint purchased, out Offer offer, out string reason)
	{
		offer = null!;
		Offer? found = Find(commodity);
		if (found == null)
		{
			reason = LayoutSupported ? "commodity missing in mileage shop" : "mileage shop layout unsupported (" + ScriptPath + ")";
			return false;
		}
		uint limit = purchaseLimits.GetValueOrDefault(commodity);
		if (limit != 0 && purchased >= limit)
		{
			reason = "purchase limit reached";
			return false;
		}
		if (points < found.Points)
		{
			reason = "insufficient mileage points";
			return false;
		}
		offer = found;
		reason = string.Empty;
		return true;
	}

	private static bool TrySelectScript(JsonElement scripts, out JsonElement script, out string path)
	{
		if (scripts.TryGetProperty(ChinaScript, out script))
		{
			path = ChinaScript;
			return true;
		}
		if (scripts.TryGetProperty(CommonScript, out script))
		{
			path = CommonScript;
			return true;
		}
		path = string.Empty;
		return false;
	}

	private void ReadOffers()
	{
		offers.Clear();
		LayoutSupported = true;
		LayoutNote = null;
		if (!sections.TryGetValue("item", out List<JsonElement> values))
		{
			LayoutNote = "no [item] section";
			return;
		}
		if (!TryNumbers(values, out List<uint> numbers, out string? note))
		{
			LayoutSupported = false;
			LayoutNote = note;
			return;
		}
		if (numbers.Count == 0)
		{
			LayoutNote = "[item] section empty";
			return;
		}
		if (numbers.Count % RowWidth != 0)
		{
			LayoutSupported = false;
			LayoutNote = "unsupported [item] row width " + numbers.Count + " (" + ScriptPath + ")";
			return;
		}
		for (int i = 0; i < numbers.Count; i += RowWidth)
		{
			uint commodity = numbers[i + ColumnCommodity];
			uint item = numbers[i + ColumnItem];
			uint count = numbers[i + ColumnCount];
			uint points = numbers[i + ColumnPoints];
			if (commodity == 0 || item == 0 || count == 0)
			{
				continue;
			}
			if (!offers.TryAdd(commodity, new Offer(commodity, item, count, points)))
			{
				throw new InvalidDataException("Duplicate mileage shop commodity " + commodity);
			}
		}
	}

	private void ReadPurchaseLimits()
	{
		purchaseLimits.Clear();
		if (!sections.TryGetValue("purchasing limit", out List<JsonElement> values))
		{
			return;
		}
		if (!TryNumbers(values, out List<uint> numbers, out string? _))
		{
			return;
		}
		if (numbers.Count % RowWidth != 0)
		{
			return;
		}
		for (int i = 0; i < numbers.Count; i += RowWidth)
		{
			uint commodity = numbers[i];
			uint limit = numbers[i + 1];
			if (commodity == 0 || limit == 0)
			{
				continue;
			}
			purchaseLimits[commodity] = limit;
		}
	}

	private static bool TryNumbers(List<JsonElement> values, out List<uint> numbers, out string? note)
	{
		numbers = new List<uint>(values.Count);
		note = null;
		foreach (JsonElement value in values)
		{
			if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number))
			{
				continue;
			}
			if (number < 0 || number > uint.MaxValue)
			{
				note = "unsupported numeric field " + number;
				return false;
			}
			numbers.Add((uint)number);
		}
		return true;
	}

	private string? ScalarText(string tag)
	{
		if (!sections.TryGetValue(tag, out List<JsonElement> values))
		{
			return null;
		}
		foreach (JsonElement value in values)
		{
			if (value.ValueKind == JsonValueKind.String)
			{
				return value.GetString()?.Trim().Trim('`');
			}
		}
		return null;
	}

	private uint Scalar(string tag)
	{
		if (!sections.TryGetValue(tag, out List<JsonElement> values))
		{
			return 0u;
		}
		foreach (JsonElement value in values)
		{
			if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out uint number))
			{
				return number;
			}
		}
		return 0u;
	}

	private static DateTimeOffset? ParseValidUntil(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
		{
			return null;
		}
		return new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), TimeSpan.FromHours(8.0));
	}
}
