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

	public Func<ModernRaidRun, uint>? ConfigurationDungeon { get; init; }

	internal Func<Cn115PassActivities?>? PassActivities { get; init; }

	internal sealed class InaeSettlementPendingException(string message) : IOException(message);

	public Draw Resolve(ModernRaidRun run, string period, Random random)
	{
		int raidId = run.RaidId;
		bool flag = ((raidId == 8 || raidId == 11) ? true : false);
		if ((!flag && !run.IsJudgment && !run.IsInae && (!run.IsNabel || !(run.Difficulty == "single"))) || run.State != ModernRaidRun.RunState.Succeeded)
		{
			throw new InvalidDataException("Raid cards are not ready");
		}
		RaidRules.Reward[] rows = catalog.ModernPhase(run.RaidId, run.IsInae ? "normal" : run.Difficulty, run.PhaseIndex);
		checked
		{
			uint dungeon = ConfigurationDungeon?.Invoke(run) ?? ((uint)catalog.Definitions[run.RaidId].RepresentativeDungeon);
			return new Draw(run.Id, run.RaidId, run.Difficulty, run.PhaseIndex, catalog.Fingerprint, run.Members.OrderBy((ModernRaidRun.Member m) => m.Seat).Select(delegate(ModernRaidRun.Member m)
			{
				SpecialDungeonOwner owner = new SpecialDungeonOwner(m.Account, m.Character);
				RaidRules.Reward[] array = ((!run.RewardEligible(m.Character) || runs.Allowance(run, owner, period, "reward").Amount == 0) ? Array.Empty<RaidRules.Reward>() : PvfRaidRewardsCatalog.RollCards(rows, random));
				return new MemberDraw(owner, m.Seat, array, rewards.Resolve(array.Select((RaidRules.Reward r) => new Cn115ContentRewards.Request((uint)r.Recipe, 1u, r.Kind)).ToArray(), random, dungeon, 0));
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
		RaidRules.Reward[] rows = catalog.ModernPhase(run.RaidId, run.IsInae ? "normal" : run.Difficulty, run.PhaseIndex);
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw m in members)
		{
			Cn115ContentRewards.Validate(m.Items);
			if (run.IsJudgment && m.Cards.Length>0 && (!run.RewardEligible(m.Owner.Character) || m.Cards.Length!=2 || m.Items.Length==0))
                throw new InvalidDataException("Inconsistent Judgment terminal draw");
            if (m.Cards.Any(delegate(RaidRules.Reward c)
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
			if ((object)runs.Execute(actor, id, "cards-draw", "cards-draw"u8.ToArray(), now, delegate(ModernRaidRun next)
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
			Cn115ContentRewards.Draw[] items = memberDraw.Items;
			foreach (Cn115ContentRewards.Draw draw2 in items)
			{
				RaidRewardCn115.FromInstance(draw2.Item.Item, draw2.Item.Quantity, draw2.Item.State, 0);
			}
			Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(memberDraw.Owner.Account, memberDraw.Owner.Character), memberDraw.Items);
			if ((object)delivery == null)
			{
				return false;
			}
			Cn115ContentRewards.Prepared direct = delivery.Direct;
			uint num3 = checked((uint)storage.Gold(memberDraw.Owner.Account, memberDraw.Owner.Character));
			if ((ulong)((long)num3 + (long)direct.Gold) > 4294967295uL)
			{
				return false;
			}
			SpecialDungeonUsage specialDungeonUsage = runs.Allowance(modernRaidRun, memberDraw.Owner, period, "clear");
			SpecialDungeonUsage specialDungeonUsage2 = runs.Allowance(modernRaidRun, memberDraw.Owner, period, "reward");
			if (specialDungeonUsage2.Amount == 0 && memberDraw.Items.Length != 0)
			{
				return false;
			}
			if (modernRaidRun.IsJudgment && specialDungeonUsage2.Amount>0 && (memberDraw.Cards.Length!=2 || memberDraw.Items.Length==0))
                throw new InvalidDataException("Judgment reward draw is missing an earned category or item");
            if (modernRaidRun.IsInae && modernRaidRun.RaidId == 13 && specialDungeonUsage2.Amount > 0 && memberDraw.Cards.Length == 0)
			{
				throw new InaeSettlementPendingException("Earned Inae settlement has no persisted card for its current allowance");
			}
			long num4 = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"raid-card-mail:{id}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
			plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num3, 0u, direct.Gold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), direct.Inventory.NewItems, direct.Inventory.Updates, new global::_003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(new SpecialDungeonUsage[2] { specialDungeonUsage, specialDungeonUsage2 }))
			{
				Mail = ((delivery.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "攻坚战奖励", num4, checked(num4 + 2592000), delivery.Mail)),
				CharacterBinding = runs.RewardBinding(modernRaidRun, memberDraw.Owner, period)
			});
		}
		byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(plans);
		return (object)runs.Execute(actor, id, "cards-commit", "cards-commit"u8.ToArray(), now, delegate(ModernRaidRun next)
		{
			Func<(long Unix, IReadOnlyList<SpecialDungeonActivityGrant> Grants)>? activity = null;
			if (next.IsInae && next.RaidId == 13 && next.State == ModernRaidRun.RunState.Succeeded
				&& PassActivities?.Invoke() is { } pass)
			{
				// Only the earned Inae card-settlement contract is evidenced here. A clear without reward allowance is distinct.
				var earnedCards = draw.Members.Where(member => member.Cards.Length != 0).Select(member => member.Owner).ToHashSet();
				var eligible = plans.Where(plan => next.RewardEligible(plan.Owner.Character) && earnedCards.Contains(plan.Owner)
						&& plan.Usage.Any(usage => usage.Counter == "reward" && usage.Amount == 1))
					.Select(plan => plan.Owner).OrderBy(owner => owner.Character)
					.GroupBy(owner => owner.Account).Select(group => group.First()).ToArray();
				if (eligible.Length != 0)
				{
					string receipt = FormattableString.Invariant($"raid:inae:13:{next.Id:N}:{next.PhaseIndex}");
					string source = FormattableString.Invariant($"{next.RulesHash}:{draw.RewardRules}:{next.Difficulty}");
					PvfPassEvent? definition = pass.TryGetPass(Cn115PassActivities.BoostUpPass);
					activity = () =>
					{
						DateTimeOffset at = pass.Clock.GetUtcNow();
						return (at.ToUnixTimeSeconds(), pass.BoostUpInaeTerminalGrants(definition, next.RaidId, eligible, receipt, source, at));
					};
				}
			}
			if (!next.FreezeReward(frozen))
			{
				throw new InvalidDataException("Raid reward changed");
			}
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, plans) { ActivityAtCommit = activity };
		}) != null;
	}
}
