using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RaidAwards(PvfRaidRewardsCatalog catalog, ModernRaidRunStore runs, SqliteInventoryStore storage, Cn115ContentRewards rewards)
{
	public sealed record MemberDraw(SpecialDungeonOwner Owner, byte Seat, RaidRules.Reward[] Cards, Cn115ContentRewards.Draw[] Items);

	public sealed record Draw(Guid Run, int Raid, string Difficulty, int Phase, string RewardRules, MemberDraw[] Members);

	public Func<SpecialDungeonOwner, ModernRaidRun, SpecialDungeonQuestProgress[]>? ClearQuestPlan { get; set; }

    public Func<ModernRaidRun, uint>? ConfigurationDungeon { get; set; }

	public static string EffectiveDifficulty(PvfRaidRewardsCatalog catalog, int raidId, string difficulty, bool isInae = false)
	{
		if (isInae)
		{
			return "normal";
		}
		if (difficulty == "single" && (!catalog.Definitions.TryGetValue(raidId, out PvfRaidRewardsCatalog.Definition? def) || !def.Difficulties.ContainsKey("single")))
		{
			return "normal";
		}
		return difficulty;
	}

	private string EffectiveDifficulty(ModernRaidRun run) =>
		EffectiveDifficulty(catalog, run.RaidId, run.Difficulty, run.IsInae);

	public Draw Resolve(ModernRaidRun run, string period, Random random)
	{
		int raidId = run.RaidId;
		bool flag = raidId == 8 || raidId == 11 || raidId == 14 || raidId == PvfMichaelaCatalog.RaidId;
		if ((!flag && !run.IsInae && !run.IsNabel) || run.State != ModernRaidRun.RunState.Succeeded)
		{
			throw new InvalidDataException("Raid cards are not ready");
		}
		RaidRules.Reward[] rows = catalog.ModernPhase(run.RaidId, EffectiveDifficulty(run), run.PhaseIndex);
		checked
		{
			uint dungeon = ConfigurationDungeon?.Invoke(run) ?? ((uint)catalog.Definitions[run.RaidId].RepresentativeDungeon);
			return new Draw(run.Id, run.RaidId, run.Difficulty, run.PhaseIndex, catalog.Fingerprint, run.Members.OrderBy((ModernRaidRun.Member m) => m.Seat).Select((ModernRaidRun.Member m) =>
			{
				SpecialDungeonOwner owner = new SpecialDungeonOwner(m.Account, m.Character);
				RaidRules.Reward[] array = ((!run.RewardEligible(m.Character) || runs.Allowance(run, owner, period, "reward").Amount == 0) ? Array.Empty<RaidRules.Reward>() : PvfRaidRewardsCatalog.RollCards(rows, random));
				return new MemberDraw(owner, m.Seat, array, rewards.ResolveOwned(m.Account, m.Character, array.Select((RaidRules.Reward r) => new Cn115ContentRewards.Request((uint)r.Recipe, 1u, r.Kind)).ToArray(), random, dungeon, 0));
			}).ToArray());
		}
	}

	public Draw Read(ModernRaidRun run)
	{
		Draw draw = JsonSerializer.Deserialize<Draw>(run.RewardDraw) ?? throw new InvalidDataException("Missing raid reward draw");
		if (draw.Run != run.Id || draw.Raid != run.RaidId || draw.Difficulty != run.Difficulty || draw.Phase != run.PhaseIndex || draw.RewardRules != catalog.Fingerprint || draw.Members.Length != run.Members.Count || !draw.Members.Select((MemberDraw memberDraw) => (Account: memberDraw.Owner.Account, Character: memberDraw.Owner.Character, Seat: memberDraw.Seat)).ToHashSet().SetEquals(run.Members.Select((ModernRaidRun.Member member) => (Account: member.Account, Character: member.Character, Seat: member.Seat))))
		{
			throw new InvalidDataException("Raid reward draw differs from its paid roster or current PVF");
		}
		RaidRules.Reward[] rows = catalog.ModernPhase(run.RaidId, EffectiveDifficulty(run), run.PhaseIndex);
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw m in members)
		{
			Cn115ContentRewards.Validate(m.Items);
			if (m.Cards.Any((RaidRules.Reward c) =>
			{
				string kind = c.Kind;
				return (!(kind == "party_card") && !(kind == "squad_item")) || 1 == 0 || !rows.Contains(c);
			}) || m.Cards.Select((RaidRules.Reward c) => c.Kind).Distinct().Count() != m.Cards.Length || m.Items.Any((Cn115ContentRewards.Draw i) => !m.Cards.Any((RaidRules.Reward c) => c.Kind == i.Kind)))
			{
				throw new InvalidDataException("Unowned raid card category");
			}
		}
		return draw;
	}

	public bool Complete(SpecialDungeonOwner actor, string id, DateTimeOffset now, Random random)
	{
		ModernRaidRun modernRaidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing owned raid reward");
		ModernRaidRun.RunState state = modernRaidRun.State;
		if ((uint)(state - 7) <= 1u)
		{
			return true;
		}
		if (modernRaidRun.State != ModernRaidRun.RunState.Succeeded)
		{
			return false;
		}
		string period = runs.AdmissionPeriod(actor, id);
		if (modernRaidRun.RewardDraw.Length == 0)
		{
			byte[] drawn = JsonSerializer.SerializeToUtf8Bytes(Resolve(modernRaidRun, period, random));
			if ((object)runs.Execute(actor, id, "cards-draw", "cards-draw"u8.ToArray(), now, (ModernRaidRun next) =>
			{
				if (!next.SaveRewardDraw(drawn))
				{
					throw new InvalidDataException("Raid draw changed");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return false;
			}
			modernRaidRun = runs.Find(actor, id, now);
		}
		Draw draw = Read(modernRaidRun);
		List<SpecialDungeonEconomy> plans = new List<SpecialDungeonEconomy>();
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw memberDraw in members)
		{
			SpecialDungeonUsage specialDungeonUsage = runs.Allowance(modernRaidRun, memberDraw.Owner, period, "clear");
			SpecialDungeonUsage specialDungeonUsage2 = runs.Allowance(modernRaidRun, memberDraw.Owner, period, "reward");
			// Per-member graceful degradation: one member hitting weekly cap, gold cap, or full bag
			// must NEVER abort settlement for the remaining raid members.
			Cn115ContentRewards.Draw[] items = specialDungeonUsage2.Amount == 0
				? Array.Empty<Cn115ContentRewards.Draw>()
				: Cn110RaidMonsterPieces.ForDelivery(memberDraw, modernRaidRun.MonsterPieceReward);
			foreach (Cn115ContentRewards.Draw draw2 in items)
			{
				RaidRewardCn115.FromInstance(draw2.Item.Item, draw2.Item.Quantity, draw2.Item.State, 0);
			}
			Cn115ContentRewards.Delivery? delivery = rewards.AllocateWithMail(storage.List(memberDraw.Owner.Account, memberDraw.Owner.Character), items, avatarLastSlot: rewards.AvatarLastSlot(memberDraw.Owner.Account, memberDraw.Owner.Character));
			uint num3 = checked((uint)storage.Gold(memberDraw.Owner.Account, memberDraw.Owner.Character));
			uint grantedGold = delivery == null ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num3));
			var newItems = delivery?.Direct.Inventory.NewItems ?? Array.Empty<CashShopDelivery>();
			var updates = delivery?.Direct.Inventory.Updates ?? Array.Empty<InventoryStackUpdate>();
			var mailItems = delivery?.Mail ?? Array.Empty<MailAttachment>();
			long num4 = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"raid-card-mail:{id}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
			List<SpecialDungeonUsage> settlementUsage = new List<SpecialDungeonUsage> { specialDungeonUsage, specialDungeonUsage2 };
			if (runs.MistHardTitle(modernRaidRun, memberDraw.Owner) is { } titleUsage)
			{
				settlementUsage.Add(titleUsage);
			}
			plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num3, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, settlementUsage)
			{
				Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "攻坚战奖励", num4, checked(num4 + 2592000), mailItems)),
				CharacterBinding = runs.RewardBinding(modernRaidRun, memberDraw.Owner, period)
			});
		}
		byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(plans);
		return (object)runs.Execute(actor, id, "cards-commit", "cards-commit"u8.ToArray(), now, (ModernRaidRun next) =>
		{
			if (!next.FreezeReward(frozen))
			{
				throw new InvalidDataException("Raid reward changed");
			}
			return new ModernRaidRunStore.Transition(Cn110MistRaidSettlement.CommitResponse(next), plans)
            {
                Quests = ClearQuestPlan == null ? [] : plans
                    .Where(p => next.RewardEligible(p.Owner.Character))
                    .SelectMany(p => ClearQuestPlan(p.Owner, next)).ToArray()
            };
		}) != null;
	}
}
