using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RubyCursePackages(PvfRubyCursePackages catalog, Cn115ContentRewards rewards)
{
	public bool Contains(uint item)
	{
		return catalog.Packages.Contains(item);
	}

	public bool AccountUsable(uint item)
	{
		return catalog.AccountPackages.Contains(item);
	}

	public bool HandlesMetadata(uint item, string field)
	{
		if (Contains(item))
		{
			return field == "[drop epic bim effect]";
		}
		return false;
	}

	public int MaximumMail(PvfBoosterTable.Group[] groups, uint amount)
	{
		return groups.Sum((PvfBoosterTable.Group g) => checked(g.Draws * (int)amount * g.Candidates.Max((PvfBoosterTable.Candidate c) => (!rewards.IsEquipment(c.Item)) ? 1 : ((int)c.Quantity))));
	}

	public Cn115ContentRewards.Delivery Allocate(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<(uint Item, uint Count)> items, int? avatarLastSlot = null)
	{
		Cn115ContentRewards.Draw[] frozen = rewards.ResolveSelections(items.Select(((uint Item, uint Count) i) => new PvfContentRewardRecipe.Selection(i.Item, i.Count, null)).ToArray(), "ruby-package", Random.Shared);
		return rewards.AllocateWithMail(stored, frozen, avatarLastSlot: avatarLastSlot) ?? throw new InvalidDataException("Ruby package delivery unavailable");
	}
}
