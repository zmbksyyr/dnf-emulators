#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Authored unit membership only. A match does not authorize changing quest state.</summary>
public sealed class PvfConnectedQuestUnits
{
	public const string ScriptPath = "n_quest/connectquestlist.etc";

	public readonly record struct Member(ushort QuestId, int SequenceValue);
	public readonly record struct SkipRange(int FirstIndex, int LastIndex);
	public sealed record Unit(int ParentKey, string Type, ImmutableArray<Member> Sequence,
		SkipRange? Skip, bool SkippableFirstCharacter, bool AccountSingleUnit,
		ImmutableArray<ushort> MissingQuestIds);

	private readonly FrozenDictionary<ushort, (int ParentKey, int Index)> membership;

	public IReadOnlyDictionary<int, Unit> Units { get; }

	private PvfConnectedQuestUnits(Dictionary<int, Unit> units,
		Dictionary<ushort, (int ParentKey, int Index)> members)
	{
		Units = units.ToFrozenDictionary();
		membership = members.ToFrozenDictionary();
	}

	public bool TryGetMember(uint parentKey, uint questId, out int index, out bool inSkipRange)
	{
		index = -1;
		inSkipRange = false;
		if (parentKey is 0 or > int.MaxValue || questId is 0 or >= ushort.MaxValue
			|| !membership.TryGetValue((ushort)questId, out var member) || member.ParentKey != parentKey)
			return false;

		Unit unit = Units[member.ParentKey];
		if (!unit.MissingQuestIds.IsEmpty)
			return false;

		index = member.Index;
		inSkipRange = unit.Skip is { } range && index >= range.FirstIndex && index <= range.LastIndex;
		return true;
	}

	internal static PvfConnectedQuestUnits? Load(PvfContentSource source, IEnumerable<PvfContentRecord> quests)
	{
		if (!source.Contains(ScriptPath))
			return null;

		var indexed = quests.Where(q => q.Id is > 0 and < ushort.MaxValue && IsLocalQuest(q.Path))
			.Select(q => (ushort)q.Id).ToHashSet();
		return Parse(source.Read(ScriptPath), indexed);
	}

	private static bool IsLocalQuest(string path)
	{
		string normalized = "/" + path.Replace('\\', '/');
		return !normalized.Contains("/kor/", StringComparison.OrdinalIgnoreCase)
			&& !normalized.Contains("\u002f\u0073\u0067\u006d\u002f", StringComparison.OrdinalIgnoreCase)
			&& !normalized.Contains("\u002f\u0072\u0065\u0031\u0031\u0030\u002f", StringComparison.OrdinalIgnoreCase)
			&& !normalized.Contains("\u002f\u0031\u002e\u0030\u0037\u002f", StringComparison.Ordinal)
			&& !normalized.Contains("\u002f\u0031\u002e\u0030\u0039\u002f", StringComparison.Ordinal)
			&& !normalized.Contains("\u002f\u0031\u002e\u0031\u0030\u002f", StringComparison.Ordinal);
	}

	public static PvfConnectedQuestUnits Parse(IReadOnlyList<PvfToken> tokens, IReadOnlySet<ushort> indexed)
	{
		var units = new Dictionary<int, Unit>();
		var members = new Dictionary<ushort, (int ParentKey, int Index)>();
		int cursor = 0;
		while (cursor < tokens.Count)
		{
			Expect("connect quest unit");
			var fields = new HashSet<string>(StringComparer.Ordinal);
			var sequence = new List<Member>();
			int key = 0;
			string? type = null;
			(ushort First, ushort Last)? endpoints = null;
			while (!At("/connect quest unit"))
			{
				if (cursor >= tokens.Count || tokens[cursor].Kind != 3
					|| tokens[cursor].Label is not string field || !fields.Add(field))
					throw Invalid("Missing or duplicate unit field");
				cursor++;
				switch (field)
				{
				case "parent key":
					key = Integer();
					if (key <= 0)
						throw Invalid("Invalid parent key");
					break;
				case "type":
					if (cursor >= tokens.Count || tokens[cursor].Kind != 6 || string.IsNullOrWhiteSpace(tokens[cursor].Text))
						throw Invalid("Invalid unit type");
					type = tokens[cursor++].Text;
					break;
				case "quest skip":
					endpoints = (QuestId(), QuestId());
					break;
				case "sequence":
					while (!At("/sequence"))
						sequence.Add(new Member(QuestId(), Integer()));
					Expect("/sequence");
					break;
				case "quest group":
					while (!At("/quest group"))
					{
						QuestId();
						Integer();
					}
					Expect("/quest group");
					break;
				case "skippable first character":
				case "account single unit":
				case "notice reward":
				case "no fade out effect":
					break;
				case "worldmap index":
				case "level section":
				case "name":
				case "complete text":
				case "movie file path":
				case "summary text":
					while (cursor < tokens.Count && tokens[cursor].Kind != 3)
						cursor++;
					break;
				default:
					throw Invalid($"Unexpected field [{field}]");
				}
			}
			Expect("/connect quest unit");
			if (key == 0 || units.ContainsKey(key) || type == null || sequence.Count == 0)
				throw Invalid($"Incomplete or duplicate unit {key}");

			var missing = ImmutableArray.CreateBuilder<ushort>();
			for (int i = 0; i < sequence.Count; i++)
			{
				ushort id = sequence[i].QuestId;
				if (!members.TryAdd(id, (key, i)))
					throw Invalid($"Ambiguous quest {id} in unit {key}");
				if (!indexed.Contains(id))
					missing.Add(id);
			}

			SkipRange? skip = null;
			if (endpoints is { } pair)
			{
				// The authored order can run backwards numerically, e.g. unit 38.
				int first = sequence.FindIndex(m => m.QuestId == pair.First);
				int last = sequence.FindIndex(m => m.QuestId == pair.Last);
				if (first < 0 || last < first)
					throw Invalid($"Invalid skip endpoints in unit {key}");
				skip = new SkipRange(first, last);
			}
			units.Add(key, new Unit(key, type, sequence.ToImmutableArray(), skip,
				fields.Contains("skippable first character"), fields.Contains("account single unit"), missing.ToImmutable()));
		}

		if (units.Count == 0)
			throw Invalid("Empty unit list");
		return new PvfConnectedQuestUnits(units, members);

		bool At(string label) => cursor < tokens.Count && tokens[cursor].Kind == 3 && tokens[cursor].Label == label;

		void Expect(string label)
		{
			if (!At(label))
				throw Invalid($"Expected [{label}]");
			cursor++;
		}

		int Integer()
		{
			if (cursor >= tokens.Count || !tokens[cursor].IsInteger)
				throw Invalid("Expected integer");
			return tokens[cursor++].Bits;
		}

		ushort QuestId()
		{
			int id = Integer();
			return id is > 0 and < ushort.MaxValue ? (ushort)id : throw Invalid($"Invalid quest ID {id}");
		}

		InvalidDataException Invalid(string reason) => new InvalidDataException($"{ScriptPath} at token {cursor}: {reason}");
	}
}
