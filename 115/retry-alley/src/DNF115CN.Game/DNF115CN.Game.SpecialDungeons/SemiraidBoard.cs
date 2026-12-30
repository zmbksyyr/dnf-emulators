using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class SemiraidBoard
{
	public sealed record Node(int Dungeon, byte Type, byte Symbol, byte State);

	public sealed record Checkpoint(string RulesHash, PvfSemiraidCatalog.Family Family, int Mode, Dictionary<int, byte> Symbols, int? HiddenOrigin, int[] Cleared, int? ActiveDungeon, long Attempt);

	private readonly PvfSemiraidCatalog catalog;

	private readonly PvfSemiraidCatalog.Mode mode;

	private readonly Dictionary<int, byte> symbols;

	private readonly HashSet<int> cleared = new HashSet<int>();

	public IReadOnlyDictionary<int, byte> Symbols => new Dictionary<int, byte>(symbols);

	public IReadOnlySet<int> Cleared => cleared.ToHashSet();

	public int? HiddenOrigin { get; }

	public int? ActiveDungeon { get; private set; }

	public long Attempt { get; private set; }

	public bool Complete => cleared.Contains(mode.Dungeons.Single((PvfSemiraidCatalog.Dungeon d) => d.Type == ((catalog.Kind != PvfSemiraidCatalog.Family.Exile) ? 1 : 2)).Id);

	public SemiraidBoard(PvfSemiraidCatalog catalog, int mode, Random random)
	{
		this.catalog = catalog;
		this.mode = catalog.Modes[mode];
		byte[] shuffled = ((catalog.Kind != PvfSemiraidCatalog.Family.EvildomWar) ? new byte[3] { 0, 1, 2 } : new byte[4] { 0, 1, 2, 3 });
		random.Shuffle(shuffled);
		symbols = this.mode.Dungeons.Where((PvfSemiraidCatalog.Dungeon d) => d.Type == 0).Select((PvfSemiraidCatalog.Dungeon d, int i) => (Id: d.Id, Symbol: shuffled[i])).ToDictionary(((int Id, byte Symbol) p) => p.Id, ((int Id, byte Symbol) p) => p.Symbol);
		foreach (PvfSemiraidCatalog.Dungeon item in this.mode.Dungeons.Where((PvfSemiraidCatalog.Dungeon d) => d.Type != 0))
		{
			symbols.Add(item.Id, (byte)((catalog.Kind == PvfSemiraidCatalog.Family.EvildomWar) ? 4 : 3));
		}
		if (this.mode.HiddenDungeon > 0 && random.Next(10000) < this.mode.HiddenChance)
		{
			PvfSemiraidCatalog.Dungeon[] array = this.mode.Dungeons.Where((PvfSemiraidCatalog.Dungeon d) => d.Type == 0).ToArray();
			HiddenOrigin = array[random.Next(array.Length)].Id;
		}
	}

	private SemiraidBoard(PvfSemiraidCatalog catalog, Checkpoint saved)
	{
		SemiraidBoard semiraidBoard = this;
		this.catalog = catalog;
		if (saved.Family != catalog.Kind || saved.RulesHash != catalog.Fingerprint || !catalog.Modes.TryGetValue(saved.Mode, out PvfSemiraidCatalog.Mode value) || saved.Attempt < 0)
		{
			throw Bad("rule identity");
		}
		mode = value;
		symbols = new Dictionary<int, byte>(saved.Symbols);
		HiddenOrigin = saved.HiddenOrigin;
		byte[] second = ((catalog.Kind != PvfSemiraidCatalog.Family.EvildomWar) ? new byte[3] { 0, 1, 2 } : new byte[4] { 0, 1, 2, 3 });
		if (symbols.Keys.ToHashSet().SetEquals(mode.Dungeons.Select((PvfSemiraidCatalog.Dungeon d) => d.Id)) && (from d in mode.Dungeons
			where d.Type == 0
			select semiraidBoard.symbols[d.Id]).Order().SequenceEqual(second) && !mode.Dungeons.Where((PvfSemiraidCatalog.Dungeon d) => d.Type != 0).Any((PvfSemiraidCatalog.Dungeon d) => semiraidBoard.symbols[d.Id] != ((catalog.Kind == PvfSemiraidCatalog.Family.EvildomWar) ? 4 : 3)))
		{
			int? hiddenOrigin = HiddenOrigin;
			if (hiddenOrigin.HasValue)
			{
				int hidden = hiddenOrigin.GetValueOrDefault();
				if (mode.HiddenDungeon <= 0 || mode.HiddenChance <= 0 || !mode.Dungeons.Any((PvfSemiraidCatalog.Dungeon d) => d.Id == hidden && d.Type == 0))
				{
					goto IL_024d;
				}
			}
			if (saved.Cleared.Distinct().Count() == saved.Cleared.Length && !saved.Cleared.Any((int d) => !semiraidBoard.symbols.ContainsKey(d)))
			{
				cleared.UnionWith(saved.Cleared);
				foreach (int item in cleared)
				{
					if (!Unlocked(item))
					{
						throw Bad("clear prerequisites");
					}
				}
				if (saved.Cleared.Length == 0 || saved.Attempt != 0L)
				{
					hiddenOrigin = saved.ActiveDungeon;
					if (hiddenOrigin.HasValue)
					{
						int valueOrDefault = hiddenOrigin.GetValueOrDefault();
						if (saved.Attempt == 0L || !CanEnter(valueOrDefault) || Resolve(Original(valueOrDefault)) != valueOrDefault)
						{
							goto IL_02fe;
						}
					}
					ActiveDungeon = saved.ActiveDungeon;
					Attempt = saved.Attempt;
					return;
				}
				goto IL_02fe;
			}
		}
		goto IL_024d;
		IL_024d:
		throw Bad("layout");
		IL_02fe:
		throw Bad("active dungeon");
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(catalog.Fingerprint, catalog.Kind, mode.Id, new Dictionary<int, byte>(symbols), HiddenOrigin, cleared.Order().ToArray(), ActiveDungeon, Attempt);
	}

	public static SemiraidBoard Restore(PvfSemiraidCatalog catalog, Checkpoint saved)
	{
		return new SemiraidBoard(catalog, saved);
	}

	public int Resolve(int node)
	{
		if (node != HiddenOrigin)
		{
			return node;
		}
		return mode.HiddenDungeon;
	}

	private int Original(int dungeon)
	{
		if (dungeon == mode.HiddenDungeon)
		{
			int? hiddenOrigin = HiddenOrigin;
			if (hiddenOrigin.HasValue)
			{
				return hiddenOrigin.GetValueOrDefault();
			}
		}
		return dungeon;
	}

	private bool Unlocked(int id)
	{
		PvfSemiraidCatalog.Dungeon dungeon = mode.Dungeons.SingleOrDefault((PvfSemiraidCatalog.Dungeon d) => d.Id == id);
		if ((object)dungeon == null)
		{
			return false;
		}
		if (dungeon.Type == 0)
		{
			return true;
		}
		if (catalog.Kind == PvfSemiraidCatalog.Family.EvildomWar)
		{
			return symbols.Where(delegate(KeyValuePair<int, byte> s)
			{
				byte value = s.Value;
				return (uint)(value - 2) <= 1u;
			}).All((KeyValuePair<int, byte> s) => cleared.Contains(s.Key));
		}
		if (dungeon.Type != 1)
		{
			return cleared.Contains(mode.Dungeons.Single((PvfSemiraidCatalog.Dungeon d) => d.Type == 1).Id);
		}
		return cleared.Contains(symbols.Single((KeyValuePair<int, byte> s) => s.Value == 0).Key);
	}

	public bool CanEnter(int dungeon)
	{
		int num = Original(dungeon);
		if (!Complete && !cleared.Contains(num) && Unlocked(num))
		{
			if (dungeon != num)
			{
				return Resolve(num) == dungeon;
			}
			return true;
		}
		return false;
	}

	public bool Enter(int dungeon)
	{
		if (ActiveDungeon.HasValue || !CanEnter(dungeon))
		{
			return false;
		}
		ActiveDungeon = Resolve(Original(dungeon));
		checked
		{
			Attempt++;
			return true;
		}
	}

	public bool Clear(int dungeon, long attempt)
	{
		if (ActiveDungeon != dungeon || Attempt != attempt || !CanEnter(dungeon))
		{
			return false;
		}
		cleared.Add(Original(dungeon));
		ActiveDungeon = null;
		return true;
	}

	public bool Retreat(long attempt)
	{
		if (!ActiveDungeon.HasValue || Attempt != attempt)
		{
			return false;
		}
		ActiveDungeon = null;
		return true;
	}

	public Node[] Nodes()
	{
		return mode.Dungeons.Select((PvfSemiraidCatalog.Dungeon d) => new Node(d.Id, checked((byte)d.Type), symbols[d.Id], (byte)(cleared.Contains(d.Id) ? 2 : ((ActiveDungeon == Resolve(d.Id)) ? 1 : ((!Unlocked(d.Id)) ? 3 : 0))))).ToArray();
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid semi-raid board " + reason);
	}
}
