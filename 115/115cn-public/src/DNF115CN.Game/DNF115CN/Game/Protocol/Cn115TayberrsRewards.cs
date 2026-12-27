using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115TayberrsRewards(PvfTayberrsCatalog catalog, Cn115ContentRewards rewards)
{
	public Cn115ContentRewards.Draw[] RollFree(int dungeon, bool dead, Random random) => RollFree(dungeon, dead, random, null);

	internal Cn115ContentRewards.Draw[] RollFree(int dungeon, bool dead, Random random, DNF115CN.Persistence.CharacterRecord? recipient)
	{
		PvfTayberrsCatalog.Variant variant = catalog.Variants[dungeon];
		if (dead && variant.DeadNoReward)
		{
			return Array.Empty<Cn115ContentRewards.Draw>();
		}
		DungeonDropProfile profile = rewards.GmDrops?.Snapshot.Profile((uint)dungeon, (byte)variant.Difficulty);
		PvfTayberrsCatalog.ItemRow itemRow = catalog.ChooseCard(dungeon, random);
		Cn115ContentRewards.Draw[] array = rewards.ResolveConfigured(new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request((uint)itemRow.Item, (uint)itemRow.Count, "tayberrs-material")), random, profile, cards: true, replaceMaterials: false, character: recipient);
		PvfContentRewardRecipe.Selection[] selections = (from r in catalog.RollIndependent(dungeon, random, profile, rewards.Rarity)
			select new PvfContentRewardRecipe.Selection((uint)r.Item, (uint)r.Count, null)).ToArray();
		Cn115ContentRewards cn115ContentRewards = rewards;
		Cn115ContentRewards.Draw[] array2 = array;
		Cn115ContentRewards.Draw[] array3 = rewards.ResolveSelections(selections, "tayberrs-clear", random, recipient);
		int num = 0;
		Cn115ContentRewards.Draw[] array4 = new Cn115ContentRewards.Draw[array2.Length + array3.Length];
		ReadOnlySpan<Cn115ContentRewards.Draw> readOnlySpan = new ReadOnlySpan<Cn115ContentRewards.Draw>(array2);
		readOnlySpan.CopyTo(new Span<Cn115ContentRewards.Draw>(array4).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		ReadOnlySpan<Cn115ContentRewards.Draw> readOnlySpan2 = new ReadOnlySpan<Cn115ContentRewards.Draw>(array3);
		readOnlySpan2.CopyTo(new Span<Cn115ContentRewards.Draw>(array4).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		return cn115ContentRewards.ReplaceMaterials(new _003C_003Ez__ReadOnlyArray<Cn115ContentRewards.Draw>(array4), profile, cards: true, random, "tayberrs-material");
	}

	public Cn115ContentRewards.Draw[] RollPaid(int level, Random random, int dungeon = 0) => RollPaid(level, random, dungeon, null);

	internal Cn115ContentRewards.Draw[] RollPaid(int level, Random random, int dungeon, DNF115CN.Persistence.CharacterRecord? recipient)
	{
		DungeonDropProfile dungeonDropProfile = ((dungeon == 0) ? null : rewards.GmDrops?.Snapshot.Profile((uint)dungeon, (byte)catalog.Variants[dungeon].Difficulty));
		PvfTayberrsCatalog.ItemRow itemRow = catalog.RollPaid(level, random, ((object)dungeonDropProfile != null && dungeonDropProfile.Custom) ? dungeonDropProfile.Cards.Equipment : ((decimal?)null));
		if ((object)itemRow != null)
		{
			return rewards.ResolveSelections(new _003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection((uint)itemRow.Item, (uint)itemRow.Count, null)), "tayberrs-paid", random, recipient);
		}
		return Array.Empty<Cn115ContentRewards.Draw>();
	}
}
