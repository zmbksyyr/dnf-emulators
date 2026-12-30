using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OrdinaryCards(PvfOrdinaryCardCatalog catalog, Cn115ContentRewards rewards, Cn115Inventory inventory)
{
	public sealed record Plan(Cn115ContentRewards.Draw[] Free, Cn115ContentRewards.Draw[] Paid, uint Cost)
	{
		public bool FreeClaimed { get; set; }

		public bool PaidClaimed { get; set; }

		public bool ContractGoldCard { get; set; }
	}

	public Cn115DevilContracts? DevilContracts { get; set; }

	public Cn110SubjugationRewards? Subjugation { get; set; }

	public Plan Create(QuestAdventureState run, Random random, CharacterRecord? character = null)
	{
		DropRateState? frozenDropRates = run.FrozenAccess?.DropRates;
		Cn115ContentRewards.Draw[] array = rewards.ResolveSelections(catalog.Roll(run.Profile, run.Visited.Count, paid: false, random, character, frozenDropRates), "ordinary-free", random, character);
		Cn115ContentRewards.Draw[] array2 = rewards.ResolveSelections(catalog.Roll(run.Profile, run.Visited.Count, paid: true, random, character, frozenDropRates), "ordinary-paid", random, character);
		array = rewards.MergeOrdinaryFree(run, array, Subjugation, random, character);
		bool flag = array2.Length != 0 && (object)character != null && (object)DevilContracts?.PlanUse(character.AccountId, character.Id, 0) != null;
		return new Plan(array, array2, (array2.Length != 0 && !flag) ? catalog.Cost(run.Profile.BasisLevel) : 0u)
		{
			ContractGoldCard = flag
		};
	}

    public bool Claim(CharacterRecord character, QuestAdventureState run, bool paid, bool allowMail = false)
    {
        return Cn110CardDelivery.Claim(character, run, paid, allowMail, rewards, inventory, DevilContracts);
    }

	public static byte[] View(QuestAdventureState run, byte[] envelope)
	{
		Plan plan = run.Cards ?? throw new InvalidDataException("Cards are not frozen");
		byte seat = OwnSeat(run);
		return DungeonRewardsCn115.Cards(envelope, run.MonsterKills, run.BossKills, plan.Cost, new DungeonRewardsCn115.FreeCard[1]
		{
			new DungeonRewardsCn115.FreeCard(seat, 0u, run.ClearGold.GetValueOrDefault(), new byte[21])
		}.Concat(plan.Free.Select((Cn115ContentRewards.Draw d) => new DungeonRewardsCn115.FreeCard(seat, d.Item.Item, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray()))).ToArray(), Array.Empty<DungeonRewardsCn115.AdditionalCard>());
	}

	internal static Cn110OrdinaryPartyR175? CardParty(QuestAdventureState run) =>
		run.OrdinaryPartyR175 is { OrdinaryMode: byte mode } party &&
			Cn110OrdinaryPartyR175.SharesRoom(mode, run.Profile) ? party : null;

	internal static byte OwnSeat(QuestAdventureState run) =>
		CardParty(run) != null ? run.PartySeat : (byte)0;

	internal static bool TrySelection(ReadOnlySpan<byte> body, byte seat, out bool paid)
	{
		paid = DungeonCardSelectionCn115.PaidRequest(body) == seat;
		return paid || DungeonCardSelectionCn115.FreeRequest(body) == seat;
	}

	public static byte[] Selection(Plan cards, ushort? error = null)
	{
		return Selection(new (byte Seat, Plan Cards)[] { (0, cards) }, error);
	}

	internal static byte[] Selection(IReadOnlyCollection<(byte Seat, Plan Cards)> members, ushort? error = null)
	{
		return DungeonCardSelectionCn115.Selection(members.Select(m => new DungeonCardSelectionCn115.Member(
			m.Seat, m.Cards.FreeClaimed, m.Cards.PaidClaimed, Dead: false,
			m.Cards.Paid.Select(d => new DungeonCardSelectionCn115.Item(d.Item.Item, d.Item.Quantity)).ToArray())).ToArray(), error);
	}
}
