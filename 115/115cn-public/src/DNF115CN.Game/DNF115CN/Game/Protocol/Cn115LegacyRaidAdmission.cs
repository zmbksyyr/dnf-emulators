using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LegacyRaidAdmission(Cn115RaidDirectory raids, IReadOnlyDictionary<int, PvfRaidCatalog> catalogs, PvfSpecialChannelCatalog channels, LegacyRaidRunStore runs, SqliteInventoryStore storage, ICharacterStore characters, PvfContentStore items)
{
	public TimeSpan GameUtcOffset { get; set; } = TimeSpan.FromHours(8);

	public TimeSpan ResetClock { get; set; }

	public bool FiendWarSinglePlayerEnabled { get; set; }

	public bool SirocoSinglePlayerEnabled { get; set; }

	public bool OzmaSinglePlayerEnabled { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	public Random Random { get; set; } = System.Random.Shared;

	public Func<GameConnectionState, bool>? WaitingRoomAllowed { get; set; }

	public RaidRun Prepare(Cn115RaidDirectory.Snapshot raid, Guid admission, byte voteMode, DateTimeOffset now)
	{
		if (admission == Guid.Empty || raid.RunId != null || !catalogs.TryGetValue(raid.Options.Raid, out PvfRaidCatalog value))
		{
			throw new InvalidDataException("Legacy admission has no unpaid recruitment");
		}
		RaidRules.Mode mode = Cn115RaidRecruitment.LegacyMode(raid.Options);
		if (!value.Variants.Any((RaidRules.Variant v) => v.Mode == mode))
		{
			throw new InvalidDataException("Legacy raid mode is absent");
		}
		ValidateMembers(raid, value, mode);
		Cn115RaidDirectory.Member member = raid.Members.Single((Cn115RaidDirectory.Member m) => m.Character == raid.Leader);
		RaidRun raidRun = new RaidRun(value, mode, raid.Key, new RaidRun.Member(member.Account, member.Character, 0, member.Connection.ConnectionId), Random.Next(2))
		{
			SquadFriendly = SquadFriendly,
			FiendWarSinglePlayer = (FiendWarSinglePlayerEnabled && value.IsFiendWar && mode == RaidRules.Mode.Normal && raid.Members.Length == 1)
		};
		RaidRun raidRun2 = raidRun;
		bool flag = SirocoSinglePlayerEnabled && value.Kind == PvfRaidKind.Siroco;
		if (flag)
		{
			RaidRules.Mode mode2 = mode;
			bool flag2 = (uint)mode2 <= 1u;
			flag = flag2;
		}
		raidRun2.SirocoSinglePlayer = flag && raid.Members.Length == 1;
		raidRun.OzmaSinglePlayer = OzmaSinglePlayerEnabled && value.IsOzma && mode == RaidRules.Mode.Normal && raid.Members.Length == 1;
		raidRun.Recruitment = new RaidRun.RecruitmentState(raid.Key, raid.Server, raid.Channel, raid.Options, admission, voteMode, raid.Members.ToDictionary((Cn115RaidDirectory.Member m) => m.Character, (Cn115RaidDirectory.Member m) => m.Seat));
		RaidRun run = raidRun;
		foreach (Cn115RaidDirectory.Member item in from m in raid.Members
			where m.Character != raid.Leader
			orderby m.Seat
			select m)
		{
			if (!run.Add(raid.Leader, new RaidRun.Member(item.Account, item.Character, 0, item.Connection.ConnectionId)))
			{
				throw new InvalidDataException("Legacy raid cannot acquire the full roster");
			}
		}
		foreach (Cn115RaidDirectory.Member item2 in raid.Members.OrderBy((Cn115RaidDirectory.Member m) => m.Seat))
		{
			byte assignedParty = item2.Party;
			if (!value.IsPrey && value.IsFiendWar && assignedParty == 0)
			{
				if (run.IsSolo)
				{
					assignedParty = 1;
				}
				else
				{
					assignedParty = (from p in Enumerable.Range(1, run.Rules.MaximumParties)
						select (byte)p).FirstOrDefault((byte p) => run.Members.All((RaidRun.Member member3) => member3.Party != p));
					if (assignedParty == 0)
					{
						assignedParty = (from p in Enumerable.Range(1, run.Rules.MaximumParties)
							select (byte)p).FirstOrDefault((byte p) => run.Members.Count((RaidRun.Member member3) => member3.Party == p) < 4);
					}
				}
			}
			if (!(value.IsPrey ? run.AssignPrey(raid.Leader, item2.Character, item2.PreySlot) : run.Assign(raid.Leader, item2.Character, assignedParty)))
			{
				throw new InvalidDataException("Legacy formation differs from current PVF");
			}
		}
		if (value.IsFiendWar)
		{
			Cn115RaidDirectory.Member[] members = raid.Members;
			foreach (Cn115RaidDirectory.Member member2 in members)
			{
				CharacterRecord characterRecord = characters.Find(member2.Account, member2.Character);
				GameConnectionState connection = member2.Connection;
				run.RememberFiendWarBase(member2.Character, checked(new RaidTownPosition((int)(connection.QuestTownId ?? characterRecord.TownId), (int)((!connection.QuestTownId.HasValue) ? characterRecord.AreaId : connection.QuestTownArea), (!connection.QuestTownId.HasValue) ? characterRecord.X : connection.QuestTownX, (!connection.QuestTownId.HasValue) ? characterRecord.Y : connection.QuestTownY)));
			}
		}
		if (!run.Prepare(raid.Leader, now))
		{
			throw new InvalidDataException("Legacy raid cannot prepare this formation");
		}
		return run;
	}

	private void ValidateMembers(Cn115RaidDirectory.Snapshot raid, PvfRaidCatalog rules, RaidRules.Mode mode)
	{
		int[] array = rules.Integers((rules.IsFiendWar && mode == RaidRules.Mode.Guide) ? "single waiting room" : "waiting room");
		if (array.Length != 2)
		{
			throw new InvalidDataException("Missing legacy waiting room");
		}
		Cn115RaidDirectory.Member[] members = raid.Members;
		int num = 0;
		while (num < members.Length)
		{
			Cn115RaidDirectory.Member member = members[num];
			CharacterRecord characterRecord = characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing legacy raid character");
			GameConnectionState connection = member.Connection;
			if (member.Current && connection != null)
			{
				byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && raids.SameEntry(raid.Server, raid.Channel, connection.Cn115ServerNo, connection.Cn115ChannelNo) && connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent) && (connection.QuestTownId ?? characterRecord.TownId) == array[0] && ((!connection.QuestTownId.HasValue) ? characterRecord.AreaId : connection.QuestTownArea) == array[1])
				{
					Func<GameConnectionState, bool>? waitingRoomAllowed = WaitingRoomAllowed;
					if (waitingRoomAllowed == null || waitingRoomAllowed(connection))
					{
						num++;
						continue;
					}
				}
			}
			throw new InvalidDataException("Legacy raid member is no longer in the authored waiting room");
		}
	}

	public RaidRun Commit(GameConnectionState leader, Cn115RaidDirectory.Snapshot approved, RaidRun preparing, DateTimeOffset now)
	{
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(leader) ?? throw new InvalidDataException("Missing legacy recruitment");
		if (leader.Session.SelectedCharacterId == approved.Leader && snapshot.Key == approved.Key)
		{
			RaidRun.RecruitmentState recruitment = preparing.Recruitment;
			if ((object)recruitment != null && recruitment.Key == approved.Key)
			{
				SpecialDungeonOwner actor = new SpecialDungeonOwner(leader.Session.AccountId.Value, approved.Leader);
				RaidRun raidRun = runs.Find(actor, preparing.Id.ToString("N"), now);
				if (raidRun != null)
				{
					if (raidRun.State == RaidRun.Status.Closed || raidRun.Recruitment?.Admission != recruitment.Admission)
					{
						throw new InvalidDataException("Legacy admission replay changed");
					}
					raids.BindRun(leader, raidRun.Id.ToString("N"));
					return raidRun;
				}
				if (snapshot.RunId != null || snapshot.Revision != approved.Revision || snapshot.Leader != approved.Leader || !Cn115RaidAdmission.Electorate(snapshot).ToHashSet().SetEquals(Cn115RaidAdmission.Electorate(approved)))
				{
					throw new InvalidDataException("Legacy roster changed during countdown");
				}
				ValidateMembers(snapshot, preparing.Pvf, preparing.Rules.Mode);
				SpecialDungeonEconomy[] admission = snapshot.Members.Select((Cn115RaidDirectory.Member member) =>
				{
					CharacterRecord character = characters.Find(member.Account, member.Character);
					IReadOnlyList<InventoryItemRecord> readOnlyList = storage.ListWithAccountCommonItems(member.Account, member.Character);
					Cn115RaidEntryCosts.Availability availability = Cn115RaidEntryCosts.Assess(preparing.Rules.EntryCosts, readOnlyList, (uint id) => items.FindStackable(id), now, runs.Access.FreeEntryMaterials);
					if (!availability.CanPay)
					{
						throw new InvalidDataException("Legacy raid member lacks an authored entry ticket");
					}
					PvfModernRaidCatalog.EntryCost selected = availability.Selected;
					Dictionary<uint, uint> costs = (((object)selected != null) ? new Dictionary<uint, uint> { [selected.Item] = selected.Count } : new Dictionary<uint, uint>());
					Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(storage, character, items, readOnlyList, costs, neverExpire: false, now);
					return new SpecialDungeonEconomy(new SpecialDungeonOwner(member.Account, member.Character), plan.GoldBefore, plan.GoldCost, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
				}).ToArray();
				string week = channels.Week(now, GameUtcOffset, ResetClock, preparing.Pvf.CommonRewards.ResetDays[preparing.RaidType]);
				string day = (now.ToOffset(GameUtcOffset).DateTime - ResetClock).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				byte[] identity = JsonSerializer.SerializeToUtf8Bytes(new
				{
					Admission = recruitment.Admission,
					Revision = approved.Revision,
					Members = Cn115RaidAdmission.Electorate(approved)
				});
				if ((object)runs.Start(actor, preparing, week, day, "admission:" + recruitment.Admission.ToString("N"), identity, new byte[1] { 1 }, admission, now) == null)
				{
					throw new InvalidDataException("Legacy admission inventory or allowance changed");
				}
				raids.BindRun(leader, preparing.Id.ToString("N"));
				return runs.Find(actor, preparing.Id.ToString("N"), now);
			}
		}
		throw new InvalidDataException("Legacy start does not own its approved roster");
	}
}
