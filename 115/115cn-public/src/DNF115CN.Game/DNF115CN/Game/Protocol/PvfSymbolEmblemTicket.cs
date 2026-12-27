#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class PvfSymbolEmblemTicket
{
	public const uint GradeAction = 406u;

	public const uint LevelAction = 407u;

	public enum TicketKind : byte
	{
		Grade = 0,
		Level = 1,
	}

	/// <summary>
	/// Parsed PVF rule for a symbol emblem grade (action 406, <c>[symbolemblem grade]</c>) or
	/// level (action 407, <c>[symbolemblem level]</c>) ticket.
	/// For <see cref="TicketKind.Grade"/>, <see cref="TargetGrade"/> is the destination grade
	/// (sets <c>(TargetGrade, 1)</c> when current grade &lt; <see cref="TargetGrade"/>).
	/// For <see cref="TicketKind.Level"/>, <see cref="TargetGrade"/> is the exclusive upper bound
	/// on current grade (advances one step when current grade &lt; <see cref="TargetGrade"/>,
	/// promoting level 5 to the next grade's level 1).
	/// </summary>
	public sealed record Rule(
		uint Action,
		TicketKind Kind,
		byte SymbolType,
		byte TargetGrade,
		PvfConsumableRules.Rule Use,
		int? PeriodDays);

	private static readonly HashSet<string> Metadata = new HashSet<string>(StringComparer.Ordinal)
	{
		"[action type]",
		"[use action packet]",
		"[need material]",
		"[action usable place]",
		"[impossible contents]",
		"[expiration date]",
		"[booster selection is check same stackable item in inventory]",
		"[icon marks]",
		"[item category]",
		"[purchase limit]",
		"[usable period]",
	};

	public static bool HandlesAction(uint action)
	{
		return action is GradeAction or LevelAction;
	}

	public static Rule Read(PvfContentRecord item, bool permanent)
	{
		ArgumentNullException.ThrowIfNull(item);

		PvfConsumableRules.Rule use = PvfConsumableRules.Read(item, permanent);
		JsonElement[] actionValues = Values(item, "[action type]");
		if (actionValues.Length != 3
			|| actionValues[0].ValueKind != JsonValueKind.String
			|| actionValues[1].ValueKind != JsonValueKind.Number
			|| !actionValues[1].TryGetInt32(out int color)
			|| actionValues[2].ValueKind != JsonValueKind.Number
			|| !actionValues[2].TryGetInt32(out int targetGrade))
		{
			throw new InvalidDataException($"Item {item.Id} is not a symbol emblem ticket");
		}

		(uint action, TicketKind kind) = actionValues[0].GetString() switch
		{
			"[symbolemblem grade]" => (GradeAction, TicketKind.Grade),
			"[symbolemblem level]" => (LevelAction, TicketKind.Level),
			_ => throw new InvalidDataException($"Item {item.Id} is not a symbol emblem ticket"),
		};

		if (color < 0 || color >= SymbolEmblemResonanceCn115.BaseSymbolCount)
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Id} targets invalid color {color}");
		}
		if (targetGrade < 1 || targetGrade > byte.MaxValue)
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Id} has invalid target grade {targetGrade}");
		}

		if (use.Type != "[waste]"
			|| use.CooldownMilliseconds != 0
			|| use.Package.Length != 0
			|| use.Hp != null
			|| use.Mp != null
			|| use.Cure != null
			|| use.Cures.Length != 0
			|| use.Sanity != null
			|| use.Dungeons.Length != 0
			|| use.ExcludedDungeons.Length != 0
			|| use.ExclusiveDungeons.Length != 0)
		{
			throw new InvalidDataException($"Unsupported symbol emblem ticket consumable rules on item {item.Id}");
		}

		string[] unhandled = use.UnhandledSections.Where(s => !Metadata.Contains(s)).ToArray();
		if (unhandled.Length != 0)
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Id} has unhandled PVF sections: {string.Join(", ", unhandled)}");
		}

		JsonElement[] places = Values(item, "[action usable place]");
		if (places.Any(p => p.ValueKind != JsonValueKind.String
			|| p.GetString() is not ("[village]" or "[seria room]" or "[dont use assult]")))
		{
			throw new InvalidDataException($"Unsupported [action usable place] on symbol emblem ticket {item.Id}");
		}
		if (places.Length != 0 && !places.Any(p => p.GetString() is "[village]" or "[seria room]"))
		{
			throw new InvalidDataException($"Symbol emblem ticket {item.Id} is not usable in town");
		}

		JsonElement[] packetFlags = Values(item, "[use action packet]");
		if (packetFlags.Length != 0
			&& (packetFlags.Length != 1
				|| packetFlags[0].ValueKind != JsonValueKind.Number
				|| !packetFlags[0].TryGetInt32(out int packetFlag)
				|| packetFlag is not (0 or 1)))
		{
			throw new InvalidDataException($"Unsupported [use action packet] on symbol emblem ticket {item.Id}");
		}

		JsonElement[] impossibleContents = Values(item, "[impossible contents]");
		if (impossibleContents.Any(v => v.ValueKind != JsonValueKind.String
			|| !Cn110ConsumableSceneRules.ContentKnown(v.GetString()!)))
		{
			throw new InvalidDataException($"Unsupported [impossible contents] on symbol emblem ticket {item.Id}");
		}

		JsonElement[] periodValues = Values(item, "[usable period]");
		int? periodDays = null;
		if (periodValues.Length != 0)
		{
			if (periodValues.Length != 1
				|| periodValues[0].ValueKind != JsonValueKind.Number
				|| !periodValues[0].TryGetInt32(out int days)
				|| days <= 0)
			{
				throw new InvalidDataException($"Unsupported [usable period] on symbol emblem ticket {item.Id}");
			}
			periodDays = days;
		}

		return new Rule(action, kind, (byte)color, (byte)targetGrade, use, periodDays);
	}

	private static JsonElement[] Values(PvfContentRecord script, string tag)
	{
		if (!script.Sections.TryGetProperty(tag, out JsonElement value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException($"Ambiguous symbol emblem ticket section {tag} on item {script.Id}");
		}
		return value[0].EnumerateArray().ToArray();
	}
}
