using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class CastleExploration
{
	public sealed record Tile(PvfCastleCatalog.Cell Cell, int Attribute, byte Steps, bool Revealed, bool Complete);

	public sealed record Visit(PvfCastleCatalog.Cell Entrance, PvfCastleCatalog.Cell Arena, short ReturnX, short ReturnY);

	public sealed record Ground(PvfCastleCatalog.Cell Cell, int Attribute);

	public sealed record Held(long Character, int Attribute);

	public sealed record Effect(int Attribute, byte Remaining, PvfCastleCatalog.Cell Source);

	public sealed record Checkpoint(string RulesHash, Tile[] Tiles, PvfCastleCatalog.Cell Position, PvfCastleCatalog.Cell[] Cleared, Visit? Visit, Ground[] Ground, Held[] Held, Effect[] Effects);

	private readonly PvfCastleCatalog rules;

	private readonly Dictionary<PvfCastleCatalog.Cell, Tile> tiles;

	private readonly HashSet<PvfCastleCatalog.Cell> cleared = new HashSet<PvfCastleCatalog.Cell>();

	private readonly Dictionary<PvfCastleCatalog.Cell, int> ground = new Dictionary<PvfCastleCatalog.Cell, int>();

	private readonly Dictionary<long, int> held = new Dictionary<long, int>();

	private readonly List<Effect> effects = new List<Effect>();

	public PvfCastleCatalog.Cell Position { get; private set; }

	public Visit? NamedVisit { get; private set; }

	public IReadOnlyList<Tile> Tiles => (from t in tiles.Values
		orderby t.Cell.Y, t.Cell.X
		select t).ToArray();

	public IReadOnlySet<PvfCastleCatalog.Cell> Cleared => cleared.ToHashSet();

	public IReadOnlyList<Effect> Effects => effects.ToArray();

	public CastleExploration(PvfCastleCatalog rules, Random random)
	{
		this.rules = rules;
		Position = rules.Start;
		tiles = (from i in Enumerable.Range(0, 16)
			select new Tile(new PvfCastleCatalog.Cell(i % 4, i / 4), 0, 0, Revealed: false, Complete: false)).ToDictionary((Tile t) => t.Cell);
		Place(rules.Start, rules.Attributes.Values.Single((PvfCastleCatalog.Attribute a) => a.Type == "start"), complete: true);
		Place(rules.Boss, rules.Attributes.Values.Single((PvfCastleCatalog.Attribute a) => a.Type == "boss"));
		foreach (PvfCastleCatalog.Cell rewardCell in rules.RewardCells)
		{
			Place(rewardCell, rules.Attributes.Values.Single((PvfCastleCatalog.Attribute a) => a.Type == "reward"));
		}
		PvfCastleCatalog.Attribute[] array = rules.Attributes.Values.Where((PvfCastleCatalog.Attribute a) => a.Type == "special").ToArray();
		foreach (PvfCastleCatalog.Cell specialCell in rules.SpecialCells)
		{
			Place(specialCell, array[random.Next(array.Length)]);
		}
		PvfCastleCatalog.Cell[] array2 = (from t in tiles.Values
			where t.Attribute == 0
			select t.Cell).ToArray();
		random.Shuffle(array2);
		List<PvfCastleCatalog.Attribute> list = rules.Attributes.Values.Where((PvfCastleCatalog.Attribute a) => a.Type == "named").ToList();
		foreach (PvfCastleCatalog.Count count in rules.Counts.Where((PvfCastleCatalog.Count c) =>
		{
			string type = c.Type;
			return ((type == "buff" || type == "debuff") ? true : false) && c.Quantity > 0;
		}))
		{
			PvfCastleCatalog.Attribute[] array3 = rules.Attributes.Values.Where((PvfCastleCatalog.Attribute a) => a.Type == count.Type && a.Name == count.Name).ToArray();
			for (int num = 0; num < count.Quantity; num++)
			{
				list.Add(array3[random.Next(array3.Length)]);
			}
		}
		if (list.Count > array2.Length)
		{
			throw Bad("attributes exceed board");
		}
		for (int num2 = 0; num2 < list.Count; num2++)
		{
			Place(array2[num2], list[num2]);
		}
		Reveal(rules.Start);
		void Place(PvfCastleCatalog.Cell cell, PvfCastleCatalog.Attribute attribute, bool complete = false)
		{
			if (!tiles.TryGetValue(cell, out Tile value) || value.Attribute != 0)
			{
				throw Bad("duplicate fixed placement");
			}
			tiles[cell] = new Tile(cell, attribute.Id, attribute.Steps, complete || attribute.Type == "boss", complete);
		}
	}

	private CastleExploration(PvfCastleCatalog rules, Checkpoint s)
	{
		this.rules = rules;
		tiles = s.Tiles.ToDictionary((Tile t) => t.Cell);
		Position = s.Position;
		NamedVisit = s.Visit;
		cleared.UnionWith(s.Cleared);
		Ground[] array = s.Ground;
		foreach (Ground ground in array)
		{
			this.ground.Add(ground.Cell, ground.Attribute);
		}
		Held[] array2 = s.Held;
		foreach (Held held in array2)
		{
			this.held.Add(held.Character, held.Attribute);
		}
		effects.AddRange(s.Effects);
	}

	public bool IsSpecial(int attribute)
	{
		if (rules.Attributes.TryGetValue(attribute, out PvfCastleCatalog.Attribute value))
		{
			return value.Type == "special";
		}
		return false;
	}

	public int HeldBy(long character)
	{
		return held.GetValueOrDefault(character);
	}

	public int OnGround(PvfCastleCatalog.Cell cell)
	{
		return ground.GetValueOrDefault(cell);
	}

	public bool IsTreasure(PvfCastleCatalog.Cell cell)
	{
		if (tiles.TryGetValue(cell, out Tile value))
		{
			return rules.Attributes.GetValueOrDefault(value.Attribute)?.Type == "reward";
		}
		return false;
	}

	public bool PortalReady(PvfCastleCatalog.Cell cell)
	{
		if (tiles.TryGetValue(cell, out Tile value) && cleared.Contains(cell))
		{
			return rules.Attributes.GetValueOrDefault(value.Attribute)?.Type == "named";
		}
		return false;
	}

	public bool Move(PvfCastleCatalog.Cell target, short returnX = -1, short returnY = -1, bool allowUncleared = false)
	{
		if ((!cleared.Contains(Position) && !allowUncleared) || target == Position)
		{
			return false;
		}
		if (allowUncleared && (Position.Y > 3 || target.Y > 3))
		{
			return false;
		}
		Visit namedVisit = NamedVisit;
		if ((object)namedVisit != null)
		{
			if (Position != namedVisit.Arena || target != namedVisit.Entrance)
			{
				return false;
			}
			Position = target;
			NamedVisit = null;
			return true;
		}
		if (PortalReady(Position) && rules.Arena(tiles[Position].Attribute).Cell == target)
		{
			NamedVisit = new Visit(Position, target, returnX, returnY);
			Position = target;
			return true;
		}
		PvfCastleCatalog.MapCell mapCell = rules.Maps.SingleOrDefault((PvfCastleCatalog.MapCell m) => m.Cell == Position);
		PvfCastleCatalog.MapCell mapCell2 = rules.Maps.SingleOrDefault((PvfCastleCatalog.MapCell m) => m.Cell == target);
		if ((object)mapCell == null || (object)mapCell2 == null || Position.Y > 3 || target.Y > 3)
		{
			return false;
		}
		int num = target.X - Position.X;
		int num2 = target.Y - Position.Y;
		(int, int) tuple;
		switch (num)
		{
		case 1:
			if (num2 != 0)
			{
				goto default;
			}
			tuple = (1, 4);
			break;
		case -1:
			if (num2 != 0)
			{
				goto default;
			}
			tuple = (4, 1);
			break;
		case 0:
			if (num2 != -1)
			{
				if (num2 != 1)
				{
					goto default;
				}
				tuple = (8, 2);
				break;
			}
			tuple = (2, 8);
			break;
		default:
			tuple = (0, 0);
			break;
		}
		var (num3, num4) = tuple;
		if (num3 == 0 || (mapCell.Doors & num3) == 0 || (mapCell2.Doors & num4) == 0)
		{
			return false;
		}
		Position = target;
		return true;
	}

	public bool CompleteRoom()
	{
		if (!cleared.Add(Position))
		{
			return false;
		}
		for (int num = effects.Count - 1; num >= 0; num--)
		{
			string type = rules.Attributes[effects[num].Attribute].Type;
			if ((type == "buff" || type == "debuff") ? true : false)
			{
				if (effects[num].Remaining <= 1)
				{
					effects.RemoveAt(num);
				}
				else
				{
					effects[num] = effects[num] with
					{
						Remaining = (byte)(effects[num].Remaining - 1)
					};
				}
			}
		}
		Visit namedVisit = NamedVisit;
		if ((object)namedVisit != null)
		{
			Complete(namedVisit.Entrance);
			return true;
		}
		Tile tile = tiles[Position];
		PvfCastleCatalog.Attribute valueOrDefault = rules.Attributes.GetValueOrDefault(tile.Attribute);
		if (valueOrDefault?.Type == "named")
		{
			return true;
		}
		bool flag;
		switch (valueOrDefault?.Type)
		{
		case "buff":
		case "debuff":
		case "specialbuff":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			effects.Add(new Effect(tile.Attribute, tile.Steps, Position));
		}
		if (valueOrDefault?.Type == "special")
		{
			ground.Add(Position, tile.Attribute);
		}
		Complete(Position);
		return true;
	}

	private void Complete(PvfCastleCatalog.Cell cell)
	{
		tiles[cell] = tiles[cell] with
		{
			Complete = true,
			Revealed = true
		};
		Reveal(cell);
	}

	private void Reveal(PvfCastleCatalog.Cell cell)
	{
		(int, int)[] array = new (int, int)[4]
		{
			(-1, 0),
			(1, 0),
			(0, -1),
			(0, 1)
		};
		for (int i = 0; i < array.Length; i++)
		{
			(int, int) tuple = array[i];
			int item = tuple.Item1;
			int item2 = tuple.Item2;
			PvfCastleCatalog.Cell key = new PvfCastleCatalog.Cell(cell.X + item, cell.Y + item2);
			if (tiles.TryGetValue(key, out Tile value))
			{
				tiles[key] = value with
				{
					Revealed = true
				};
			}
		}
	}

	public bool Pick(long character, int attribute, out int previous)
	{
		previous = HeldBy(character);
		if (character <= 0 || !cleared.Contains(Position) || !IsSpecial(attribute) || OnGround(Position) != attribute)
		{
			return false;
		}
		if (previous == 0)
		{
			ground.Remove(Position);
		}
		else
		{
			ground[Position] = previous;
		}
		held[character] = attribute;
		return true;
	}

	public bool Use(long character, int attribute)
	{
		if (!IsSpecial(attribute) || HeldBy(character) != attribute)
		{
			return false;
		}
		if (rules.Attributes[attribute].Name == "darkness bottle")
		{
			foreach (Tile item in Tiles.Where((Tile t) => !t.Complete && t.Cell != Position))
			{
				tiles[item.Cell] = item with
				{
					Revealed = true
				};
			}
		}
		return held.Remove(character);
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(rules.Fingerprint, Tiles.ToArray(), Position, (from c in cleared
			orderby c.Y, c.X
			select c).ToArray(), NamedVisit, (from p in ground
			orderby p.Key.Y, p.Key.X
			select new Ground(p.Key, p.Value)).ToArray(), (from p in held
			orderby p.Key
			select new Held(p.Key, p.Value)).ToArray(), effects.ToArray());
	}

	public static CastleExploration Restore(PvfCastleCatalog rules, Checkpoint s)
	{
		if (s.RulesHash != rules.Fingerprint || s.Tiles.Length != 16 || s.Tiles.Select((Tile t) => t.Cell).Distinct().Count() != 16 || s.Tiles.Any((Tile t) =>
		{
			int x = t.Cell.X;
			bool flag4 = ((x < 0 || x > 3) ? true : false);
			bool flag5 = flag4;
			if (!flag5)
			{
				int y = t.Cell.Y;
				bool flag6 = ((y < 0 || y > 3) ? true : false);
				flag5 = flag6;
			}
			return flag5 || (t.Attribute != 0 && !rules.Attributes.ContainsKey(t.Attribute)) || t.Steps != ((t.Attribute != 0) ? rules.Attributes[t.Attribute].Steps : 0) || (t.Complete && !t.Revealed);
		}) || !rules.Maps.Any((PvfCastleCatalog.MapCell m) => m.Cell == s.Position) || s.Cleared.Distinct().Count() != s.Cleared.Length || s.Cleared.Any((PvfCastleCatalog.Cell c) => !rules.Maps.Any((PvfCastleCatalog.MapCell m) => m.Cell == c)) || s.Ground.Select((Ground g) => g.Cell).Distinct().Count() != s.Ground.Length || s.Held.Select((Held h) => h.Character).Distinct().Count() != s.Held.Length || s.Ground.Any((Ground g) => !s.Cleared.Contains(g.Cell) || !rules.Attributes.TryGetValue(g.Attribute, out PvfCastleCatalog.Attribute value) || value.Type != "special") || s.Held.Any((Held h) => h.Character <= 0 || !rules.Attributes.TryGetValue(h.Attribute, out PvfCastleCatalog.Attribute value) || value.Type != "special") || s.Effects.Select((Effect e) => e.Source).Distinct().Count() != s.Effects.Length || s.Effects.Any((Effect e) =>
		{
			bool flag4 = !rules.Attributes.TryGetValue(e.Attribute, out PvfCastleCatalog.Attribute value);
			if (!flag4)
			{
				bool flag5;
				switch (value.Type)
				{
				case "buff":
				case "debuff":
				case "specialbuff":
					flag5 = true;
					break;
				default:
					flag5 = false;
					break;
				}
				flag4 = !flag5;
			}
			return flag4 || e.Remaining == 0 || e.Remaining > value.Steps || !s.Cleared.Contains(e.Source) || !s.Tiles.Any((Tile t) => t.Cell == e.Source && t.Attribute == e.Attribute && t.Complete);
		}))
		{
			throw Bad("checkpoint shape");
		}
		CastleExploration run = new CastleExploration(rules, s);
		foreach (Tile tile in run.Tiles)
		{
			PvfCastleCatalog.Attribute valueOrDefault = rules.Attributes.GetValueOrDefault(tile.Attribute);
			bool flag = tile.Cell == rules.Start != (valueOrDefault?.Type == "start") || tile.Cell == rules.Boss != (valueOrDefault?.Type == "boss") || rules.RewardCells.Contains(tile.Cell) != (valueOrDefault?.Type == "reward") || rules.SpecialCells.Contains(tile.Cell) != (valueOrDefault?.Type == "special");
			if (!flag)
			{
				bool flag2 = (object)valueOrDefault != null;
				if (flag2)
				{
					bool flag3;
					switch (valueOrDefault.Type)
					{
					case "named":
					case "start":
					case "boss":
					case "buff":
					case "debuff":
					case "reward":
					case "special":
						flag3 = true;
						break;
					default:
						flag3 = false;
						break;
					}
					flag2 = !flag3;
				}
				flag = flag2;
			}
			if (flag || (tile.Cell != rules.Start && tile.Complete != ((valueOrDefault?.Type == "named") ? run.cleared.Contains(rules.Arena(tile.Attribute).Cell) : run.cleared.Contains(tile.Cell))) || (valueOrDefault?.Type == "named" && tile.Complete && !run.cleared.Contains(tile.Cell)))
			{
				throw Bad("checkpoint placement or completion");
			}
		}
		foreach (PvfCastleCatalog.Count count in rules.Counts.Where((PvfCastleCatalog.Count c) =>
		{
			string type = c.Type;
			return (type == "buff" || type == "debuff") ? true : false;
		}))
		{
			if (Enumerable.Count(run.Tiles, (Tile t) => rules.Attributes.TryGetValue(t.Attribute, out PvfCastleCatalog.Attribute value) && value.Type == count.Type && value.Name == count.Name) != count.Quantity)
			{
				throw Bad("checkpoint category counts");
			}
		}
		foreach (IGrouping<int, int> group in from a in s.Ground.Select((Ground g) => g.Attribute).Concat(s.Held.Select((Held h) => h.Attribute))
			group a by a)
		{
			if (group.Count() > Enumerable.Count(run.Tiles, (Tile t) => t.Attribute == group.Key && t.Complete))
			{
				throw Bad("checkpoint pickup conservation");
			}
		}
		Visit visit = s.Visit;
		if (((object)visit != null && (s.Position != visit.Arena || !run.PortalReady(visit.Entrance) || rules.Arena(run.tiles[visit.Entrance].Attribute).Cell != visit.Arena)) || ((object)s.Visit == null && s.Position.Y > 3) || !run.tiles[rules.Start].Complete || rules.Attributes.Values.Where((PvfCastleCatalog.Attribute a) => a.Type == "named").Any((PvfCastleCatalog.Attribute a) => Enumerable.Count(run.Tiles, (Tile t) => t.Attribute == a.Id) != 1))
		{
			throw Bad("checkpoint arena");
		}
		return run;
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Invalid castle exploration: " + message);
	}
}
