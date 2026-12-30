using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanScriptoriumRewards
{
	private readonly PvfAsrahanScriptoriumCatalog rules;

	private readonly PvfSpecialGroundDrops drops;

	private readonly Cn115ContentRewards rewards;

	private readonly HashSet<int> special;

	private readonly Func<uint, bool> recipe;

	public Cn115AsrahanScriptoriumRewards(PvfAsrahanScriptoriumCatalog rules, PvfSpecialGroundDrops drops, Cn115ContentRewards rewards, Func<uint, bool> recipe)
	{
		this.rules = rules;
		this.drops = drops;
		this.rewards = rewards;
		this.recipe = recipe;
		if (drops.Dungeon != rules.Dungeon || drops.Channel != "dgn_normal")
		{
			throw new InvalidDataException("Mismatched Scriptorium reward table");
		}
		special = (from s in rules.NamedWave.Concat(rules.BossWave)
			select s.Monster).Append(rules.DreamyBoss).Append(rules.DreamyWithoutReward).ToHashSet();
	}

	public Cn115ContentRewards.Draw[] Prepare(uint seed, AsrahanScriptoriumWaves encounter, AsrahanScriptoriumWaves.Actor death)
	{
		if (!death.Dead || !encounter.History.Contains(death) || encounter.Map != rules.Floors[encounter.Floor].Map)
		{
			throw new InvalidDataException("Uncommitted Scriptorium reward source");
		}
		if (death.Monster == rules.DreamyWithoutReward)
		{
			return Array.Empty<Cn115ContentRewards.Draw>();
		}
		Random random = new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"scriptorium:{seed}:{encounter.Floor}:{death.Wave}:{death.Slot}"))));
		DungeonDropProfile profile = rewards.GmDrops?.Snapshot.Profile((uint)rules.Dungeon, rules.Difficulty);
		PvfSpecialGroundDrops.Drop[] array = drops.Roll(checked((uint)death.Monster), (byte)(special.Contains(death.Monster) ? 3 : 0), checked((byte)rules.Difficulty), random, profile, rewards.Rarity, (uint item) => recipe(item) && rewards.RecipeHasEquipment(item));
		List<Cn115ContentRewards.Draw> list = new List<Cn115ContentRewards.Draw>();
		PvfSpecialGroundDrops.Drop[] array2 = array;
		foreach (PvfSpecialGroundDrops.Drop drop in array2)
		{
			string kind = "scriptorium:" + encounter.Floor + ":" + death.Wave + ":" + death.Slot;
			list.AddRange(recipe(drop.Item) ? rewards.ResolveConfigured(new global::_003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(drop.Item, drop.Count, kind)), random, rewards.AfterGroundSlot(profile, drop.Item), cards: false, replaceMaterials: false) : rewards.ResolveSelections(new global::_003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection(drop.Item, drop.Count, null)), kind, random));
		}
		Cn115ContentRewards.Draw[] array3 = rewards.ReplaceMaterials(list, profile, cards: false, random);
		Cn115ContentRewards.Validate(array3);
		return array3;
	}

	public bool Returnable(uint item)
	{
		return !rules.RewardWhitelist.Contains(checked((int)item));
	}
}
