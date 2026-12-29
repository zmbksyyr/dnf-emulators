using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangTreasureDrops
{
	private readonly HashSet<uint> monsters;

	private readonly PvfOrdinaryRewards rewards;

	private readonly PvfWeiyangCatalog catalog;

	private readonly Random random;

	public PvfWeiyangTreasureDrops(PvfGameContent content, PvfWeiyangCatalog catalog, Random? random = null)
	{
		this.catalog = catalog;
		this.random = random ?? Random.Shared;
		monsters = (from p in content.Documents.Index("monster")
			where p.Value.Replace('\\', '/').Contains("gcontents/200618_miangdevilpalace/hidden/", StringComparison.OrdinalIgnoreCase)
			select checked((uint)p.Key)).ToHashSet();
		rewards = new PvfOrdinaryRewards(content.OrdinaryRewards, 1L);
	}

	public PvfWeiyangRewardCatalog.DropGroup[]? Roll(WeiyangRunInfo run, byte[] actor)
	{
		if (actor.Length != 22)
		{
			throw new InvalidDataException("Incomplete treasure actor");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8));
		if (!monsters.Contains(num))
		{
			return null;
		}
		(PvfWeiyangCatalog.Floor, PvfWeiyangCatalog.Route) tuple = catalog.Routes[checked((int)run.Compass.Item)];
		if (tuple.Item1.Number != run.Floor)
		{
			throw new InvalidDataException("Treasure floor differs from its compass");
		}
		PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[tuple.Item2.Dungeon];
		JsonElement property = PvfDocuments.Sections(catalog.Scripts.GetProperty(dungeon.Path).GetProperty("tokens")).GetProperty("[difficulty]");
		bool flag = property.GetArrayLength() != 1 || property[0].GetArrayLength() != 1;
		if (!flag)
		{
			int @int = property[0][0].GetInt32();
			bool flag2 = ((@int < 0 || @int > 4) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid treasure dungeon difficulty");
		}
		List<PvfWeiyangRewardCatalog.DropGroup> list = new List<PvfWeiyangRewardCatalog.DropGroup>();
		foreach (PvfOrdinaryRewards.Reward item in rewards.RollAuthored(num, actor[12], (byte)property[0][0].GetInt32(), checked((byte)dungeon.BasisLevel), checked((uint)dungeon.Id), random))
		{
			if (item.Count > 255 - list.Count)
			{
				throw new InvalidDataException("Treasure exceeds ground packet budget");
			}
			for (uint num2 = 0u; num2 < item.Count; num2++)
			{
				list.Add(new PvfWeiyangRewardCatalog.DropGroup("[group]", new PvfWeiyangRewardCatalog.Drop[1]
				{
					new PvfWeiyangRewardCatalog.Drop(item.Item, 1)
				}));
			}
		}
		return list.ToArray();
	}
}
