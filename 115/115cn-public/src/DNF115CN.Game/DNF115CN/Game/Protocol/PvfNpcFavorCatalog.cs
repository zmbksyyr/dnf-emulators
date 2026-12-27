using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNpcFavorCatalog
{
	public sealed record Gift(uint Count, int Minimum, int Maximum);

	public sealed record Npc(uint Id, int[] Thresholds)
	{
		public int Maximum => Thresholds[^1];
	}

	public const string Path = "etc/npcfavorsystem.etc";

	private readonly Func<uint, JsonElement?> npcSections;

	private readonly ConcurrentDictionary<uint, Npc> npcs = new ConcurrentDictionary<uint, Npc>();

	private readonly Dictionary<uint, Gift> common = new Dictionary<uint, Gift>();

	private readonly Dictionary<(int Npc, uint Item), Gift> extra = new Dictionary<(int, uint), Gift>();

	public IReadOnlySet<uint> Leaders { get; }

	public IReadOnlySet<byte> Colors { get; }

	public byte MinimumLevel { get; }

	public byte DailyLimit { get; }

	public PvfNpcFavorCatalog(PvfContentSource source)
		: this(new PvfDocuments(source)) { }

	private PvfNpcFavorCatalog(PvfDocuments docs)
		: this(PvfDocuments.Sections(docs.Tokens(Path)), id =>
			id <= int.MaxValue && docs.Index("npc").TryGetValue((int)id, out string relative)
				? PvfDocuments.Sections(docs.Tokens(docs.Resolve("npc", relative))) : null) { }

	public PvfNpcFavorCatalog(JsonElement fields, Func<uint, JsonElement?> npcSections)
	{
		this.npcSections = npcSections;
		uint uInt;
		JsonElement jsonElement;
		checked
		{
			MinimumLevel = (byte)Field("[favor condition level]")[0].GetInt32();
			DailyLimit = (byte)Field("[favor gift limit]")[0].GetInt32();
			uInt = Field("[favor gift item count]")[0].GetUInt32();
			Leaders = (from v in Field("[total favor leader npc]").EnumerateArray()
				select v.GetUInt32()).ToHashSet();
			int count = Leaders.Count;
			if (((count > 255 || count == 0) ? true : false) || MinimumLevel == 0 || DailyLimit == 0 || uInt == 0)
			{
				throw new InvalidDataException("Invalid current NPC favor bounds");
			}
			jsonElement = Field("[favor level point up]");
		}
		if (jsonElement.GetArrayLength() % 3 != 0)
		{
			throw new InvalidDataException("Invalid favor gift table");
		}
		for (int num = 0; num < jsonElement.GetArrayLength(); num += 3)
		{
			common.Add(jsonElement[num].GetUInt32(), Validate(new Gift(uInt, jsonElement[num + 1].GetInt32(), jsonElement[num + 2].GetInt32())));
		}
		JsonElement jsonElement2 = Field("[extra favor gift]");
		if (jsonElement2.GetArrayLength() % 6 != 0)
		{
			throw new InvalidDataException("Invalid extra favor gift table");
		}
		for (int num2 = 0; num2 < jsonElement2.GetArrayLength(); num2 += 6)
		{
			if (jsonElement2[num2 + 3].GetInt32() >= 0 && jsonElement2[num2 + 4].GetInt32() >= 0)
			{
				(int, uint) key = (jsonElement2[num2].GetInt32(), jsonElement2[num2 + 1].GetUInt32());
				Gift gift = Validate(new Gift(jsonElement2[num2 + 2].GetUInt32(), jsonElement2[num2 + 3].GetInt32(), jsonElement2[num2 + 4].GetInt32()));
				if (!extra.TryAdd(key, gift) && extra[key] != gift)
				{
					throw new InvalidDataException("Conflicting NPC gift rows");
				}
			}
		}
		JsonElement colors = Field("[npc color map]");
		if (colors.GetArrayLength() % 5 != 0)
		{
			throw new InvalidDataException("Invalid NPC dye palette");
		}
		Colors = (from i in Enumerable.Range(0, colors.GetArrayLength() / 5)
			select checked((byte)colors[i * 5].GetInt32())).ToHashSet();
		JsonElement Field(string propertyName)
		{
			return fields.GetProperty(propertyName)[0];
		}
	}

	private static Gift Validate(Gift gift)
	{
		if (gift.Count == 0 || gift.Minimum <= 0 || gift.Maximum < gift.Minimum || gift.Maximum > 65535)
		{
			throw new InvalidDataException("Invalid NPC gift point range");
		}
		return gift;
	}

	// A shared NPC addresses its leader's favor state. Only a direct PVF link to
	// a registered leader is accepted, never a fallback to all NPCs.
	public Npc? GiftRecipient(uint id)
	{
		if (Leaders.Contains(id)) return Find(id);
		if (npcSections(id) is not { } sections || !sections.TryGetProperty("[favor sharing]", out var field) || field.GetArrayLength() != 1 ||
		    field[0].GetArrayLength() != 1 || field[0][0].ValueKind != JsonValueKind.Number || !field[0][0].TryGetUInt32(out uint leader) || !Leaders.Contains(leader))
			return null;
		return Find(leader);
	}

	public Gift? Quote(uint npc, uint item)
	{
		object obj;
		if (Leaders.Contains(npc))
		{
			obj = extra.GetValueOrDefault((checked((int)npc), item));
			if (obj == null)
			{
				obj = extra.GetValueOrDefault((-1, item));
				if (obj == null)
				{
					return common.GetValueOrDefault(item);
				}
			}
		}
		else
		{
			obj = null;
		}
		return (Gift?)obj;
	}

	public Npc? Find(uint id)
	{
		if (!Leaders.Contains(id))
		{
			return null;
		}
		return npcs.GetOrAdd(id, (uint key) =>
		{
			if (npcSections(key) is not { } sections || !sections.TryGetProperty("[favor level point]", out var value) || value.GetArrayLength() != 1)
			{
				throw new InvalidDataException($"Missing relationship thresholds for NPC {key}");
			}
			int[] array = (from v in value[0].EnumerateArray()
				select v.GetInt32()).ToArray();
			if (array.Length == 0 || array.Any((int p) => p <= 0) || !array.SequenceEqual(array.Distinct().Order()))
			{
				throw new InvalidDataException($"Invalid relationship thresholds for NPC {key}");
			}
			return new Npc(key, array);
		});
	}
}
