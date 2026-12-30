using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SingleDungeonBindings(PvfSingleDungeonCatalog rules, SqliteSpecialDungeonBindings store, TimeSpan offset, TimeSpan reset)
{
	public Cn115GmDropRules? GmDrops { get; init; }

	public Func<long, DateTimeOffset, IEnumerable<(int Group, long Character)>>? ActiveBindings { get; init; }

	public string Fingerprint => rules.Fingerprint + ":" + offset.Ticks + ":" + reset.Ticks;

	public SpecialDungeonCharacterBinding? Quote(int dungeon, DateTimeOffset now)
	{
		PvfSingleDungeonCatalog.Group obj = rules.Find(dungeon);
		if ((object)obj == null)
		{
			return null;
		}
		if (obj.ClearDungeon.HasValue || obj.HigherDungeon)
		{
			throw new InvalidDataException("This character roster requires a separate clear rule");
		}
		return new SpecialDungeonCharacterBinding(obj.Id, PvfSingleDungeonCatalog.Period(obj, now, offset, reset), (GmDrops?.Access ?? new DungeonAccessSettings()).WeeklyLimit(obj.MaximumCharacters));
	}

	public IEnumerable<(int Group, long Character)> Bound(long account, DateTimeOffset now, Func<PvfSingleDungeonCatalog.Group, long[]?>? own = null)
	{
		return from p in rules.Groups.Values.OrderBy((PvfSingleDungeonCatalog.Group g) => g.Id).SelectMany((PvfSingleDungeonCatalog.Group g) => (own?.Invoke(g) ?? store.Read(account, g.Id, PvfSingleDungeonCatalog.Period(g, now, offset, reset))).Select((long c) => (Group: g.Id, Character: c))).Concat(ActiveBindings?.Invoke(account, now) ?? Array.Empty<(int, long)>())
				.Distinct()
			orderby p.Group, p.Character
			select p;
	}

	public void Check(SpecialDungeonOwner owner, SpecialDungeonCharacterBinding? binding)
	{
		if ((object)binding != null)
		{
			long[] array = store.Read(owner.Account, binding.Group, binding.Period);
			if (!array.Contains(owner.Character) && array.Length >= binding.Maximum)
			{
				throw new InvalidDataException("Guide account character roster is full");
			}
		}
	}
}
