using System;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class DazzlementStash
{
    // Native 8e9a0 accepts a historical digest, then validates the complete frozen reward sequence.
	public static DazzlementStash Restore(PvfDazzlementCatalog rules, Checkpoint saved)
	{
		DazzlementStash stash = new DazzlementStash(rules, saved.Owner, saved.Period);
		if (saved.RulesHash == null || saved.RulesHash.Length != 64 || !saved.RulesHash.All(Uri.IsHexDigit) || saved.Floors.Length > rules.MaxLayer || saved.Selected.Length != 4 || saved.Selected[0] != -1)
		{
			throw Bad("checkpoint");
		}
		Floor[] array = saved.Floors;
		foreach (Floor floor in array)
		{
			Roll roll = Draw(rules, floor.Dungeon, floor.Seed, floor.GmRewards);
			if (floor.Material != roll.Material || floor.NextDungeon != ((stash.Cleared + 1 != rules.MaxLayer) ? roll.NextDungeon : 0) || !stash.Deposit(stash.Cleared, floor.Dungeon, floor.Seed, floor.Items, floor.GmRewards))
			{
				throw Bad("floor sequence");
			}
		}
		int[] array2 = saved.Selected.Where((int num) => num >= 0).ToArray();
		if (saved.Selected.Any((int num) => num < -1 || num >= stash.Items.Length) || array2.Distinct().Count() != array2.Length || saved.Selected.Skip(rules.OpenSlots(stash.Cleared) + 1).Any((int num) => num >= 0) || (stash.Cleared == 0 && saved.MaterialClaimed) || (array2.Length != 0 && !saved.MaterialClaimed))
		{
			throw Bad("claimed slots");
		}
		stash.MaterialClaimed = saved.MaterialClaimed;
		saved.Selected.CopyTo(stash.selected, 0);
		return stash;
	}

}
