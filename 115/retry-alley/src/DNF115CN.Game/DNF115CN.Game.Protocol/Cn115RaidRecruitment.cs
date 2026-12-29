using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RaidRecruitment(Cn115RaidDirectory raids, Cn115PartyDirectory parties, PvfModernRaidCatalog catalog, ICharacterStore characters, Cn115RaidProjection projection, IProtocolLog log, SqliteInventoryStore? storage = null)
{
	private sealed record ApplicationActor(GameConnectionState Connection, long Account, long Character, byte Server, byte Channel);

	private sealed record Application(ApplicationActor Applicant, ApplicationActor Leader, uint Raid, byte[] Profile, DateTimeOffset Expires);

	private sealed record ApplicationReceipt(ApplicationActor Applicant, byte[] Identity, uint[] Raids);

	private sealed record DecisionReceipt(Application Application, byte[] Identity, bool Joined);

	private sealed record LeaveReceipt(byte[] Identity, uint Key);

	private sealed record RosterAck(GameConnectionState Connection, long Account, long Character, uint Raid, ushort Opcode, ushort Sequence, byte[] Body, long? AdmittedCharacter);

	private readonly Dictionary<(uint Raid, long Character), Application> applications = new Dictionary<(uint, long), Application>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), ApplicationReceipt> applicationReceipts = new Dictionary<(long, long, ushort), ApplicationReceipt>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), DecisionReceipt> decisionReceipts = new Dictionary<(long, long, ushort), DecisionReceipt>();

	private readonly HashSet<(GameConnectionState Leader, GameConnectionState Applicant)> usedApplications = new HashSet<(GameConnectionState, GameConnectionState)>();

	private readonly HashSet<Application> removals = new HashSet<Application>();

	private readonly Dictionary<(long Connection, long Character, ushort Sequence), LeaveReceipt> leaves = new Dictionary<(long, long, ushort), LeaveReceipt>();

	private readonly Dictionary<(uint Raid, long Connection), byte[]> published = new Dictionary<(uint, long), byte[]>();

	private readonly Dictionary<(long Connection, ushort Opcode, ushort Sequence), RosterAck> pendingRosterAcks = new Dictionary<(long, ushort, ushort), RosterAck>();

	public Cn115GmDropRules? GmDrops { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public Cn115LegacyRaidPreparation? Legacy { get; set; }

	public Cn115RaidPreparation? Modern { get; set; }

	public Cn115RaidModuleRegistry Modules { get; init; } = Cn115RaidModuleRegistry.Empty;

	public PvfContentStore? EntryItems { get; init; }

	public IReadOnlyDictionary<int, PvfRaidCatalog> LegacyRaids { get; init; } = new Dictionary<int, PvfRaidCatalog>();

	private static ApplicationActor Actor(GameConnectionState c)
	{
		return new ApplicationActor(c, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, c.Cn115ServerNo, c.Cn115ChannelNo);
	}

	private static bool Current(ApplicationActor actor)
	{
		if (actor.Connection.Session.State == SessionState.CharacterSelected && actor.Connection.Session.AccountId == actor.Account && actor.Connection.Session.SelectedCharacterId == actor.Character && actor.Connection.Cn115ServerNo == actor.Server && actor.Connection.Cn115ChannelNo == actor.Channel && !actor.Connection.Disconnected.IsCancellationRequested)
		{
			byte[] cn115KeyMaterial = actor.Connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null)
			{
				return cn115KeyMaterial.Length == 334;
			}
			return false;
		}
		return false;
	}

	private static bool InTown(ApplicationActor a)
	{
		if (a.Connection.QuestAdventure == null && !a.Connection.QuestDungeonMenu)
		{
			if (a.Connection.SceneEntrySent)
			{
				return a.Connection.TutorialReturnSent;
			}
			return true;
		}
		return false;
	}

	private bool AvailableApplicant(ApplicationActor a)
	{
		if (Current(a) && InTown(a) && !parties.Contains(a.Account, a.Character))
		{
			return !raids.Contains(a.Account, a.Character);
		}
		return false;
	}

	private bool CurrentLeader(Application application)
	{
		if (Current(application.Leader) && InTown(application.Leader))
		{
			Cn115RaidDirectory.Snapshot snapshot = raids.Find(application.Leader.Connection);
			if ((object)snapshot != null && snapshot.RunId == null && snapshot.Key == application.Raid)
			{
				return snapshot.Leader == application.Leader.Character;
			}
		}
		return false;
	}

	private async Task HandleApplicationAsync(GameConnectionState c, ushort opcode, byte[] identity, ushort sequence, CancellationToken ct)
	{
		ApplicationActor actor = Actor(c);
		(long, long, ushort) key = (c.ConnectionId, actor.Character, sequence);
		if (opcode == 814)
		{
			if (storage == null || !AvailableApplicant(actor))
			{
				throw new InvalidDataException("Raid applicant is unavailable");
			}
			RaidApplicationCn115.Request request = RaidApplicationCn115.ParseApply(identity);
			if (applicationReceipts.TryGetValue(key, out ApplicationReceipt value))
			{
				if (value.Applicant != actor || !((ReadOnlySpan<byte>)identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Identity))
				{
					throw new InvalidDataException("Raid application replay differs");
				}
				Application[] array = value.Raids.Select((uint item) => applications.GetValueOrDefault((item, actor.Character)) ?? throw new InvalidDataException("Raid application has ended")).ToArray();
				Application[] array2 = array;
				foreach (Application application in array2)
				{
					if (!CurrentLeader(application) || application.Expires <= Clock.GetUtcNow())
					{
						throw new InvalidDataException("Raid application expired");
					}
				}
				Application[] array3 = array;
				foreach (Application application2 in array3)
				{
					await Send(application2.Leader.Connection, 0, 745, application2.Profile, ct);
				}
			}
			else
			{
				byte[] profile = RaidApplicationCn115.EncodeNotice(projection.Applicant(c, storage));
				DateTimeOffset expires = Clock.GetUtcNow() + projection.ApplicationLifetime;
				Application[] array4 = request.Targets.Select(delegate(RaidApplicationCn115.Target target)
				{
					if (target.Server != actor.Server || target.Channel != actor.Channel)
					{
						throw new InvalidDataException("Cross-channel raid migration is not registered");
					}
					uint num3 = RaidRosterCn115.MakeKey(target.Key, target.Server, target.Channel);
					Cn115RaidDirectory.Snapshot group = raids.Inspect(c, num3);
					if ((object)group == null || group.RunId != null || group.Members.Length >= group.Limits.Members)
					{
						throw new InvalidDataException("Raid is no longer recruiting");
					}
					ApplicationActor applicationActor = Actor(group.Members.Single((Cn115RaidDirectory.Member m) => m.Character == group.Leader).Connection ?? throw new InvalidDataException("Raid leader is offline"));
					Application application7 = new Application(actor, applicationActor, num3, profile, expires);
					if (!CurrentLeader(application7) || applicationActor.Account == actor.Account)
					{
						throw new InvalidDataException("Raid leader unavailable");
					}
					if (applications.TryGetValue((num3, actor.Character), out Application value3))
					{
						if (value3.Applicant != actor || value3.Leader != applicationActor || value3.Expires <= Clock.GetUtcNow())
						{
							throw new InvalidDataException("Previous application no longer owns this relationship");
						}
						return value3;
					}
					if (usedApplications.Contains((applicationActor.Connection, c)))
					{
						throw new InvalidDataException("Application relationship retired on these transports");
					}
					return application7;
				}).ToArray();
				Application[] array2 = array4;
				foreach (Application application3 in array2)
				{
					applications[(application3.Raid, actor.Character)] = application3;
					usedApplications.Add((application3.Leader.Connection, c));
				}
				applicationReceipts[key] = new ApplicationReceipt(actor, identity.ToArray(), array4.Select((Application a) => a.Raid).ToArray());
				Application[] array3 = array4;
				foreach (Application application4 in array3)
				{
					await Send(application4.Leader.Connection, 0, 745, application4.Profile, ct);
				}
			}
			await Send(c, 1, opcode, RaidApplicationCn115.ApplyResponse(), ct);
		}
		else
		{
			if (identity.Length < 3 || identity[2] != 10)
			{
				return;
			}
			RaidApplicationCn115.Reply reply = RaidApplicationCn115.ParseAnswer(identity);
			if (reply.Decision > 1)
			{
				throw new InvalidDataException("Unmapped raid application decision");
			}
			if (decisionReceipts.TryGetValue(key, out DecisionReceipt value2))
			{
				if (value2.Application.Leader != actor || !((ReadOnlySpan<byte>)value2.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)identity))
				{
					throw new InvalidDataException("Raid consent replay differs");
				}
				if (value2.Joined)
				{
					Cn115RaidDirectory.Snapshot snapshot = raids.Find(value2.Application.Applicant.Connection);
					if (snapshot?.Key != value2.Application.Raid || !Current(value2.Application.Applicant) || !CurrentLeader(value2.Application))
					{
						throw new InvalidDataException("Raid consent belongs to a departed roster");
					}
					RetainRosterAck(c, snapshot.Key, opcode, sequence, RaidApplicationCn115.AnswerResponse(reply.Actor), value2.Application.Applicant.Character);
					if (await PublishAsync(snapshot, force: true, ct))
					{
						await CompleteRosterAckAsync(c, opcode, sequence, ct);
					}
				}
				else
				{
					await Send(c, 1, opcode, RaidApplicationCn115.AnswerResponse(reply.Actor), ct);
				}
				return;
			}
			Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(c) ?? throw new InvalidDataException("Raid leader required");
			if (!applications.TryGetValue((snapshot2.Key, reply.Actor), out Application application5) || application5.Leader != actor || !CurrentLeader(application5) || !AvailableApplicant(application5.Applicant) || application5.Expires <= Clock.GetUtcNow())
			{
				throw new InvalidDataException("Missing current owned raid application");
			}
			Cn115RaidDirectory.Snapshot admitted = null;
			if (reply.Decision == 0)
			{
				RaidRosterCn115.EncodeMember(projection.Member(application5.Applicant.Account, application5.Applicant.Character, 0));
				raids.Invite(c, application5.Applicant.Account, application5.Applicant.Character, application5.Expires);
				admitted = raids.Accept(application5.Applicant.Connection, application5.Raid, Clock.GetUtcNow());
			}
			decisionReceipts[key] = new DecisionReceipt(application5, identity.ToArray(), (object)admitted != null);
			Application[] array2 = applications.Values.Where((Application a) => ((object)admitted == null) ? (a == application5) : (a.Applicant == application5.Applicant)).ToArray();
			foreach (Application application6 in array2)
			{
				Retire(application6);
			}
			if ((object)admitted != null)
			{
				RetainRosterAck(c, admitted.Key, opcode, sequence, RaidApplicationCn115.AnswerResponse(reply.Actor), application5.Applicant.Character);
				if (!(await PublishAsync(admitted, force: true, ct)))
				{
					return;
				}
			}
			await FlushApplicationRemovalsAsync(ct);
			if ((object)admitted != null)
			{
				await CompleteRosterAckAsync(c, opcode, sequence, ct);
			}
			else
			{
				await Send(c, 1, opcode, RaidApplicationCn115.AnswerResponse(reply.Actor), ct);
			}
		}
	}

	private void Retire(Application application)
	{
		applications.Remove((application.Raid, application.Applicant.Character));
		removals.Add(application);
	}

	private async Task ReconcileApplicationsAsync(CancellationToken ct)
	{
		Application[] array = applications.Values.ToArray();
		foreach (Application application in array)
		{
			if (!AvailableApplicant(application.Applicant) || !CurrentLeader(application) || application.Expires <= Clock.GetUtcNow())
			{
				Retire(application);
			}
		}
		await FlushApplicationRemovalsAsync(ct);
		(long, long, ushort)[] array2 = (from x in applicationReceipts
			where !Current(x.Value.Applicant)
			select x.Key).ToArray();
		foreach ((long, long, ushort) key in array2)
		{
			applicationReceipts.Remove(key);
		}
		array2 = (from x in decisionReceipts
			where !Current(x.Value.Application.Leader)
			select x.Key).ToArray();
		foreach ((long, long, ushort) key2 in array2)
		{
			decisionReceipts.Remove(key2);
		}
		usedApplications.RemoveWhere(((GameConnectionState Leader, GameConnectionState Applicant) pair) => pair.Leader.Disconnected.IsCancellationRequested || pair.Applicant.Disconnected.IsCancellationRequested);
	}

	private async Task FlushApplicationRemovalsAsync(CancellationToken ct)
	{
		Application[] array = removals.ToArray();
		foreach (Application application in array)
		{
			if (Current(application.Leader))
			{
				byte[] array2 = application.Profile.ToArray();
				array2[58] = 1;
				try
				{
					await Send(application.Leader.Connection, 0, 745, array2, ct);
				}
				catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Warn, "RAID", "Applicant removal retained for retry", application.Leader.Connection.ConnectionId);
					continue;
				}
			}
			removals.Remove(application);
		}
	}

	public static RaidRules.Mode LegacyMode(RaidCommandCn115.CreateRequest request)
	{
		if (request.NativeOptions[0] == 0)
		{
			if (request.NativeOptions[1] == 0)
			{
				return RaidRules.Mode.Normal;
			}
			return RaidRules.Mode.Hard;
		}
		if (request.NativeOptions[2] != 3)
		{
			return RaidRules.Mode.Guide;
		}
		return RaidRules.Mode.Squad;
	}

	private RaidRules.Variant LegacyVariant(RaidCommandCn115.CreateRequest request)
	{
		return LegacyRaids[request.Raid].Variants.SingleOrDefault((RaidRules.Variant v) => v.Mode == LegacyMode(request)) ?? throw new InvalidDataException("Raid mode is absent from current PVF");
	}

	private Cn115RaidDirectory.Limits Limits(RaidCommandCn115.CreateRequest request)
	{
		ICn115RaidModule cn115RaidModule = Modules.Find(request.Raid);
		if (cn115RaidModule != null)
		{
			return cn115RaidModule.Limits(request);
		}
		if (LegacyRaids.TryGetValue(request.Raid, out PvfRaidCatalog value))
		{
			RaidRules.Variant variant = LegacyVariant(request);
			RaidRules.Mode mode = variant.Mode;
			bool flag = (uint)(mode - 2) <= 1u;
			bool flag2 = flag;
			return new Cn115RaidDirectory.Limits(flag2 ? 1 : value.Integer("raid member max"), flag2 ? 1 : variant.MaximumParties, flag2 ? 1 : 4)
			{
				Prey = value.IsPrey
			};
		}
		if (!catalog.Entries.TryGetValue(request.Raid, out PvfModernRaidCatalog.Entry value2))
		{
			throw new InvalidDataException("Unregistered raid");
		}
		if (value2.Nabel != null && PvfNabelCatalog.ModeFromOptions(request.NativeOptions) == "single")
		{
			return new Cn115RaidDirectory.Limits(1, 1, 1);
		}
		return new Cn115RaidDirectory.Limits(value2.RaidMemberMax, Math.Max(value2.RaidPartyMax, value2.HardRaidPartyMax.GetValueOrDefault()), value2.PartyMemberMax);
	}

	public async Task HandleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		if ((object)characters.Find(account, character) == null)
		{
			return;
		}
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length <= 13)
		{
			return;
		}
		checked
		{
			try
			{
				bool flag = opcode == 657 && Modern != null;
				if (flag)
				{
					flag = await Modern.HandleNabelLeaveAsync(c, frame, ct);
				}
				if (flag)
				{
					return;
				}
				flag = opcode == 657 && Modern != null;
				if (flag)
				{
					flag = await Modern.HandleLeaveAsync(c, frame, ct);
				}
				if (flag)
				{
					return;
				}
				flag = opcode == 657 && Legacy != null;
				if (flag)
				{
					flag = await Legacy.HandleLeaveAsync(c, frame, ct, 657);
				}
				if (flag)
				{
					return;
				}
				if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
				{
					throw new InvalidDataException("Raid recruitment requires town");
				}
				byte[] identity = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
				ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				ushort num = opcode;
				if ((num == 11 || num == 814) ? true : false)
				{
					await HandleApplicationAsync(c, opcode, identity, sequence, ct);
					return;
				}
				switch (opcode)
				{
				case 650:
				{
					if (RaidCommandCn115.ParseQuery(identity) > 1)
					{
						break;
					}
					Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(c);
					List<RaidEntryCostCn115.Member> list = new List<RaidEntryCostCn115.Member>();
					if ((object)snapshot2 != null)
					{
						ICn115RaidModule cn115RaidModule = Modules.Find(snapshot2.Options.Raid);
						IReadOnlyList<PvfModernRaidCatalog.EntryCost> readOnlyList;
						if (cn115RaidModule == null)
						{
							if (!LegacyRaids.ContainsKey(snapshot2.Options.Raid))
							{
								readOnlyList = catalog[snapshot2.Options.Raid].CostsFor(snapshot2.Options.NativeOptions[1] != 0);
							}
							else
							{
								IReadOnlyList<PvfModernRaidCatalog.EntryCost> entryCosts = LegacyVariant(snapshot2.Options).EntryCosts;
								readOnlyList = entryCosts;
							}
						}
						else
						{
							readOnlyList = cn115RaidModule.EntryCosts(snapshot2.Options);
						}
						IReadOnlyList<PvfModernRaidCatalog.EntryCost> alternatives = readOnlyList;
						Cn115RaidDirectory.Member[] members = snapshot2.Members;
						foreach (Cn115RaidDirectory.Member member in members)
						{
							CharacterRecord characterRecord = characters.Find(member.Account, member.Character) ?? throw new InvalidDataException("Missing raid member");
							Cn115RaidEntryCosts.Availability availability = Cn115RaidEntryCosts.Assess(alternatives, storage?.ListWithAccountCommonItems(characterRecord.AccountId, characterRecord.Id) ?? throw new InvalidDataException("Raid inventory store unavailable"), (uint id) => EntryItems?.FindStackable(id), Clock.GetUtcNow(), GmDrops?.Access.FreeEntryMaterials ?? false);
							list.Add(new RaidEntryCostCn115.Member((ushort)member.Character, availability.CanPay, availability.CarriedCount));
						}
					}
					await Send(c, 0, 585, RaidEntryCostCn115.Encode(list), ct);
					break;
				}
				case 825:
					if (identity.Length != 8 || identity[0] != 1)
					{
						RaidCommandCn115.SearchRequest request = RaidCommandCn115.ParseSearch(identity);
						Cn115RaidDirectory.Snapshot[] array = (from r in raids.Recruitments(c.Cn115ServerNo, c.Cn115ChannelNo)
							where request.Text.Length == 0 || ((ReadOnlySpan<byte>)r.Options.Title.AsSpan()).IndexOf((ReadOnlySpan<byte>)request.Text) >= 0
							select r).ToArray();
						uint num2 = Math.Min(request.Offset, (uint)array.Length);
						RaidRosterCn115.Listing[] page = array.Skip((int)num2).Take(30).Select(projection.Listing)
							.ToArray();
						await Send(c, 0, 743, RaidRosterCn115.EncodeSearch((uint)array.Length, num2, page), ct);
					}
					break;
				case 1353:
				{
					RaidCommandCn115.InspectRequest inspectRequest = RaidCommandCn115.ParseInspect(identity);
					Cn115RaidDirectory.Snapshot raid = raids.Inspect(c, inspectRequest.Key) ?? throw new InvalidDataException("Raid inspection target is unavailable on this channel");
					await Send(c, 1, opcode, RaidRosterCn115.EncodeInspection(inspectRequest.Mode, projection.Record(raid)), ct);
					break;
				}
				case 656:
				{
					RaidCommandCn115.CreateRequest request2 = RaidCommandCn115.ParseCreate(identity);
					log.Write(ProtocolLogLevel.Info, "RAID", $"创建攻坚队 raid={request2.Raid} 频道={c.Cn115ServerNo}:{c.Cn115ChannelNo} 选项={Convert.ToHexString(request2.NativeOptions)}", c.ConnectionId);
					if (parties.Contains(account, character))
					{
						throw new InvalidDataException("Another group owns this member");
					}
					// [SERVER_POLICY] Only the configured local 121 lobby (43/80) is enabled for Judgment.
					if (request2.Raid == 15 && PvfMichaelaJudgment.Select(request2.NativeOptions) == PvfMichaelaJudgment.Mode &&
						(c.Cn115ServerNo != 43 || c.Cn115ChannelNo != 80))
						throw new InvalidDataException("Judgment requires the configured Michaela channel");
					Cn115RaidDirectory.Limits limits = Limits(request2);
					RaidRosterCn115.EncodeMember(projection.Member(account, character, 0));
					raids.ValidateCreate(c, request2, limits, sequence, identity);
					if (Legacy != null)
					{
						await Legacy.ReleasePreviousChannelAsync(c, sequence, identity, ct);
					}
					if (Modern != null)
					{
						await Modern.ReleasePreviousChannelAsync(c, sequence, identity, ct);
					}
					await Modules.ReleasePreviousChannelAsync(c, sequence, identity, ct);
					Cn115RaidDirectory.Snapshot snapshot3 = raids.Create(c, request2, limits, sequence, identity);
					RetainRosterAck(c, snapshot3.Key, opcode, sequence, RaidCommandCn115.CreateResponse(snapshot3.Key));
					if (await PublishAsync(snapshot3, force: true, ct))
					{
						await CompleteRosterAckAsync(c, opcode, sequence, ct);
					}
					break;
				}
				case 661:
				{
					bool flag2 = (raids.Find(c)?.Limits.Prey ?? false) && identity.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(identity) == 2;
					RaidCommandCn115.FormationRequest formationRequest = (flag2 ? RaidCommandCn115.ParsePreyFormation(identity) : RaidCommandCn115.ParseFormation(identity));
					Cn115RaidDirectory.Snapshot raid2 = (flag2 ? raids.AssignPrey(c, formationRequest.Actor, formationRequest.Party) : raids.AssignParty(c, formationRequest.Actor, formationRequest.Party));
					RaidRosterCn115.Member[] members2 = projection.Record(raid2).Members;
					await Send(c, 0, 578, RaidRosterCn115.EncodeMembers(raid2.Key, members2, raid2.Options.NativeFilter, Array.Empty<RaidRosterCn115.Auxiliary>()), ct);
					published[(raid2.Key, c.ConnectionId)] = RaidRosterCn115.EncodeFull(projection.Record(raid2));
					await PublishAsync(raid2, force: true, ct, c);
					await Send(c, 1, opcode, RaidCommandCn115.FormationResponse(), ct);
					break;
				}
				case 657:
				{
					if (RaidCommandCn115.ParseLeave(identity) != character)
					{
						throw new InvalidDataException("Cannot leave for another actor");
					}
					(long, long, ushort) key = (c.ConnectionId, character, sequence);
					if (!leaves.TryGetValue(key, out LeaveReceipt receipt))
					{
						Cn115RaidDirectory.Departure departure = raids.Leave(c);
						receipt = new LeaveReceipt(identity.ToArray(), departure.Before.Key);
						leaves.Add(key, receipt);
						Cn115RaidDirectory.Snapshot after = departure.After;
						if ((object)after != null)
						{
							await PublishAsync(after, force: true, ct);
						}
					}
					else if (!((ReadOnlySpan<byte>)receipt.Identity.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)identity))
					{
						throw new InvalidDataException("Raid leave replay differs");
					}
					Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
					if ((object)snapshot == null || snapshot.Key == receipt.Key)
					{
						await Send(c, 0, 9, PartyCn115.EncodeDisband(unchecked((ushort)receipt.Key), c.Cn115ServerNo, c.Cn115ChannelNo), ct);
						await Send(c, 0, 578, RaidCommandCn115.Remove(receipt.Key), ct);
						await Send(c, 1, opcode, RaidCommandCn115.LeaveResponse(0), ct);
					}
					break;
				}
				}
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
			}
		}
	}

	public async Task<bool> PublishAsync(Cn115RaidDirectory.Snapshot raid, bool force, CancellationToken ct, GameConnectionState? except = null)
	{
		byte[] body = RaidRosterCn115.EncodeFull(projection.Record(raid));
		bool delivered = true;
		Cn115RaidDirectory.Member[] members = raid.Members;
		foreach (Cn115RaidDirectory.Member member in members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && c != except && !c.Disconnected.IsCancellationRequested && c.Session.AccountId == member.Account && c.Session.SelectedCharacterId == member.Character && c.Session.State == SessionState.CharacterSelected && (force || !published.TryGetValue((raid.Key, c.ConnectionId), out byte[] value) || !((ReadOnlySpan<byte>)value.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)body)))
			{
				try
				{
					await Send(c, 0, 578, body, ct);
					published[(raid.Key, c.ConnectionId)] = body;
				}
				catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
				{
					delivered = false;
					log.Write(ProtocolLogLevel.Warn, "RAID", "Roster delivery retained for retry: " + ex.Message, c.ConnectionId);
				}
			}
		}
		return delivered;
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected)
		{
			long? selectedCharacterId = c.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				long selected = selectedCharacterId.GetValueOrDefault();
				if (c.RaidReadyCharacter != selected)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.QuestTownId.HasValue && !c.PendingReturnTownCharacterId.HasValue)
					{
						try
						{
							await Send(c, 0, 1220, RaidVoteCn115.EncodeCharacterReady(0), ct);
							c.RaidReadyCharacter = selected;
						}
						catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
						{
							log.Write(ProtocolLogLevel.Warn, "RAID", "Character raid initialization retained for retry: " + ex.Message, c.ConnectionId);
						}
					}
				}
			}
		}
		Cn115RaidDirectory.Departure[] array = raids.RemoveStaleRecruitments(Clock.GetUtcNow());
		for (int i = 0; i < array.Length; i++)
		{
			Cn115RaidDirectory.Snapshot after = array[i].After;
			if ((object)after != null)
			{
				await PublishAsync(after, force: false, ct);
			}
		}
		Cn115RaidDirectory.Snapshot snapshot = raids.Find(c);
		if ((object)snapshot != null && snapshot.RunId == null)
		{
			await PublishAsync(snapshot, force: false, ct);
		}
		await ReconcileApplicationsAsync(ct);
		RosterAck[] array2 = pendingRosterAcks.Values.ToArray();
		foreach (RosterAck ack in array2)
		{
			GameConnectionState owner = ack.Connection;
			Cn115RaidDirectory.Snapshot snapshot2 = raids.Find(owner);
			if (owner.Session.AccountId == ack.Account && owner.Session.SelectedCharacterId == ack.Character && snapshot2?.Key == ack.Raid)
			{
				long? selectedCharacterId = ack.AdmittedCharacter;
				if (selectedCharacterId.HasValue)
				{
					long required = selectedCharacterId.GetValueOrDefault();
					if (!snapshot2.Members.Any((Cn115RaidDirectory.Member m) => m.Character == required))
					{
						goto IL_055c;
					}
				}
				bool flag = snapshot2.RunId == null;
				if (flag)
				{
					flag = await PublishAsync(snapshot2, force: false, ct);
				}
				if (flag)
				{
					await CompleteRosterAckAsync(owner, ack.Opcode, ack.Sequence, ct);
				}
				continue;
			}
			goto IL_055c;
			IL_055c:
			pendingRosterAcks.Remove((owner.ConnectionId, ack.Opcode, ack.Sequence));
		}
		if (c.Disconnected.IsCancellationRequested)
		{
			(long, long, ushort)[] array3 = leaves.Keys.Where(((long Connection, long Character, ushort Sequence) k) => k.Connection == c.ConnectionId).ToArray();
			foreach ((long, long, ushort) key in array3)
			{
				leaves.Remove(key);
			}
			(uint, long)[] array4 = published.Keys.Where(((uint Raid, long Connection) k) => k.Connection == c.ConnectionId).ToArray();
			foreach ((uint, long) key2 in array4)
			{
				published.Remove(key2);
			}
		}
	}

	private void RetainRosterAck(GameConnectionState c, uint raid, ushort opcode, ushort sequence, byte[] body, long? admittedCharacter = null)
	{
		pendingRosterAcks[(c.ConnectionId, opcode, sequence)] = new RosterAck(c, c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value, raid, opcode, sequence, body, admittedCharacter);
	}

	private async Task CompleteRosterAckAsync(GameConnectionState c, ushort opcode, ushort sequence, CancellationToken ct)
	{
		if (pendingRosterAcks.TryGetValue((c.ConnectionId, opcode, sequence), out RosterAck value))
		{
			await Send(c, 1, opcode, value.Body, ct);
			pendingRosterAcks.Remove((c.ConnectionId, opcode, sequence));
		}
	}

	internal static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		int num;
		switch (opcode % 14)
		{
		case 2:
		case 3:
		case 4:
		case 9:
		case 12:
			num = 16;
			break;
		case 10:
			num = 4;
			break;
		default:
			num = 8;
			break;
		}
		int num2 = num;
		byte[] array = new byte[(body.Length + num2 - 1) / num2 * num2];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 raid {(char)((category == 0) ? 78 : 83)}{opcode}", ct);
	}
}
