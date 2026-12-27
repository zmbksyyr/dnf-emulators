using System;
using System.Buffers.Binary;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SpecialGroundRewards(PvfSpecialGroundDrops catalog, Cn115ContentRewards rewards, Func<uint, bool> isRecipe, Func<uint, PvfContentRewardRecipe> recipe)
{
	public byte[][] Roll(uint monster, byte rank, byte difficulty, Random random, DNF115CN.Persistence.CharacterRecord? character = null)
	{
		DungeonDropProfile profile = rewards.GmDrops?.Snapshot.Profile(catalog.Dungeon, difficulty);
		Cn115ContentRewards.Draw[] array = catalog.Roll(monster, rank, difficulty, random, profile, rewards.Rarity, (uint item) => isRecipe(item) && rewards.RecipeHasEquipment(item)).SelectMany((PvfSpecialGroundDrops.Drop drop) =>
		{
			if (drop.Equipment || !isRecipe(drop.Item))
			{
				return rewards.ResolveSelections(new _003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection(drop.Item, drop.Count, null)), "special-ground", random, character);
			}
			return ((object)profile == null || !profile.Custom) ? rewards.ResolveSelections(recipe(drop.Item).Roll(drop.Count, random), "special-ground", random, character) : rewards.ResolveConfigured(new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(drop.Item, drop.Count, "special-ground")), random, rewards.AfterGroundSlot(profile, drop.Item), cards: false, replaceMaterials: false, character: character);
		}).ToArray();
		if (rank == 3)
		{
			array = rewards.ReplaceMaterials(array, profile, cards: false, random);
		}
		return array.Select((Cn115ContentRewards.Draw draw) =>
		{
			byte[] array2 = draw.Item.State.ToArray();
			if (draw.Item.Item == 1)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), 0u);
			}
			return array2;
		}).ToArray();
	}
}
