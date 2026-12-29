using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAbyssRewards
{
	public sealed record Candidate(int Item, int Weight, uint Quantity, int Grade = 0);

	public sealed record Data(int Version, uint Dungeon, uint ClearBoss, uint AuxiliaryBoss, string Mode, Candidate[] Base, Candidate[] Primer, Candidate[] Bonus, Dictionary<string, Candidate[]> Virtual);

	public sealed record Prepared(uint Boss, uint AuxiliaryBoss, int PrimerGrade, int OathGrade, byte[][] Cores);

	private readonly Data _data;

	private readonly PvfRewardExpansion expansion;

	public uint Dungeon => _data.Dungeon;

    public uint ClearBoss => _data.ClearBoss;
    public Candidate Guaranteed => _data.Base[0];

	public Cn115GmDropRules? GmDrops { get; init; }

	public Func<uint, int>? EquipmentRarity { get; init; }

	public long[][] EquipmentPool => (from r in _data.Virtual.Values.SelectMany((Candidate[] r) => r)
		group r by r.Item into g
		select new long[2]
		{
			g.Key,
			((IEnumerable<Candidate>)g).Sum((Func<Candidate, long>)((Candidate r) => r.Weight))
		}).ToArray();

	public PvfAbyssRewards(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfAbyssRewards(JsonElement source)
	{
		_data = source.Deserialize<Data>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing abyss catalog");
		if (_data.Version != 1 || _data.Mode != "pvf-compensation-normal" || _data.Dungeon == 0 || _data.ClearBoss == 0 || _data.AuxiliaryBoss == _data.ClearBoss || _data.Base.Length != 1 || _data.Primer.Any(delegate(Candidate c)
		{
			int grade = c.Grade;
			return (grade < 40 || grade > 45) ? true : false;
		}) || _data.Primer.Select((Candidate c) => c.Grade).Distinct().Count() != 6)
		{
			throw new InvalidDataException("Invalid abyss catalog");
		}
		foreach (Candidate[] item2 in new Candidate[3][] { _data.Base, _data.Primer, _data.Bonus }.Concat<Candidate[]>(_data.Virtual.Values))
		{
			if (item2.Length == 0 || item2.Any(delegate(Candidate c)
			{
				int item = c.Item;
				bool flag = ((item < -1 || item == 0) ? true : false);
				return flag || c.Weight <= 0 || c.Quantity == 0;
			}) || ((IEnumerable<Candidate>)item2).Sum((Func<Candidate, long>)((Candidate c) => c.Weight)) > int.MaxValue)
			{
				throw new InvalidDataException("Invalid abyss reward candidates");
			}
		}
		if (_data.Bonus.Any((Candidate c) => c.Item > 0 && !_data.Virtual.ContainsKey(c.Item.ToString())))
		{
			throw new InvalidDataException("Missing abyss virtual equipment pool");
		}
		expansion = new PvfRewardExpansion(_data.Virtual.ToDictionary<KeyValuePair<string, Candidate[]>, uint, PvfBoosterTable.Group[]>((KeyValuePair<string, Candidate[]> p) => uint.Parse(p.Key, CultureInfo.InvariantCulture), (KeyValuePair<string, Candidate[]> p) => new PvfBoosterTable.Group[1]
		{
			new PvfBoosterTable.Group(1, p.Value.Select(delegate(Candidate c)
			{
				if (c.Item <= 0)
				{
					throw new InvalidDataException("Invalid abyss virtual carrier target");
				}
				return new PvfBoosterTable.Candidate((uint)c.Item, c.Weight, c.Quantity);
			}).ToArray())
		}));
	}

	private static Candidate Pick(Candidate[] table, Random random)
	{
		int num = random.Next(table.Sum((Candidate c) => c.Weight));
		foreach (Candidate candidate in table)
		{
			if ((num -= candidate.Weight) < 0)
			{
				return candidate;
			}
		}
		throw new InvalidDataException("Invalid abyss reward weights");
	}

    // A reconnect must reuse the exact roll, including its item cores. Do not call Prepare here.
    internal static bool ValidSavedShape(Prepared plan) => plan.Boss != 0 && plan.Boss != plan.AuxiliaryBoss &&
        plan.PrimerGrade is >= 40 and <= 45 && plan.OathGrade == 40 && plan.Cores is { Length: > 0 and <= 256 } &&
        plan.Cores.All(core => core is { Length: 212 } && BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != 0);

    public bool MatchesSavedPlan(Prepared plan, Cn115Inventory inventory)
    {
        if (!ValidSavedShape(plan) || Dungeon != PvfEndkeeperEntryCatalog.NormalId || plan.Boss != _data.ClearBoss ||
            plan.AuxiliaryBoss != _data.AuxiliaryBoss) return false;
        static uint Id(byte[] core) => BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2));
        bool Matches(byte[] core, Candidate expected)
        {
            if (Id(core) != expected.Item) return false;
            uint field = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6));
            // NewGroundState writes quality for equipment, quantity only for stackables.
            return inventory.Rule(Id(core)) is { } equipment
                ? expected.Quantity == 1 && field == (equipment.Type.EndsWith(" avatar]", StringComparison.Ordinal) ? 0u : 46242u)
                : field == expected.Quantity;
        }
        if (!Matches(plan.Cores[0], _data.Base[0])) return false;
        int firstBonus = plan.PrimerGrade == 40 ? 1 : 2;
        if (firstBonus == 2 && (plan.Cores.Length < 2 || !_data.Primer.Any(p => p.Grade == plan.PrimerGrade && Matches(plan.Cores[1], p)))) return false;
        if (plan.Cores.Length == firstBonus) return true;
        return _data.Bonus.Any(b => b.Item > 0 && plan.Cores.Length - firstBonus <= b.Quantity &&
            plan.Cores.Skip(firstBonus).All(core => _data.Virtual[b.Item.ToString(CultureInfo.InvariantCulture)].Any(c => Matches(core, c))));
    }

	public Prepared Prepare(Cn115Inventory inventory, Random random)
	{
		Candidate candidate = Pick(_data.Primer, random);
		List<Candidate> list = new List<Candidate> { _data.Base[0] };
		if (candidate.Grade > 40)
		{
			list.Add(candidate);
		}
		Candidate candidate2 = Pick(_data.Bonus, random);
		DropRateState state;
		DungeonDropProfile profile;
		if (candidate2.Item > 0)
		{
			state = GmDrops?.Snapshot;
			profile = state?.Profile(Dungeon, 0);
			if ((object)state != null && EquipmentRarity != null && (Enumerable.Range(0, 9).Any((int r) => Quality(r).HasValue) || ((object)profile != null && profile.Custom && profile.GroundEquipmentItems != null)))
			{
				Candidate[] source = _data.Virtual[candidate2.Item.ToString(CultureInfo.InvariantCulture)];
				for (uint num = 0u; num < candidate2.Quantity; num++)
				{
					uint selected = Cn115GmDropRules.Choose(source.Select((Candidate r) => new long[2] { r.Item, r.Weight }).ToArray(), EquipmentRarity, Quality, ((object)profile != null && profile.Custom) ? profile.GroundEquipmentItems : null, random);
					if (selected != 0)
					{
						list.Add(source.First((Candidate r) => r.Item == selected));
					}
				}
			}
			else
			{
				list.AddRange(from r in expansion.Roll((uint)candidate2.Item, candidate2.Quantity, random)
					select new Candidate(checked((int)r.Item), 1, r.Count));
			}
		}
		byte[][] cores = list.Select((Candidate r) => inventory.NewGroundState(checked((uint)r.Item), r.Quantity)).ToArray();
		return new Prepared(_data.ClearBoss, _data.AuxiliaryBoss, candidate.Grade, 40, cores);
		decimal? Quality(int rarity)
		{
			if ((object)profile == null)
			{
				return state?.TraditionalHell.Quality(rarity);
			}
			DungeonDropProfile dungeonDropProfile = profile;
			if (!dungeonDropProfile.Custom)
			{
				return null;
			}
			return dungeonDropProfile.Ground.Quality(rarity);
		}
	}
}
