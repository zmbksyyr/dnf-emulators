using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RaidAdmission(Cn115RaidDirectory raids, PvfModernRaidCatalog catalog, PvfSpecialChannelCatalog channels, ModernRaidRunStore runs, SqliteInventoryStore storage, ICharacterStore characters, Cn115Inventory inventory, PvfContentStore items)
{
	public TimeSpan GameUtcOffset { get; set; } = TimeSpan.FromHours(8);

	public TimeSpan ResetClock { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	internal string WeeklyPeriod(int raid, DateTimeOffset now) =>
        channels.Week(now, GameUtcOffset, ResetClock, catalog[raid].ResetDay);

    public static RaidStartVote.Member[] Electorate(Cn115RaidDirectory.Snapshot raid)
	{
		return (from m in raid.Members
			where m.Current
			select new RaidStartVote.Member(m.Account, m.Character, m.Connection.ConnectionId, m.Party)).ToArray();
	}

	public ModernRaidRun Validate(Cn115RaidDirectory.Snapshot raid, RaidStartVote vote, DateTimeOffset now)
	{
		vote.Reconcile(raid.Revision, raid.Leader, Electorate(raid), now);
		bool flag = raid.RunId != null;
		if (!flag)
		{
			RaidStartVote.VoteState state = vote.State;
			bool flag2 = (uint)state <= 1u;
			flag = !flag2;
		}
		if (flag || !vote.Matches(raid.Revision, raid.Leader, Electorate(raid)))
		{
			throw new InvalidDataException("Raid consent no longer owns the current roster");
		}
		PvfModernRaidCatalog.Entry entry = catalog[raid.Options.Raid];
		bool flag3 = raid.Options.NativeOptions[1] != 0
			|| ((entry.Id == 14 || entry.Id == PvfMichaelaCatalog.RaidId) && raid.Options.NativeOptions.Length >= 5 && (raid.Options.NativeOptions[4] == 1 || raid.Options.NativeOptions[4] == 4));
		bool dedicatedSolo = entry.Nabel == null && (entry.Id == 14 || entry.Id == PvfMichaelaCatalog.RaidId) && raid.Options.NativeOptions.Length == 6
			&& (raid.Options.NativeOptions.AsSpan().SequenceEqual(new byte[6] { 1, 0, 0, 7, 2, 0 }) || raid.Options.NativeOptions[4] == 2);
		bool dedicatedMatch = entry.Nabel == null && (entry.Id == 14 || entry.Id == PvfMichaelaCatalog.RaidId) && raid.Options.NativeOptions.Length == 6
			&& raid.Options.NativeOptions[4] == 3;
		bool dedicatedHeroes = entry.Nabel == null && (entry.Id == 14 || entry.Id == PvfMichaelaCatalog.RaidId) && raid.Options.NativeOptions.Length == 6
			&& raid.Options.NativeOptions[4] == 4;
		string text;
		if (entry.Nabel != null)
		{
			text = PvfNabelCatalog.ModeFromOptions(raid.Options.NativeOptions);
		}
		else if (dedicatedSolo)
		{
			text = entry.ModePhases.ContainsKey("single") ? "single" : "normal";
		}
		else if (dedicatedMatch)
		{
			text = entry.ModePhases.ContainsKey("match") ? "match" : "normal";
		}
		else if (dedicatedHeroes)
		{
			text = entry.HasHardVariant ? "hard" : "normal";
		}
		else
		{
			text = (flag3 ? "hard" : "normal");
		}
		if (text == "single" && raid.Members.Length != 1)
		{
			throw new InvalidDataException("Artificial God single mode admits exactly one character");
		}
		Cn115RaidDirectory.Member[] members = raid.Members;
		foreach (Cn115RaidDirectory.Member member in members)
		{
			CharacterRecord characterRecord = characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing raid character");
			GameConnectionState gameConnectionState = member.Connection ?? throw new InvalidDataException("Raid member has not reconnected");
			PvfInaeCatalog inae = entry.Inae;
			if (inae != null && (!inae.MinimumLevel.HasValue || !inae.MinimumFame.HasValue || characterRecord.Level < inae.MinimumLevel || inventory.Fame(characterRecord) < inae.MinimumFame))
			{
				throw new InvalidDataException($"队员未满足入场条件：等级 {characterRecord.Level}/{inae.MinimumLevel}，名望 {inventory.Fame(characterRecord)}/{inae.MinimumFame}。");
			}
			if (!member.Current || !raids.SameEntry(raid.Server, raid.Channel, gameConnectionState.Cn115ServerNo, gameConnectionState.Cn115ChannelNo) || gameConnectionState.QuestAdventure != null || gameConnectionState.QuestDungeonMenu || (gameConnectionState.SceneEntrySent && !gameConnectionState.TutorialReturnSent) || (entry.WaitingRoom.Length >= 2 && ((gameConnectionState.QuestTownId ?? characterRecord.TownId) != entry.WaitingRoom[0] || ((!gameConnectionState.QuestTownId.HasValue) ? characterRecord.AreaId : gameConnectionState.QuestTownArea) != entry.WaitingRoom[1])))
			{
				throw new InvalidDataException("Raid members must occupy the authored waiting room");
			}
			if (!flag3)
			{
				continue;
			}
			int? hardLimitFame = entry.HardLimitFame;
			if (hardLimitFame.HasValue)
			{
				int valueOrDefault = hardLimitFame.GetValueOrDefault();
				if (inventory.Fame(characterRecord) < valueOrDefault)
				{
					throw new InvalidDataException("Raid member does not meet the authored hard-mode fame");
				}
			}
		}
		return new ModernRaidRun(entry, text, raid.Leader, Formation(entry, text, raid.Members.Select((Cn115RaidDirectory.Member m) => new ModernRaidRun.Member(m.Account, m.Character, m.Connection.ConnectionId)
		{
			Party = m.Party,
			Seat = m.Seat
		}).ToArray()), now, SquadFriendly)
		{
			Recruitment = new ModernRaidRun.RecruitmentState(raid.Key, raid.Server, raid.Channel, raid.Options, vote.Id, vote.Mode)
		};
	}

	private static ModernRaidRun.Member[] Formation(PvfModernRaidCatalog.Entry rule, string difficulty, ModernRaidRun.Member[] roster)
	{
		if ((rule.Family == PvfRaidDirectoryCatalog.Family.Bakal || rule.Family == PvfRaidDirectoryCatalog.Family.Delezie || rule.Id == 11) && roster != null && roster.Length == 1)
		{
			ModernRaidRun.Member member = roster[0];
			if ((object)member != null && member.Party == 0)
			{
				return new ModernRaidRun.Member[1] { member with
				{
					Party = 1
				} };
			}
		}
		if (roster.All((ModernRaidRun.Member m) => m.Party > 0))
		{
			return roster;
		}
		int count = ((!(difficulty == "hard")) ? rule.RaidPartyMax : (rule.HardRaidPartyMax ?? rule.RaidPartyMax));
		if (count <= 0) count = 1;
		ModernRaidRun.Member[] result = roster.ToArray();
		for (int num = 0; num < result.Length; num++)
		{
			if (result[num].Party > 0)
			{
				continue;
			}
			byte b = (from p in Enumerable.Range(1, count)
				select (byte)p).FirstOrDefault((byte p) => result.Count((ModernRaidRun.Member m) => m.Party == p) < rule.PartyMemberMax);
			if (b == 0)
			{
				throw new InvalidDataException("Raid formation has no party with room");
			}
			result[num] = result[num] with
			{
				Party = b
			};
		}
		return result;
	}

	public ModernRaidRun Commit(GameConnectionState leader, RaidStartVote vote, DateTimeOffset now)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(leader) ?? throw new InvalidDataException("Missing raid recruitment");
		if (leader.Session.SelectedCharacterId != snapshot.Leader || vote.State != RaidStartVote.VoteState.Approved)
		{
			throw new InvalidDataException("Raid start requires the approved leader");
		}
		SpecialDungeonOwner actor = new SpecialDungeonOwner(leader.Session.AccountId.Value, snapshot.Leader);
		ModernRaidRun modernRaidRun = runs.FindAdmissionReplay(actor, snapshot.RunId, vote.Id, now);
		if (modernRaidRun != null)
		{
			ModernRaidRun.RecruitmentState recruitment = modernRaidRun.Recruitment;
			if ((object)recruitment == null || recruitment.Key != snapshot.Key || recruitment.Vote != vote.Id || modernRaidRun.Leader != snapshot.Leader || modernRaidRun.Closed)
			{
				throw new InvalidDataException("Another special run owns this character");
			}
			raids.BindRun(leader, modernRaidRun.Id.ToString("N"));
			return modernRaidRun;
		}
		ModernRaidRun run = Validate(snapshot, vote, now);
		PvfModernRaidCatalog.Entry rule = catalog[run.RaidId];
		SpecialDungeonEconomy[] admission = snapshot.Members.Select((Cn115RaidDirectory.Member member) =>
		{
			CharacterRecord character = characters.Find(member.Account, member.Character);
			IReadOnlyList<InventoryItemRecord> readOnlyList = storage.ListWithAccountCommonItems(member.Account, member.Character);
			Cn115RaidEntryCosts.Availability availability = Cn115RaidEntryCosts.Assess(rule.CostsFor(run.Difficulty == "hard"), readOnlyList, (uint id) => items.FindStackable(id), now, runs.Access.FreeEntryMaterials);
			if (!availability.CanPay)
			{
				throw new InvalidDataException("Raid member lacks an authored entry ticket");
			}
			PvfModernRaidCatalog.EntryCost selected = availability.Selected;
			Dictionary<uint, uint> costs = (((object)selected != null) ? new Dictionary<uint, uint> { [selected.Item] = selected.Count } : new Dictionary<uint, uint>());
			Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(storage, character, items, readOnlyList, costs, neverExpire: false, now);
			return new SpecialDungeonEconomy(new SpecialDungeonOwner(member.Account, member.Character), plan.GoldBefore, plan.GoldCost, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
		}).ToArray();
		string entryPeriod = channels.Week(now, GameUtcOffset, ResetClock, rule.ResetDay);
		byte[] identity = JsonSerializer.SerializeToUtf8Bytes(new { vote.Id, vote.Revision, vote.Members, vote.Mode });
		if ((object)runs.Start(actor, run, entryPeriod, "admission:" + vote.Id.ToString("N"), identity, RaidVoteCn115.StartResponse(), admission, now) == null)
		{
			throw new InvalidDataException("Raid admission inventory or weekly allowance changed");
		}
		raids.BindRun(leader, run.Id.ToString("N"));
		return run;
	}
}
