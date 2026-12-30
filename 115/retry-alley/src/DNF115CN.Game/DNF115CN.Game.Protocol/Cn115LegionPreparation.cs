using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LegionPreparation(Cn115PartyDirectory parties, PvfLegionCatalog catalog, PvfSpecialChannelCatalog channels, LegionRunStore runs, SqliteSpecialDungeonStore counters, SqliteInventoryStore storage, SqliteCharacterStore characters, Cn115Inventory inventory, Func<string, int> countdown, IProtocolLog log) : IAsyncDisposable
{
	private sealed record LeaveReceipt(long Character, ushort Sequence);

	private sealed class Departure(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member member)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Cn115PartyDirectory.Member Member = member;

		public int Step;
	}

	private sealed class EligibilityView
	{
		public long Account;

		public long Character;

		public bool Ready;

		public byte[]? Body;

		public DateTimeOffset NextRefresh;
	}

	private sealed class RecruitmentReturn(Cn115PartyDirectory.Snapshot party)
	{
		public Cn115PartyDirectory.Snapshot Party = party;

		public Dictionary<long, int> Steps = party.Members.ToDictionary((Cn115PartyDirectory.Member m) => m.Character, (Cn115PartyDirectory.Member _) => 0);
	}

	private sealed class Presentation
	{
		public bool Life;

		public bool Inventory;

		public bool PhaseState;

		public bool NextPhaseState;

		public bool BaseReward;

		public bool OperationReward;

		public bool RewardRequested;

		public bool Movie;

		public bool MovieFinished;

		public bool Result;

		public bool PurifyProgress;

		public int? GateBoard;

		public DateTimeOffset? MovieDeadline;

		public byte[]? PendingReturn;
	}

	private sealed class TownReturn(Cn115PartyDirectory.Member owner, LegionBattle.Participant? scene, bool acknowledgeExit, bool abandon, bool navigationExit)
	{
		public Cn115PartyDirectory.Member Owner = owner;

		public LegionBattle.Participant? Scene = scene;

		public bool AcknowledgeExit = acknowledgeExit;

		public bool Abandon = abandon;

		public bool NavigationExit = navigationExit;

		public int Step;
	}

	private readonly Dictionary<(string Run, long Character), Cn115PartyDirectory.Member> apocalypseCampReturns = new Dictionary<(string, long), Cn115PartyDirectory.Member>();

	private Cn115QuestAdventure? adventure;

	private Func<PvfLegionCatalog.Stage, PvfLegionStageProfile>? battleStage;

	private Func<PvfLegionCatalog.Stage, int>? deathMilliseconds;

	private readonly Dictionary<string, LegionBattle> battles = new Dictionary<string, LegionBattle>();

	private readonly string process = Guid.NewGuid().ToString("N");

	private readonly Dictionary<string, DateTimeOffset> timers = new Dictionary<string, DateTimeOffset>();

	private readonly CancellationTokenSource stopping = new CancellationTokenSource();

	private Task? timerLoop;

	private static readonly string[] SupportedContents = new string[7] { "Ispins", "Dimension Cloister", "DuskyIsland", "ForestOfAwakeningNormal", "ForestOfAwakeningHard", "Venus Legion", "Apocalypse" };

	private readonly ConditionalWeakTable<GameConnectionState, LeaveReceipt> leaveReceipts = new ConditionalWeakTable<GameConnectionState, LeaveReceipt>();

	private readonly Dictionary<GameConnectionState, Departure> departures = new Dictionary<GameConnectionState, Departure>();

	private readonly ConditionalWeakTable<GameConnectionState, EligibilityView> eligibilityViews = new ConditionalWeakTable<GameConnectionState, EligibilityView>();

	private readonly HashSet<(string Run, long Attempt, long Character, long Connection)> potionViews = new HashSet<(string, long, long, long)>();

	private bool recovered;

	private readonly HashSet<(string Run, long Attempt, long Character, long Connection)> pendingBossQuests = new HashSet<(string, long, long, long)>();

	private readonly Dictionary<ushort, RecruitmentReturn> recruitmentReturns = new Dictionary<ushort, RecruitmentReturn>();

	private readonly Dictionary<(string Run, long Attempt, long Character, long Connection), Presentation> presentations = new Dictionary<(string, long, long, long), Presentation>();

	private readonly Dictionary<(string Run, long Character), TownReturn> townReturns = new Dictionary<(string, long), TownReturn>();

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public Cn115PassActivities? PassActivities { get; set; }

	public SemaphoreSlim? OperationGate { get; init; }

	public TimeSpan GameUtcOffset { get; init; } = TimeSpan.FromHours(8);

	public TimeSpan ResetClock { get; init; }

	public ushort FailureCode { get; init; } = 19;

	public bool EnableCloisterMorosAcceptanceRotation { get; init; }

	public PvfDungeonPotionCatalog? PotionRules { get; init; }

	public Func<Cn115PartyDirectory.Snapshot, CancellationToken, Task>? PublishParty { get; init; }

	public Cn115LegionAwards? Awards { get; set; }

	private async Task HandleModernOperation(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.OperationRequest request, string key, byte[] identity, CancellationToken ct)
	{
		string id = party.RunId;
		bool flag = id == null || party.Members.Length != 1 || party.Leader != actor.Character || party.Options.Mode != 38 || request.Content != 107;
		if (!flag)
		{
			int action = request.Action;
			bool flag2 = (((uint)(action - 1) <= 1u || action == 4) ? true : false);
			flag = !flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int action = request.Action;
			bool flag2 = ((action == 1 || action == 4) ? true : false);
			flag3 = flag2 && request.Auxiliary != byte.MaxValue;
		}
		if (flag3)
		{
			throw new InvalidDataException("Invalid solo Apocalypse operation action");
		}
		LegionRun legionRun = RequiredRun(actor, id, c.ConnectionId);
		if ((object)legionRun.Apocalypse == null)
		{
			throw new InvalidDataException("Operation belongs to another content");
		}
		if ((object)counters.FindReceipt(actor.Account, actor.Character, id, key, identity) == null)
		{
			if (c.QuestAdventure != null || c.QuestTownId != catalog.Definitions[legionRun.Content].Waiting.Town || c.QuestTownArea != catalog.Definitions[legionRun.Content].Waiting.Index)
			{
				throw new InvalidDataException("Apocalypse operation requires its waiting area");
			}
			if (request.Action == 2)
			{
				if (request.Auxiliary > 2)
				{
					throw new InvalidDataException("Apocalypse matching is outside solo preparation");
				}
				PvfLegionCatalog.Definition definition = catalog.Definitions[legionRun.Content];
				PvfLateLegionCatalog.Operation operation = definition.LateRules.ApocalypseSelectedOperation(request.Auxiliary);
				PvfLegionCatalog.Admission admission = definition.Admissions.Single((PvfLegionCatalog.Admission a) => a.Difficulty == operation.Difficulty && a.Members == "solo");
				CharacterRecord characterRecord = characters.Find(actor.Account, actor.Character);
				if ((object)characterRecord == null || characterRecord.Level < definition.MinimumLevel || inventory.Fame(characterRecord) < admission.Fame)
				{
					throw new InvalidDataException("Apocalypse difficulty requires the owned character's level and fame");
				}
			}
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonCommitResult saved = runs.Execute(actor, id, key, identity, now, delegate(LegionRun next)
		{
			bool flag4 = request.Action == 2;
			if (flag4 ? (!next.SelectApocalypse(actor.Character, request.Auxiliary, now)) : (!next.OpenApocalypseSelection(actor.Character, request.Action == 4, now)))
			{
				throw new InvalidDataException("Apocalypse operation state changed");
			}
			return new LegionRunStore.Transition(LegionCommandCn115.OperationResponse(107, request.Action, (!flag4) ? checked((int)next.SelectionDeadline.Value.ToUnixTimeSeconds()) : 0, flag4 ? next.Apocalypse.Choice : byte.MaxValue), Array.Empty<SpecialDungeonEconomy>());
		}) ?? throw new InvalidDataException("Apocalypse operation ownership conflict");
		legionRun = RequiredRun(actor, id, c.ConnectionId);
		Schedule(party, legionRun);
		await SendMember(c, 0, 2864, Cn115LegionState.Build(legionRun), ct);
		if (!saved.Replayed || counters.Find(actor.Account, actor.Character, id)?.Revision == saved.Revision)
		{
			await SendMember(c, 1, 2355, saved.Response, ct);
		}
	}

	private async Task HandleModernRole(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.RoleRequest request, string key, byte[] identity, CancellationToken ct)
	{
		string runId = party.RunId;
		if (runId == null || party.Members.Length != 1 || party.Leader != actor.Character || party.Options.Mode != 38 || request.Content != 107)
		{
			throw new InvalidDataException("Invalid solo Apocalypse role owner");
		}
		LegionRun legionRun = RequiredRun(actor, runId, c.ConnectionId);
		if ((object)legionRun.Apocalypse == null)
		{
			throw new InvalidDataException("Role belongs to another content");
		}
		if ((object)counters.FindReceipt(actor.Account, actor.Character, runId, key, identity) == null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && questAdventure.Loaded)
			{
				LegionBattle legion = questAdventure.Legion;
				if (legion != null && !(legion.RunId != runId) && legion.Attempt == legionRun.Attempt && OwnedBattle(c, questAdventure).Phase == 0)
				{
					if (legionRun.Apocalypse.Role != 0)
					{
						await SendMember(c, 1, 2356, LegionCommandCn115.Failure(1), ct);
						return;
					}
					goto IL_01f3;
				}
			}
			throw new InvalidDataException("Apocalypse role requires its loaded owned prologue");
		}
		goto IL_01f3;
		IL_01f3:
		SpecialDungeonCommitResult saved = runs.Execute(actor, runId, key, identity, Clock.GetUtcNow(), delegate(LegionRun next)
		{
			if (!next.SelectApocalypseRole(actor.Character, request.Role))
			{
				throw new InvalidDataException("Apocalypse solo role is unavailable");
			}
			return new LegionRunStore.Transition(LegionCommandCn115.RoleResponse(), Array.Empty<SpecialDungeonEconomy>());
		}) ?? throw new InvalidDataException("Apocalypse role ownership conflict");
		legionRun = RequiredRun(actor, runId, c.ConnectionId);
		await SendMember(c, 0, 2864, Cn115LegionState.Build(legionRun), ct);
		await SendMember(c, 1, 2356, saved.Response, ct);
	}

	private async Task RefreshApocalypseGateBoard(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
		bool flag;
		if ((object)apocalypse != null)
		{
			byte choice = apocalypse.Choice;
			if ((uint)(choice - 1) <= 1u)
			{
				flag = true;
				goto IL_0043;
			}
		}
		flag = false;
		goto IL_0043;
		IL_0043:
		if (!flag || run.Phase != 1 || run.State != LegionRun.RunState.Fighting)
		{
			return;
		}
		string runId = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(party.RunOwner.Account, party.RunOwner.Character);
		if (run.RefreshApocalypseGates(now))
		{
			string text = $"apocalypse-gates:{run.Attempt}:{string.Join(",", run.Apocalypse.ShortcutOpen)}";
			runs.Execute(actor, runId, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
			{
				next.RefreshApocalypseGates(now);
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
			run = runs.Find(actor, runId, now);
		}
		int board = run.Apocalypse.ShortcutOpen.Select((bool open, int i) => open ? (1 << i) : 0).Sum();
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			GameConnectionState c = member.Connection;
			if (c != null && run.Owns(member.Account, member.Character, c.ConnectionId) && View(run, c).GateBoard != board)
			{
				try
				{
					await Send(c, 0, 2864, Cn115LegionState.Build(run), ct);
					View(run, c).GateBoard = board;
				}
				catch (IOException)
				{
				}
			}
		}
	}

	private async Task CompleteApocalypseIntermediate(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = new SpecialDungeonOwner(party.RunOwner.Account, party.RunOwner.Character);
		string id = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		if (run.State == LegionRun.RunState.Defeated)
		{
			DateTimeOffset value = now;
			DateTimeOffset? clearReadyAt = run.ClearReadyAt;
			if (value < clearReadyAt)
			{
				Schedule(party, run);
				return;
			}
			string text = $"apocalypse-clear:{run.Phase}:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
			{
				if (!next.CompleteApocalypseIntermediate(now))
				{
					throw new InvalidDataException("Apocalypse intermediate clear changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = runs.Find(owner, id, now);
		}
		Cn115PartyDirectory.Member member = party.Members.Single();
		GameConnectionState c = member.Connection;
		if (c == null || c.Disconnected.IsCancellationRequested || !run.Owns(member.Account, member.Character, c.ConnectionId))
		{
			Schedule(party, run);
			return;
		}
		LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
		if ((object)apocalypse != null && apocalypse.GateCamp)
		{
			Schedule(party, run);
			return;
		}
		if (run.State == LegionRun.RunState.PhaseComplete)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && questAdventure.Loaded)
			{
				LegionBattle legion = questAdventure.Legion;
				if (legion != null && !(legion.RunId != id) && legion.Attempt == run.Attempt)
				{
					questAdventure.Settled = true;
					try
					{
						if (!View(run, c).PhaseState)
						{
							await Send(c, 0, 2864, Cn115LegionState.PhaseClear(run), ct);
							View(run, c).PhaseState = true;
						}
					}
					catch (IOException)
					{
						Schedule(party, run);
						return;
					}
					if (run.ApocalypseAwaitingGate)
					{
						if (!View(run, c).NextPhaseState)
						{
							try
							{
								await Send(c, 0, 2864, Cn115LegionState.Build(run), ct);
								View(run, c).NextPhaseState = true;
							}
							catch (IOException)
							{
							}
						}
						Schedule(party, run);
						return;
					}
					string text2 = $"apocalypse-next:{run.Phase}:{run.Attempt}";
					if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun next)
					{
						if (!next.AdvanceApocalypseIntermediate(next.Leader))
						{
							throw new InvalidDataException("Apocalypse CTP continuation changed");
						}
						return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						return;
					}
					run = runs.Find(owner, id, now);
					goto IL_0548;
				}
			}
			Schedule(party, run);
			return;
		}
		goto IL_0548;
		IL_0548:
		if (run.Phase > 0 && run.State == LegionRun.RunState.Ready && !View(run, c).NextPhaseState)
		{
			try
			{
				await Send(c, 0, 2864, Cn115LegionState.Build(run), ct);
				View(run, c).NextPhaseState = true;
			}
			catch (IOException)
			{
			}
		}
		Schedule(party, run);
	}

	private void QueueApocalypseCampRecovery(GameConnectionState c, Cn115PartyDirectory.Snapshot party, LegionRun run)
	{
		bool flag = (object)run.Apocalypse == null || party.Members.Length != 1 || c.QuestAdventure != null || battles.ContainsKey(run.Id.ToString("N"));
		if (!flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)state <= 3u;
			flag = !flag2 && (!run.ApocalypseAwaitingGate || !run.Apocalypse.GateCamp);
		}
		if (flag)
		{
			return;
		}
		PvfLegionCatalog.Area waiting = catalog.Definitions[run.Content].Waiting;
		if (c.QuestTownId != waiting.Town || c.QuestTownArea != waiting.Index || c.QuestTownX != waiting.X || c.QuestTownY != waiting.Y)
		{
			apocalypseCampReturns[(run.Id.ToString("N"), c.Session.SelectedCharacterId.Value)] = party.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c);
		}
	}

	private async Task RetryApocalypseCampRecovery(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		KeyValuePair<(string Run, long Character), Cn115PartyDirectory.Member>[] array = apocalypseCampReturns.Where<KeyValuePair<(string, long), Cn115PartyDirectory.Member>>((KeyValuePair<(string Run, long Character), Cn115PartyDirectory.Member> p) => p.Key.Run == id).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, long Character), Cn115PartyDirectory.Member> entry = array[num];
			Cn115PartyDirectory.Member value = entry.Value;
			GameConnectionState c = value.Connection;
			bool flag = run.Closed || c == null || c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != value.Account || c.Session.SelectedCharacterId != value.Character || !run.Owns(value.Account, value.Character, c.ConnectionId) || c.QuestAdventure != null;
			if (!flag)
			{
				LegionRun.RunState state = run.State;
				bool flag2 = (uint)state <= 3u;
				flag = !flag2 && (!run.ApocalypseAwaitingGate || !run.Apocalypse.GateCamp);
			}
			if (flag)
			{
				apocalypseCampReturns.Remove(entry.Key);
				continue;
			}
			try
			{
				await adventure.ReturnLegionCampAsync(value, catalog.Definitions[run.Content].Waiting, ct);
				apocalypseCampReturns.Remove(entry.Key);
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Owned Apocalypse camp retained for transport retry: " + ex.Message, c.ConnectionId);
			}
		}
	}

	public void AttachAdventure(Cn115QuestAdventure engine, Func<PvfLegionCatalog.Stage, PvfLegionStageProfile> stage, Func<PvfLegionCatalog.Stage, int> deathDuration)
	{
		if (adventure != null)
		{
			throw new InvalidOperationException("Legion adventure already attached");
		}
		adventure = engine;
		battleStage = stage;
		deathMilliseconds = deathDuration;
		engine.Legions = this;
	}

	private async Task Enter(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, string key, byte[] identity, CancellationToken ct)
	{
		if (adventure != null && battleStage != null && deathMilliseconds != null)
		{
			string runId = party.RunId;
			if (runId != null && party.Leader == actor.Character && request.First == LegionPartyCn115.Find(party.Options.Mode).CommandContent)
			{
				LegionRun run = RequiredRun(actor, runId, c.ConnectionId);
				DateTimeOffset utcNow = Clock.GetUtcNow();
				LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
				if ((object)apocalypse != null && apocalypse.Choice > 2)
				{
					throw new InvalidDataException("Apocalypse entry requires its selected CTP operation");
				}
				if (request.Second != run.Phase)
				{
					throw new InvalidDataException("Legion entry belongs to another phase");
				}
				if (run.State == LegionRun.RunState.Fighting)
				{
					LegionBattle legionBattle = c.QuestAdventure?.Legion;
					if (legionBattle != null && legionBattle.Members.Any((LegionBattle.Participant m) => m.Connection == c && (object)m.EntryEffect != null))
					{
						return;
					}
				}
				SpecialDungeonCommitResult specialDungeonCommitResult = counters.FindReceipt(actor.Account, actor.Character, runId, key, identity);
				if ((object)specialDungeonCommitResult != null)
				{
					if (run.State == LegionRun.RunState.Fighting)
					{
						await SendMember(c, 1, 2045, specialDungeonCommitResult.Response, ct);
					}
					await SendMember(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
				}
				else if (run.ApocalypseAwaitingGate && run.Apocalypse.GateCamp)
				{
					if (c.QuestAdventure != null)
					{
						throw new InvalidDataException("Apocalypse gate recovery requires camp");
					}
					SpecialDungeonCommitResult saved = runs.Execute(actor, runId, key, identity, utcNow, delegate(LegionRun next)
					{
						if (!next.ApocalypseGateCamp(actor.Character, camp: false))
						{
							throw new InvalidDataException("Apocalypse gate camp changed");
						}
						return new LegionRunStore.Transition(LegionCommandCn115.StageResponse(2045, 0, 107, next.Phase, 0), Array.Empty<SpecialDungeonEconomy>());
					}) ?? throw new InvalidDataException("Apocalypse gate camp owner changed");
					run = RequiredRun(actor, runId, c.ConnectionId);
					await RestoreBattleAsync(c, party, run, ct);
					await SendMember(c, 1, 2045, saved.Response, ct);
					Schedule(party, run);
				}
				else
				{
					if (run.State != LegionRun.RunState.Ready)
					{
						throw new InvalidDataException("Legion stage is not ready");
					}
					ValidateParty(party, catalog.Definitions[run.Content]);
					await EnterStage(c, actor, party, run, key, identity, acknowledge: true, ct);
				}
				return;
			}
		}
		throw new InvalidDataException("Legion entry requires its owned leader and battle engine");
	}

	private async Task EnterStage(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionRun run, string key, byte[] identity, bool acknowledge, CancellationToken ct, int? apocalypseGate = null)
	{
		string text = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		if (apocalypseGate.HasValue)
		{
			int valueOrDefault = apocalypseGate.GetValueOrDefault();
			run = LegionRun.Restore(catalog.Definitions[run.Content], run.Capture(), now, disconnect: false);
			if (!run.SelectApocalypseGate(actor.Character, valueOrDefault))
			{
				throw new InvalidDataException("Apocalypse gate is not earned");
			}
		}
		PvfLegionStageProfile pvfLegionStageProfile = battleStage(run.Stage);
		deathMilliseconds(run.Stage);
		LegionBattle battle = adventure.PrepareLegion(party, pvfLegionStageProfile, text, checked(run.Attempt + 1));
		bool flag;
		switch (run.Content)
		{
		case "Venus Legion":
		case "Apocalypse":
		case "ForestOfAwakeningNormal":
		case "ForestOfAwakeningHard":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag && run.Phase > 0 && pvfLegionStageProfile.ContinuationPreservationMask != 0)
		{
			using IEnumerator<LegionBattle.Participant> enumerator = battle.Members.GetEnumerator();
			LegionBattle.Participant current;
			int preservePreviousScene;
			for (; enumerator.MoveNext(); current.PreservePreviousScene = (byte)preservePreviousScene != 0)
			{
				current = enumerator.Current;
				QuestAdventureState questAdventure = current.Connection.QuestAdventure;
				if (questAdventure != null && questAdventure.Loaded && questAdventure.Settled)
				{
					LegionBattle legion = questAdventure.Legion;
					if (legion != null && legion.RunId == text)
					{
						preservePreviousScene = ((legion.Attempt == run.Attempt) ? 1 : 0);
						continue;
					}
				}
				preservePreviousScene = 0;
			}
		}
		PvfLegionCatalog.SeamlessLoading effect = ((run.Content == "ForestOfAwakeningHard" && c.QuestAdventure == null) ? catalog.Definitions[run.Content].SeamlessLoadings.SingleOrDefault((PvfLegionCatalog.SeamlessLoading e) => e.Phase == run.Phase) : null);
		if ((object)effect != null)
		{
			LegionCommandCn115.SeamlessLoadingNotice(effect.Type, effect.Seconds, effect.PassiveObject);
		}
		byte[] response = LegionCommandCn115.StageResponse(2045, 0, Cn115LegionState.NativeContent(run.Content), run.Phase, ((object)effect != null) ? ((byte)1) : ((byte)0));
		SpecialDungeonCommitResult committed = runs.Execute(actor, text, key, identity, now, delegate(LegionRun next)
		{
			if (apocalypseGate.HasValue)
			{
				int valueOrDefault2 = apocalypseGate.GetValueOrDefault();
				if (!next.SelectApocalypseGate(actor.Character, valueOrDefault2))
				{
					throw new InvalidDataException("Apocalypse gate changed before entry");
				}
			}
			if (!next.Owns(actor.Account, actor.Character, c.ConnectionId) || !next.Enter(actor.Character, next.Stage.Dungeon, now))
			{
				throw new InvalidDataException("Legion entry changed");
			}
			return new LegionRunStore.Transition(response, Array.Empty<SpecialDungeonEconomy>());
		}) ?? throw new InvalidDataException("Legion entry conflict");
		if (committed.Replayed)
		{
			throw new InvalidDataException("Legion entry was concurrently replayed");
		}
		battles[text] = battle;
		Cn115QuestAdventure.BindLegion(battle);
		run = RequiredRun(actor, text, c.ConnectionId);
		Schedule(party, run);
		if (apocalypseGate.HasValue)
		{
			await Broadcast(party, 0, 2864, Cn115LegionState.Build(run), ct);
		}
		foreach (LegionBattle.Participant member in battle.Members)
		{
			member.EntryEffect = effect;
			member.DeferredEntryResponse = ((((object)effect != null) & acknowledge) ? committed.Response : null);
			try
			{
				await SendBattleEntryAsync(member, run, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Paid battle entry send failed: " + ex.Message, member.Connection.ConnectionId);
			}
		}
		if (acknowledge && (object)effect == null)
		{
			await Broadcast(party, 1, 2045, committed.Response, ct);
		}
	}

	private async Task SendBattleEntryAsync(LegionBattle.Participant member, LegionRun run, CancellationToken ct)
	{
		PvfLegionCatalog.SeamlessLoading effect = member.EntryEffect;
		if ((object)effect != null)
		{
			if (!member.EntryReadyAt.HasValue)
			{
				await Send(member.Connection, 0, 2568, LegionCommandCn115.SeamlessLoadingNotice(effect.Type, effect.Seconds, effect.PassiveObject), ct);
				member.EntryReadyAt = Clock.GetUtcNow().AddSeconds(effect.Seconds);
				return;
			}
			DateTimeOffset utcNow = Clock.GetUtcNow();
			DateTimeOffset? entryReadyAt = member.EntryReadyAt;
			if (utcNow < entryReadyAt)
			{
				return;
			}
		}
		if (!member.EntrySent)
		{
			await adventure.EnterLegionAsync(member, ct, () => Send(member.Connection, 0, Cn115LegionState.Notification(run), Cn115LegionState.SceneEntry(run), ct));
		}
		byte[] deferredEntryResponse = member.DeferredEntryResponse;
		if (deferredEntryResponse != null)
		{
			await Send(member.Connection, 1, 2045, deferredEntryResponse, ct);
			member.DeferredEntryResponse = null;
		}
		member.EntryEffect = null;
	}

	private async Task CrossContinuation(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionRun run, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			if (frame.Length != 61 || party.Leader != actor.Character || run.Phase == 0 || adventure == null || battleStage == null)
			{
				throw new InvalidDataException("Legion crossing lacks its owned next stage");
			}
			BakalBattleCn115.Crossing request = BakalBattleCn115.ParseCrossing(Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2062, frame.Span.Slice(13), encrypt: false));
			bool apocalypseAwaitingGate = run.ApocalypseAwaitingGate;
			bool flag = request.NativeMode != 0;
			if (!flag)
			{
				bool flag2 = !apocalypseAwaitingGate;
				if (flag2)
				{
					bool flag3 = request.Dungeon != run.Stage.Dungeon;
					if (!flag3)
					{
						LegionRun.RunState state = run.State;
						bool flag4 = (uint)(state - 3) <= 1u;
						flag3 = !flag4;
					}
					flag2 = flag3;
				}
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Legion crossing differs from its paid route");
			}
			if (apocalypseAwaitingGate)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null && questAdventure.Loaded && questAdventure.Settled)
				{
					LegionBattle legion = questAdventure.Legion;
					if (legion != null && !(legion.RunId != run.Id.ToString("N")) && legion.Attempt == run.Attempt)
					{
						ValidateParty(party, catalog.Definitions[run.Content], continuation: true);
						int value = Array.FindIndex(run.Capture().Order, (int index) => catalog.Definitions[run.Content].Stages[index].Dungeon == request.Dungeon);
						string text = $"cross-enter:{value}:{run.Attempt}";
						await EnterStage(c, actor, party, run, text, Encoding.UTF8.GetBytes(text), acknowledge: true, ct, request.Dungeon);
						goto IL_05e6;
					}
				}
				throw new InvalidDataException("Apocalypse gate needs its owned cleared scene");
			}
			if (run.State == LegionRun.RunState.Ready)
			{
				ValidateParty(party, catalog.Definitions[run.Content], continuation: true);
				string text2 = $"cross-enter:{run.Phase}:{run.Attempt}";
				await EnterStage(c, actor, party, run, text2, Encoding.UTF8.GetBytes(text2), acknowledge: true, ct);
			}
			else
			{
				LegionBattle legionBattle = c.QuestAdventure?.Legion;
				if (legionBattle == null || legionBattle.Attempt != run.Attempt || legionBattle.RunId != run.Id.ToString("N") || (object)counters.FindReceipt(actor.Account, actor.Character, legionBattle.RunId, $"cross-enter:{run.Phase}:{run.Attempt - 1}", Encoding.UTF8.GetBytes($"cross-enter:{run.Phase}:{run.Attempt - 1}")) == null)
				{
					throw new InvalidDataException("Legion crossing replay has no matching scene");
				}
			}
			goto IL_05e6;
			IL_05e6:
			await SendMember(c, 1, 2062, BakalBattleCn115.CrossingAccepted(), ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			await SendMember(c, 1, 2062, LegionCommandCn115.Failure(FailureCode), ct);
		}
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party != null && SupportedMode(party.Options.Mode))
		{
			string runId = party.RunId;
			if (runId != null)
			{
				ushort num = opcode;
				if (((uint)(num - 15) <= 1u || num == 46 || (uint)(num - 69) <= 2u) ? true : false)
				{
					return true;
				}
				SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				LegionRun run = RequiredRun(actor, runId, c.ConnectionId);
				switch (opcode)
				{
				case 72:
					try
					{
						LegionRun.RunState state = run.State;
						bool flag = (uint)(state - 3) <= 1u;
						if (flag || run.ApocalypseAwaitingGate)
						{
							await ReturnBattleNavigation(c, actor, party, run, frame, ct);
						}
						else
						{
							await ReturnResult(c, party, run, frame, ct);
						}
					}
					catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
					{
						log.Write(ProtocolLogLevel.Warn, "LEGION", "C72 owned navigation rejected: " + ex.Message, c.ConnectionId);
					}
					return true;
				case 2059:
					await PhaseSynchronization(c, actor, run, frame, ct);
					return true;
				case 2062:
					if (ContinuesInDungeon(run.Content))
					{
						await CrossContinuation(c, actor, party, run, frame, ct);
						return true;
					}
					break;
				}
				LegionBattle battle = c.QuestAdventure?.Legion;
				if (battle == null)
				{
					return false;
				}
				if (battle.Members.Any((LegionBattle.Participant m) => m.Connection == c && (object)m.EntryEffect != null) && opcode != 42)
				{
					return true;
				}
				if (opcode == 37 && battle.RunId == runId && run.Attempt == battle.Attempt && (run.State == LegionRun.RunState.PhaseComplete || ((object)run.Apocalypse != null && run.State == LegionRun.RunState.Ready && run.Phase > 0 && battle.Rules.Profile.Id != run.Stage.Dungeon)))
				{
					return false;
				}
				bool flag2 = run.Attempt != battle.Attempt;
				if (!flag2)
				{
					LegionRun.RunState state = run.State;
					bool flag3 = (uint)(state - 4) <= 3u;
					flag2 = !flag3;
				}
				if (flag2)
				{
					return true;
				}
				if (opcode != 42)
				{
					return false;
				}
				if (frame.Length != 13 || run.Leader != actor.Character || run.State != LegionRun.RunState.Fighting)
				{
					return true;
				}
				string text = $"retreat:{process}:{battle.RunId}:{battle.Attempt}";
				if ((object)runs.Execute(actor, battle.RunId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(LegionRun next)
				{
					if (!next.Retreat(actor.Character, battle.Attempt))
					{
						throw new InvalidDataException("Legion retreat is not available");
					}
					return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return true;
				}
				run = RequiredRun(actor, battle.RunId, c.ConnectionId);
				foreach (LegionBattle.Participant member in battle.Members)
				{
					QueueTownReturn(party, member.Character, acknowledgeExit: true, abandon: false);
				}
				await RetryTownReturns(party, run, ct);
				ReleaseRuntime(party, run);
				Schedule(party, run);
				await Broadcast(party, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
				return true;
			}
		}
		return false;
	}

	public async Task MonsterDiedAsync(GameConnectionState c, QuestAdventureState state, ushort actorId, byte[] actorRecord, CancellationToken ct)
	{
		LegionBattle battle = state.Legion ?? throw new InvalidDataException("Missing legion battle");
		SpecialDungeonOwner actor = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		LegionRun legionRun = RequiredRun(actor, battle.RunId, c.ConnectionId);
		if (legionRun.Attempt != battle.Attempt || !battle.Members.Any((LegionBattle.Participant participant) => participant.Connection == c && participant.State == state && participant.Character == actor.Character))
		{
			return;
		}
		bool first = !state.Dead.Contains(actorId);
		if ((legionRun.State != LegionRun.RunState.Fighting) & first)
		{
			return;
		}
		// Sample once: expiry and the defeat ledger must see the same instant.
		DateTimeOffset observedAt = Clock.GetUtcNow();
		if (legionRun.Apocalypse is { Choice: <= 2 } && legionRun.State == LegionRun.RunState.Fighting
			&& await FailExpiredBattle(parties.Find(c), legionRun, ct, observedAt))
		{
			return;
		}
		uint monster = BinaryPrimitives.ReadUInt32LittleEndian(actorRecord.AsSpan(8));
		bool boss = monster == battle.Rules.Boss && state.CurrentRoom.Map.MapId == battle.Rules.BossMap && actorRecord[13] == 3;
		if (first & boss)
		{
			string key = $"defeat:{battle.RunId}:{battle.Attempt}";
			DateTimeOffset now = observedAt;
			SpecialDungeonQuestProgress[] quests = Array.Empty<SpecialDungeonQuestProgress>();
			SpecialDungeonActivityGrant[] activityProgress = Array.Empty<SpecialDungeonActivityGrant>();
			SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(actor, battle.RunId, key, Encoding.UTF8.GetBytes(key), now, delegate(LegionRun next)
			{
				if (!(((object)next.Apocalypse != null && next.Phase == 0) ? next.DefeatApocalypsePrologue(actor.Character, battle.Attempt, battle.Rules, now, deathMilliseconds(next.Stage)) : checked(next.Defeat(actor.Character, battle.Attempt, (int)state.Profile.Id, (int)monster, now, deathMilliseconds(next.Stage)))))
				{
					throw new InvalidDataException("Legion boss death changed");
				}
				quests = adventure.LegionBossQuestPlan(battle, next, state, actorId, actorRecord, key);
				activityProgress = adventure.LegionBossActivityPlan(battle, next, state, actorRecord);
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())
				{
					Quests = quests,
					ActivityProgress = activityProgress,
					ActivityNowUnix = now.ToUnixTimeSeconds()
				};
			});
			if ((object)specialDungeonCommitResult == null)
			{
				return;
			}
			if (!specialDungeonCommitResult.Replayed)
			{
				foreach (LegionBattle.Participant item in battle.Members.Where((LegionBattle.Participant participant) => quests.Any((SpecialDungeonQuestProgress q) => q.Owner.Character == participant.Character)))
				{
					pendingBossQuests.Add((battle.RunId, battle.Attempt, item.Character, item.Connection.ConnectionId));
				}
			}
			foreach (LegionBattle.Participant member in battle.Members)
			{
				member.State.Clear = true;
			}
		}
		state.Dead.Add(actorId);
		foreach (LegionBattle.Participant p in battle.Members.Where((LegionBattle.Participant participant) => participant.State.Room == state.Room && participant.State.Layer == state.Layer && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && (first || participant.Connection == c)))
		{
			try
			{
				await adventure.LegionDeathAsync(p.Connection, actorId, ct);
			}
			catch (IOException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed monster death send failed: " + ex.Message, p.Connection.ConnectionId);
			}
		}
		if (first & boss)
		{
			Cn115PartyDirectory.Snapshot party = parties.Find(c);
			legionRun = RequiredRun(actor, battle.RunId, c.ConnectionId);
			Schedule(party, legionRun);
		}
		await RetryBossQuests(RequiredRun(actor, battle.RunId, c.ConnectionId), ct);
	}

	private static bool SupportedMode(byte mode)
	{
		switch (mode)
		{
		case 11:
		case 13:
		case 16:
		case 24:
		case 25:
		case 34:
		case 38:
			return true;
		default:
			return false;
		}
	}

	public string Period(string content, DateTimeOffset now)
	{
		return channels.Week(now, GameUtcOffset, ResetClock, catalog.Definitions[content].ResetDay);
	}

	public byte[] PartyCounters(Cn115PartyDirectory.Snapshot party)
	{
		string name = Cn115LegionState.Content(party.Options.Mode);
		if (name == null)
		{
			return Array.Empty<byte>();
		}
		PvfLegionCatalog.Definition rule = catalog.Definitions[name];
		string period = Period(name, Clock.GetUtcNow());
		return LegionPartyCn115.EncodeCounters(0, (from m in party.Members
			orderby m.Seat
			select new LegionPartyCn115.Counter((ushort)((!runs.Access.IgnoreWeeklyEntryLimits) ? checked((ushort)Math.Min(rule.WeeklyEntries, counters.Usage(m.Account, m.Character, "legion:" + name, period, "entry", -1))) : 0), checked((ushort)rule.WeeklyEntries), 0, Array.Empty<ushort>(), 0)).ToArray());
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
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null || !SupportedMode(snapshot.Options.Mode))
		{
			return;
		}
		SpecialDungeonOwner actor = new SpecialDungeonOwner(valueOrDefault, valueOrDefault2);
		try
		{
			if (LegionCommandCn115.IsSelection(opcode) && opcode != Cn115LegionState.Selection(Cn115LegionState.Content(snapshot.Options.Mode)))
			{
				return;
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			string key = $"wire:{process}:{c.ConnectionId}:{opcode}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			switch (opcode)
			{
			case 2355:
				await HandleModernOperation(c, actor, snapshot, LegionCommandCn115.ParseOperation(array), key, array, ct);
				return;
			case 2356:
				await HandleModernRole(c, actor, snapshot, LegionCommandCn115.ParseRole(array), key, array, ct);
				return;
			}
			LegionCommandCn115.Request request = LegionCommandCn115.Parse(opcode, array);
			switch (opcode)
			{
			case 2294:
				await HandleVenusEnd(c, actor, snapshot, request, ct);
				return;
			case 2043:
				await Start(c, actor, snapshot, request, key, array, ct);
				return;
			case 2292:
				await HandleVenusRelic(c, actor, snapshot, request, key, array, ct);
				return;
			}
			if (LegionCommandCn115.IsSelection(opcode))
			{
				await Select(c, actor, snapshot, request, key, array, ct);
				return;
			}
			switch (opcode)
			{
			case 2045:
				await Enter(c, actor, snapshot, request, key, array, ct);
				break;
			case 2046:
				await Reward(c, actor, snapshot, request, ct);
				break;
			case 2044:
				await Abandon(c, actor, snapshot, key, array, ct);
				break;
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "LEGION", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
			await Send(c, 1, opcode, LegionCommandCn115.Failure(FailureCode), ct);
		}
	}

	private void Preflight(Cn115PartyDirectory.Snapshot party, PvfLegionCatalog.Definition rule, PvfLegionRoute.Route route)
	{
		if (battleStage == null || deathMilliseconds == null)
		{
			return;
		}
		int num = 0;
		int[] order = route.Order;
		foreach (int num2 in order)
		{
			PvfLegionCatalog.Stage stage = rule.Stages[num2];
			PvfLegionStageProfile pvfLegionStageProfile = battleStage(stage);
			num = checked(num + pvfLegionStageProfile.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length) + pvfLegionStageProfile.DynamicMonsters.Length);
			bool flag = rule.Name == "Apocalypse" && stage.Boss == 0 && pvfLegionStageProfile.Boss != 0 && pvfLegionStageProfile.Boss == pvfLegionStageProfile.Profile.HuntMonster;
			if (pvfLegionStageProfile.Profile.Id != stage.Dungeon || (pvfLegionStageProfile.Boss != stage.Boss && !flag) || (rule.Name == "Apocalypse" && stage.Boss == 0 && !flag) || pvfLegionStageProfile.TimeoutSeconds <= 0 || deathMilliseconds(stage) < 0)
			{
				throw new InvalidDataException("Legion stage cannot be prepared before admission");
			}
		}
		if (party.Members.Max((Cn115PartyDirectory.Member m) => Math.Max(m.Connection.NextOrdinaryMonster, checked((int)m.Character + 1))) <= 65535 - num + 1)
		{
			return;
		}
		throw new InvalidDataException("Legion route exhausts native actor IDs; reconnect before admission");
	}

	private async Task Start(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, string key, byte[] identity, CancellationToken ct)
	{
		if (party.Closing || request.First != LegionPartyCn115.Find(party.Options.Mode).CommandContent || party.Leader != actor.Character)
		{
			throw new InvalidDataException("Legion start requires the owned leader and matching content");
		}
		if (OperationGate == null)
		{
			throw new InvalidDataException("Legion preparation requires the dispatch gate");
		}
		PvfLegionCatalog.Definition definition = catalog.Definitions[Cn115LegionState.Content(party.Options.Mode)];
		if (definition.Name == "Apocalypse" && (adventure == null || Awards == null || battleStage == null || deathMilliseconds == null))
		{
			throw new InvalidDataException("Apocalypse admission requires its complete battle and reward composition");
		}
		if (definition.Name == "Apocalypse" && party.Members.Length != 1)
		{
			throw new InvalidDataException("Apocalypse preparation currently requires its owned solo role");
		}
		if (definition.Name == "Venus Legion" && party.Members.Length != 1)
		{
			throw new InvalidDataException("Venus party member-kind projection needs CN evidence");
		}
		ValidateParty(party, definition);
		DateTimeOffset utcNow = Clock.GetUtcNow();
		string runId = party.RunId;
		if (runId != null)
		{
			LegionRun previous = RequiredRun(actor, runId, c.ConnectionId);
			LegionRun.RunState state = previous.State;
			if ((uint)state > 3u)
			{
				throw new InvalidDataException("Legion start cannot reset an active stage");
			}
			counters.FindReceipt(actor.Account, actor.Character, runId, key, identity);
			Schedule(party, previous);
			await SendMember(c, 1, 2043, LegionCommandCn115.StartResponse(0), ct);
			await SendMember(c, 0, Cn115LegionState.Notification(previous), Cn115LegionState.Build(previous), ct);
			return;
		}
		if (definition.Name == "Ispins")
		{
			Cn115PartyDirectory.Member[] members = party.Members;
			foreach (Cn115PartyDirectory.Member member in members)
			{
				ValidateIspinsEligibility(member.Connection);
			}
		}
		PvfLegionRoute.Route route = PvfLegionRoute.Create(definition, "normal", utcNow.ToOffset(GameUtcOffset).DateTime, Random.Shared, EnableCloisterMorosAcceptanceRotation);
		if (EnableCloisterMorosAcceptanceRotation && definition.Name == "Dimension Cloister")
		{
			log.Write(ProtocolLogLevel.Warn, "legion-acceptance", "Moros terminal-week override for new run; order=" + string.Join(',', route.Order) + "; calendar and counters unchanged", c.ConnectionId);
		}
		Preflight(party, definition, route);
		LegionRun run = new LegionRun(definition, "normal", actor.Character, party.Members.Select((Cn115PartyDirectory.Member m) => new LegionRun.Member(m.Account, m.Character, m.Connection.ConnectionId)
		{
			Seat = m.Seat
		}).ToArray(), route.Order, route.Pools, BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)), utcNow, countdown(definition.Name))
		{
			Recruitment = new LegionRun.RecruitmentState(party.Server, party.Channel, party.Options)
		};
		Cn115LegionState.Build(run);
		SpecialDungeonEconomy[] admission = party.Members.Select((Cn115PartyDirectory.Member m) => new SpecialDungeonEconomy(new SpecialDungeonOwner(m.Account, m.Character), checked((uint)storage.Gold(m.Account, m.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())).ToArray();
		if (definition.Fatigue != 0 || definition.EntryRules.Any(delegate(PvfToken t)
		{
			bool flag = t.Kind == 3;
			if (flag)
			{
				string label = t.Label;
				bool flag2 = ((label == "weekly enter count" || label == "phase reward count") ? true : false);
				flag = !flag2;
			}
			return flag;
		}))
		{
			throw new InvalidDataException("Legion admission requires its declared cost implementation");
		}
		byte[] array = LegionCommandCn115.StartResponse(0);
		if ((object)runs.Start(actor, run, Period(definition.Name, utcNow), key, identity, array, admission) == null)
		{
			throw new InvalidDataException("Legion admission was exhausted or changed");
		}
		party = parties.BindRun(c, run.Id.ToString("N"));
		Schedule(party, run);
		await SendMember(c, 1, 2043, array, ct);
		await Broadcast(party, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
	}

	private void ValidateParty(Cn115PartyDirectory.Snapshot party, PvfLegionCatalog.Definition rule, bool continuation = false)
	{
		PvfLegionCatalog.Admission admission = rule.Admissions.Single((PvfLegionCatalog.Admission a) => a.Difficulty == "normal" && a.Members == ((party.Members.Length == 1) ? "solo" : "party"));
		PvfSpecialChannelCatalog.Entry[] array = channels.Entries.Values.Where((PvfSpecialChannelCatalog.Entry e) => channels.Towns.TryGetValue(e.Channel, out var value) && value == rule.Recruiting.Town).ToArray();
		int num;
		if (rule.Name == "Apocalypse" && array.Length == 0)
		{
			int[] array2 = PvfSpecialFields.Integers(rule.SourceTokens, "quest index");
			if (array2 != null && array2.Length == 2 && array2[0] == 0)
			{
				num = ((array2[1] > 0) ? 1 : 0);
				if (num != 0)
				{
					goto IL_00b8;
				}
			}
			else
			{
				num = 0;
			}
		}
		else
		{
			num = 0;
		}
		if (array.Length == 1)
		{
			goto IL_00b8;
		}
		int num2 = 1;
		goto IL_00e0;
		IL_00e0:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			int num3 = party.Members.Length;
			bool flag2 = ((num3 < 1 || num3 > 4) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Legion channel/roster differs from the CN catalog");
		}
		PvfSpecialChannelCatalog.Entry entry = ((num != 0) ? null : array[0]);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			GameConnectionState connection = member.Connection;
			int num4;
			if (continuation)
			{
				QuestAdventureState questAdventureState = connection?.QuestAdventure;
				if (questAdventureState != null)
				{
					LegionBattle legion = questAdventureState.Legion;
					if (legion != null && questAdventureState.Settled)
					{
						num4 = ((legion.RunId == party.RunId) ? 1 : 0);
						goto IL_018f;
					}
				}
			}
			num4 = 0;
			goto IL_018f;
			IL_018f:
			bool flag3 = (byte)num4 != 0;
			CharacterRecord characterRecord = characters.Find(member.Account, member.Character);
			if (member.Character <= 65535 && connection != null && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == member.Account && connection.Session.SelectedCharacterId == member.Character && (connection.QuestAdventure == null || flag3) && !connection.QuestDungeonMenu)
			{
				byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (!connection.SceneEntrySent || connection.TutorialReturnSent || flag3) && connection.QuestTownId == rule.Waiting.Town && connection.QuestTownArea == rule.Waiting.Index && (object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= rule.MinimumLevel && !(characterRecord.Level < entry?.MinimumLevel) && inventory.Fame(characterRecord) >= admission.Fame)
				{
					int? num5 = entry?.UnlockQuest;
					if (!num5.HasValue)
					{
						continue;
					}
					int valueOrDefault = num5.GetValueOrDefault();
					if (Enumerable.Contains(characters.CompletedQuests(member.Account, member.Character), checked((ushort)valueOrDefault)))
					{
						continue;
					}
				}
			}
			throw new InvalidDataException("An owned member is not eligible in the legion waiting area");
		}
		return;
		IL_00b8:
		num2 = ((Cn115LegionState.Content(party.Options.Mode) != rule.Name) ? 1 : 0);
		goto IL_00e0;
	}

	private LegionRun RequiredRun(SpecialDungeonOwner actor, string id, long connection)
	{
		LegionRun legionRun = runs.Find(actor, id, Clock.GetUtcNow());
		if (legionRun == null || !SupportedContents.Contains(legionRun.Content) || legionRun.Closed || !legionRun.Owns(actor.Account, actor.Character, connection))
		{
			throw new InvalidDataException("No owned live legion run");
		}
		return legionRun;
	}

	private async Task Select(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, string key, byte[] identity, CancellationToken ct)
	{
		if (Cn115LegionState.Content(party.Options.Mode) == "Venus Legion")
		{
			await SelectVenus(c, actor, party, request, key, identity, ct);
			return;
		}
		string runId = party.RunId;
		bool flag = runId == null || party.Leader != actor.Character;
		if (!flag)
		{
			int first = request.First;
			bool flag2 = (((uint)(first - 1) <= 1u || first == 4) ? true : false);
			flag = !flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int first = request.First;
			bool flag2 = ((first == 1 || first == 4) ? true : false);
			flag3 = flag2 && request.Second != -1;
		}
		if (flag3)
		{
			throw new InvalidDataException("Invalid legion operation action");
		}
		LegionRun legionRun = RequiredRun(actor, runId, c.ConnectionId);
		ValidateParty(party, catalog.Definitions[legionRun.Content], ContinuesInDungeon(legionRun.Content) && legionRun.Phase > 0);
		ushort selection = Cn115LegionState.Selection(legionRun.Content);
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonCommitResult committed = runs.Execute(actor, runId, key, identity, now, delegate(LegionRun run)
		{
			if (!run.Owns(actor.Account, actor.Character, c.ConnectionId))
			{
				throw new InvalidDataException("Legion connection changed");
			}
			bool flag4 = request.First == 2;
			if (flag4 ? (!run.Select(actor.Character, request.Second.Value, now)) : (!run.OpenSelection(actor.Character, request.First == 4, now)))
			{
				throw new InvalidDataException("Legion operation is not valid in this phase");
			}
			return new LegionRunStore.Transition(checked(LegionCommandCn115.SelectionResponse(request.First, (short)request.Second.Value, 0, 0u, (!flag4) ? ((int)run.SelectionDeadline.Value.ToUnixTimeSeconds()) : 0, 0u)), Array.Empty<SpecialDungeonEconomy>());
		}) ?? throw new InvalidDataException("Legion operation state changed");
		LegionRun current = RequiredRun(actor, runId, c.ConnectionId);
		Schedule(party, current);
		if (committed.Replayed)
		{
			if (counters.Find(actor.Account, actor.Character, runId)?.Revision == committed.Revision)
			{
				await SendMember(c, 1, selection, committed.Response, ct);
			}
			await SendMember(c, 0, Cn115LegionState.Notification(current), Cn115LegionState.Build(current), ct);
			return;
		}
		if (request.First == 2)
		{
			await Broadcast(party, 1, selection, committed.Response, ct);
		}
		await Broadcast(party, 0, Cn115LegionState.Notification(current), Cn115LegionState.Build(current), ct);
		if (request.First != 2)
		{
			await Broadcast(party, 1, selection, committed.Response, ct);
		}
	}

	public async Task AdvanceAsync(GameConnectionState c, CancellationToken ct)
	{
		await RetryRecruitmentReturns(ct);
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot != null)
		{
			await AdvanceParty(snapshot, ct);
		}
	}

	private async Task AdvanceParty(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		if (!SupportedMode(party.Options.Mode))
		{
			return;
		}
		string id = party.RunId;
		if (id == null)
		{
			return;
		}
		Cn115PartyDirectory.SavedMember runOwner = party.RunOwner;
		SpecialDungeonOwner actor = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
		DateTimeOffset now = Clock.GetUtcNow();
		LegionRun run = runs.Find(actor, id, now);
		if (run == null)
		{
			timers.Remove(id);
			return;
		}
		(party, run) = await ExpireMembers(party, run, ct);
		await RetryTownReturns(party, run, ct);
		await RetryApocalypseCampRecovery(party, run, ct);
		ReleaseRuntime(party, run);
		if (run.Closed || await FailExpiredBattle(party, run, ct))
		{
			return;
		}
		await RetryBattleEntryAsync(run, ct);
		await RefreshApocalypseGateBoard(party, run, ct);
		bool flag = (object)run.Apocalypse != null;
		LegionRun.RunState state;
		if (flag)
		{
			bool flag2 = !run.IsTerminalStage;
			if (flag2)
			{
				state = run.State;
				bool flag3 = ((state == LegionRun.RunState.Defeated || state == LegionRun.RunState.PhaseComplete) ? true : false);
				flag2 = flag3;
			}
			flag = flag2 || (run.Phase > 0 && run.State == LegionRun.RunState.Ready);
		}
		if (flag)
		{
			await CompleteApocalypseIntermediate(party, run, ct);
			return;
		}
		flag = (object)run.Venus != null && !run.IsTerminalStage;
		if (flag)
		{
			state = run.State;
			bool flag2 = ((state == LegionRun.RunState.Defeated || state == LegionRun.RunState.PhaseComplete) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			await CompleteVenusIntermediate(party, run, ct);
			return;
		}
		flag = run.Content == "ForestOfAwakeningHard" && catalog.Definitions[run.Content].RewardOnlyLastPhase;
		if (flag)
		{
			bool flag2 = !run.IsTerminalStage;
			if (flag2)
			{
				state = run.State;
				bool flag3 = ((state == LegionRun.RunState.Defeated || state == LegionRun.RunState.PhaseComplete) ? true : false);
				flag2 = flag3;
			}
			flag = flag2 || (run.Phase > 0 && run.State == LegionRun.RunState.Ready);
		}
		if (flag)
		{
			await CompleteForestHardIntermediate(party, run, ct);
			return;
		}
		state = run.State;
		if ((state == LegionRun.RunState.Defeated || state == LegionRun.RunState.Result) ? true : false)
		{
			await CompleteStage(party, run, ct);
			return;
		}
		DateTimeOffset? dateTimeOffset = ((run.State == LegionRun.RunState.Countdown) ? new DateTimeOffset?(run.ReadyAt) : run.SelectionDeadline);
		if (dateTimeOffset.HasValue)
		{
			DateTimeOffset value = now;
			DateTimeOffset? dateTimeOffset2 = dateTimeOffset;
			if (!(value < dateTimeOffset2))
			{
				bool selection = run.State == LegionRun.RunState.Selecting;
				string text = $"timer:{run.Phase}:{run.State}:{dateTimeOffset.Value.UtcTicks}";
				SpecialDungeonCommitResult committed = runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun r)
				{
					if (selection ? (!(((object)r.Apocalypse != null) ? r.ApocalypseSelectionTimeout(now) : (((object)r.Venus == null) ? r.SelectionTimeout(now) : r.VenusSelectionTimeout(now)))) : (!r.Ready(now)))
					{
						throw new InvalidDataException("Expired legion timer");
					}
					return new LegionRunStore.Transition(Cn115LegionState.Build(r), Array.Empty<SpecialDungeonEconomy>());
				});
				if ((object)committed == null || committed.Replayed)
				{
					return;
				}
				run = runs.Find(actor, id, now);
				Schedule(party, run);
				if (selection && (object)run.Apocalypse != null)
				{
					await Broadcast(party, 0, Cn115LegionState.Notification(run), committed.Response, ct);
					await Broadcast(party, 1, 2355, LegionCommandCn115.OperationResponse(107, 2, 0, run.Apocalypse.Choice), ct);
					return;
				}
				if (selection)
				{
					Cn115LegionPreparation cn115LegionPreparation = this;
					Cn115PartyDirectory.Snapshot party2 = party;
					ushort opcode = Cn115LegionState.Selection(run.Content);
					LegionRun.VenusProgress venus = run.Venus;
					await cn115LegionPreparation.Broadcast(party2, 1, opcode, ((object)venus != null) ? LegionCommandCn115.VenusSelectionResponse(2, venus.Choice, close: true, 0, venus.Submode) : LegionCommandCn115.SelectionResponse(2, checked((short)run.SelectedId), 0, 0u, 0, 0u), ct);
				}
				await Broadcast(party, 0, Cn115LegionState.Notification(run), committed.Response, ct);
				return;
			}
		}
		Schedule(party, run);
	}

	private void Schedule(Cn115PartyDirectory.Snapshot party, LegionRun run)
	{
		DateTimeOffset? dateTimeOffset;
		switch (run.State)
		{
		case LegionRun.RunState.Countdown:
			dateTimeOffset = run.ReadyAt;
			break;
		case LegionRun.RunState.Ready:
			if (((object)run.Apocalypse != null || (run.Content == "ForestOfAwakeningHard" && catalog.Definitions[run.Content].RewardOnlyLastPhase)) && run.Phase > 0 && party.Members.Any(delegate(Cn115PartyDirectory.Member m)
			{
				GameConnectionState connection = m.Connection;
				return connection != null && !connection.Disconnected.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected && connection.Session.AccountId == m.Account && connection.Session.SelectedCharacterId == m.Character && run.Owns(m.Account, m.Character, connection.ConnectionId) && !View(run, connection).NextPhaseState;
			}))
			{
				dateTimeOffset = Clock.GetUtcNow().AddSeconds(1.0);
				break;
			}
			goto default;
		case LegionRun.RunState.Fighting:
			dateTimeOffset = Clock.GetUtcNow().AddSeconds(1.0);
			break;
		case LegionRun.RunState.Defeated:
			dateTimeOffset = run.ClearReadyAt;
			break;
		case LegionRun.RunState.Result:
		case LegionRun.RunState.PhaseComplete:
			dateTimeOffset = Clock.GetUtcNow().AddSeconds(1.0);
			break;
		default:
			dateTimeOffset = run.SelectionDeadline;
			break;
		}
		DateTimeOffset? dateTimeOffset2 = dateTimeOffset;
		string id = run.Id.ToString("N");
		dateTimeOffset = run.DisconnectDeadline;
		if (dateTimeOffset.HasValue)
		{
			DateTimeOffset valueOrDefault = dateTimeOffset.GetValueOrDefault();
			if (dateTimeOffset2.HasValue)
			{
				DateTimeOffset value = valueOrDefault;
				dateTimeOffset = dateTimeOffset2;
				if (!(value < dateTimeOffset))
				{
					goto IL_01ea;
				}
			}
			dateTimeOffset2 = valueOrDefault;
		}
		goto IL_01ea;
		IL_01ea:
		bool flag = townReturns.Keys.Any<(string, long)>(((string Run, long Character) k) => k.Run == id) || apocalypseCampReturns.Keys.Any<(string, long)>(((string Run, long Character) k) => k.Run == id);
		if (flag)
		{
			dateTimeOffset2 = Clock.GetUtcNow().AddSeconds(1.0);
		}
		if (!dateTimeOffset2.HasValue || (run.Closed && !flag))
		{
			timers.Remove(id);
		}
		else if (OperationGate != null && !stopping.IsCancellationRequested)
		{
			timers[id] = dateTimeOffset2.Value;
			if (timerLoop == null)
			{
				timerLoop = Tick();
			}
		}
	}

	private async Task Tick()
	{
		using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100L), Clock);
		_ = 4;
		try
		{
			while (await timer.WaitForNextTickAsync(stopping.Token))
			{
				await OperationGate.WaitAsync(stopping.Token);
				try
				{
					await RetryRecruitmentReturns(stopping.Token);
					await RetryDepartures(stopping.Token);
					string[] array = (from t in timers
						where t.Value <= Clock.GetUtcNow()
						select t.Key).ToArray();
					foreach (string id in array)
					{
						Cn115PartyDirectory.Snapshot snapshot = parties.FindRun(id);
						if ((object)snapshot == null)
						{
							timers.Remove(id);
							continue;
						}
						try
						{
							await AdvanceParty(snapshot, stopping.Token);
						}
						catch (Exception ex) when (!(ex is OperationCanceledException))
						{
							log.Write(ProtocolLogLevel.Warn, "LEGION", "Preparation timer " + id + ": " + ex.Message, 0L);
						}
					}
				}
				finally
				{
					OperationGate.Release();
				}
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
		}
	}

	private async Task Broadcast(Cn115PartyDirectory.Snapshot party, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			if (member.Connection != null && !member.Connection.Disconnected.IsCancellationRequested && member.Connection.Session.State == SessionState.CharacterSelected && member.Connection.Session.AccountId == member.Account && member.Connection.Session.SelectedCharacterId == member.Character)
			{
				await SendMember(member.Connection, category, opcode, body, ct);
			}
		}
	}

	private async Task SendMember(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		try
		{
			await Send(c, category, opcode, body, ct);
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "LEGION", $"Committed state retained after N/S{opcode} send failure: {ex.Message}", c.ConnectionId);
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		if (timerLoop != null)
		{
			await timerLoop;
		}
		timers.Clear();
		townReturns.Clear();
		apocalypseCampReturns.Clear();
		recruitmentReturns.Clear();
		departures.Clear();
		battles.Clear();
		presentations.Clear();
		potionViews.Clear();
		stopping.Dispose();
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		bool flag;
		switch (opcode)
		{
		case 2252:
		case 2254:
		case 2255:
		case 2314:
		case 2467:
		case 2565:
		case 2655:
		case 2864:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		int num;
		if (flag)
		{
			num = 16;
		}
		else
		{
			int num2;
			if ((opcode == 2563 || opcode == 2568) ? true : false)
			{
				num2 = 8;
			}
			else
			{
				int num3;
				if (opcode == 2253)
				{
					num3 = 8;
				}
				else
				{
					bool flag2 = ((opcode == 2059 || opcode == 2062) ? true : false);
					num3 = (flag2 ? 16 : LegionCommandCn115.BlockSize(opcode));
				}
				num2 = num3;
			}
			num = num2;
		}
		int num4 = num;
		byte[] array = new byte[(body.Length + num4 - 1) / num4 * num4];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 legion {(char)((category == 0) ? 78 : 83)}{opcode}", ct);
	}

	public Task ReturnToSelectionAsync(GameConnectionState c, ushort sequence, CancellationToken ct)
	{
		return DepartExplicitlyAsync(c, sequence, "selection", ct);
	}

	public Task ExitGameAsync(GameConnectionState c, ushort sequence, CancellationToken ct)
	{
		return DepartExplicitlyAsync(c, sequence, "exit", ct);
	}

	private async Task DepartExplicitlyAsync(GameConnectionState c, ushort sequence, string request, CancellationToken ct)
	{
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null && c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long character = accountId.GetValueOrDefault();
					SavedSpecialDungeon saved = counters.Find(account, character);
					if ((object)saved != null)
					{
						snapshot = parties.PaidRuns().SingleOrDefault((Cn115PartyDirectory.Snapshot p) => p.RunId == saved.RunId && SupportedMode(p.Options.Mode) && p.Members.Any((Cn115PartyDirectory.Member m) => m.Account == account && m.Character == character));
					}
				}
			}
		}
		if ((object)snapshot == null || !SupportedMode(snapshot.Options.Mode))
		{
			return;
		}
		Cn115PartyDirectory.Member member = snapshot.Members.Single((Cn115PartyDirectory.Member m) => m.Account == c.Session.AccountId && m.Character == c.Session.SelectedCharacterId);
		string runId = snapshot.RunId;
		if (runId != null)
		{
			SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
			DateTimeOffset now = Clock.GetUtcNow();
			LegionRun legionRun = runs.Find(actor, runId, now);
			LegionRun.Member member2 = legionRun.Members.Single((LegionRun.Member m) => m.Account == member.Account && m.Character == member.Character);
			long departureConnection = (legionRun.Owns(member.Account, member.Character, c.ConnectionId) ? c.ConnectionId : 0);
			if (departureConnection == 0L && (member2.Connection != 0L || !member2.DisconnectedAt.HasValue || member2.Expired))
			{
				return;
			}
			string text = $"{request}-leave:{process}:{c.ConnectionId}:{sequence}";
			if ((object)runs.Execute(actor, runId, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
			{
				if (!next.LeaveForSelection(member.Account, member.Character, departureConnection, now))
				{
					throw new InvalidDataException("Selection departure changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Selection departure was not persisted");
			}
			LegionRun legionRun2 = runs.Find(actor, runId, now);
			Cn115PartyDirectory.Snapshot snapshot2 = parties.PruneRun(runId, legionRun2.Leader, legionRun2.ActiveMembers.Select((LegionRun.Member m) => m.Character).ToHashSet());
			ReleaseRuntime(snapshot2, legionRun2);
			Schedule(snapshot2, legionRun2);
			if (snapshot2.Members.Length != 0 && PublishParty != null)
			{
				await PublishParty(snapshot2, ct);
			}
		}
		else
		{
			Cn115PartyDirectory.Snapshot snapshot3 = parties.Leave(c);
			if ((object)snapshot3 != null && PublishParty != null)
			{
				await PublishParty(snapshot3, ct);
			}
		}
		log.Write(ProtocolLogLevel.Info, "LEGION", "Explicit " + request + " released this party member; paid usage retained", c.ConnectionId);
	}

	public bool CanEnterWaitingRoom(GameConnectionState c, uint town, uint area)
	{
		PvfLegionCatalog.Definition[] array = catalog.Definitions.Values.Where((PvfLegionCatalog.Definition rule) => rule.Waiting.Town == town && rule.Waiting.Index == area).ToArray();
		if (array.Length == 0)
		{
			return true;
		}
		Cn115PartyDirectory.Snapshot party = parties.Find(c);
		if ((object)party != null && !party.Closing && party.Server == c.Cn115ServerNo && party.Channel == c.Cn115ChannelNo)
		{
			return array.Any((PvfLegionCatalog.Definition rule) => rule.Name == Cn115LegionState.Content(party.Options.Mode));
		}
		return false;
	}

	public async Task<bool> TryLeaveRecruitmentAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long valueOrDefault = default(long);
		int num;
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId.HasValue)
		{
			long? selectedCharacterId = c.Session.SelectedCharacterId;
			if (selectedCharacterId.HasValue)
			{
				valueOrDefault = selectedCharacterId.GetValueOrDefault();
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				num = ((cn115KeyMaterial == null || cn115KeyMaterial.Length != 334) ? 1 : 0);
				goto IL_00bf;
			}
		}
		num = 1;
		goto IL_00bf;
		IL_00bf:
		bool flag = (byte)num != 0;
		if (!flag)
		{
			int length = frame.Length;
			bool flag2 = ((length == 13 || length == 21) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		if (departures.ContainsKey(c))
		{
			await RetryDepartures(ct);
			return true;
		}
		if (leaveReceipts.TryGetValue(c, out LeaveReceipt value) && value == new LeaveReceipt(valueOrDefault, num2))
		{
			await SendLeaveAck(c, ct);
			return true;
		}
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null || !SupportedMode(snapshot.Options.Mode))
		{
			return false;
		}
		PvfLegionCatalog.Definition definition = catalog.Definitions[Cn115LegionState.Content(snapshot.Options.Mode)];
		if (snapshot.Closing || c.QuestAdventure != null || adventure == null || (c.QuestTownId != definition.Recruiting.Town && c.QuestTownId != definition.Waiting.Town))
		{
			return true;
		}
		Cn115PartyDirectory.Member member = snapshot.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c);
		string runId = snapshot.RunId;
		if (runId != null)
		{
			SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
			DateTimeOffset now = Clock.GetUtcNow();
			LegionRun legionRun = runs.Find(actor, runId, now);
			if (legionRun == null || !legionRun.LeaveCamp(member.Account, member.Character, c.ConnectionId, now))
			{
				return true;
			}
			string text = $"camp-leave:{process}:{c.ConnectionId}:{num2}";
			if ((object)runs.Execute(actor, runId, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
			{
				if (!next.LeaveCamp(member.Account, member.Character, c.ConnectionId, now))
				{
					throw new InvalidDataException("Camp departure changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return true;
			}
			legionRun = runs.Find(actor, runId, now);
			Cn115PartyDirectory.Snapshot party = parties.PruneRun(runId, legionRun.Leader, legionRun.ActiveMembers.Select((LegionRun.Member m) => m.Character).ToHashSet());
			ReleaseRuntime(party, legionRun);
			Schedule(party, legionRun);
		}
		else
		{
			parties.Leave(c);
		}
		leaveReceipts.Remove(c);
		leaveReceipts.Add(c, new LeaveReceipt(valueOrDefault, num2));
		departures.Add(c, new Departure(snapshot, member));
		if (OperationGate != null && !stopping.IsCancellationRequested && timerLoop == null)
		{
			timerLoop = Tick();
		}
		await RetryDepartures(ct);
		return true;
	}

	private static Task SendLeaveAck(GameConnectionState c, CancellationToken ct)
	{
		byte[] array = new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
		return c.Sink.SendAsync(GamePacketCn115.Seal(1, 13, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 13, array, encrypt: true)), "CN115 legion S13", ct);
	}

	private async Task RetryDepartures(CancellationToken ct)
	{
		KeyValuePair<GameConnectionState, Departure>[] array = departures.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<GameConnectionState, Departure> keyValuePair = array[i];
			GameConnectionState c = keyValuePair.Key;
			Departure pending = keyValuePair.Value;
			Cn115PartyDirectory.Member member = pending.Member;
			if (c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != member.Account || c.Session.SelectedCharacterId != member.Character || (object)parties.Find(c) != null)
			{
				pending.Step = 3;
			}
			try
			{
				if (pending.Step == 0)
				{
					await SendLeaveAck(c, ct);
					pending.Step++;
				}
				if (pending.Step == 1)
				{
					await SendBattleState(c, 9, PartyCn115.EncodeDisband(pending.Party.Id, pending.Party.Server, pending.Party.Channel), ct);
					pending.Step++;
				}
				if (pending.Step == 2)
				{
					string key = Cn115LegionState.Content(pending.Party.Options.Mode);
					await adventure.ReturnLegionCampAsync(member, catalog.Definitions[key].Recruiting, ct);
					pending.Step++;
				}
				Cn115PartyDirectory.Snapshot remaining = (from m in pending.Party.Members
					where m.Character != member.Character && m.Connection != null
					select parties.Find(m.Connection)).FirstOrDefault((Cn115PartyDirectory.Snapshot p) => p?.Id == pending.Party.Id);
				if ((object)remaining != null)
				{
					if (PublishParty != null)
					{
						await PublishParty(remaining, ct);
					}
					string runId = remaining.RunId;
					if (runId != null && runId == pending.Party.RunId)
					{
						LegionRun legionRun = runs.Find(new SpecialDungeonOwner(member.Account, member.Character), runId, Clock.GetUtcNow());
						if (legionRun != null)
						{
							await Broadcast(remaining, 0, Cn115LegionState.Notification(legionRun), Cn115LegionState.Build(legionRun), ct);
						}
					}
				}
				departures.Remove(c);
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Recruitment departure retained for retry: " + ex.Message, c.ConnectionId);
			}
		}
	}

	private async Task<(Cn115PartyDirectory.Snapshot Party, LegionRun Run)> ExpireMembers(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		if (!LegionRun.Restore(catalog.Definitions[run.Content], run.Capture(), now, disconnect: false).ExpireDisconnected(now))
		{
			return (Party: party, Run: run);
		}
		string id = run.Id.ToString("N");
		SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(party.RunOwner.Account, party.RunOwner.Character);
		long revision = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, id).Revision;
		string text = $"expire:{revision}";
		if ((object)runs.Execute(specialDungeonOwner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
		{
			if (!next.ExpireDisconnected(now))
			{
				throw new InvalidDataException("Legion disconnect deadline changed");
			}
			return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return (Party: party, Run: run);
		}
		run = runs.Find(specialDungeonOwner, id, now);
		HashSet<long> expired = (from m in run.Members
			where m.Expired
			select m.Character).ToHashSet();
		party = parties.PruneRun(id, run.Leader, run.ActiveMembers.Select((LegionRun.Member m) => m.Character).ToHashSet());
		if (battles.TryGetValue(id, out LegionBattle value))
		{
			LegionBattle.Participant[] array = value.Members.Where((LegionBattle.Participant m) => expired.Contains(m.Character)).ToArray();
			foreach (LegionBattle.Participant participant in array)
			{
				if (participant.Connection.QuestAdventure == participant.State)
				{
					participant.Connection.QuestAdventure = null;
				}
				value.Roster.Remove(participant);
			}
		}
		potionViews.RemoveWhere(((string Run, long Attempt, long Character, long Connection) k) => k.Run == id && expired.Contains(k.Character));
		(string, long, long, long)[] array2 = presentations.Keys.Where<(string, long, long, long)>(((string Run, long Attempt, long Character, long Connection) k) => k.Run == id && expired.Contains(k.Character)).ToArray();
		foreach ((string, long, long, long) key in array2)
		{
			presentations.Remove(key);
		}
		if (party.Members.Length != 0)
		{
			if (PublishParty != null)
			{
				await PublishParty(party, ct);
			}
			await Broadcast(party, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
		}
		return (Party: party, Run: run);
	}

	public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
	{
		string text = Cn115LegionState.Content(request.Mode);
		if (text != null && SupportedMode(request.Mode) && (request.Action != 1 || parties.Find(c)?.RunId == null))
		{
			ValidateWeeklyEntryEligibility(c, text);
			if (text == "Ispins")
			{
				ValidateIspinsEligibility(c);
			}
		}
	}

	private void ValidateWeeklyEntryEligibility(GameConnectionState c, string content)
	{
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if ((object)characters.Find(valueOrDefault, valueOrDefault2) != null)
					{
						PvfLegionCatalog.Definition definition = catalog.Definitions[content];
						string period = Period(content, Clock.GetUtcNow());
						if (!runs.Access.IgnoreWeeklyEntryLimits && counters.Usage(valueOrDefault, valueOrDefault2, "legion:" + content, period, "entry", -1) >= definition.WeeklyEntries)
						{
							throw new InvalidDataException("Legion weekly entries are exhausted before recruitment");
						}
						return;
					}
				}
			}
		}
		throw new InvalidDataException("Legion recruitment requires its owned character");
	}

	private void ValidateIspinsEligibility(GameConnectionState c)
	{
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long account = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long character = accountId.GetValueOrDefault();
					if ((object)characters.Find(account, character) != null)
					{
						PvfLegionCatalog.Definition rule = catalog.Definitions["Ispins"];
						string week = Period(rule.Name, Clock.GetUtcNow());
						if (!runs.Access.IgnoreWeeklyEntryLimits && counters.Usage(account, character, "legion:Ispins", week, "entry", -1) >= rule.WeeklyEntries)
						{
							throw new InvalidDataException("Ispins weekly entries are exhausted before recruitment");
						}
						if (!runs.Access.IgnoreRewardLimits && Enumerable.Range(0, rule.LastPhase + 1).All((int stage) => counters.Usage(account, character, "legion:Ispins", week, "reward", stage) >= rule.PhaseRewardCount))
						{
							throw new InvalidDataException("Ispins weekly phase rewards are exhausted before recruitment");
						}
						return;
					}
				}
			}
		}
		throw new InvalidDataException("Ispins recruitment requires its owned character");
	}

	public byte[] PersonalEligibility(long account, long character)
	{
		if ((object)characters.Find(account, character) == null)
		{
			throw new InvalidDataException("Missing personal legion owner");
		}
		DateTimeOffset now = Clock.GetUtcNow();
		LegionRun active = runs.Find(new SpecialDungeonOwner(account, character), null, now);
		int[] apocalypseClears = ApocalypseClearCounts(account, character, Period("Apocalypse", now));
		return LegionEligibilityCn115.Encode(SupportedContents.Select(delegate(string name)
		{
			PvfLegionCatalog.Definition rule = catalog.Definitions[name];
			string week = Period(name, now);
			ushort usedEntries = (ushort)((!runs.Access.IgnoreWeeklyEntryLimits) ? checked((ushort)Math.Min(rule.WeeklyEntries, counters.Usage(account, character, "legion:" + name, week, "entry", -1))) : 0);
			ushort[] stageRewards = (from stage in Enumerable.Range(0, rule.Stages.Length)
				select (ushort)((!runs.Access.IgnoreRewardLimits) ? checked((ushort)Math.Min(rule.PhaseRewardCount, Math.Max(counters.Usage(account, character, "legion:" + name, week, "reward", stage), (name == "Apocalypse") ? apocalypseClears[stage] : 0))) : 0)).ToArray();
			int[] order = ((active != null && !active.Closed && active.Content == name) ? active.Capture().Order : Array.Empty<int>());
			return new LegionEligibilityCn115.Entry(LegionPartyCn115.Find(Cn115LegionState.Mode(name)).CommandContent, usedEntries, stageRewards, order);
		}).ToArray());
	}

	private int[] ApocalypseClearCounts(long account, long character, string week)
	{
		int[] array = new int[6];
		foreach (byte[] item in counters.OwnedPayloads(account, character, "legion:Apocalypse"))
		{
			LegionRun.Checkpoint checkpoint = JsonSerializer.Deserialize<LegionRunStore.Envelope>(item)?.State ?? throw new InvalidDataException("Missing owned Apocalypse history");
			if (!(checkpoint.Content != "Apocalypse"))
			{
				LegionRun.ApocalypseProgress apocalypse = checkpoint.Apocalypse;
				if ((object)apocalypse != null)
				{
					uint[] phaseMarks = apocalypse.PhaseMarks;
					if (phaseMarks != null && phaseMarks.Length == 6 && checkpoint.Members.Any((LegionRun.Member m) => m.Account == account && m.Character == character))
					{
						LegionRun.ClearedStage[] clears = checkpoint.Clears;
						foreach (LegionRun.ClearedStage clearedStage in clears)
						{
							int num2 = Array.IndexOf(checkpoint.Order, clearedStage.Index);
							bool flag = num2 < 0 || num2 >= 6;
							if (!flag)
							{
								int index = clearedStage.Index;
								bool flag2 = ((index < 0 || index >= 6) ? true : false);
								flag = flag2;
							}
							if (flag || apocalypse.PhaseMarks[num2] == 0)
							{
								throw new InvalidDataException("Apocalypse clear lacks its saved phase mark");
							}
							if (Period("Apocalypse", DateTimeOffset.FromUnixTimeSeconds(apocalypse.PhaseMarks[num2])) == week)
							{
								array[clearedStage.Index]++;
							}
						}
						continue;
					}
				}
			}
			throw new InvalidDataException("Apocalypse history owner differs from its ledger");
		}
		return array;
	}

	public async Task ObserveEligibilityAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					EligibilityView orCreateValue = eligibilityViews.GetOrCreateValue(c);
					if (orCreateValue.Account != valueOrDefault || orCreateValue.Character != valueOrDefault2)
					{
						orCreateValue.Account = valueOrDefault;
						orCreateValue.Character = valueOrDefault2;
						orCreateValue.Ready = false;
						orCreateValue.Body = null;
					}
					bool changed = false;
					if (frame.Length >= 13 && frame.Span[0] == 1)
					{
						ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1));
						if (num == 4)
						{
							orCreateValue.Ready = false;
							orCreateValue.Body = null;
						}
						if (num == 35 && frame.Length == 21 && c.TutorialReturnSent && c.QuestAdventure == null)
						{
							orCreateValue.Ready = true;
						}
						bool flag;
						switch (num)
						{
						case 12:
						case 13:
						case 72:
						case 2043:
						case 2044:
						case 2046:
							flag = true;
							break;
						default:
							flag = false;
							break;
						}
						changed = flag;
					}
					await PublishEligibility(c, changed, ct);
					Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
					if ((object)snapshot == null)
					{
						return;
					}
					foreach (Cn115PartyDirectory.Member item in snapshot.Members.Where((Cn115PartyDirectory.Member m) => m.Connection != null && m.Connection != c))
					{
						await PublishEligibility(item.Connection, changed, ct);
					}
					return;
				}
			}
		}
		eligibilityViews.Remove(c);
	}

	private async Task PublishEligibility(GameConnectionState c, bool changed, CancellationToken ct)
	{
		if (!eligibilityViews.TryGetValue(c, out EligibilityView view) || !view.Ready || c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != view.Account || c.Session.SelectedCharacterId != view.Character)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.QuestAdventure != null || !c.TutorialReturnSent)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		if (!changed && view.Body != null && now < view.NextRefresh)
		{
			return;
		}
		byte[] body = PersonalEligibility(view.Account, view.Character);
		if (view.Body != null && ((ReadOnlySpan<byte>)body.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)view.Body))
		{
			view.NextRefresh = now.AddSeconds(5.0);
			return;
		}
		try
		{
			await Send(c, 0, 2254, body, ct);
			view.Body = body;
			view.NextRefresh = now.AddSeconds(5.0);
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "LEGION", "Personal eligibility projection will retry: " + ex.Message, c.ConnectionId);
		}
	}

	private async Task CompleteForestHardIntermediate(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = new SpecialDungeonOwner(party.RunOwner.Account, party.RunOwner.Character);
		string id = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		if (run.State == LegionRun.RunState.Defeated)
		{
			DateTimeOffset value = now;
			DateTimeOffset? clearReadyAt = run.ClearReadyAt;
			if (value < clearReadyAt)
			{
				Schedule(party, run);
				return;
			}
			string text = $"forest-hard-clear:{run.Phase}:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
			{
				if (!next.CompleteForestHardIntermediate(now))
				{
					throw new InvalidDataException("Forest hard intermediate victory changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = runs.Find(owner, id, now);
		}
		if (run.State == LegionRun.RunState.PhaseComplete)
		{
			Schedule(party, run);
			Cn115PartyDirectory.Member[] members = party.Members;
			foreach (Cn115PartyDirectory.Member member in members)
			{
				GameConnectionState c = member.Connection;
				if (c == null || c.Disconnected.IsCancellationRequested || !run.Owns(member.Account, member.Character, c.ConnectionId))
				{
					continue;
				}
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure == null || !questAdventure.Loaded)
				{
					continue;
				}
				LegionBattle legion = questAdventure.Legion;
				if (legion == null || legion.RunId != id || legion.Attempt != run.Attempt)
				{
					continue;
				}
				questAdventure.Settled = true;
				if (!View(run, c).PhaseState)
				{
					try
					{
						await Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.PhaseClear(run), ct);
						View(run, c).PhaseState = true;
					}
					catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
					{
					}
				}
			}
			if (run.ActiveMembers.Any(delegate(LegionRun.Member member3)
			{
				GameConnectionState gameConnectionState = party.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Character == member3.Character)?.Connection;
				return gameConnectionState == null || gameConnectionState.Disconnected.IsCancellationRequested || !run.Owns(member3.Account, member3.Character, gameConnectionState.ConnectionId) || !View(run, gameConnectionState).PhaseState;
			}))
			{
				return;
			}
			string text2 = $"forest-hard-next:{run.Phase}:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun next)
			{
				if (!next.AdvanceForestHardIntermediate(next.Leader))
				{
					throw new InvalidDataException("Forest hard continuous stage changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = runs.Find(owner, id, now);
		}
		if (run.State == LegionRun.RunState.Ready && run.Phase > 0)
		{
			Cn115PartyDirectory.Member[] members = party.Members;
			foreach (Cn115PartyDirectory.Member member2 in members)
			{
				GameConnectionState c = member2.Connection;
				if (c != null && !c.Disconnected.IsCancellationRequested && run.Owns(member2.Account, member2.Character, c.ConnectionId) && !View(run, c).NextPhaseState)
				{
					try
					{
						await Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
						View(run, c).NextPhaseState = true;
					}
					catch (Exception ex2) when (ex2 is IOException || (ex2 is OperationCanceledException && !ct.IsCancellationRequested))
					{
					}
				}
			}
		}
		Schedule(party, run);
	}

	private int? PotionMaximum(LegionRun run, PvfDungeonPotionCatalog rules)
	{
		if ((object)run.Apocalypse != null && run.Phase == 0 && run.Stage.Boss == 0 && !rules.Dungeons.ContainsKey(run.Stage.Dungeon))
		{
			return null;
		}
		return PvfLegionOperation.PotionLimit(catalog.Definitions[run.Content], run, rules.Limit(run.Stage.Dungeon));
	}

	private LegionRun OwnedBattle(GameConnectionState c, QuestAdventureState state)
	{
		LegionRun run = OwnedBattleScene(c, state);
		if (run.State != LegionRun.RunState.Fighting)
			throw new InvalidDataException("Legion life/use belongs to another battle");
		return run;
	}

	private LegionRun OwnedBattleScene(GameConnectionState c, QuestAdventureState state)
	{
		LegionBattle legionBattle = state.Legion ?? throw new InvalidDataException("Missing legion battle");
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		LegionRun legionRun = RequiredRun(owner, legionBattle.RunId, c.ConnectionId);
		if (c.QuestAdventure != state || legionRun.Attempt != legionBattle.Attempt || !legionBattle.Members.Any((LegionBattle.Participant p) => p.Connection == c && p.State == state && p.Account == owner.Account && p.Character == owner.Character))
		{
			throw new InvalidDataException("Legion life/use belongs to another battle");
		}
		return legionRun;
	}

	public void RecordDeath(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		LegionRun run = OwnedBattle(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character)
		{
			throw new InvalidDataException("Legion death belongs to another member");
		}
		string key = $"death:{run.Attempt}:{owner.Character}:{death.Generation}";
		if ((object)runs.Execute(owner, run.Id.ToString("N"), key, JsonSerializer.SerializeToUtf8Bytes(death), Clock.GetUtcNow(), delegate(LegionRun next)
		{
			if (!next.Died(owner.Character, run.Attempt, new LegionRun.Life(death.Generation, Dead: true, death.X, death.Y)))
			{
				throw new InvalidDataException("Legion death changed");
			}
			return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			throw new InvalidDataException("Legion death checkpoint conflict");
		}
	}

	public SpecialDungeonCheckpoint PrepareRevive(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife death)
	{
		LegionRun run = OwnedBattle(c, state);
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		if (death.Character != owner.Character)
		{
			throw new InvalidDataException("Legion revive belongs to another member");
		}
		int maximum = PvfLegionOperation.CoinLimit(catalog.Definitions[run.Content], run, state.Legion.Rules.CoinLimit);
		return runs.PrepareBattleUse(owner, run.Id.ToString("N"), Clock.GetUtcNow(), (LegionRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.Revive(owner.Character, run.Attempt, death.Generation, maximum));
	}

	public SpecialDungeonCheckpoint? PreparePotion(GameConnectionState c, uint item)
	{
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure == null || questAdventure.Legion == null)
		{
			return null;
		}
		LegionRun run = OwnedBattle(c, questAdventure);
		if (!questAdventure.Loaded || questAdventure.Clear || questAdventure.Settled || questAdventure.DeferredLayerMove)
		{
			throw new InvalidDataException("Legion is not ready for item use");
		}
		PvfDungeonPotionCatalog pvfDungeonPotionCatalog = PotionRules ?? throw new InvalidDataException("Legion potion catalog is unavailable");
		if (!pvfDungeonPotionCatalog.Items.Contains(item))
		{
			return null;
		}
		int? num = PotionMaximum(run, pvfDungeonPotionCatalog);
		if (num.HasValue)
		{
			int maximum = num.GetValueOrDefault();
			SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
			return runs.PrepareBattleUse(owner, run.Id.ToString("N"), Clock.GetUtcNow(), (LegionRun next) => next.Owns(owner.Account, owner.Character, c.ConnectionId) && next.UsePotion(owner.Character, run.Attempt, maximum));
		}
		return null;
	}

	public async Task NotifyLifeAsync(GameConnectionState c, QuestAdventureState state, DungeonCharacterLife life, CancellationToken ct)
	{
		LegionBattle legion = state.Legion;
		LegionRun run = RequiredRun(new SpecialDungeonOwner(c.Session.AccountId.Value, life.Character), legion.RunId, c.ConnectionId);
		byte[] packet = CharacterLifeCn115.State(checked((ushort)life.Character), !life.Dead, life.X, life.Y);
		foreach (LegionBattle.Participant p in legion.Members.Where((LegionBattle.Participant participant) => participant.State.Room == state.Room && participant.State.Layer == state.Layer && participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				await SendBattleState(p.Connection, 32, packet, ct);
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed life retained after transport failure: " + ex.Message, p.Connection.ConnectionId);
			}
		}
	}

	public async Task LoadedAsync(GameConnectionState c, QuestAdventureState state, CancellationToken ct)
	{
		LegionBattle battle = state.Legion;
		SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
		LegionRun run = RequiredRun(owner, battle.RunId, c.ConnectionId);
		if (run.Attempt != battle.Attempt)
		{
			return;
		}
		if (state.Clear)
		{
			pendingBossQuests.Add((battle.RunId, battle.Attempt, owner.Character, c.ConnectionId));
			await RetryBossQuests(run, ct);
		}
		if (run.State == LegionRun.RunState.Fighting)
		{
			await SendBattleState(c, 1474, LegionBattleCn115.Timer(battle.Rules.TimeoutSeconds, run.EnteredAt.Value), ct);
		}
		foreach (LegionBattle.Participant item in battle.Members.Where((LegionBattle.Participant p) => p.State.Room == state.Room && p.State.Layer == state.Layer))
		{
			LegionRun.Life life = run.MemberLife(item.Character);
			if ((object)life != null)
			{
				await SendBattleState(c, 32, CharacterLifeCn115.State(checked((ushort)item.Character), run.State == LegionRun.RunState.Result || !life.Dead, life.X, life.Y), ct);
			}
		}
		LegionRun.RunState state2 = run.State;
		if ((state2 == LegionRun.RunState.Result || state2 == LegionRun.RunState.PhaseComplete) ? true : false)
		{
			await AdvanceAsync(c, ct);
		}
		else
		{
			if (PotionRules == null || ((object)run.Apocalypse != null && run.State == LegionRun.RunState.Ready))
			{
				return;
			}
			(string RunId, long Attempt, long Character, long ConnectionId) key = (RunId: battle.RunId, Attempt: battle.Attempt, Character: owner.Character, ConnectionId: c.ConnectionId);
			if (!potionViews.Contains(key))
			{
				int? num = PotionMaximum(run, PotionRules);
				byte[] array = new byte[4];
				Span<byte> destination = array;
				int value;
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					value = Math.Max(0, valueOrDefault - run.PotionsUsed(owner.Character));
				}
				else
				{
					value = 0;
				}
				BinaryPrimitives.WriteInt32LittleEndian(destination, value);
				await SendBattleState(c, 1584, array, ct);
				potionViews.Add(key);
			}
		}
	}

	private static Task SendBattleState(GameConnectionState c, ushort opcode, byte[] body, CancellationToken ct)
	{
		byte[] array = new byte[(body.Length + 15) / 16 * 16];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(0, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true)), $"CN115 legion N{opcode}", ct);
	}

	public void Recover()
	{
		if (recovered)
		{
			return;
		}
		if (adventure == null || Awards == null || OperationGate == null)
		{
			throw new InvalidOperationException("Legion recovery requires its completed runtime composition");
		}
		string[] supportedContents = SupportedContents;
		foreach (string content in supportedContents)
		{
			LegionRun[] array = runs.RecoverOpen(content, Clock.GetUtcNow());
			foreach (LegionRun legionRun in array)
			{
				LegionRun.RecruitmentState recruitmentState = legionRun.Recruitment ?? throw new InvalidDataException("Open legion has no saved recruitment");
				LegionRun.Member member = legionRun.Members.First();
				Cn115PartyDirectory.Snapshot party = parties.RestoreDormantRun(legionRun.Id.ToString("N"), new Cn115PartyDirectory.SavedMember(member.Account, member.Character, member.Seat), recruitmentState.Server, recruitmentState.Channel, legionRun.Leader, recruitmentState.Options, legionRun.ActiveMembers.Select((LegionRun.Member m) => new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
				Schedule(party, legionRun);
			}
		}
		recovered = true;
	}

	public async Task ReconcileAsync(GameConnectionState connection, CancellationToken ct)
	{
		pendingBossQuests.RemoveWhere(((string Run, long Attempt, long Character, long Connection) k) => !battles.ContainsKey(k.Run));
		await RetryRecruitmentReturns(ct);
		await RetryDepartures(ct);
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (Cn115PartyDirectory.Snapshot party in from p in parties.PaidRuns()
			where SupportedMode(p.Options.Mode)
			select p)
		{
			string runId = party.RunId;
			Cn115PartyDirectory.SavedMember runOwner = party.RunOwner;
			SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(runOwner.Account, runOwner.Character);
			LegionRun run = runs.Find(specialDungeonOwner, runId, now);
			if (run == null)
			{
				continue;
			}
			if (run.Closed)
			{
				await RetryTownReturns(party, run, ct);
				ReleaseRuntime(party, run);
				continue;
			}
			foreach (LegionRun.Member member in run.Members.Where((LegionRun.Member m) => m.Connection > 0))
			{
				GameConnectionState connection2 = party.Members.Single((Cn115PartyDirectory.Member m) => m.Account == member.Account && m.Character == member.Character).Connection;
				if (connection2 == null || connection2.ConnectionId != member.Connection || connection2.Disconnected.IsCancellationRequested || connection2.Session.State != SessionState.CharacterSelected || connection2.Session.AccountId != member.Account || connection2.Session.SelectedCharacterId != member.Character)
				{
					long revision = counters.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, runId).Revision;
					string text = $"disconnect:{process}:{member.Character}:{member.Connection}:{revision}";
					if ((object)runs.Execute(specialDungeonOwner, runId, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun r)
					{
						if (!r.Disconnect(member.Character, member.Connection, now))
						{
							throw new InvalidDataException("Legion disconnect changed");
						}
						return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
					}) == null)
					{
						throw new InvalidDataException("Legion disconnect was not persisted");
					}
				}
			}
			await RetryBossQuests(runs.Find(specialDungeonOwner, runId, now), ct);
			await AdvanceParty(party, ct);
		}
		if (connection.Disconnected.IsCancellationRequested || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || connection.QuestAdventure != null)
		{
			return;
		}
		SpecialDungeonOwner actor = new SpecialDungeonOwner(account, character);
		SavedSpecialDungeon saved = counters.Find(account, character);
		if ((object)saved == null || !SupportedContents.Any((string content) => saved.Content == "legion:" + content))
		{
			return;
		}
		LegionRun active = runs.Find(actor, saved.RunId, now);
		if (active.Closed)
		{
			return;
		}
		LegionRun.RecruitmentState recruitment = active.Recruitment;
		if ((object)recruitment == null || recruitment.Server != connection.Cn115ServerNo || recruitment.Channel != connection.Cn115ChannelNo || connection.QuestTownId != catalog.Definitions[active.Content].Recruiting.Town)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot currentParty = parties.Find(connection);
		if (active.Owns(account, character, connection.ConnectionId) && currentParty?.RunId == saved.RunId)
		{
			QueueApocalypseCampRecovery(connection, currentParty, active);
			await RetryApocalypseCampRecovery(currentParty, active, ct);
			Schedule(currentParty, active);
			if (!(await RestoreBattleAsync(connection, currentParty, active, ct)))
			{
				await SendMember(connection, 0, Cn115LegionState.Notification(active), Cn115LegionState.Build(active), ct);
			}
			return;
		}
		if (Cn115LegionState.Content(recruitment.Options.Mode) != active.Content || ((object)currentParty != null && currentParty.RunId != saved.RunId))
		{
			throw new InvalidDataException("Legion recovery conflicts with current recruitment");
		}
		LegionRun.Member member2 = active.Members.Single((LegionRun.Member m) => m.Account == account && m.Character == character);
		if (member2.Expired)
		{
			return;
		}
		if (!member2.DisconnectedAt.HasValue && member2.Connection != connection.ConnectionId)
		{
			throw new InvalidDataException("Legion recovery is still owned by another connection");
		}
		Cn115PartyDirectory.Snapshot restored = parties.RestoreRun(connection, saved.RunId, recruitment.Server, recruitment.Channel, active.Leader, recruitment.Options, active.ActiveMembers.Select((LegionRun.Member m) => new Cn115PartyDirectory.SavedMember(m.Account, m.Character, m.Seat)).ToArray());
		if (!active.Owns(account, character, connection.ConnectionId))
		{
			string text2 = $"reconnect:{process}:{character}:{connection.ConnectionId}:{member2.DisconnectedAt.Value.UtcTicks}";
			if ((object)runs.Execute(actor, saved.RunId, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun r)
			{
				if (!r.Reconnect(account, character, connection.ConnectionId))
				{
					throw new InvalidDataException("Legion reconnect changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				throw new InvalidDataException("Legion reconnect was not persisted");
			}
		}
		active = runs.Find(actor, saved.RunId, now);
		QueueApocalypseCampRecovery(connection, restored, active);
		await RetryApocalypseCampRecovery(restored, active, ct);
		Schedule(restored, active);
		if (PublishParty != null)
		{
			await PublishParty(restored, ct);
		}
		if (!(await RestoreBattleAsync(connection, restored, active, ct)))
		{
			await SendMember(connection, 0, Cn115LegionState.Notification(active), Cn115LegionState.Build(active), ct);
		}
		await AdvanceParty(restored, ct);
	}

	private async Task<bool> RestoreBattleAsync(GameConnectionState c, Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
		if ((object)apocalypse != null && apocalypse.GateCamp)
		{
			return false;
		}
		string text = run.Id.ToString("N");
		bool flag = (object)run.Apocalypse != null && run.Phase > 0 && run.State == LegionRun.RunState.Ready && battles.TryGetValue(text, out LegionBattle value) && value.Attempt == run.Attempt && value.Rules.Profile.Id != run.Stage.Dungeon;
		bool flag2 = adventure == null || battleStage == null;
		if (!flag2)
		{
			bool flag3 = !flag;
			if (flag3)
			{
				bool flag4;
				switch (run.State)
				{
				case LegionRun.RunState.Fighting:
				case LegionRun.RunState.Defeated:
				case LegionRun.RunState.Result:
				case LegionRun.RunState.PhaseComplete:
					flag4 = true;
					break;
				default:
					flag4 = false;
					break;
				}
				flag3 = !flag4;
			}
			flag2 = flag3;
		}
		if (flag2 || run.Capture().Acknowledgements.Contains(c.Session.SelectedCharacterId.Value))
		{
			return false;
		}
		if (!battles.TryGetValue(text, out LegionBattle value2))
		{
			if (run.State == LegionRun.RunState.Fighting)
			{
				throw new InvalidDataException("Live legion room is missing");
			}
			Cn115PartyDirectory.Member member = party.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c);
			c.NextOrdinaryMonster = Math.Max(c.NextOrdinaryMonster, checked((int)party.Members.Max((Cn115PartyDirectory.Member m) => m.Character) + 1));
			value2 = adventure.PrepareLegion(party with
			{
				Leader = member.Character,
				Members = new Cn115PartyDirectory.Member[1] { member }
			}, battleStage(run.Stage), text, run.Attempt);
			value2.Roster.Clear();
			battles.Add(text, value2);
			int room;
			for (room = 0; room < value2.Rules.Profile.Rooms.Length; room++)
			{
				QuestAdventureRoom[] array = value2.Rules.Profile.Rooms[room].Scenes.ToArray();
				for (int num = 0; num < array.Length; num++)
				{
					Dictionary<(int, int), HashSet<ushort>> deaths = value2.Deaths;
					(int, int) key = (room, num - 1);
					IEnumerable<ushort> first = array[num].Map.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
					IEnumerable<ushort> second;
					if (num != 0)
					{
						IEnumerable<ushort> enumerable = Array.Empty<ushort>();
						second = enumerable;
					}
					else
					{
						second = from m in value2.Monsters
							where m.Room == room
							select m.Actor;
					}
					deaths[key] = first.Concat(second).ToHashSet();
				}
			}
		}
		LegionBattle.Participant participant = Cn115QuestAdventure.RebindLegion(value2, party.Members.Single((Cn115PartyDirectory.Member m) => m.Connection == c), run);
		checked
		{
			if ((object)run.Apocalypse != null)
			{
				PvfLegionCatalog.Area waiting = catalog.Definitions[run.Content].Waiting;
				c.QuestTownId = (uint)waiting.Town;
				c.QuestTownArea = (uint)waiting.Index;
				c.QuestTownX = (ushort)waiting.X;
				c.QuestTownY = (ushort)waiting.Y;
				if (flag)
				{
					participant.State.Settled = true;
				}
			}
			await adventure.EnterLegionAsync(participant, ct, () => Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.SceneEntry(run), ct));
			return true;
		}
	}

	private async Task RetryBattleEntryAsync(LegionRun run, CancellationToken ct)
	{
		if (adventure == null || !battles.TryGetValue(run.Id.ToString("N"), out LegionBattle value))
		{
			return;
		}
		foreach (LegionBattle.Participant p in value.Members.Where((LegionBattle.Participant participant) => (!participant.EntrySent || !participant.RoomSent || participant.DeferredEntryResponse != null) && participant.Connection.QuestAdventure == participant.State && !participant.Connection.Disconnected.IsCancellationRequested && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			try
			{
				if (!p.EntrySent || p.DeferredEntryResponse != null)
				{
					await SendBattleEntryAsync(p, run, ct);
				}
				else
				{
					await adventure.SendLegionRoomAsync(p, retry: true, ct);
				}
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed scene retained for retry: " + ex.Message, p.Connection.ConnectionId);
			}
		}
	}

	private async Task ReturnBattleNavigation(GameConnectionState c, SpecialDungeonOwner owner, Cn115PartyDirectory.Snapshot party, LegionRun run, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || frame.Length != 29 || run.Leader != owner.Character)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
		if (array[0] != 1 || array[1] != 2 || array[2] > 1 || ((ReadOnlySpan<byte>)array.AsSpan(3)).IndexOfAnyExcept((byte)0) >= 0)
		{
			return;
		}
		string text = run.Id.ToString("N");
		string key = $"navigation-exit:{process}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		SpecialDungeonCommitResult specialDungeonCommitResult = counters.FindReceipt(owner.Account, owner.Character, text, key, array);
		if ((object)specialDungeonCommitResult == null)
		{
			QuestAdventureState scene = c.QuestAdventure;
			if (scene == null)
			{
				return;
			}
			LegionBattle battle = scene.Legion;
			if (battle == null || battle.RunId != text || battle.Attempt != run.Attempt || !battle.Members.Any((LegionBattle.Participant m) => m.Connection == c && m.State == scene && m.Account == owner.Account && m.Character == owner.Character))
			{
				return;
			}
			bool awaitingGate = run.ApocalypseAwaitingGate;
			bool clearedScene = (object)run.Apocalypse != null && run.State == LegionRun.RunState.Ready && run.Phase > 0 && scene.Settled && battle.Rules.Profile.Id != run.Stage.Dungeon;
			if (run.State != LegionRun.RunState.Fighting && !clearedScene && !awaitingGate)
			{
				return;
			}
			byte[] metadata = new byte[12];
			BinaryPrimitives.WriteInt64LittleEndian(metadata, run.Attempt);
			BinaryPrimitives.WriteInt32LittleEndian(metadata.AsSpan(8), run.Phase);
			specialDungeonCommitResult = runs.Execute(owner, text, key, array, Clock.GetUtcNow(), delegate(LegionRun next)
			{
				if (!next.Owns(owner.Account, owner.Character, c.ConnectionId) || next.Attempt != run.Attempt || next.Phase != run.Phase || (awaitingGate ? (!next.ApocalypseGateCamp(owner.Character, camp: true)) : (clearedScene ? (next.State != LegionRun.RunState.Ready) : (!next.Retreat(owner.Character, battle.Attempt)))))
				{
					throw new InvalidDataException("Owned legion navigation withdrawal changed");
				}
				return new LegionRunStore.Transition(metadata, Array.Empty<SpecialDungeonEconomy>());
			});
			if ((object)specialDungeonCommitResult == null)
			{
				return;
			}
		}
		run = RequiredRun(owner, text, c.ConnectionId);
		if (specialDungeonCommitResult.Response.Length != 12 || (run.State != LegionRun.RunState.Ready && (!run.ApocalypseAwaitingGate || !run.Apocalypse.GateCamp)) || run.Attempt != BinaryPrimitives.ReadInt64LittleEndian(specialDungeonCommitResult.Response) || run.Phase != BinaryPrimitives.ReadInt32LittleEndian(specialDungeonCommitResult.Response.AsSpan(8)))
		{
			return;
		}
		if (c.QuestAdventure == null && !townReturns.ContainsKey((text, owner.Character)))
		{
			await adventure.AcknowledgeLegionResult(c, 1, 2, ct);
			return;
		}
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			QueueTownReturn(party, member.Character, acknowledgeExit: false, abandon: false, navigationExit: true);
		}
		await RetryTownReturns(party, run, ct);
		ReleaseRuntime(party, run);
		Schedule(party, run);
	}

	private async Task PhaseSynchronization(GameConnectionState c, SpecialDungeonOwner actor, LegionRun run, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			QuestAdventureState scene = default(QuestAdventureState);
			LegionBattle battle = default(LegionBattle);
			int num;
			if (frame.Length == 21)
			{
				scene = c.QuestAdventure;
				if (scene != null && scene.Loaded)
				{
					battle = scene.Legion;
					if (battle != null && !(battle.RunId != run.Id.ToString("N")) && battle.Attempt == run.Attempt)
					{
						num = ((!battle.Members.Any((LegionBattle.Participant m) => m.Connection == c && m.State == scene && m.Character == actor.Character && m.Account == actor.Account)) ? 1 : 0);
						goto IL_014e;
					}
				}
			}
			num = 1;
			goto IL_014e;
			IL_01fa:
			LegionBattleCn115.PhaseRequest phaseRequest = LegionBattleCn115.ParsePhaseRequest(Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2059, frame.Span.Slice(13), encrypt: false));
			PvfLegionStageProfile.PhaseRecoveryRule phaseRecovery = battle.Rules.PhaseRecovery;
			if ((object)phaseRecovery != null && (phaseRequest.HpPerMille != phaseRecovery.HpPerMille || phaseRequest.MpPerMille != phaseRecovery.MpPerMille))
			{
				throw new InvalidDataException("Legion callback differs from its owned ACT rates");
			}
			PvfLegionStageProfile.PhaseRecoveryRule phaseRecovery2 = battle.Rules.PhaseRecovery;
			if ((object)phaseRecovery2 != null && phaseRecovery2.MaximumTagCount == 1)
			{
				await RecoverOwnedPhase(c, actor, run, scene, battle, phaseRequest, ct);
				return;
			}
			byte[] array = new byte[4];
			BinaryPrimitives.WriteUInt16LittleEndian(array, phaseRequest.HpPerMille);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), phaseRequest.MpPerMille);
			string key = $"phase-sync:{process}:{c.ConnectionId}:{run.Attempt}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
			SpecialDungeonCommitResult? specialDungeonCommitResult = runs.Execute(actor, battle.RunId, key, array, Clock.GetUtcNow(), delegate(LegionRun next)
			{
				if (next.Owns(actor.Account, actor.Character, c.ConnectionId) && next.Attempt == battle.Attempt)
				{
					LegionRun.Life life3 = next.MemberLife(actor.Character);
					if ((object)life3 == null || !life3.Dead)
					{
						return new LegionRunStore.Transition(LegionBattleCn115.PhaseAccepted(), Array.Empty<SpecialDungeonEconomy>());
					}
				}
				throw new InvalidDataException("Phase synchronization ownership changed");
			});
			if ((object)specialDungeonCommitResult == null)
			{
				throw new InvalidDataException("Phase synchronization checkpoint conflict");
			}
			SpecialDungeonCommitResult specialDungeonCommitResult2 = specialDungeonCommitResult;
			await SendMember(c, 1, 2059, specialDungeonCommitResult2.Response, ct);
			return;
			IL_014e:
			bool flag = (byte)num != 0;
			if (!flag)
			{
				LegionRun.RunState state = run.State;
				bool flag2 = (((uint)(state - 4) <= 1u || state == LegionRun.RunState.PhaseComplete) ? true : false);
				flag = !flag2;
			}
			if (!flag)
			{
				phaseRecovery2 = battle.Rules.PhaseRecovery;
				if ((object)phaseRecovery2 != null && phaseRecovery2.MaximumTagCount == 1)
				{
					goto IL_01fa;
				}
				DungeonCharacterLife life = scene.Life;
				if ((object)life == null || !life.Dead)
				{
					LegionRun.Life life2 = run.MemberLife(actor.Character);
					if ((object)life2 == null || !life2.Dead)
					{
						goto IL_01fa;
					}
				}
			}
			throw new InvalidDataException("Phase synchronization lacks its owned live scene");
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			await SendMember(c, 1, 2059, LegionCommandCn115.Failure(FailureCode), ct);
		}
	}

	private async Task RecoverOwnedPhase(GameConnectionState c, SpecialDungeonOwner actor, LegionRun run, QuestAdventureState scene, LegionBattle battle, LegionBattleCn115.PhaseRequest request, CancellationToken ct)
	{
		PvfLegionStageProfile.PhaseRecoveryRule rule = battle.Rules.PhaseRecovery ?? throw new InvalidDataException("Missing authored legion recovery");
		if (run.State != LegionRun.RunState.Fighting || rule.MaximumTagCount != 1 || request.HpPerMille != rule.HpPerMille || request.MpPerMille != rule.MpPerMille)
		{
			throw new InvalidDataException("Legion recovery differs from its owned ACT tag");
		}
		LegionRun.PhaseRecoveryUse phaseRecoveryUse = run.PhaseRecovered(actor.Character);
		if ((object)phaseRecoveryUse != null)
		{
			if (!(phaseRecoveryUse.SourceHash != rule.SourceHash) && phaseRecoveryUse.Generation == (run.MemberLife(actor.Character)?.Generation ?? 0))
			{
				LegionRun.Life life = run.MemberLife(actor.Character);
				if ((object)life == null || !life.Dead)
				{
					goto IL_01c7;
				}
			}
			throw new InvalidDataException("Legion recovery tag was consumed before this death");
		}
		goto IL_01c7;
		IL_01c7:
		string value = (((object)run.Venus == null) ? "legion-phase-recovery" : "venus-phase-recovery");
		string key = $"{value}:{run.Attempt}:{actor.Character}";
		byte[] bytes = Encoding.UTF8.GetBytes($"{rule.SourceHash}:{rule.HpPerMille}:{rule.MpPerMille}");
		bool num = run.MemberLife(actor.Character)?.Dead ?? false;
		SpecialDungeonCommitResult saved = runs.Execute(actor, battle.RunId, key, bytes, Clock.GetUtcNow(), delegate(LegionRun next)
		{
			if (!next.Owns(actor.Account, actor.Character, c.ConnectionId) || !next.RecoverSinglePhase(actor.Character, battle.Attempt, rule.SourceHash))
			{
				throw new InvalidDataException("Legion phase recovery ownership changed");
			}
			return new LegionRunStore.Transition(LegionBattleCn115.PhaseAccepted(), Array.Empty<SpecialDungeonEconomy>());
		}) ?? throw new InvalidDataException("Legion phase recovery checkpoint conflict");
		run = RequiredRun(actor, battle.RunId, c.ConnectionId);
		LegionRun.Life life2 = run.MemberLife(actor.Character);
		if ((object)life2 != null)
		{
			scene.Life = new DungeonCharacterLife(actor.Character, life2.Generation, life2.Dead, life2.X, life2.Y);
		}
		if (num)
		{
			byte[] state = CharacterLifeCn115.State(checked((ushort)actor.Character), alive: true, rule.HpPerMille, rule.MpPerMille);
			state[2] = 3;
			foreach (LegionBattle.Participant m in battle.Members.Where((LegionBattle.Participant participant) => participant.Connection != c && participant.State.Loaded && participant.State.Room == scene.Room && participant.State.Layer == scene.Layer && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
			{
				try
				{
					await SendBattleState(m.Connection, 32, state, ct);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed Legion recovery send failed: " + ex.Message, m.Connection.ConnectionId);
				}
			}
		}
		await SendMember(c, 1, 2059, saved.Response, ct);
	}

	private async Task RetryBossQuests(LegionRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		if (adventure == null || !battles.TryGetValue(id, out LegionBattle battle))
		{
			return;
		}
		pendingBossQuests.RemoveWhere(((string Run, long Attempt, long Character, long Connection) k) => k.Run == id && (k.Attempt != run.Attempt || !battle.Members.Any((LegionBattle.Participant participant) => participant.Character == k.Character && participant.Connection.ConnectionId == k.Connection && run.Owns(participant.Account, participant.Character, k.Connection))));
		foreach (LegionBattle.Participant m in battle.Members.Where((LegionBattle.Participant participant) => participant.State.Loaded && participant.Connection.QuestAdventure == participant.State && run.Owns(participant.Account, participant.Character, participant.Connection.ConnectionId)))
		{
			(string id, long Attempt, long Character, long ConnectionId) key = (id: id, Attempt: run.Attempt, Character: m.Character, ConnectionId: m.Connection.ConnectionId);
			if (pendingBossQuests.Contains(key))
			{
				try
				{
					await adventure.PublishLegionQuests(m.Connection, ct);
					pendingBossQuests.Remove(key);
				}
				catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed quest progress retained: " + ex.Message, m.Connection.ConnectionId);
				}
			}
		}
	}

	private async Task RetryRecruitmentReturns(CancellationToken ct)
	{
		KeyValuePair<ushort, RecruitmentReturn>[] array = recruitmentReturns.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<ushort, RecruitmentReturn> entry = array[i];
			RecruitmentReturn pending = entry.Value;
			Cn115PartyDirectory.Snapshot party = pending.Party;
			string content = Cn115LegionState.Content(party.Options.Mode);
			Cn115PartyDirectory.Member[] members = party.Members;
			foreach (Cn115PartyDirectory.Member member in members)
			{
				if (!pending.Steps.TryGetValue(member.Character, out var step))
				{
					continue;
				}
				GameConnectionState c = member.Connection;
				if (c != null && !c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == member.Account && c.Session.SelectedCharacterId == member.Character)
				{
					Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
					if ((object)snapshot != null && snapshot.Closing && snapshot.Id == party.Id)
					{
						try
						{
							if (step == 0)
							{
								await Send(c, 1, 2044, LegionCommandCn115.AbandonResponse(0, -1), ct);
								step = (pending.Steps[member.Character] = step + 1);
							}
							if (step == 1)
							{
								await Send(c, 0, Cn115LegionState.Notification(content), Cn115LegionState.Closed(content), ct);
								step = (pending.Steps[member.Character] = step + 1);
							}
							if (step == 2)
							{
								await SendBattleState(c, 9, PartyCn115.EncodeDisband(party.Id, party.Server, party.Channel), ct);
								step = (pending.Steps[member.Character] = step + 1);
							}
							await adventure.ReturnLegionCampAsync(member, catalog.Definitions[content].Recruiting, ct);
							pending.Steps.Remove(member.Character);
						}
						catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
						{
							log.Write(ProtocolLogLevel.Warn, "LEGION", "Unpaid recruitment closure retained for retry: " + ex.Message, c.ConnectionId);
						}
						continue;
					}
				}
				pending.Steps.Remove(member.Character);
			}
			if (pending.Steps.Count == 0)
			{
				parties.FinishDisbandRecruitment(party.Id);
				recruitmentReturns.Remove(entry.Key);
			}
		}
	}

	private Cn115P0AActivityServices? p0aActivities;

	public Cn115P0AActivityServices? P0AActivities => p0aActivities;

	public void AttachP0AActivities(Cn115P0AActivityServices activities)
	{
		p0aActivities = activities ?? throw new ArgumentNullException(nameof(activities));
		if (Awards is not null) Awards.P0AActivities = activities;
	}

	public void AttachRewards(Cn115ContentRewards rewards)
	{
		Awards = new Cn115LegionAwards(catalog, runs, storage, rewards)
		{
			Characters = characters,
			PassActivities = () => PassActivities,
			P0AActivities = p0aActivities
		};
	}

	private Presentation View(LegionRun run, GameConnectionState c)
	{
		(string, long, long, long) key = (run.Id.ToString("N"), run.Attempt, c.Session.SelectedCharacterId.Value, c.ConnectionId);
		if (!presentations.TryGetValue(key, out Presentation value))
		{
			presentations.Add(key, value = new Presentation());
		}
		return value;
	}

	private static bool ContinuesInDungeon(string content)
	{
		switch (content)
		{
		case "ForestOfAwakeningNormal":
		case "ForestOfAwakeningHard":
		case "Venus Legion":
		case "Apocalypse":
			return true;
		default:
			return false;
		}
	}

	private async Task CompleteStage(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		if (Awards == null)
		{
			return;
		}
		string text = run.Id.ToString("N");
		LegionRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		DateTimeOffset now = Clock.GetUtcNow();
		if ((object)run.Apocalypse != null && run.State == LegionRun.RunState.Defeated)
		{
			DateTimeOffset value = now;
			DateTimeOffset? clearReadyAt = run.ClearReadyAt;
			if (value >= clearReadyAt)
			{
				string text2 = $"apocalypse-terminal:{run.Phase}:{run.Attempt}";
				if ((object)runs.Execute(actor, text, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun next)
				{
					if (!next.RecordApocalypseTerminal(now))
					{
						throw new InvalidDataException("Apocalypse terminal mark changed");
					}
					return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				run = runs.Find(actor, text, now);
			}
		}
		if (run.State == LegionRun.RunState.Defeated && !Awards.Complete(actor, text, Period(run.Content, now), now, Random.Shared))
		{
			timers[text] = now.AddSeconds(1.0);
			return;
		}
		run = runs.Find(actor, text, now);
		if (run.State != LegionRun.RunState.Result)
		{
			return;
		}
		Schedule(party, run);
		bool purifyLegionClear = false;
		if (Awards is { } awards && P0AActivities is { } p0a)
		{
			Cn115LegionAwards.Draw draw = Cn115LegionAwards.Read(run);
			try
			{
				byte mode = Cn115LegionState.Mode(run.Content);
				purifyLegionClear = draw.OperationSucceeded && run.IsTerminalStage && p0a.IsPurifyLegionMode(mode);
			}
			catch (InvalidDataException)
			{
				purifyLegionClear = false;
			}
		}
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member2 in members)
		{
			GameConnectionState c = member2.Connection;
			if (c != null && !c.Disconnected.IsCancellationRequested && c.Session.SelectedCharacterId == member2.Character && c.Session.AccountId == member2.Account && run.Owns(member2.Account, member2.Character, c.ConnectionId) && !run.Capture().Acknowledgements.Contains(member2.Character))
			{
				try
				{
					Presentation presentation = View(run, c);
					if (purifyLegionClear && run.Participated(member2.Character) && !presentation.PurifyProgress
						&& P0AActivities is { } activities
						&& activities.HasPurifyBeastBreathReceipt(member2.Account, member2.Character))
					{
						await activities.SendPurifyStateAsync(c, member2.Account, ct).ConfigureAwait(false);
						presentation.PurifyProgress = true;
					}
					await PresentResult(c, run, ct);
				}
				catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
				{
					log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed result retained after transport failure: " + ex.Message, c.ConnectionId);
				}
			}
		}
		if (ContinuesInDungeon(run.Content) && !run.IsTerminalStage)
		{
			await AdvanceContinuation(party, run, ct);
		}
	}

	private async Task AdvanceContinuation(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		long[] participants = run.Capture().Participants.Where((long id) => run.ActiveMembers.Any((LegionRun.Member m) => m.Character == id)).ToArray();
		if (participants.Any(delegate(long id)
		{
			GameConnectionState gameConnectionState = party.Members.SingleOrDefault((Cn115PartyDirectory.Member m) => m.Character == id)?.Connection;
			return gameConnectionState == null || gameConnectionState.Disconnected.IsCancellationRequested || !run.Owns(gameConnectionState.Session.AccountId.Value, id, gameConnectionState.ConnectionId) || !View(run, gameConnectionState).Result;
		}))
		{
			return;
		}
		Cn115PartyDirectory.Member member = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == run.Leader);
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string runId = run.Id.ToString("N");
		string text = $"direct-phase:{run.Phase}:{run.Attempt}";
		SpecialDungeonCommitResult specialDungeonCommitResult = runs.Execute(actor, runId, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(LegionRun next)
		{
			long[] array = participants;
			foreach (long actor2 in array)
			{
				if (!next.Acknowledge(actor2))
				{
					throw new InvalidDataException("Direct legion phase acknowledgement changed");
				}
			}
			if (!next.Advance(next.Leader))
			{
				throw new InvalidDataException("Direct legion phase cannot advance");
			}
			return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		});
		if ((object)specialDungeonCommitResult != null && !specialDungeonCommitResult.Replayed)
		{
			LegionRun current = runs.Find(actor, runId, Clock.GetUtcNow());
			await Broadcast(party, 0, Cn115LegionState.Notification(current), Cn115LegionState.Build(current), ct);
			Schedule(party, current);
		}
	}

	private async Task PresentResult(GameConnectionState c, LegionRun run, CancellationToken ct)
	{
		if (Awards == null || run.State != LegionRun.RunState.Result || run.Capture().Acknowledgements.Contains(c.Session.SelectedCharacterId.Value))
		{
			return;
		}
		Presentation view = View(run, c);
		if (view.Result)
		{
			await ReturnPendingResult(c, run, view, ct);
			return;
		}
		QuestAdventureState questAdventure = c.QuestAdventure;
		if (questAdventure != null && questAdventure.Legion != null && !questAdventure.Loaded)
		{
			return;
		}
		QuestAdventureState questAdventure2 = c.QuestAdventure;
		if (questAdventure2 != null && questAdventure2.Legion != null)
		{
			questAdventure2.Settled = true;
		}
		if (!view.Life)
		{
			QuestAdventureState scene = c.QuestAdventure;
			if (scene != null)
			{
				LegionBattle legion = scene.Legion;
				if (legion != null)
				{
					foreach (LegionBattle.Participant item in legion.Members.Where((LegionBattle.Participant m) => m.State.Room == scene.Room && m.State.Layer == scene.Layer))
					{
						LegionRun.Life life = run.MemberLife(item.Character);
						if ((object)life != null && life.Dead)
						{
							await SendBattleState(c, 32, CharacterLifeCn115.State(checked((ushort)item.Character), alive: true, life.X, life.Y), ct);
						}
					}
					DungeonCharacterLife life2 = scene.Life;
					if ((object)life2 != null && life2.Dead)
					{
						scene.Life = life2 with
						{
							Dead = false
						};
					}
				}
			}
			view.Life = true;
		}
		if (!view.Inventory)
		{
			CharacterRecord character = characters.Find(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value) ?? throw new InvalidDataException("Missing reward owner");
			await inventory.SendBagsAsync(c, character, ct);
			view.Inventory = true;
		}
		await PresentAwards(c, run, view, ct);
		if (!view.PhaseState)
		{
			await Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.PhaseClear(run), ct);
			view.PhaseState = true;
		}
		if (run.IsTerminalStage && !view.RewardRequested)
		{
			return;
		}
		if (run.IsTerminalStage && !view.MovieFinished)
		{
			if (!view.Movie)
			{
				int? movieSeconds = catalog.Definitions[run.Content].MovieSeconds;
				if (movieSeconds.HasValue)
				{
					int seconds = movieSeconds.GetValueOrDefault();
					if (seconds > 0)
					{
						await Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run, finalMovie: true), ct);
						view.Movie = true;
						view.MovieDeadline = Clock.GetUtcNow().AddSeconds(seconds);
						goto IL_0692;
					}
				}
				throw new InvalidDataException("Missing authored legion movie duration");
			}
			goto IL_0692;
		}
		goto IL_06d9;
		IL_0692:
		DateTimeOffset utcNow = Clock.GetUtcNow();
		DateTimeOffset? movieDeadline = view.MovieDeadline;
		if (utcNow < movieDeadline)
		{
			return;
		}
		view.MovieFinished = true;
		goto IL_06d9;
		IL_06d9:
		if (run.IsTerminalStage)
		{
			await Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
		}
		view.Result = true;
		await ReturnPendingResult(c, run, view, ct);
	}

	private async Task ReturnPendingResult(GameConnectionState c, LegionRun run, Presentation view, CancellationToken ct)
	{
		byte[] pendingReturn = view.PendingReturn;
		if (pendingReturn != null)
		{
			Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
			if ((object)snapshot != null && snapshot.RunId == run.Id.ToString("N"))
			{
				await ReturnResult(c, snapshot, run, pendingReturn, ct);
			}
		}
	}

	private async Task PresentAwards(GameConnectionState c, LegionRun run, Presentation view, CancellationToken ct)
	{
		Cn115LegionRewardView.Packets packet = Awards.View(run);
		if (!view.BaseReward)
		{
			await Send(c, 0, 2252, packet.Base, ct);
			view.BaseReward = true;
		}
		if (!view.OperationReward)
		{
			await Send(c, 0, 2253, packet.Operation, ct);
			view.OperationReward = true;
		}
	}

	private async Task Reward(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, CancellationToken ct)
	{
		string runId = party.RunId;
		if (runId == null)
		{
			throw new InvalidDataException("Missing legion result");
		}
		LegionRun run = RequiredRun(actor, runId, c.ConnectionId);
		if (run.State != LegionRun.RunState.Result || request.First != LegionPartyCn115.Find(party.Options.Mode).CommandContent || request.Second != run.RewardPhase || request.NativeFlag != run.RewardStageIndex)
		{
			throw new InvalidDataException("Reward request differs from the committed stage");
		}
		View(run, c).RewardRequested = true;
		if (ContinuesInDungeon(run.Content) || run.IsTerminalStage)
		{
			await PresentResult(c, run, ct);
		}
		await SendMember(c, 1, 2046, LegionCommandCn115.StageResponse(2046, 0, request.First, run.RewardPhase, checked((byte)run.RewardStageIndex)), ct);
		if (!ContinuesInDungeon(run.Content) && !run.IsTerminalStage)
		{
			await PresentResult(c, run, ct);
		}
	}

	public async Task HandleMovieAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 21)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		Cn115PartyDirectory.Snapshot snapshot = parties.Find(c);
		if ((object)snapshot == null)
		{
			return;
		}
		string runId = snapshot.RunId;
		if (runId != null && SupportedMode(snapshot.Options.Mode))
		{
			LegionRun legionRun = runs.Find(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), runId, Clock.GetUtcNow());
			if (legionRun != null && legionRun.State == LegionRun.RunState.Result && legionRun.Owns(valueOrDefault, valueOrDefault2, c.ConnectionId) && legionRun.IsTerminalStage && View(legionRun, c).Movie && Cn115PacketCipher.Transform(cn115KeyMaterial, 1646, frame.Span.Slice(13), encrypt: false)[0] == 1)
			{
				View(legionRun, c).MovieFinished = true;
				await PresentResult(c, legionRun, ct);
			}
		}
	}

	private async Task ReturnResult(GameConnectionState c, Cn115PartyDirectory.Snapshot party, LegionRun run, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (adventure == null || frame.Length != 29 || run.State != LegionRun.RunState.Result)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 72, frame.Span.Slice(13), encrypt: false);
		byte b = array[0];
		bool flag = (uint)(b - 1) <= 1u;
		if (!flag || array[2] != 1)
		{
			return;
		}
		Presentation presentation = View(run, c);
		bool flag2 = run.IsTerminalStage && presentation.BaseReward && presentation.OperationReward && presentation.PhaseState && array[0] == 1 && array[1] == 2;
		if (!presentation.Result & flag2)
		{
			Presentation presentation2 = presentation;
			if (presentation2.PendingReturn == null)
			{
				presentation2.PendingReturn = frame.ToArray();
			}
		}
		else
		{
			if (!presentation.Result && (!run.IsTerminalStage || !presentation.Movie || !presentation.OperationReward || array[0] != 2 || array[1] != 2))
			{
				return;
			}
			if (array[0] == 2 || array[1] == 3)
			{
				await adventure.AcknowledgeLegionResult(c, array[0], array[1], ct);
			}
			else
			{
				if (array[1] != 2)
				{
					return;
				}
				string id = run.Id.ToString("N");
				SpecialDungeonOwner owner = new SpecialDungeonOwner(c.Session.AccountId.Value, c.Session.SelectedCharacterId.Value);
				string text = $"result-return:{run.Phase}:{run.Attempt}:{owner.Character}";
				if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), Clock.GetUtcNow(), delegate(LegionRun next)
				{
					if (!next.Acknowledge(owner.Character))
					{
						throw new InvalidDataException("Legion result already acknowledged");
					}
					next.Advance(next.Leader);
					return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					return;
				}
				presentation.PendingReturn = null;
				try
				{
					await adventure.AcknowledgeLegionResult(c, array[0], array[1], ct);
				}
				catch (IOException ex)
				{
					log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed return ACK send failed: " + ex.Message, c.ConnectionId);
				}
				LegionRun current = runs.Find(owner, id, Clock.GetUtcNow());
				QueueTownReturn(party, owner.Character, acknowledgeExit: false, abandon: false);
				await RetryTownReturns(party, current, ct);
				if (current.State != LegionRun.RunState.Result)
				{
					ReleaseRuntime(party, current);
					Schedule(party, current);
					if (!current.Closed)
					{
						await Broadcast(party, 0, Cn115LegionState.Notification(current), Cn115LegionState.Build(current), ct);
					}
					if (PublishParty != null)
					{
						await PublishParty(parties.Find(c), ct);
					}
				}
			}
		}
	}

	private void QueueTownReturn(Cn115PartyDirectory.Snapshot party, long character, bool acknowledgeExit, bool abandon, bool navigationExit = false)
	{
		string runId = party.RunId;
		Cn115PartyDirectory.Member member = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == character);
		LegionBattle.Participant scene = battles.GetValueOrDefault(runId)?.Members.SingleOrDefault((LegionBattle.Participant m) => m.Character == character && m.Connection == member.Connection);
		townReturns.TryAdd((runId, character), new TownReturn(member, scene, acknowledgeExit, abandon, navigationExit));
	}

	private async Task RetryTownReturns(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		string id = run.Id.ToString("N");
		KeyValuePair<(string Run, long Character), TownReturn>[] array = townReturns.Where<KeyValuePair<(string, long), TownReturn>>((KeyValuePair<(string Run, long Character), TownReturn> keyValuePair) => keyValuePair.Key.Run == id).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(string Run, long Character), TownReturn> entry = array[num];
			TownReturn p = entry.Value;
			Cn115PartyDirectory.Member m = p.Owner;
			GameConnectionState c = m.Connection;
			if (c == null || c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != m.Account || c.Session.SelectedCharacterId != m.Character || !run.Owns(m.Account, m.Character, c.ConnectionId))
			{
				townReturns.Remove(entry.Key);
				continue;
			}
			try
			{
				if (p.Step == 0)
				{
					if (p.Abandon)
					{
						await Send(c, 1, 2044, LegionCommandCn115.AbandonResponse(0, -1), ct);
					}
					else if (p.NavigationExit)
					{
						await adventure.AcknowledgeLegionResult(c, 1, 2, ct);
					}
					p.Step++;
				}
				if (p.Step == 1)
				{
					bool flag = p.Abandon;
					if (!flag)
					{
						bool flag2 = p.NavigationExit;
						if (flag2)
						{
							string content = run.Content;
							bool flag3 = ((content == "ForestOfAwakeningNormal" || content == "ForestOfAwakeningHard") ? true : false);
							flag2 = flag3;
						}
						flag = flag2;
					}
					if (flag)
					{
						await Send(c, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
					}
					p.Step++;
				}
				if (p.Step == 2)
				{
					if (p.Abandon)
					{
						await SendBattleState(c, 9, PartyCn115.EncodeDisband(party.Id, party.Server, party.Channel), ct);
					}
					p.Step++;
				}
				if (p.Step == 3)
				{
					if ((object)p.Scene != null)
					{
						await adventure.ReturnLegionAsync(p.Scene, p.AcknowledgeExit, ct, p.NavigationExit);
					}
					p.Step++;
				}
				if (p.Abandon)
				{
					await adventure.ReturnLegionCampAsync(m, catalog.Definitions[run.Content].Recruiting, ct);
				}
				townReturns.Remove(entry.Key);
				if (p.NavigationExit && battles.TryGetValue(id, out LegionBattle value) && value.Members.All((LegionBattle.Participant participant) => participant.Connection.QuestAdventure != participant.State))
				{
					battles.Remove(id);
				}
			}
			catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
			{
				log.Write(ProtocolLogLevel.Warn, "LEGION", "Committed town return retained for retry: " + ex.Message, c.ConnectionId);
			}
		}
	}

	private void ReleaseRuntime(Cn115PartyDirectory.Snapshot party, LegionRun run)
	{
		string id = run.Id.ToString("N");
		if (townReturns.Keys.Any<(string, long)>(((string Run, long Character) k) => k.Run == id))
		{
			Schedule(party, run);
			return;
		}
		LegionRun.RunState state = run.State;
		bool flag = (uint)(state - 4) <= 3u;
		if (!flag && (!ContinuesInDungeon(run.Content) || run.Closed || !battles.TryGetValue(id, out LegionBattle value) || (!value.Members.Any((LegionBattle.Participant m) => m.Connection.QuestAdventure == m.State) && ((object)run.Apocalypse == null || run.State != LegionRun.RunState.Ready || run.Phase <= 0 || value.Attempt != run.Attempt || value.Rules.Profile.Id == run.Stage.Dungeon))))
		{
			battles.Remove(id);
			(string, long, long, long)[] array = presentations.Keys.Where<(string, long, long, long)>(((string Run, long Attempt, long Character, long Connection) k) => k.Run == id).ToArray();
			foreach ((string, long, long, long) key in array)
			{
				presentations.Remove(key);
			}
			potionViews.RemoveWhere(((string Run, long Attempt, long Character, long Connection) k) => k.Run == id);
			if (run.Closed)
			{
				timers.Remove(id);
				parties.ReleaseRun(id, run.State == LegionRun.RunState.Abandoned);
			}
		}
	}

	private async Task Abandon(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, string key, byte[] identity, CancellationToken ct)
	{
		if (party.RunId == null)
		{
			if (adventure == null || party.Leader != actor.Character || party.Members.Any((Cn115PartyDirectory.Member m) => m.Connection?.QuestAdventure != null))
			{
				throw new InvalidDataException("Recruitment closure requires its leader and town roster");
			}
			Cn115PartyDirectory.Snapshot party2 = parties.BeginDisbandRecruitment(c);
			recruitmentReturns.TryAdd(party.Id, new RecruitmentReturn(party2));
			if (OperationGate != null && !stopping.IsCancellationRequested && timerLoop == null)
			{
				timerLoop = Tick();
			}
			await RetryRecruitmentReturns(ct);
			return;
		}
		if (adventure != null)
		{
			string runId = party.RunId;
			if (runId != null && party.Leader == actor.Character && c.QuestAdventure == null)
			{
				LegionRun run = runs.Find(actor, runId, Clock.GetUtcNow()) ?? throw new InvalidDataException("Missing expedition");
				if (!run.Owns(actor.Account, actor.Character, c.ConnectionId))
				{
					throw new InvalidDataException("Abandon owner changed");
				}
				if ((object)runs.Execute(actor, runId, key, identity, Clock.GetUtcNow(), delegate(LegionRun next)
				{
					if (!next.Abandon(actor.Character))
					{
						throw new InvalidDataException("Expedition cannot abandon during settlement");
					}
					return new LegionRunStore.Transition(LegionCommandCn115.AbandonResponse(0, -1), Array.Empty<SpecialDungeonEconomy>());
				}) == null)
				{
					throw new InvalidDataException("Abandon commit changed");
				}
				run = runs.Find(actor, runId, Clock.GetUtcNow());
				Cn115PartyDirectory.Member[] members = party.Members;
				foreach (Cn115PartyDirectory.Member member in members)
				{
					QueueTownReturn(party, member.Character, acknowledgeExit: false, abandon: true);
				}
				await RetryTownReturns(party, run, ct);
				ReleaseRuntime(party, run);
				return;
			}
		}
		throw new InvalidDataException("Abandon requires the owned expedition leader in town");
	}

	private async Task<bool> FailExpiredBattle(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct, DateTimeOffset? observedAt = null)
	{
		string text = run.Id.ToString("N");
		if (run.State != LegionRun.RunState.Fighting || !battles.TryGetValue(text, out LegionBattle battle))
		{
			return false;
		}
		int maximum = PvfLegionOperation.CoinLimit(catalog.Definitions[run.Content], run, battle.Rules.CoinLimit);
		DateTimeOffset now = observedAt ?? Clock.GetUtcNow();
		if (!run.BattleExpired(now, battle.Rules.TimeoutSeconds, maximum))
		{
			return false;
		}
		LegionRun.Member member = run.Members.First();
		SpecialDungeonOwner actor = new SpecialDungeonOwner(member.Account, member.Character);
		string text2 = $"battle-failed:{run.Attempt}";
		if ((object)runs.Execute(actor, text, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun next)
		{
			if (!next.FailBattle(run.Attempt, now, battle.Rules.TimeoutSeconds, maximum))
			{
				throw new InvalidDataException("Battle expiry changed");
			}
			return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) == null)
		{
			return false;
		}
		run = runs.Find(actor, text, now);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member2 in members)
		{
			QueueTownReturn(party, member2.Character, acknowledgeExit: false, run.Closed);
		}
		await RetryTownReturns(party, run, ct);
		ReleaseRuntime(party, run);
		Schedule(party, run);
		if (!run.Closed)
		{
			await Broadcast(party, 0, Cn115LegionState.Notification(run), Cn115LegionState.Build(run), ct);
		}
		return true;
	}

	private async Task SelectVenus(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, string key, byte[] identity, CancellationToken ct)
	{
		string id = party.RunId;
		bool flag = id == null || party.Leader != actor.Character;
		if (!flag)
		{
			int first = request.First;
			bool flag2 = (((uint)(first - 1) <= 1u || first == 4) ? true : false);
			flag = !flag2;
		}
		bool flag3 = flag || !request.Second.HasValue;
		if (!flag3)
		{
			int first = request.First;
			bool flag2 = ((first == 1 || first == 4) ? true : false);
			flag3 = flag2 && request.Second != -1;
		}
		if (flag3 || !request.NativeFlag.HasValue)
		{
			throw new InvalidDataException("Invalid Venus difficulty action");
		}
		LegionRun legionRun = RequiredRun(actor, id, c.ConnectionId);
		PvfLegionCatalog.Definition definition = catalog.Definitions[legionRun.Content];
		if ((object)legionRun.Venus == null)
		{
			throw new InvalidDataException("Difficulty action belongs to another content");
		}
		ValidateParty(party, definition);
		if (request.First == 2)
		{
			string difficulty = request.Second.Value switch
			{
				0 => "normal", 
				1 => "expert", 
				2 => "master", 
				_ => throw new InvalidDataException("Invalid Venus choice"), 
			};
			PvfLegionCatalog.Admission admission = definition.Admissions.Single((PvfLegionCatalog.Admission a) => a.Difficulty == difficulty && a.Members == ((party.Members.Length == 1) ? "solo" : "party"));
			if (party.Members.Any((Cn115PartyDirectory.Member m) => inventory.Fame(characters.Find(m.Account, m.Character)) < admission.Fame))
			{
				throw new InvalidDataException("Venus difficulty requires every owned member's fame");
			}
		}
		DateTimeOffset now = Clock.GetUtcNow();
		SpecialDungeonCommitResult saved = runs.Execute(actor, id, key, identity, now, checked(delegate(LegionRun next)
		{
			bool flag4 = request.First == 2;
			if (flag4 ? (!next.SelectVenus(actor.Character, (byte)request.Second.Value, request.NativeFlag.Value, now)) : (!next.OpenVenusSelection(actor.Character, request.First == 4, now)))
			{
				throw new InvalidDataException("Venus difficulty state changed");
			}
			LegionRun.VenusProgress venus = next.Venus;
			return new LegionRunStore.Transition(LegionCommandCn115.VenusSelectionResponse(request.First, flag4 ? venus.Choice : byte.MaxValue, close: false, (!flag4) ? ((int)next.SelectionDeadline.Value.ToUnixTimeSeconds()) : 0, venus.Submode), Array.Empty<SpecialDungeonEconomy>());
		})) ?? throw new InvalidDataException("Venus difficulty ownership conflict");
		legionRun = RequiredRun(actor, id, c.ConnectionId);
		Schedule(party, legionRun);
		if (saved.Replayed)
		{
			await SendMember(c, 0, 2655, Cn115LegionState.Build(legionRun), ct);
			if (counters.Find(actor.Account, actor.Character, id)?.Revision == saved.Revision)
			{
				await SendMember(c, 1, 2291, saved.Response, ct);
			}
		}
		else
		{
			await Broadcast(party, 0, 2655, Cn115LegionState.Build(legionRun), ct);
			await Broadcast(party, 1, 2291, saved.Response, ct);
		}
	}

	private async Task HandleVenusRelic(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, string key, byte[] identity, CancellationToken ct)
	{
		string runId = party.RunId;
		checked
		{
			if (runId != null)
			{
				QuestAdventureState questAdventure = c.QuestAdventure;
				if (questAdventure != null && questAdventure.Loaded)
				{
					LegionBattle legion = questAdventure.Legion;
					if (legion != null && request.First > 0)
					{
						byte? nativeFlag = request.NativeFlag;
						if (nativeFlag.HasValue)
						{
							byte relic = nativeFlag.GetValueOrDefault();
							DateTimeOffset observedAt = Clock.GetUtcNow();
						LegionRun legionRun = OwnedBattleScene(c, questAdventure);
						uint monster = checked((uint)request.First);
						bool bossWindow = questAdventure.Clear && !questAdventure.Settled &&
							legion.Rules.Boss == monster && legion.Rules.BossMap == questAdventure.CurrentRoom.Map.MapId &&
							legionRun.VenusBossRelicWindow(monster, observedAt);
						if (legionRun.State != LegionRun.RunState.Fighting && !bossWindow)
							throw new InvalidDataException("Venus relic is outside the active battle or boss presentation");
							if ((object)legionRun.Venus == null || legion.RunId != runId || !legion.KilledSource(questAdventure, (uint)request.First))
							{
								throw new InvalidDataException("Relic source was not killed in this owned scene");
							}
							SpecialDungeonCommitResult saved = runs.Execute(actor, runId, key, identity, observedAt, delegate(LegionRun next)
							{
								if (next.Attempt != legion.Attempt || next.Phase != legionRun.Phase || next.State != legionRun.State ||
								!next.ClaimVenusRelic(actor.Character, monster, relic, observedAt))
								{
									throw new InvalidDataException("Relic is foreign, duplicated or unavailable");
								}
								byte[] obj = new byte[6] { 1, 0, 0, 0, 0, 0 };
								BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), request.First);
								obj[5] = relic;
								return new LegionRunStore.Transition(obj, Array.Empty<SpecialDungeonEconomy>());
							}) ?? throw new InvalidDataException("Relic ownership changed");
							legionRun = RequiredRun(actor, runId, c.ConnectionId);
							await Broadcast(party, 0, 2655, Cn115LegionState.Build(legionRun), ct);
							await SendMember(c, 1, 2292, saved.Response, ct);
							return;
						}
					}
				}
			}
			throw new InvalidDataException("Relic requires an installed Venus battle");
		}
	}

	private async Task CompleteVenusIntermediate(Cn115PartyDirectory.Snapshot party, LegionRun run, CancellationToken ct)
	{
		SpecialDungeonOwner owner = new SpecialDungeonOwner(party.RunOwner.Account, party.RunOwner.Character);
		string id = run.Id.ToString("N");
		DateTimeOffset now = Clock.GetUtcNow();
		if (run.State == LegionRun.RunState.Defeated)
		{
			DateTimeOffset value = now;
			DateTimeOffset? clearReadyAt = run.ClearReadyAt;
			if (value < clearReadyAt)
			{
				Schedule(party, run);
				return;
			}
			string text = $"venus-clear:{run.Phase}:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(LegionRun next)
			{
				if (!next.CompleteVenusIntermediate(now))
				{
					throw new InvalidDataException("Venus intermediate victory changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			run = runs.Find(owner, id, now);
		}
		if (run.State != LegionRun.RunState.PhaseComplete)
		{
			return;
		}
		Schedule(party, run);
		Cn115PartyDirectory.Member[] members = party.Members;
		foreach (Cn115PartyDirectory.Member member in members)
		{
			GameConnectionState c = member.Connection;
			if (c == null || c.Disconnected.IsCancellationRequested || !run.Owns(member.Account, member.Character, c.ConnectionId))
			{
				continue;
			}
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure == null || !questAdventure.Loaded)
			{
				continue;
			}
			LegionBattle legion = questAdventure.Legion;
			if (legion == null || legion.Attempt != run.Attempt)
			{
				continue;
			}
			questAdventure.Settled = true;
			if (!View(run, c).PhaseState)
			{
				try
				{
					await SendMember(c, 0, 2655, Cn115LegionState.PhaseClear(run), ct);
					View(run, c).PhaseState = true;
				}
				catch (IOException)
				{
				}
			}
		}
		if (!run.ActiveMembers.Any(delegate(LegionRun.Member m)
		{
			GameConnectionState gameConnectionState = party.Members.SingleOrDefault((Cn115PartyDirectory.Member p) => p.Character == m.Character)?.Connection;
			return gameConnectionState == null || gameConnectionState.Disconnected.IsCancellationRequested || !run.Owns(m.Account, m.Character, gameConnectionState.ConnectionId) || !View(run, gameConnectionState).PhaseState;
		}))
		{
			string text2 = $"venus-next:{run.Phase}:{run.Attempt}";
			if ((object)runs.Execute(owner, id, text2, Encoding.UTF8.GetBytes(text2), now, delegate(LegionRun next)
			{
				if (!next.AdvanceVenusIntermediate(next.Leader))
				{
					throw new InvalidDataException("Venus continuous stage changed");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) != null)
			{
				run = runs.Find(owner, id, now);
				await Broadcast(party, 0, 2655, Cn115LegionState.Build(run), ct);
				Schedule(party, run);
			}
		}
	}

	private async Task HandleVenusEnd(GameConnectionState c, SpecialDungeonOwner actor, Cn115PartyDirectory.Snapshot party, LegionCommandCn115.Request request, CancellationToken ct)
	{
		string runId = party.RunId;
		if (runId == null)
		{
			throw new InvalidDataException("Missing Venus run");
		}
		LegionRun legionRun = RequiredRun(actor, runId, c.ConnectionId);
		string text = $"venus-end:{legionRun.Attempt}";
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		if ((object)legionRun.Venus == null || legionRun.Leader != actor.Character)
		{
			throw new InvalidDataException("Venus end requires its owned leader");
		}
		if ((object)counters.FindReceipt(actor.Account, actor.Character, runId, text, bytes) == null)
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure == null || !questAdventure.Loaded || OwnedBattle(c, questAdventure).Attempt != legionRun.Attempt)
			{
				throw new InvalidDataException("Venus end requires its installed fourth battle");
			}
			if ((object)runs.Execute(actor, runId, text, bytes, Clock.GetUtcNow(), delegate(LegionRun next)
			{
				if (!next.EndVenusFourth(actor.Character, Clock.GetUtcNow()))
				{
					throw new InvalidDataException("Venus end is not available");
				}
				return new LegionRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return;
			}
			if (battles.TryGetValue(runId, out LegionBattle value))
			{
				foreach (LegionBattle.Participant member in value.Members)
				{
					member.State.Clear = true;
				}
			}
		}
		legionRun = RequiredRun(actor, runId, c.ConnectionId);
		Schedule(party, legionRun);
		await CompleteStage(party, legionRun, ct);
		await SendMember(c, 1, 2294, new byte[1] { 1 }, ct);
	}
}
