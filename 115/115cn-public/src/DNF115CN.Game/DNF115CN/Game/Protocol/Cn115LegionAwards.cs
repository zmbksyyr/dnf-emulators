using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LegionAwards(PvfLegionCatalog catalog, LegionRunStore runs, SqliteInventoryStore storage, Cn115ContentRewards rewards)
{
	public sealed record MemberDraw(SpecialDungeonOwner Owner, byte Seat, SpecialDungeonUsage Allowance, Cn115ContentRewards.Draw[] Items);

	public sealed record Draw(Guid Run, int Phase, int Stage, long Attempt, bool OperationSucceeded, MemberDraw[] Members);

	public SqliteCharacterStore? Characters { get; set; }

	public PvfQuestChain? Quests { get; set; }

	public Cn115LegionRewardView.Packets View(LegionRun run)
	{
		LegionRun.VenusProgress venus = run.Venus;
		if ((object)venus != null)
		{
			byte? terminalChoice = venus.TerminalChoice;
			if (terminalChoice.HasValue && (terminalChoice.GetValueOrDefault() is <= 1 or 4))
			{
				return Cn115VenusRewardView.Build(Read(run), run.ClearMilliseconds);
			}
		}
		return Cn115LegionRewardView.Standard(Read(run), run.ClearMilliseconds, rewards.IsEquipment);
	}

	public Draw Resolve(LegionRun run, string period, Random random)
	{
		PvfLegionCatalog.Definition rule = catalog.Definitions[run.Content];
		bool success = PvfLegionOperation.Succeeded(rule, run);
		return new Draw(run.Id, run.RewardPhase, run.RewardStageIndex, run.Attempt, success, run.Members.OrderBy((LegionRun.Member m) => m.Seat).Select((LegionRun.Member m) =>
		{
			SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(m.Account, m.Character);
			SpecialDungeonUsage specialDungeonUsage = runs.RewardAllowance(run, specialDungeonOwner, period);
			Cn115ContentRewards.Request[] requests = ((specialDungeonUsage.Amount == 0) ? Array.Empty<Cn115ContentRewards.Request>() : (((object)run.Venus != null) ? PvfVenusRewardSelection.Select(rule, run, m.DisconnectedAt.HasValue, random) : (((object)run.Apocalypse != null) ? PvfApocalypseRewardSelection.Select(rule, run, m.DisconnectedAt.HasValue, random) : PvfLegionRewardSelection.Select(rule, run.Difficulty, rule.UseFixedMemberCountAtStart ? run.Members.Count : run.Capture().Participants.Length, run.SelectedId, success, m.DisconnectedAt.HasValue, (run.Content == "ForestOfAwakeningHard" && run.IsTerminalStage) ? new HashSet<string> { "basic", "account", "phase3" } : ((run.Content == "ForestOfAwakeningNormal" && run.IsTerminalStage) ? new HashSet<string> { "basic", "phase3" } : new HashSet<string> { "basic" }), random))));
			Cn115ContentRewards.Draw[] array = rewards.Resolve(requests, random, (uint)run.RewardStage.Dungeon, rewards.DungeonDifficulty((uint)run.RewardStage.Dungeon), character: Characters?.Find(m.Account, m.Character));
            var questRequests = Cn110LegionQuestRewards.Select(rule, run, m, specialDungeonUsage, success, Characters);
            if (questRequests.Length != 0)
                array = array.Concat(rewards.ResolveQuestRewards(questRequests,
                    storage.List(specialDungeonOwner.Account, specialDungeonOwner.Character), random)).ToArray();
            array = array.Concat(Cn110CloisterQuestRewards.Resolve(rule, run, m, specialDungeonUsage,
                success, Characters, Quests, storage, rewards, random)).ToArray();
			return new MemberDraw(specialDungeonOwner, m.Seat, specialDungeonUsage, array);
		}).ToArray());
	}

	public static Draw Read(LegionRun run)
	{
		Draw draw = JsonSerializer.Deserialize<Draw>(run.RewardDraw) ?? throw new InvalidDataException("Missing legion reward draw");
		if (draw.Run != run.Id || draw.Phase != run.RewardPhase || draw.Stage != run.RewardStageIndex || draw.Attempt != run.Attempt || draw.Members.Length != run.Members.Count || !draw.Members.Select((MemberDraw m) => (Account: m.Owner.Account, Character: m.Owner.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((LegionRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw new InvalidDataException("Legion reward draw differs from its paid roster");
		}
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw memberDraw in members)
		{
			Cn115ContentRewards.Validate(memberDraw.Items);
			bool flag = memberDraw.Allowance.Stage != draw.Stage || memberDraw.Allowance.Counter != "reward";
			if (!flag)
			{
				int amount = memberDraw.Allowance.Amount;
				bool flag2 = ((amount < 0 || amount > 1) ? true : false);
				flag = flag2;
			}
			if (flag || (memberDraw.Allowance.Amount == 0 && memberDraw.Items.Length != 0))
			{
				throw new InvalidDataException("Invalid saved legion reward allowance");
			}
		}
		return draw;
	}

	public bool Complete(SpecialDungeonOwner actor, string id, string period, DateTimeOffset now, Random random)
	{
		LegionRun legionRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing owned legion run");
		LegionRun.RunState state = legionRun.State;
		if ((uint)(state - 7) <= 1u)
		{
			return true;
		}
		if (legionRun.State == LegionRun.RunState.Defeated)
		{
			DateTimeOffset value = now;
			DateTimeOffset? clearReadyAt = legionRun.ClearReadyAt;
			if (!(value < clearReadyAt))
			{
				if (legionRun.RewardDraw.Length == 0)
				{
					byte[] drawn = JsonSerializer.SerializeToUtf8Bytes(Resolve(legionRun, period, random));
					string text = $"reward-draw:{legionRun.Phase}:{legionRun.Attempt}";
					if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), now, (LegionRun next) =>
					{
						if (!next.SaveRewardDraw(now, drawn))
						{
							throw new InvalidDataException("Legion draw changed");
						}
						return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return false;
					}
					legionRun = runs.Find(actor, id, now);
				}
				Draw draw = Read(legionRun);
				View(legionRun);
				List<SpecialDungeonEconomy> plans = new List<SpecialDungeonEconomy>();
				MemberDraw[] members = draw.Members;
				foreach (MemberDraw memberDraw in members)
				{
					Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(memberDraw.Owner.Account, memberDraw.Owner.Character), memberDraw.Items, avatarLastSlot: rewards.AvatarLastSlot(memberDraw.Owner.Account, memberDraw.Owner.Character));
					uint num2 = checked((uint)storage.Gold(memberDraw.Owner.Account, memberDraw.Owner.Character));
					uint grantedGold = ((object)delivery == null) ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num2));
					CashShopDelivery[] newItems = ((object)delivery == null) ? Array.Empty<CashShopDelivery>() : delivery.Direct.Inventory.NewItems;
					InventoryStackUpdate[] updates = ((object)delivery == null) ? Array.Empty<InventoryStackUpdate>() : delivery.Direct.Inventory.Updates;
					MailAttachment[] mailItems = ((object)delivery == null) ? Array.Empty<MailAttachment>() : delivery.Mail;
					Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"legion-mail:{id}:{legionRun.Attempt}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
					long num3 = now.ToUnixTimeSeconds();
					plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num2, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(memberDraw.Allowance))
					{
						Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "军团奖励", num3, checked(num3 + 2592000), mailItems))
					});
				}
				byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(plans);
				string text2 = $"reward-commit:{legionRun.Phase}:{legionRun.Attempt}";
				return (object)runs.Execute(actor, id, text2, Encoding.UTF8.GetBytes(text2), now, (LegionRun next) =>
				{
					if (!next.FreezeReward(now, frozen) || !next.RewardCommitted())
					{
						throw new InvalidDataException("Legion reward transition changed");
					}
					return new LegionRunStore.Transition(new byte[1] { 1 }, plans);
				}) != null;
			}
		}
		return false;
	}
}
