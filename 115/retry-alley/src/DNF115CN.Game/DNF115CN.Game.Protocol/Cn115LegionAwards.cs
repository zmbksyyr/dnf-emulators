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

	public SqliteCharacterStore? Characters { get; init; }
	public Cn115P0AActivityServices? P0AActivities { get; set; }

	internal Func<Cn115PassActivities?>? PassActivities { get; init; }

	private static (int LegionId, byte Choice, string ReceiptTag)? BoostUpTerminal(LegionRun run, Draw draw)
	{
		if (run.State != LegionRun.RunState.Defeated || !draw.OperationSucceeded || !run.IsTerminalStage
			|| draw.Run != run.Id || draw.Attempt != run.Attempt || draw.Phase != run.Phase || draw.Stage != run.RewardStageIndex)
		{
			return null;
		}
		if (run.Content == "Venus Legion" && run.Venus is { } venus && venus.TerminalPhase == run.Phase
			&& venus.TerminalChoice == venus.Choice && ((venus.Choice <= 1 && run.Phase == 2) || (venus.Choice == 2 && run.Phase == 3)))
		{
			return (106, venus.Choice, "venus-clear");
		}
		// Authored solo operations only; nonterminal or unearned routes cannot reach a successful draw.
		if (run.Content == "Apocalypse" && run.Apocalypse is { Choice: <= 2, Role: 1 } apocalypse
			&& (uint)run.Phase < (uint)apocalypse.PhaseMarks.Length && apocalypse.PhaseMarks[run.Phase] != 0)
		{
			return (107, apocalypse.Choice, "apocalypse-clear");
		}
		return null;
	}

	public Cn115LegionRewardView.Packets View(LegionRun run)
	{
		LegionRun.VenusProgress venus = run.Venus;
		if ((object)venus != null)
		{
			byte? terminalChoice = venus.TerminalChoice;
			if (terminalChoice.HasValue && terminalChoice.GetValueOrDefault() <= 1)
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
		return new Draw(run.Id, run.RewardPhase, run.RewardStageIndex, run.Attempt, success, run.Members.OrderBy((LegionRun.Member m) => m.Seat).Select(delegate(LegionRun.Member m)
		{
			SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(m.Account, m.Character);
			SpecialDungeonUsage specialDungeonUsage = runs.RewardAllowance(run, specialDungeonOwner, period);
			Cn115ContentRewards.Request[] requests = ((specialDungeonUsage.Amount == 0) ? Array.Empty<Cn115ContentRewards.Request>() : (((object)run.Venus != null) ? PvfVenusRewardSelection.Select(rule, run, m.DisconnectedAt.HasValue, random) : (((object)run.Apocalypse != null) ? PvfApocalypseRewardSelection.Select(rule, run, m.DisconnectedAt.HasValue, random) : PvfLegionRewardSelection.Select(rule, run.Difficulty, rule.UseFixedMemberCountAtStart ? run.Members.Count : run.Capture().Participants.Length, run.SelectedId, success, m.DisconnectedAt.HasValue, (run.Content == "ForestOfAwakeningHard" && run.IsTerminalStage) ? new HashSet<string> { "basic", "account", "phase3" } : ((run.Content == "ForestOfAwakeningNormal" && run.IsTerminalStage) ? new HashSet<string> { "basic", "phase3" } : new HashSet<string> { "basic" }), random))));
			Cn115ContentRewards.Draw[] array = rewards.Resolve(requests, random, (uint)run.RewardStage.Dungeon, rewards.DungeonDifficulty((uint)run.RewardStage.Dungeon));
			if (((specialDungeonUsage.Amount != 0) & success) && run.Content == "ForestOfAwakeningHard" && run.IsTerminalStage)
			{
				SqliteCharacterStore characters = Characters;
				if (characters != null)
				{
					HashSet<int> active = ((IEnumerable<QuestRecord>)characters.ActiveQuests(specialDungeonOwner.Account, specialDungeonOwner.Character)).Select((Func<QuestRecord, int>)((QuestRecord q) => q.Id)).ToHashSet();
					HashSet<uint> completed = characters.CompletedQuests(specialDungeonOwner.Account, specialDungeonOwner.Character).ToHashSet();
					Cn115ContentRewards.Request[] requests2 = (from q in rule.ClearQuestRewards
						where q.Phase == run.Phase && active.Contains(q.Quest) && !completed.Contains((uint)q.Quest)
						select new Cn115ContentRewards.Request(q.Recipe, q.Count, "quest")).ToArray();
					Cn115ContentRewards.Draw[] array2 = array;
					Cn115ContentRewards.Draw[] array3 = rewards.ResolveQuestRewards(requests2, storage.List(specialDungeonOwner.Account, specialDungeonOwner.Character), random);
					int num = 0;
					Cn115ContentRewards.Draw[] array4 = new Cn115ContentRewards.Draw[array2.Length + array3.Length];
					ReadOnlySpan<Cn115ContentRewards.Draw> readOnlySpan = new ReadOnlySpan<Cn115ContentRewards.Draw>(array2);
					readOnlySpan.CopyTo(new Span<Cn115ContentRewards.Draw>(array4).Slice(num, readOnlySpan.Length));
					num += readOnlySpan.Length;
					ReadOnlySpan<Cn115ContentRewards.Draw> readOnlySpan2 = new ReadOnlySpan<Cn115ContentRewards.Draw>(array3);
					readOnlySpan2.CopyTo(new Span<Cn115ContentRewards.Draw>(array4).Slice(num, readOnlySpan2.Length));
					num += readOnlySpan2.Length;
					array = array4;
				}
			}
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
					if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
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
					Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(memberDraw.Owner.Account, memberDraw.Owner.Character), memberDraw.Items);
					if ((object)delivery == null)
					{
						return false;
					}
					Cn115ContentRewards.Prepared direct = delivery.Direct;
					uint num2 = checked((uint)storage.Gold(memberDraw.Owner.Account, memberDraw.Owner.Character));
					if ((ulong)((long)num2 + (long)direct.Gold) > 4294967295uL)
					{
						return false;
					}
					Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"legion-mail:{id}:{legionRun.Attempt}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
					long num3 = now.ToUnixTimeSeconds();
					plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num2, 0u, direct.Gold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), direct.Inventory.NewItems, direct.Inventory.Updates, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(memberDraw.Allowance))
					{
						Mail = ((delivery.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "军团奖励", num3, checked(num3 + 2592000), delivery.Mail))
					});
				}
				SpecialDungeonActivityGrant[] terminalProgress = Array.Empty<SpecialDungeonActivityGrant>();
				if (draw.OperationSucceeded && legionRun.IsTerminalStage && P0AActivities is { } p0a)
				{
                    var participants = draw.Members.Where(m => legionRun.Participated(m.Owner.Character)).ToArray();
                    var purify = participants.Select(memberDraw => p0a.BuildPurifyLegionClearGrant(memberDraw.Owner, id,
                        legionRun.Attempt, legionRun.Content, now.ToUnixTimeSeconds())).OfType<SpecialDungeonActivityGrant>();
                    var miracle = participants.OrderBy(m => m.Owner.Character).GroupBy(m => m.Owner.Account)
                        .Select(group => p0a.BuildMiracleLegionClearGrant(group.First().Owner, id,
                            legionRun.Attempt, legionRun.Content, now)).OfType<SpecialDungeonActivityGrant>();
                    terminalProgress = purify.Concat(miracle).ToArray();
				}
				byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(plans);
				string text2 = $"reward-commit:{legionRun.Phase}:{legionRun.Attempt}";
				return (object)runs.Execute(actor, id, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun next)
				{
					var pass = PassActivities?.Invoke();
					Func<(long Unix, IReadOnlyList<SpecialDungeonActivityGrant> Grants)>? activity = null;
					if (pass != null && BoostUpTerminal(next, draw) is { } terminal)
					{
						var participants = next.Members.Where(m => next.Participated(m.Character))
							.OrderBy(m => m.Character).GroupBy(m => m.Account).Select(g => g.First())
							.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
						string receipt = FormattableString.Invariant($"legion:{terminal.ReceiptTag}:{id}:{next.Phase}:{next.Attempt}");
						string source = FormattableString.Invariant($"{next.RulesHash}:{draw.Stage}:{terminal.Choice}");
						if (participants.Length != 0 && pass.TryGetPass(Cn115PassActivities.BoostUpPass) is { } definition)
						{
							activity = () =>
							{
								DateTimeOffset at = pass.Clock.GetUtcNow();
								return (at.ToUnixTimeSeconds(), pass.BoostUpLegionTerminalGrants(definition, terminal.LegionId, participants, receipt, source, at));
							};
						}
					}
					if (!next.FreezeReward(now, frozen) || !next.RewardCommitted())
					{
						throw new InvalidDataException("Legion reward transition changed");
					}
					return new LegionRunStore.Transition(new byte[1] { 1 }, plans) { ActivityAtCommit = activity, ActivityProgress = terminalProgress, ActivityNowUnix = terminalProgress.Length == 0 ? 0 : now.ToUnixTimeSeconds() };
				}) != null;
			}
		}
		return false;
	}
}
