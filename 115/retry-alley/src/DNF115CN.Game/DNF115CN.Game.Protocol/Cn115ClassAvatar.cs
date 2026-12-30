using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;






























public enum ClassAvatarVerdict
{
	Allowed = 1,
	Denied = 2,
	Undetermined = 3
}

public sealed record ClassAvatarRow(uint Item, ClassAvatarVerdict Verdict);

public sealed class Cn115ClassAvatar(Cn115Inventory inventory, PvfContentStore equipment, IProtocolLog? log = null)
{
	/// <summary>收集段内所有字符串标记（`[all]` / 职业 token / `[SKILL_LEVEL]` 这类）。</summary>
	public static List<string> Tokens(JsonElement element)
	{
		List<string> tokens = new List<string>();
		switch (element.ValueKind)
		{
		case JsonValueKind.String:
			tokens.Add(element.GetString() ?? string.Empty);
			break;
		case JsonValueKind.Array:
			foreach (JsonElement row in element.EnumerateArray())
			{
				tokens.AddRange(Tokens(row));
			}
			break;
		}
		return tokens;
	}

	public static ClassAvatarVerdict Verdict(PvfContentRecord avatar, string jobToken)
	{
		List<string> select = avatar.Sections.TryGetProperty("[avatar type select]", out JsonElement selectElement) ? Tokens(selectElement) : new List<string>();
		List<string> filter = avatar.Sections.TryGetProperty("[avatar func filter]", out JsonElement filterElement) ? Tokens(filterElement) : new List<string>();
		if (select.Count == 0 && filter.Count == 0)
		{
			return ClassAvatarVerdict.Undetermined;
		}
		List<string> union = new List<string>(select);
		union.AddRange(filter);
		if (union.Any((string token) => string.Equals(token, jobToken, StringComparison.OrdinalIgnoreCase)))
		{
			return ClassAvatarVerdict.Allowed;
		}
		if (union.Any((string token) => token == "[all]"))
		{
			return ClassAvatarVerdict.Allowed;
		}
		return select.Count > 0 ? ClassAvatarVerdict.Denied : ClassAvatarVerdict.Undetermined;
	}

	/// <summary>按当前角色职业过滤一批时装 id；Undetermined 单独成桶，调用方自己决定策略。</summary>
	public IReadOnlyList<ClassAvatarRow> Filter(CharacterRecord character, IEnumerable<uint> items)
	{
		string jobToken = inventory.JobToken(character) ?? throw new InvalidDataException("Character has no resolvable job token");
		List<ClassAvatarRow> rows = new List<ClassAvatarRow>();
		foreach (uint item in items.Distinct())
		{
			PvfContentRecord? record = equipment.FindEquipment(item);
			if (record is null)
			{
				continue;
			}
			rows.Add(new ClassAvatarRow(item, Verdict(record, jobToken)));
		}
		log?.Write(ProtocolLogLevel.Info, "CLASS-AVATAR", $"job={jobToken} rows={rows.Count}", 0L);
		return rows;
	}
}
