using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
	private sealed record MoveOutcome(bool Ok, string Error, long ItemId, uint MoveValue, ushort DstSlot, bool MainBagChanged, bool WornChanged, List<int> AvatarBagSlotsChanged);

	private sealed record TownView(uint Town, uint Area, int Port, HashSet<int> Peers);

	private readonly AppConfig _cfg;

    private ActivityControl? _activities;
    public ActivityControl Activities => System.Threading.LazyInitializer.EnsureInitialized(ref _activities, () => {
        var activities = new ActivityControl(_store.StateDir);
        var snapshot = activities.Read();
        _store.UnlimitedFatigue = snapshot.UnlimitedFatigue;
        _store.UnlimitedEntries = snapshot.UnlimitedEntries;
        activities.OnUnlimitedFatigueChanged = on => _store.UnlimitedFatigue = on;
        activities.OnUnlimitedEntriesChanged = on => _store.UnlimitedEntries = on;
        return activities;
    });

    private DropControl? _drops;
    public DropControl Drops => System.Threading.LazyInitializer.EnsureInitialized(ref _drops, () => new DropControl(_store, _log));

	private readonly CharStore _store;

	private readonly ConcurrentDictionary<int, GameSession> _online = new ConcurrentDictionary<int, GameSession>();

	private readonly FileLog _log;

	private readonly PartyHub _parties = new PartyHub();

	private int _peerCounter;

    private int _peerHandshakeSamples;

	private readonly AuthPending? _pending;
	private readonly ChannelTable? _table;
	private readonly ChannelHandoff? _handoff;
    internal ChannelHandoff? Handoff => _handoff;

	private readonly SemaphoreSlim _townGate = new SemaphoreSlim(1, 1);

	// Serialize local GM room clearing with client commands and dungeon timers.
	private readonly SemaphoreSlim _testCommandGate = new(1,1);
	private readonly AsyncLocal<bool> _testCommandContext = new();
    private sealed record ActiveCommand(ushort Op, int Character, long Started) { public long PausedMs; }
    private volatile ActiveCommand _activeCommand;

    internal async Task MonitorDispatchAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        long previous = Environment.TickCount64;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var current = _activeCommand;
                long now = Environment.TickCount64;
                long elapsed = current == null ? 0 : now - current.Started - current.PausedMs;
                _log.Write($"DIAG server-pulse intervalMs={now-previous} online={_online.Count} dispatchGate={_testCommandGate.CurrentCount} townGate={_townGate.CurrentCount} op={current?.Op} char={current?.Character} elapsedMs={elapsed} workingMB={Environment.WorkingSet>>20} heapMB={GC.GetTotalMemory(false)>>20} queued={ThreadPool.PendingWorkItemCount}");
                previous = now;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

	private readonly Dictionary<GameSession, TownView> _townViews = new Dictionary<GameSession, TownView>();

	public bool IsOnline(int charId)
	{
		return _online.ContainsKey(charId);
	}

	public bool IsInDungeon(int charId)
	{
		if (_online.TryGetValue(charId, out GameSession value))
		{
			return value.Phase == "Dungeon";
		}
		return false;
	}

	private async Task RegisterOnlineAsync(GameSession s)
	{
		if ((object)s.Selected != null)
		{
			if (!string.Equals(s.Selected.AccountId, s.Account, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("Selected character does not belong to the authenticated account");
			}
			int charId = s.Selected.Id;
			while (true)
			{
				if (_online.TryAdd(charId, s))
				{
					break;
				}
				if (!_online.TryGetValue(charId, out GameSession old) || old == s)
				{
					break;
				}
				if (!((ICollection<KeyValuePair<int, GameSession>>)_online).Remove(new KeyValuePair<int, GameSession>(charId, old)))
				{
					continue;
				}
				_log.Write($"DIAG online-takeover char={charId} oldRemote={old.RemoteAddress}:{old.GamePort} newRemote={s.RemoteAddress}:{s.GamePort}");
				old.CloseForTakeover();
				await Task.WhenAny(old.HandlerDone.Task, Task.Delay(1500));
			}
			s.MineLoginMs=s.ChannelReconnect?0:DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            s.MineClockSeconds=0;
            _log.Write($"DIAG online-character account={s.Account} char={s.Selected.Id} port={s.GamePort}");
		}
	}

	private void UnregisterOnline(GameSession s)
	{
        if (_relayClients.TryGetValue((uint)s.Peer, out var relay) && relay.Owner == s)
            relay.Client.Dispose();
        foreach (var item in _online)
        {
            if (!ReferenceEquals(item.Value,s))continue;
            try { LeaveExpedition(s); }
            finally
            {
                s.DisassemblyShop=null;
                s.VisitingMachine=null;
                _online.TryRemove(item);
            }
        }
    }

	public GameServer(AppConfig cfg, CharStore store, FileLog log, AuthPending? pending = null, ChannelTable? table = null, ChannelHandoff? handoff = null)
	{
		_cfg = cfg;
		_store = store;
		_log = log;
		_pending = pending;
		_table = table;
		_handoff = handoff;
	}

    public Task RunAsync(TcpListener listener, CancellationToken ct)
        => new ConnectionTasks(_log.Write,"game").AcceptAsync(listener,HandleAsync,ct);

	private async Task HandleAsync(TcpClient client, CancellationToken ct)
	{
		using (client)
		{
			NetworkStream stream = client.GetStream();
			string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
			GameSession session = new GameSession
			{
				Stream = stream,
                RemoteAddress = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString(),
				GamePort = ((IPEndPoint)client.Client.LocalEndPoint).Port
			};
			try
			{
				_ = 3;
				try
				{
					session.Peer = Interlocked.Increment(ref _peerCounter);
                    int peerId = ReserveRelayLogin(session);
					session.IsLoopback = IPAddress.IsLoopback(((IPEndPoint)client.Client.RemoteEndPoint).Address);
					session.Account = null;
					session.Authed = false;
					await SendAsync(stream, session, 1, 1, Packets.LoginBody(peerId, _cfg.PublicAddress, _cfg.RelayPort, LoginChannelType(session)), "login54-connect");
					while (!ct.IsCancellationRequested)
					{
						                        var pendingFrame=Wire.ReadClientFrameAsync(stream,ct);
                        while(!pendingFrame.IsCompleted){await Task.WhenAny(pendingFrame,Task.Delay(500,ct));ct.ThrowIfCancellationRequested();if(!pendingFrame.IsCompleted)await MaybeAutomaticCardAsync(stream,session,DateTimeOffset.UtcNow);if(!pendingFrame.IsCompleted)await MaybePublishOculusAsync(session,DateTimeOffset.UtcNow);if(!pendingFrame.IsCompleted)await MaybePublishExileAsync(session,DateTimeOffset.UtcNow);
                            if(!pendingFrame.IsCompleted)await StellaShowAsync(stream,session,DateTimeOffset.UtcNow);
                            if(!pendingFrame.IsCompleted && session.Ozma!=null && session.Phase=="Town" && session.DungeonId==0)
                                await SyncOzmaMeterAsync(session,"tick");
                            if(!pendingFrame.IsCompleted && session.Ozma is {Phase:2})await PollOzmaThroneAsync(session);
                            if (!pendingFrame.IsCompleted && session.TownPeerPositionDeadline != 0 &&
                                Environment.TickCount64 >= session.TownPeerPositionDeadline)
                                await SyncTownPresenceAsync(session, 0, Array.Empty<byte>());
                        }
                        byte[] incomingFrame=await pendingFrame;
                        (byte, ushort, ushort, byte[]) tuple;
                        try { tuple = Wire.DecodeClient(incomingFrame); }
                        catch (InvalidDataException failure) when (!session.Authed && failure.Message == "invalid packet checksum")
                        {
                            if (Interlocked.Increment(ref _peerHandshakeSamples) <= 16)
                                _log.Write($"DIAG peer-handshake-header remote={remote} localPort={session.GamePort} frameBytes={incomingFrame.Length} header13={Convert.ToHexString(incomingFrame.AsSpan(0,13))} calculated={Wire.Checksum(incomingFrame.AsSpan(11)):X8}");
                            throw;
                        }
						ushort op = tuple.Item2;
						byte[] body = tuple.Item4;
                        session.EpicFrame++;
                        session.EconomySequence=op is 183 or 184 or 185 or 186 or 187 or 334 ? tuple.Item3 : null;
                        session.EpicSequence = op is 1297 or 1774 or 64 or 18 or 38 or 1858 or 1859 or 1860 or 1861 or 1862 or 1901 or 1919 or 16 or 25 or 39 or 44 or 45 or 72 or 507 or 777 or 1719 or 1875 or 21 or 22 or 1803 or 1804 or 874 or 1902 or 1903 or 1908 or 1561 or 1857 or 490 or 806 or 1718 or 1810 or 100 or 430 or 451 or 783 or 1015 or 1016 or 1017 or 1795 or 1798 or 1799 or 80 or 1721 or 1722 or 1734 or 1738 or 1739 or 1740 or 1854 or 1855 or 1856 or 1923 or 1924 or 160 or 510 or 549 or 780 or 1409 or 1411 or 1412 or 1802 or 1836 or 1652 or 1766 or 1818 or 1819 or 1820 or 1584 or 1530 or 494 or 17 or 416 or 1937 or 1938 or 1939 or 1940 or 1941 or 1942 or 1956 or 1632 or 1633 or 1769 or 37 or 46 or 255 or 258 or 317 or 449 or 450 or 1107 or 595 or 604 ? tuple.Item3 : null;
						_log.LogOp("C2S", "game", op, body.Length, "from=" + remote + " account=" + (session.Account ?? "-"));
						await RefreshDailyFatigueAsync(stream,session);
                        TracePlayerInteraction(session, op, body);
                        await ReconcileTicketProjectionAsync(stream, session, op);
                        await DispatchAsync(stream, session, remote, op, body);
                        if (session.TakenOver) break;
                        if(session.Ozma is {Phase:2})await PollOzmaThroneAsync(session);
                        if(session.Ozma!=null && session.Phase=="Town" && session.DungeonId==0)
                            await SyncOzmaMeterAsync(session,"tick");
                    await SyncTownPresenceAsync(session, op, body);
                    await CompleteInitialTownAppearanceAsync(stream, session, op, body);
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is OperationCanceledException || ex is InvalidDataException || ex is ObjectDisposedException) ? true : false)
				{
					_log.Write($"game session closed {remote} account={session.Account ?? "-"} {ex.Message}");
				}
				catch (Exception ex2)
				{
					_log.Write($"DIAG game session handler error {remote} account={session.Account ?? "-"} {ex2}");
				}
			}
			finally
			{
				try
				{
                    await DisconnectSessionAsync(stream,session);
				}
				finally
				{
					session.HandlerDone.TrySetResult(true);
				}
			}
		}
	}

    private async Task DisconnectSessionAsync(Stream stream, GameSession session)
	{
		void Report(string step, Exception ex) =>
			ConnectionTasks.Report(_log.Write, $"DIAG game disconnect peer={session.Peer} char={session.Selected?.Id} step={step} failed: {ex}");

		async Task RunStepAsync(string name, Func<Task> step)
		{
			try { await step(); }
			catch (Exception ex) { Report(name, ex); }
		}

		// Settle rewards before detaching the stream. Release the online slot
		// before publishing the town departure, even if another step fails.
		try
		{
			_relayLogins.TryRemove(new KeyValuePair<int,GameSession>(session.RelayLoginId,session));
            await RunStepAsync(nameof(TryIssueDamagedCompassMailAsync), () => TryIssueDamagedCompassMailAsync(session));
			session.Stream = null;
			await RunStepAsync(nameof(BroadcastRaidMarksAsync), () => BroadcastRaidMarksAsync(session));
            await RunStepAsync(nameof(LeaveDuelAsync), () => LeaveDuelAsync(session, disconnected: true));
			await RunStepAsync(nameof(CancelPlayerTradeForSessionAsync), () => CancelPlayerTradeForSessionAsync(session));
			await RunStepAsync(nameof(ClearPartyOnDisconnectAsync), () => ClearPartyOnDisconnectAsync(session));
		}
		finally
		{
			session.Stream = null;
			try { UnregisterOnline(session); }
			catch (Exception ex) { Report(nameof(UnregisterOnline), ex); }
		}
		await RunStepAsync(nameof(SyncTownPresenceAsync), () => SyncTownPresenceAsync(session, 0, Array.Empty<byte>(), disconnected: true));
	}

	private async Task SendAsync(Stream stream, GameSession s, byte cls, ushort op, byte[] body, string what, bool compressed = false, CancellationToken cancellationToken = default)
	{
		// 100 客户端 N2 Mode0 会重建角色基础信息，不含本人职级（actor+98E4）；
		// 公会成员每次收到 Mode0 后补一条 N127，避免重登/每日票据刷新等 N2 把会长身份冲成 0。
		bool guildGradeRefresh = cls == 0 && op == 2 && !compressed && body.Length is >= 580 and <= 900 && body[0] == 0;
        // V34 收到计数为 0 的 N561 时还会清空特殊频道查询的已完成任务表。
        // 保留空表以清除最后一个进行中的任务，再用本角色的 N342 恢复完成状态。
        // 按最终包体判断（已接任务可能全被过滤），不要回放结算或伪造进行中任务。
        var restoreQuests = cls == 0 && op == 561 && !compressed && body is [0, 0, 0, 0]
            && s.Selected is { } row ? QuestSnapshot(s, row, s.Town, s.Area) : null;
        // A stalled client must not hold the shared command or town gate indefinitely.
        using var deadline = stream is NetworkStream
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        deadline?.CancelAfter(TimeSpan.FromSeconds(5));
        var sendToken = deadline?.Token ?? cancellationToken;
        bool acquired = false;
		try
		{
            await s.SendLock.WaitAsync(sendToken);
            acquired = true;
			if(!compressed)body=ProjectCraftPacket(s,cls,op,body);
			ushort num = (ushort)((!compressed) ? s.Seq++ : 0);
			byte[] array = Wire.EncodeServer(cls, op, num, body, compressed);
			_log.LogOp("S2C", "game", op, body.Length, what + (compressed ? " compressed seq=0" : $" seq={num}"));
			await stream.WriteAsync(array, sendToken);
            if (restoreQuests != null)
            {
                // 同一发送锁、同一超时；压缩通知不占用普通包序号。
                await stream.WriteAsync(Wire.EncodeServer(0, 342, 0, restoreQuests, compressed: true), sendToken);
                _log.LogOp("S2C", "game", 342, restoreQuests.Length, what + "-restore342 compressed seq=0");
            }
		}
        catch (OperationCanceledException) when (deadline?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            stream.Dispose();
            _log.Write($"DIAG game-send-timeout char={s.Selected?.Id} op={op} stage={(acquired?"write":"lock")}");
            throw new IOException("Game connection timed out while sending");
        }
		finally
		{
			if(acquired)s.SendLock.Release();
		}
		if(guildGradeRefresh && s.Selected != null)
		{
			var guild = _store.GuildMembership(s.Selected.Id);
			if(guild != null)
				await SendAsync(stream, s, 0, 127, new byte[] { guild.GradeOf(s.Selected.Id) }, "guild-grade-refresh127");
		}
	}

	private async Task SendToSessionAsync(GameSession target, byte cls, ushort op, byte[] body, string what)
	{
		Stream stream = target.Stream;
		if (stream == null)
		{
			return;
		}
		try
		{
			await SendAsync(stream, target, cls, op, body, what);
		}
		catch (Exception ex) when ((ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException) ? true : false)
		{
			_log.Write($"DIAG udp-send-to char={target.Selected?.Id} op={op} failed: {ex.Message}");
		}
	}

	private async Task RefreshPartyEndpointsAsync(GameSession reporter, bool includeHosts = true)
	{
		if (reporter.PartyId == 0)
		{
			return;
		}
		List<(string, uint)> members = _parties.Members(reporter.PartyId);
		if (members.Count == 0)
		{
			return;
		}
		foreach (var item3 in members)
		{
			uint item = item3.Item2;
			if (!_online.TryGetValue((int)item, out GameSession target) || target.Stream == null)
			{
				continue;
			}
			List<(ushort, PartyUdp.UdpEndpoint, uint, byte)> list = new List<(ushort, PartyUdp.UdpEndpoint, uint, byte)>();
			foreach (var item4 in members)
			{
				uint item2 = item4.Item2;
				if (item2 == item || !_online.TryGetValue((int)item2, out GameSession value) || (object)value.UdpEndpoint == null)
				{
					continue;
				}
				PartyUdp.UdpEndpoint udpEndpoint = value.UdpEndpoint;
				if (udpEndpoint.PortWord != 0 && SameUdpContext(target, value) && value.Peer != 0)
				{
					list.Add(((ushort)item2, udpEndpoint, (uint)value.Peer, 100));
					if (list.Count >= 4)
					{
						break;
					}
				}
			}
			if (list.Count > 0)
			{
				_log.Write($"DIAG party-endpoint-map toChar={target.Selected?.Id} toPeer={target.Peer} party={target.PartyId} port={target.GamePort} peers=[{string.Join(",",list.Select(p=>$"char={p.Item1}:field={p.Item3}"))}]");
                await SendToSessionAsync(target, 0, 11, PartyUdp.BuildPeers11(list), "udp-peers-11");
			}
			if (includeHosts) await SendPartyHostAsync(target, members);
			target = null;
		}
	}

    private async Task SendPartyHostAsync(GameSession target, List<(string, uint)> members, bool initializeScene=false)
    {
        byte slot = HostSlotFor(target, members);
        if (!initializeScene && target.LastUdpHostSlot == slot) return;
        target.LastUdpHostSlot = slot;
        await SendToSessionAsync(target, 0, 26, PartyUdp.BuildHost26(slot), "udp-host-26");
    }

	private static bool SameUdpContext(GameSession a, GameSession b)
	{
		bool flag = a.Phase == "Dungeon";
		bool flag2 = b.Phase == "Dungeon";
		if (flag != flag2)
		{
            // A Prey landing has already sent N29 to the whole squad. The
            // first C37 must include still-loading peers in N11 before N9
            // caches their endpoints. N3 continues to require their own C37.
            return flag && b.Phase=="DungeonSelect" &&
                a.Prey is {Flight:not null,Finished:false,Failed:false} && a.Prey==b.Prey &&
                a.PartyId!=0 && a.PartyId==b.PartyId &&
                a.SpecialRunPartyId==a.PartyId && b.SpecialRunPartyId==a.PartyId &&
                a.DungeonId!=0 && a.DungeonId==b.DungeonId && a.MapId!=0 && a.MapId==b.MapId;
		}
		if (flag && a.DungeonId != b.DungeonId)
		{
			return false;
		}
		return true;
	}

	private byte HostSlotFor(GameSession target, List<(string Account, uint CharId)> members)
	{
        // N26 also enters the native leader-announcement branch when its slot
        // differs from the party leader. Independent room occupancy must never
        // elect a different party-wide UDP host; keep the same selection as N9.

		byte b = 0;
		while (b < members.Count && b <= 3)
		{
			uint item = members[b].CharId;
			if (_online.TryGetValue((int)item, out GameSession value) &&
                (target.SpecialRunPartyId == target.PartyId && target.PartyId != 0 || SameUdpContext(target, value)))
			{
				return b;
			}
			b++;
		}
		return 0;
	}

	private TutorialCatalog.Route? BladeIntroExit(GameSession s)
    {
        if (s.Selected==null || !CharStore.IsTutorialFinished(s.Selected)
            || !s.AcceptedQuests.Contains(12450u) || !BladeSongRestricted(s)
            || BladeDestination(s)!=130) return null;
        var route=TutorialCatalog.For(s.Selected);
        return route.EventOnly && route.Town[0]==130 ? route : null;
    }

    private void MarkTutorialFinished(GameSession s)
	{
		if ((object)s.Selected == null || s.Account == null || CharStore.IsTutorialFinished(s.Selected))
		{
			return;
		}
		CharRow updated = _store.SetTutorialFinished(s.Account, s.Selected.Id);
		if ((object)updated == null)
		{
			_log.Write($"DIAG tutorial-finished FAILED char={s.Selected.Id} name={s.Selected.Name}");
			return;
		}
		s.Selected = updated;
		int num = s.Roster.FindIndex((CharRow c) => c.Id == updated.Id);
		if (num >= 0)
		{
			s.Roster[num] = updated;
		}
        var intro=s.AcceptedQuests.ToList();
        ReconcileBladeIntro(s,intro);
        if(!intro.SequenceEqual(s.AcceptedQuests)){
            s.AcceptedQuests=intro;
            PersistAcceptedQuests(s);
        }
		_log.Write($"DIAG tutorial-finished char={updated.Id} name={updated.Name} account={s.Account}");
	}

	private async Task RefreshStaleGuideAsync(Stream stream, GameSession s, ushort id)
    {
        var row = s.Selected;
        await SendAsync(stream,s,0,342,QuestSnapshot(s,row,s.Town,s.Area),"guide-completed342",compressed:true);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"guide-active561");
        await SendAsync(stream,s,0,21,Packets.QuestList(row.Level,QuestCatalog.GuidanceOffers(row)),"guide-available21");
        _log.Write($"DIAG stale-quest-guide char={row.Id} retired={id}");
    }

    private void PersistAcceptedQuests(GameSession s)
	{
		if ((object)s.Selected == null || s.Account == null)
		{
			return;
		}
		CharRow updated = _store.SetAcceptedQuests(s.Account, s.Selected.Id, s.AcceptedQuests);
		if ((object)updated == null)
		{
			_log.Write($"DIAG persist-quests FAILED char={s.Selected.Id} name={s.Selected.Name}");
			return;
		}
		s.Selected = updated;
		int num = s.Roster.FindIndex((CharRow c) => c.Id == updated.Id);
		if (num >= 0)
		{
			s.Roster[num] = updated;
		}
	}

	private static int AvailableSp(GameSession s, int level)
	{
		if (IsDuelChannel(s))
			return (int)(s.Selected == null ? DuelSkillRules.SpBudget : CharStore.AvailableDuelSp(s.Selected));
		long spent = s.Selected == null ? 0 : CharStore.GetSpSpent(s.Selected);
		return (int)Math.Max(0L, CharStore.TotalSpForLevel(level) - spent);
	}
	private static int AvailableTp(GameSession s) => s.Selected == null ? 0 : IsDuelChannel(s) ? CharStore.AvailableDuelTp(s.Selected) : CharStore.AvailableTp(s.Selected);
	private static Dictionary<int, (int Level, int Slot)> ActiveSkills(GameSession s) => s.Selected == null ? new() : IsDuelChannel(s) ? CharStore.GetDuelSkills(s.Selected) : CharStore.GetSkills(s.Selected);
    private static bool SkillMasterForDisplay(GameSession s) =>
        !IsDuelChannel(s) && s.PremiumDeadlines?.GetValueOrDefault(PremiumContracts.SkillMasterType) > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	private static Dictionary<int, (int Level, int Slot)> SkillsForClient(GameSession s) =>
		s.Selected == null ? new() : IsDuelChannel(s) ? CharStore.GetDuelSkillsForClient(s.Selected) :
            CharStore.SkillsForDisplay(s.Selected, SkillMasterForDisplay(s));

	private static List<(int Slot, int Skill, int Level)> SkillList(GameSession s)
	{
		if (s.Selected == null) return Packets.DefaultSkills.Select(d => ((int)d.Slot, (int)d.Skill, (int)d.Level)).ToList();
		return SkillsForClient(s).OrderBy(kv => kv.Value.Slot).Select(kv => (kv.Value.Slot, kv.Key, kv.Value.Level)).ToList();
	}

	private static byte[] SkillInfoFor(GameSession s, bool town, int? sp = null, int? tp = null)
	{
		if (s.Selected != null && !IsDuelChannel(s) && CharStore.IsSkillTreeExpanded(s.Selected))
			return Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(s.Selected, SkillMasterForDisplay(s)));
		int spValue = sp ?? AvailableSp(s, s.Selected?.Level ?? 1);
		int tpValue = tp ?? AvailableTp(s);
		return Packets.BuildSkillInfo(spValue,SkillList(s),tpValue,
            s.Selected==null || IsDuelChannel(s) ? null : CharStore.SkillCommands(s.Selected));
	}

    private void CommitConfirmedAdventureName(GameSession s,string stage)
    {
        var pending=s.PendingAdventureName;
        s.PendingAdventureName=null;
        if(!s.Authed || string.IsNullOrEmpty(s.Account) ||
           pending is not { Confirmed:true } confirmed || confirmed.Account!=s.Account)return;
        var existing=_store.GetAdventureGroup(s.Account);
        if(!string.IsNullOrEmpty(existing))
        {
            s.AdventureGroup=existing;
            return;
        }
        _store.SetAdventureGroup(s.Account,confirmed.Name);
        s.AdventureGroup=confirmed.Name;
        _log.Write($"adventure-group account={s.Account} confirmed on {stage}");
    }

	private async Task SendRosterAsync(Stream stream, GameSession s)
	{
		s.Roster = CharStore.OrderRoster(_store.ListCharacters(s.Account));
		// DIAG blade-song-convert: 满100/活动结束未满100的活动角色在名单阶段转正常（幂等）。
		BladeSongConvertRoster(s);
		await SendAsync(stream, s, 0, 2, Packets.Roster(s.Roster), "roster");
		await SendAsync(stream, s, 0, 108, Wire.ZlibCompress(Activities.VisibilityPacket()), "roster-activities108", compressed: true);
		if(Activities.Active(802))await SendPass21(stream,s,_store.GetSeason(s.Account));
        var levelupActivity = PrimaryLevelupActivity(s);
		byte[] rosterEvent1588 = levelupActivity == LevelupActivity.GrowthBooster ? GrowthBoosterRosterBody(s) : BladeSongRosterBody(s);
		await SendAsync(stream, s, 0, 1588, rosterEvent1588, levelupActivity == LevelupActivity.GrowthBooster ? "roster-growth1588" : "roster-bladesong1588");
		await SendAsync(stream, s, 0, 1631, Convert.FromHexString("FFFFFFFF0200000000000000"), "roster-burst1631");
		string adventureGroup = s.AdventureGroup;
		if (string.IsNullOrEmpty(adventureGroup) && s.Account != null)
		{
			adventureGroup = _store.GetAdventureGroup(s.Account);
		}
		if (string.IsNullOrEmpty(adventureGroup))
		{
			await SendAsync(stream, s, 0, 1363, Convert.FromHexString("0000000001"), "roster-burst1363");
		}
		else
		{
			byte[] bytes = Encoding.GetEncoding(54936).GetBytes(adventureGroup);
			List<byte> list = new List<byte>();
			Wire.PutU32(list, (uint)bytes.Length);
			list.AddRange(bytes);
			list.Add(1);
			await SendAsync(stream, s, 0, 1363, list.ToArray(), "roster-burst1363-named");
		}
		await SendAsync(stream, s, 0, 1767, _store.RosterImages(s.Account), "roster-burst1767");
	}

	// 退选角/角色列表刷新时客户端会清空任务完成查询表，导致特殊频道选角误判未完成入场任务并跳回普通频道。
	// 按 N561(活动)→N21(手册)→N342(完成) 顺序补发刚下线角色的任务快照，恢复客户端完成查询表。
	private async Task SendRosterQuestSnapshotAsync(Stream stream, GameSession s, CharRow row, IReadOnlyList<uint> accepted, uint town, uint area)
	{
		var effectiveAccepted = QuestCatalog.EffectiveAccepted(row, accepted);
		await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(effectiveAccepted, row), "return-quest561");
		await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row)), "return-questlist21");
		await SendAsync(stream, s, 0, 342, QuestSnapshot(s, row, town, area), "return-completed342", compressed: true);
	}

	private static void FillMode0Shoulder(byte[] b, GameSession s)
	{
		if ((object)s.Selected != null)
		{
			(int, uint) tuple = CharStore.GetEquipment(s.Selected).FirstOrDefault(((int EquipSlot, uint ItemId) e) => e.EquipSlot == 17);
			if (tuple.Item2 != 0)
			{
				Array.Copy(BitConverter.GetBytes(tuple.Item2), 0, b, 487, 4);
			}
		}
	}

	private byte[] FillTownAvatarSummary(byte[] packet, GameSession session, bool dungeon=false)
    {
        if (session.Selected == null) return packet;
        // The frozen Mode0 has a bounded name followed by job/grow/level/reserved,
        // a count byte, then fourteen 25-byte appearance summaries.
        if (packet.Length < 151) throw new InvalidDataException("Truncated town appearance header");
        uint nameBytes = BitConverter.ToUInt32(packet, 147);
        if (nameBytes > 128) throw new InvalidDataException("Invalid town appearance name length");
        int countOffset = checked(151 + (int)nameBytes + 5);
        int rows = countOffset + 1;
        if (rows + 14 * 25 > packet.Length || packet[countOffset] != 14)
            throw new InvalidDataException("Unexpected town appearance summary layout");
        for (int slot = 0; slot < 14; slot++)
            if (packet[rows + slot * 25] != slot)
                throw new InvalidDataException("Unexpected town appearance slot ordering");
        var avatars = new Dictionary<int, uint>();
        foreach (var item in CharStore.GetEquipment(session.Selected))
            if (((item.EquipSlot >= 0 && item.EquipSlot <= 11) || item.EquipSlot is 17 or 24) && item.ItemId != 0)
                avatars[CharStore.ActorSlotForEquipSlot(item.EquipSlot)] = item.ItemId;
        foreach (var item in CharStore.GetWornAvatars(session.Selected))
            if (item.Slot >= 0 && item.Slot <= 11 && item.ItemId > 0 && item.ItemId < uint.MaxValue)
                avatars[item.Slot] = (uint)item.ItemId;
        if(dungeon && GaleActive(session))
            foreach(int slot in avatars.Keys.ToArray()) avatars[slot]=GaleDisplay(slot,avatars[slot]);
        for (int slot = 0; slot < 14; slot++)
            BitConverter.GetBytes(avatars.TryGetValue(slot, out uint item) ? item : uint.MaxValue)
                .CopyTo(packet, rows + slot * 25 + 1);
        foreach(var (slot,visual) in AvatarLooks.Resolve(session.Selected))
        {
            int at = rows + slot * 25;
            if (dungeon) BitConverter.TryWriteBytes(packet.AsSpan(at + 1, 4), visual);
            BitConverter.TryWriteBytes(packet.AsSpan(at + 12, 4), visual);
        }
        // 100CN 140B 角色头 raw+0x78（正文偏移 5+0x78=125）为武器幻化外观编号：
        // 客户端 Mode0 解析到该 dword 变化后会以外观槽 12 刷新武器外观。
        if (packet.Length >= 129)
        {
            uint weaponSkin = 0;
            try
            {
                var skinChar = CharStore.GetSkinState(session.Selected);
                if (skinChar.WeaponSkin != 0)
                {
                    var account = _store.GetAccountSkinState(session.Selected.AccountId);
                    var clean = SkinStorageRules.SanitizeSelections(skinChar, account, (byte)session.Selected.Job, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    weaponSkin = clean.WeaponSkin;
                }
            }
            catch { weaponSkin = 0; }
            BitConverter.GetBytes(weaponSkin).CopyTo(packet, 125);
        }
        // Client 0x3365760 reads a separate visual item at row+12. For slot 9,
        // a positive visual item also requires a length-prefixed payload after
        // row+19 (0x33658db..0x33658f9 -> 0x35f9f50 -> 0x4954320).
        if (avatars.TryGetValue(9, out uint aura) && aura > 0 && aura < uint.MaxValue)
        {
            int auraRow = rows + 9 * 25;
            BitConverter.GetBytes(aura).CopyTo(packet, auraRow + 12);
            int insert = auraRow + 20;
            byte[] expanded = new byte[packet.Length + 4];
            packet.AsSpan(0, insert).CopyTo(expanded);
            // Empty visual payload: uint32 byte length = 0.
            packet.AsSpan(insert).CopyTo(expanded.AsSpan(insert + 4));
            return expanded;
        }
        return packet;
    }

    private byte[] FillActorName(byte[] packet, GameSession session)
    {
        if (session.Selected == null) return packet;
        if (packet.Length < 151) throw new InvalidDataException("Truncated actor name header");
        // Mode 0 uses a fixed 16-byte adventure name before the actor id.
        if (packet.AsSpan(55, 6).SequenceEqual("123456"u8))
        {
            var group = session.AdventureGroup ?? _store.GetAdventureGroup(session.Selected.AccountId);
            var field = packet.AsSpan(55, 16);
            field.Clear();
            if (!string.IsNullOrEmpty(group))
                Encoding.GetEncoding(54936).GetEncoder().Convert(group.AsSpan(), field, true, out _, out _, out _);
        }
        int oldLength = checked((int)BitConverter.ToUInt32(packet, 147));
        if (oldLength > 128 || oldLength > packet.Length - 151)
            throw new InvalidDataException("Invalid actor name layout");
        byte[] name = Encoding.GetEncoding(54936).GetBytes(session.Selected.Name);
        if (name.Length == 0 || name.Length > 128)
            throw new InvalidDataException("Invalid selected character name");
        byte[] result = new byte[packet.Length - oldLength + name.Length];
        Array.Copy(packet, 0, result, 0, 147);
        BitConverter.GetBytes((uint)name.Length).CopyTo(result, 147);
        name.CopyTo(result, 151);
        Array.Copy(packet, 151 + oldLength, result, 151 + name.Length, packet.Length - 151 - oldLength);
        return result;
    }

    // 100 客户端 N2 Mode0 公会投影：模式 0 的公会 ID 位于宠物段前 U32，公会名 DSTR 与 U32 会标位于宠物段之后。
    // 位置按名称长度/光环后移计算，不改变无公会角色的原始模板字节。
    private byte[] FillGuildSummary(byte[] packet, CharRow row)
    {
        if (string.IsNullOrEmpty(row.AccountId))return packet;
        var guild = _store.GuildMembership(row.Id);
        if (guild == null) return packet;
        try
        {
            int nameLen = BitConverter.ToInt32(packet, 147);
            int rowsStart = 151 + nameLen + 6;
            int auraExtra = packet.Length - (633 + nameLen);
            if (rowsStart < 0 || auraExtra < 0 || auraExtra > 8) return packet;
            int petStart = rowsStart + 14 * 25 + auraExtra + 34;
            // Mode 0 的两个相邻字段依次为公会编号、小组编号。
            int guildIdAt = petStart - 9;
            int guildIdAltAt = petStart - 5;
            // 原版 CharacterPackets.Mode0 字节布局：宠物本体 15B（U32模板+DSTR空名+U8存活+2B+U32），
            // 随后 560 起是公会名 DSTR、564 起 U32 会标、568 U16 保留，570 起专家段 U32(1)。
            int guildBlockAt = petStart + 15;
            if (guildIdAt < 0 || guildBlockAt + 8 > packet.Length) return packet;
            var gbk = Encoding.GetEncoding(54936);
            byte[] full = gbk.GetBytes(guild.Name);
            byte[] nameBytes;
            if (full.Length <= 14) nameBytes = full;
            else
            {
                var sb = new StringBuilder();
                foreach (char ch in guild.Name)
                {
                    if (gbk.GetByteCount(sb.ToString() + ch) > 14) break;
                    sb.Append(ch);
                }
                nameBytes = gbk.GetBytes(sb.ToString());
            }
            var result = new byte[packet.Length + nameBytes.Length];
            Array.Copy(packet, 0, result, 0, guildBlockAt);
            BitConverter.GetBytes((uint)nameBytes.Length).CopyTo(result, guildBlockAt);
            Array.Copy(nameBytes, 0, result, guildBlockAt + 4, nameBytes.Length);
            Array.Copy(packet, guildBlockAt + 4, result, guildBlockAt + 4 + nameBytes.Length, packet.Length - guildBlockAt - 4);
            BitConverter.GetBytes((uint)guild.Id).CopyTo(result, guildIdAt);
            BitConverter.GetBytes(guild.Circles.FirstOrDefault(c=>c.Users.Contains(row.Id))?.Id??0).CopyTo(result, guildIdAltAt);
            BitConverter.GetBytes((uint)Math.Clamp(1, 1, 15)).CopyTo(result, guildBlockAt + 4 + nameBytes.Length);
            return result;
        }
        catch (Exception ex) { _log.Write($"DIAG guild-summary-failed char={row.Id} error={ex.GetType().Name}"); return packet; }
    }

    private byte[] UserInfo637For(GameSession s, byte phase, bool peer = false)
	{
		byte[] array = S100LogBytes.TownUserInfo637.ToArray();
        FillUserChannel(array, s);
		ushort num = (ushort)(s.Selected?.Id ?? 0);
		array[145] = (byte)(num & 0xFF);
		array[146] = (byte)(num >> 8);
		array[15] = 0; // raw profile reservation-event flag, not character level.
        array[155]=(byte)(s.Selected?.Job??0);array[156]=s.Selected==null?(byte)0:CharStore.GetGrowType(s.Selected);
        byte value = (array[157] = (byte)(s.Selected?.Level ?? 1));
		FillMode0Shoulder(array, s);
        if(s.Selected!=null)ExpertJobs.FillSummary(array,s.Selected);
        WriteExpeditionDisguise(array,s);
        array[619] = (byte)CharStore.SkillTreeWireIndex(s.Selected);
        UniqueAvatars.FillBeast(array,s);
        array = FillTownAvatarSummary(array, s);
        if(s.Selected!=null)array=PetInventory.Scene(array,s.Selected);
		_log.Write($"DIAG userinfo637 id={num} level={value} phase={phase} name={s.Selected?.Name}");
		byte[] result637 = FillActorName(array, s);
		if(s.Selected!=null)result637=FillGuildSummary(result637,s.Selected);
		// Noti 2 Mode 0 (0x14336A4AC..0x14336A526) compares packet[3]/packet[4] against
		// Noti 1 CHANNELINFO group/id (0x148D90CD8/0x148D90CE0); only an exact match
		// inserts the peer into Table A (0x143A88DE0) read by Noti 24 (AREA_USERS) and Noti 22.
		if (peer) { _log.Write($"DIAG userinfo637-peer-A id={num} b3={result637[3]} b4={result637[4]}"); }
		return s.Selected==null ? result637 : AvatarTintRows.Scene(result637,s.Selected);
	}

	private byte[] DungeonUserInfo637For(GameSession s, bool peer = false)
	{
		byte[] array = S100LogBytes.DungeonOp2_637.ToArray();
        FillUserChannel(array, s);
		ushort num = (ushort)(s.Selected?.Id ?? 0);
		array[145] = (byte)(num & 0xFF);
		array[146] = (byte)(num >> 8);
		array[15] = 0; // raw profile reservation-event flag, not character level.
        array[155]=(byte)(s.Selected?.Job??0);array[156]=s.Selected==null?(byte)0:CharStore.GetGrowType(s.Selected);
        byte value = (array[157] = (byte)(s.Selected?.Level ?? 1));
		FillMode0Shoulder(array, s);
        if(s.Selected!=null)ExpertJobs.FillSummary(array,s.Selected);
        WriteExpeditionDisguise(array,s);
        array[619] = (byte)CharStore.SkillTreeWireIndex(s.Selected);
        // Never carry a town ride action into combat.
        if(s.Selected!=null && UniqueAvatars.Equipped(s.Selected).Effect==1040){
            array[136]=1;
            array[137]=29;
        }
        array=FillTownAvatarSummary(array,s,true);
        if(s.Selected!=null)array=PetInventory.Scene(array,s.Selected);
		_log.Write($"DIAG dungeon-userinfo637 id={num} level={value} name={s.Selected?.Name}");
		byte[] result637 = FillActorName(array, s);
		if(s.Selected!=null)result637=FillGuildSummary(result637,s.Selected);
		if (peer) { _log.Write($"DIAG dungeon-userinfo637-peer-A id={num} b3={result637[3]} b4={result637[4]}"); }
		return s.Selected==null ? result637 : AvatarTintRows.Scene(result637,s.Selected);
	}

	private byte[] DungeonUserInfo549For(GameSession s)
	{
		IReadOnlyList<(int, uint)> readOnlyList = (((object)s.Selected == null) ? CharStore.StarterEquipmentForJob(0) : CharStore.GetEquipment(s.Selected));
		List<(int, int)> list = Mode1SkillsFor(s);
		ulong num = (((object)s.Selected == null) ? 0 : CharStore.GetExp(s.Selected));
		if(GaleActive(s)) readOnlyList=readOnlyList.Select(e=>(e.Item1,GaleDisplay(e.Item1,e.Item2))).ToArray();
        var craft=CharStore.GetCraftState(s.Selected);
        byte[] array = Packets.Mode1Dynamic(readOnlyList, list, num, S100LogBytes.DungeonOp2_549, ((object)s.Selected == null) ? null : CharStore.GetWornAvatars(s.Selected), CharStore.GetUnsealed(s.Selected), s.Selected?.Job ?? 0, s.Selected?.Level ?? 1, (object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected), CharStore.GetEquipSlotStat(s.Selected),craft,CharStore.GetDurability(s.Selected),CharStore.GetChangeAbility(s.Selected),BuffSkillFor(s),(object)s.Selected == null ? null : CharStore.GetWornAvatarSockets(s.Selected),CharStore.GetInactiveSkillTreeClient(s.Selected, SkillMasterForDisplay(s)));
        FillUserChannel(array, s);
		if(s.Selected!=null){array=PetInventory.Actor(array,s.Selected);array=InjectTalismansAndRunesIntoMode1(array,s.Selected);}
        ushort num2 = (ushort)(s.Selected?.Id ?? 0);
		array[26] = (byte)(num2 & 0xFF);
		array[27] = (byte)(num2 >> 8);
		_log.Write($"DIAG dungeon-userinfo549 id={num2} name={s.Selected?.Name} equip={readOnlyList.Count} exp={num} skills=[{string.Join(",", list.Select(((int Skill, int Level) x) => $"{x.Skill}:{x.Level}"))}]");
		_log.Write($"DIAG fix-stat-recalc id={num2} job={s.Selected?.Job ?? 0} level={s.Selected?.Level ?? 1} grow={((object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected))} hp={BitConverter.ToUInt32(array, 40)} mp={BitConverter.ToUInt32(array, 44)} physAtk={BitConverter.ToUInt16(array, 48)} physDef={BitConverter.ToUInt16(array, 50)}");
        if(s.Selected!=null)AvatarLooks.FillActor(array,s.Selected);
		return s.Selected==null ? array : AvatarTintRows.Actor(array,s.Selected);
	}

	// Mode0 can destroy an existing scene actor. For the independent throne,
	// publish profiles only to the transitioning client before its N29.
	private async Task SendPreMap29PeersAsync(GameSession s){
	 if(s.PartyId==0||s.Selected==null)return;
	 foreach(var m in _parties.Members(s.PartyId)){
	  if(m.Item2==(uint)s.Selected.Id)continue;
	  if(!_online.TryGetValue((int)m.Item2,out var p))continue;
	  if(!CurrentPlayer(p)||p.Account!=m.Item1||p.PartyId!=s.PartyId||p.GamePort!=s.GamePort||p.Stream==null||p.Selected==null)continue;
	  if(!IsIndependentThrone(s)&&(p.DungeonId!=s.DungeonId||p.MapId!=s.MapId))continue;
	  if(p.Phase!="DungeonSelect"&&p.Phase!="Dungeon"&&!(IsIndependentThrone(s)&&p.Phase=="Town"))continue;
	  await SendToSessionAsync(s,0,2,DungeonUserInfo637For(p, peer: true),"pre29-peer0");
	  await SendToSessionAsync(s,0,2,DungeonUserInfo549For(p),"pre29-peer1");
	  if(!IsIndependentThrone(s)){
	   await SendToSessionAsync(p,0,2,DungeonUserInfo637For(s, peer: true),"pre29-peer0");
	   await SendToSessionAsync(p,0,2,DungeonUserInfo549For(s),"pre29-peer1");
	  }
	  _log.Write($"DIAG pre29-peers s={s.Selected.Id} peer={p.Selected.Id} dungeon={s.DungeonId} map={s.MapId}");
	 }
	}

	private byte[] TownUserInfo549For(GameSession s) => CharacterDetailsFor(s, logTown: true);

	private byte[] CharacterDetailsFor(GameSession s, bool logTown, bool inspection = false)
	{
		IReadOnlyList<(int, uint)> readOnlyList = (((object)s.Selected == null) ? CharStore.StarterEquipmentForJob(0) : CharStore.GetEquipment(s.Selected));
		List<(int, int)> list = Mode1SkillsFor(s);
		ulong num = (((object)s.Selected == null) ? 0 : CharStore.GetExp(s.Selected));
		var inactive = CharStore.GetInactiveSkillTreeClient(s.Selected, SkillMasterForDisplay(s));
		byte[] array = Packets.Mode1Dynamic(readOnlyList, list, num, S100LogBytes.TownUserInfo549, ((object)s.Selected == null) ? null : CharStore.GetWornAvatars(s.Selected), CharStore.GetUnsealed(s.Selected), s.Selected?.Job ?? 0, s.Selected?.Level ?? 1, (object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected), CharStore.GetEquipSlotStat(s.Selected),CharStore.GetCraftState(s.Selected),CharStore.GetDurability(s.Selected),CharStore.GetChangeAbility(s.Selected),inspection ? 0 : BuffSkillFor(s),(object)s.Selected == null ? null : CharStore.GetWornAvatarSockets(s.Selected),inactive);
        FillUserChannel(array, s);
		if(s.Selected!=null){array=PetInventory.Actor(array,s.Selected);array=InjectTalismansAndRunesIntoMode1(array,s.Selected);}
        ushort num2 = (ushort)(s.Selected?.Id ?? 0);
		array[26] = (byte)(num2 & 0xFF);
		array[27] = (byte)(num2 >> 8);
		if (logTown)
		{
			_log.Write($"DIAG town-userinfo549 id={num2} name={s.Selected?.Name} equip={readOnlyList.Count} exp={num} skills=[{string.Join(",", list.Select(((int Skill, int Level) x) => $"{x.Skill}:{x.Level}"))}]");
			_log.Write($"DIAG fix-stat-recalc id={num2} job={s.Selected?.Job ?? 0} level={s.Selected?.Level ?? 1} grow={((object)s.Selected == null ? 0 : CharStore.GetGrowType(s.Selected))} hp={BitConverter.ToUInt32(array, 40)} mp={BitConverter.ToUInt32(array, 44)} physAtk={BitConverter.ToUInt16(array, 48)} physDef={BitConverter.ToUInt16(array, 50)}");
		}
		if (s.Selected != null) array = AvatarTintRows.Actor(array, s.Selected);
		return inspection ? Packets.PlayerInspection(array, list.Count, inactive?.Count ?? 0) : array;
	}

	// Mode1 携带的 BuffSkill：客户端在角色包里读到 0 会把已登记的强化选择清空，
	// 所以每次投影都要带已保存且仍已学的技能（未设置/已洗掉才发 0）。
	private static int BuffSkillFor(GameSession s)
	{
		if(s.Selected==null)return 0;
		var (skill,_)=CharStore.ProjectSkillSwitch(s.Selected);
		return skill!=0&&SkillsForClient(s).ContainsKey(skill)?skill:0;
	}

	private static List<(int Skill, int Level)> Mode1SkillsFor(GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return (from t in SkillCatalog.InitialSkills
				orderby t[0]
				select (t[0], t[1])).ToList();
		}
		return (from kv in SkillsForClient(s)
			orderby kv.Key
			select (Key: kv.Key, Level: kv.Value.Level)).ToList();
	}

	private byte SettlementOptions(GameSession s)
    {
        // N261 value 1 triggers the exhausted-party notice. Entry permissions
        // remain in the individual dungeon handlers, including C72 retry.
        var members=s.PartyId==0 ? new[]{s} : SpecialMembers(s);
        // Evildom charges once at party start. Its zero per-map cost must not
        // suppress the exhausted-party notice or cause another debit.
        int minimum=s.SpecialRunKind==5 && s.Evildom!=null ? 1 : DungeonFatigue.Minimum(s.DungeonId);
        bool exhausted=CharStore.GetFatigue(s.Selected)<minimum || members.Any(p=>
            p.DungeonId==s.DungeonId && p.Phase=="Dungeon" && CharStore.GetFatigue(p.Selected)<minimum);
        return exhausted?(byte)1:(byte)9;
    }

    private static byte[] FatiguePacketFor(GameSession s)
	{
		int num = (((object)s.Selected == null) ? 156 : CharStore.GetFatigue(s.Selected));
		int num2 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigueLimit(s.Selected));
		return Packets.Fatigue(num2 - num, num2);
	}

    private void FillUserChannel(byte[] packet, GameSession session)
    {
        var channel = ChannelOp1For(session);
        packet[3] = channel[7];
        packet[4] = channel[9];
    }

	private byte[] ChannelOp1For(GameSession s)
	{
		// N1 CHANNELINFO. Group and channel ID are single-byte varints in
		// the S100 template. Do not mutate the template shared by other channels.
		byte[] array = S100LogBytes.SelectOp1_28.ToArray();
		uint group = 99;
		uint id = 14;
		if (_table != null && _table.TryGetChannelByPort(s.GamePort, out uint g, out uint i) && g <= 255 && i <= 255)
		{
			group = g;
			id = i;
		}
		array[7] = (byte)group;
		array[9] = (byte)id;
		if (group == 114)
		{
			// Prey measures symbol 205 against field 11 (0x58) of CHANNELINFO.
			// Selection and channel reconnect must use the same Unix clock as
			// PreyFlight.Arrival, not the time of the captured packet.
			uint utc = checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			// Current Unix seconds occupy exactly five protobuf varint bytes.
			for (int pos = 13; pos < 17; pos++, utc >>= 7)
				array[pos] = (byte)((utc & 0x7F) | 0x80);
			array[17] = (byte)utc;
		}
		return array;
	}

	private async Task SelectBurstAsync(Stream stream, GameSession s)
	{
                s.WisdomBuffShown=-1;
        s.PrionBuffShown=-1;
        if(s.Selected!=null && s.Selected.AccountId==s.Account && s.SpecialRunKind==0)
        {
            ApplyTicketRow(s,_store.RecoverRaidCards(s.Selected));
            await RestoreDungeonDeliveriesAsync(s);
        }
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeAvatarOptions(s.Selected)??s.Selected);
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeExpansionItems(s.Selected)??s.Selected);
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeMaterialSlots(s.Selected));
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeShopEquipment(s.Selected));
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeRevivalCoins(s.Selected));
        if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeSeriaDailyQuest(s.Selected));
        if(s.Selected!=null && !IsDuelChannel(s))ApplyTicketRow(s,_store.NormalizeBladeStarter(s.Selected));
        if(!IsDuelChannel(s)&&s.Selected!=null){var fixedSkillRow=_store.NormalizeSkillQuestDiscount(s.Selected);if(fixedSkillRow!=null){s.Selected=fixedSkillRow;int fixedSkillIndex=s.Roster.FindIndex(c=>c.Id==fixedSkillRow.Id);if(fixedSkillIndex>=0)s.Roster[fixedSkillIndex]=fixedSkillRow;}}
        if(IsDuelChannel(s)&&s.Selected!=null){var duelSkillRow=_store.NormalizeDuelSkillQuestDiscount(s.Selected);if(duelSkillRow!=null){s.Selected=duelSkillRow;int duelSkillIndex=s.Roster.FindIndex(c=>c.Id==duelSkillRow.Id);if(duelSkillIndex>=0)s.Roster[duelSkillIndex]=duelSkillRow;}}
        // 达人契约过期回收超上限技能并退 SP/TP（110 LocalSkillMasterRules.Expire，选角/登录时执行）。
        if(s.Selected!=null&&s.Account!=null&&!IsDuelChannel(s)){var exRow=_store.ExpireSkillMaster(s.Selected,DateTimeOffset.UtcNow.ToUnixTimeSeconds());if(exRow!=null&&!ReferenceEquals(exRow,s.Selected)){ApplyTicketRow(s,exRow);_log.Write($"DIAG skill-master-expired-select char={s.Selected.Id} sp={CharStore.GetSpSpent(s.Selected)}");}}
        await RefreshDailyFatigueAsync(stream,s);
		// Client clears EventMgr+0x38 (0x0325B78B -> 0x033B3C30) on channel switch and skips op8,
		// so re-publish Noti 108 on every op4 to keep raid channels (414/462/482/2449) & events active.
		await SendAsync(stream, s, 0, 108, Wire.ZlibCompress(SelectedActivityPacket(s)), "select-activities108", compressed: true);
		s.ListedTownParties.Clear();
        s.LastMenuApplyTick=0;
        var menu = s.SelectedMenu = LoadMenu(s);
        if(menu.General173() is {} general) await SendAsync(stream,s,0,173,general,"select-options173");
        await SendAsync(stream, s, 0, 376, CharStore.CharacterOptions376(s.Selected), "select-376");
		await SendAsync(stream, s, 0, 440, menu.Hotkeys440(s.Selected?.Job??0), "select-440");
		await SendAsync(stream, s, 0, 402, S100LogBytes.Select402.ToArray(), "select-402");
		await SendAsync(stream, s, 0, 426, InformNoticePackets.Second(s.Selected), "select-426");
		await SendAsync(stream, s, 0, 397, S100LogBytes.Select397.ToArray(), "select-397");
		await SendAsync(stream, s, 0, 1372, S100LogBytes.Select1372.ToArray(), "select-1372");
		await SendAsync(stream, s, 0, 715, CharStore.AccountTutorialFlagsPacket(_store.GetAccountTutorialFlags(s.Account ?? "")), "select-715");
        // The current native STORY_DIGEST_INFO is1370, not1375 (ONE_COLOR_BALL).
		await SendAsync(stream, s, 0, 2086, WatcherInfo(s), "select-2086");
		{var selectDeadlines=GetPremiumDeadlines(s);long selectNow=DateTimeOffset.UtcNow.ToUnixTimeSeconds();await SendAsync(stream, s, 1, 897, Packets.PremiumServicesSnapshot(selectDeadlines, selectNow, ServiceUsageFor(s, selectNow)), "select-897");}
		await SendAsync(stream, s, 0, 99, new byte[2], "select-mailbox99");
        await SendDungeonCountsAsync(stream,s);
        // ENTER_SELECT_DUNGEON is acknowledged only in response to C15.
		await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "select-fatigue36");
		await SendTitleBookAsync(stream, s, "select-titlebook344");
		await SendAsync(stream, s, 0, 1585, AvatarPresets.Packet(s.Selected), "select-1585");
		await SendAsync(stream, s, 0, 362, S100LogBytes.Select362.ToArray(), "select-362");
		await SendAsync(stream, s, 0, 1, ChannelOp1For(s), "select-op1-28");
		await SendAsync(stream, s, 0, 105, new byte[1], "select-105");
		await SendAsync(stream, s, 0, 2, UserInfo637For(s, 1), "select-userinfo637");
        await RestoreAppearanceAsync(stream,s);
		// The first Mode1 arrives before selection completes (N124). An empty gear
		// template here contradicts Mode0 until the town inventory arrives.
		await SendAsync(stream, s, 0, 2, CharacterDetailsFor(s, logTown: false), "select-userinfo-details");
		await SendAsync(stream, s, 0, 345, new byte[20], "select-345");
		_log.Write($"DIAG select-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
		await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "select-snapshot342", compressed: true);
		await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "select-quest561");
        await PublishVolumesAsync(stream,s);
		await SendAsync(stream, s, 0, 1370, BitConverter.GetBytes((uint)(s.Selected?.Level ?? 1)), "story-digest1370-login-level");
		await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.GuidanceOffers(s.Selected)), "select-questlist21");
		List<byte> list = new List<byte>();
		Wire.PutU32(list, (uint)(s.Selected?.Id ?? 0));
		await SendAsync(stream, s, 0, 124, list.ToArray(), "select-complete124");
		// Fixed horn announcement disabled at user request.
		s.Phase = "Selected";
	}

    private async Task CompleteEntryQuestSyncAsync(Stream stream, GameSession s)
    {
        if (!s.EntryQuestSyncPending || s.Selected == null || s.Phase != "Town") return;
        await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "entry-post-ready-completed342", compressed: true);
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "entry-post-ready-active561");
        var available = QuestCatalog.GuidanceOffers(s.Selected);
        await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected.Level, available), "entry-post-ready-quests21");
        await SendAsync(stream,s,0,1370,BitConverter.GetBytes((uint)s.Selected.Level),"entry-post-quests-story1370");
        await SendAdventureAsync(stream,s,1331,Array.Empty<byte>());
        await RefreshConquestAsync(stream,s);
        // N342 includes raid gates. Replaying C34 here retriggers quest cinematics.
        // SelectBurst precedes Town during a channel transfer.
        // POST_CHARAC_INFO initializes the native raid window's three-second entry timer.
        // Do not repeat on C825 refresh or on creation: both would restart the timer.
        if (IsAnyRaidChannel(s))
            await SendAsync(stream,s,0,1220,new byte[]{0},"raid-post-character1220");
        if (IsModernRaidChannel(s) && s.Anton == null)
        {
            await SendAsync(stream,s,0,577,AntonPackets.Directory(ChannelRaidsFor(s)),"raid-ready-directory577");
            await SendAsync(stream,s,0,579,RaidWaitingPacket(s),"raid-ready-waiting579");
        }
        s.EntryQuestSyncPending = false;
        _log.Write($"DIAG entry-quest-sync char={s.Selected.Id} active={s.AcceptedQuests.Count} available={available.Count}");
    }

	private async Task CompleteInitialTownAppearanceAsync(Stream stream, GameSession session, ushort readiness, byte[] body)
    {
        // Valid movement after a dungeon return proves the local town actor is active.
        // Keep initial-login readiness unchanged: early entry positions may precede actor creation.
        bool exitMovement = session.NeedTownAvatarResend &&
            (readiness == 35 && body.Length == 7 || readiness == 623 && body.Length == 13 ||
             readiness==36 && session.Town==59 && session.Area==2 &&
             session.RaidDraw is {PreyTeam:true,Stage:2} && session.Prey==null);
        if ((!exitMovement && readiness is not (143 or 1715)) || !session.TownAvatarRefreshPending || session.Selected == null || session.Phase != "Town") return;
        // The room already exists after readiness. Refresh appearance without
        // sending area23/areausers24 again, which rebuild the local actor.
        await SendAsync(stream, session, 0, 2, UserInfo637For(session, 2), "initial-avatar-summary");
        await RestoreAppearanceAsync(stream,session);
        await SendSelfActorAsync(stream, session, TownUserInfo549For(session), "initial-avatar-details");
        await SendAvatarInventoryAsync(stream, session);
        await SendPetsAsync(stream,session);
        // Both clients discarded their dungeon actors. Replay peers after the
        // returning client is ready, even when party/town membership is unchanged.
        foreach(var peer in _online.Values.Distinct().Where(p=>p!=session&&p.Selected!=null&&p.Stream!=null&&p.TownPeerPositionDeadline==0&&SharesTown(session,p)))
        {
            await SendTownPeerInfoAsync(session,peer);
            if(session.TownPeerPositionDeadline==0&&peer.Phase=="Town"&&!peer.TownAvatarRefreshPending)await SendTownPeerInfoAsync(peer,session);
        }
        await RestoreTownPartyMembershipAsync(session);
        // The returning client has now built its town actors. Replace the partial
        // snapshot it received while other squad members were still in the dungeon.
        if(session.NeedTownAvatarResend)await RestoreOzmaTownMapAsync(session);
        // The Prey HUD is torn down on dungeon entry. Restore it once the deck is ready.
        if(session.NeedTownAvatarResend && session.Town==59 && session.Area==3 &&
           session.Prey is {Flight:not null,Finished:false,Failed:false})
            await SendRaidClockAsync(session,DateTimeOffset.UtcNow,force:true);
            await RefreshTownSkillsAsync(stream,session);
        session.TownAvatarRefreshPending = false;
        session.NeedTownAvatarResend = false;
        _log.Write($"DIAG town-initial-avatar-ready id={session.Selected.Id} town={session.Town} area={session.Area}");
        if(session.RaidDraw is {} pendingDraw && pendingDraw.Deferred && pendingDraw.Has(session) && !pendingDraw.Done)
            await BeginDeferredRaidDrawAsync(session,DateTimeOffset.UtcNow);
    }

	private async Task EnsureBackpackInitAsync(Stream stream, GameSession s)
	{
		if (!s.BackpackInitSent && (object)s.Selected != null && !(s.Phase != "Town"))
		{
			// Lv.100 满级奖励改走邮件（2026-12-03，用户定）：旧的密制防具/武器背包直发
			// （EnsureLevel100Gear/Weapon）已停用，改发一封最高天装备邮件。
			// 触发点三处共用 TrySendLevel100HighestMailAsync，level100_highest_mail_sent
			// 标记防重复；已满级的老角色进城时回填补发，新升到 100 级的当场发。
			var mail100 = await TrySendLevel100HighestMailAsync(s.Account, s.Selected.Id);
			if (mail100.Sent)
			{
				if ((object)mail100.Row != null)
				{
					s.Selected = mail100.Row;
					int mi100 = s.Roster.FindIndex((CharRow c) => c.Id == mail100.Row.Id);
					if (mi100 >= 0)
					{
						s.Roster[mi100] = mail100.Row;
					}
				}
				await AlarmMailboxAsync(s.Selected.Id);
			}
            await SendTownInventoryBeforeAreaAsync(stream, s, "town-lazy");
            await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "town-userinfo549-lazy");
            await SendQuickbarReconcileAsync(stream, s);
            await SendJadesAsync(stream,s);
			await SendAsync(stream, s, 0, 19, SkillInfoFor(s, true, AvailableSp(s, s.Selected.Level), AvailableTp(s)), "town-skill19-lazy");
			s.BackpackInitSent = true;
			_log.Write($"DIAG backpack-init-lazy id={s.Selected.Id} bag+worn=13");
		}
	}

	// ---- op393 解除魔法封印：体 4 字节 [U16 目标格子][U16 工具格子]，工具格子须为 0xFFFF；
	// 校验（装备、未开封、金币够）→ 掷属性 → 写持久化 → 扣费 → 回两条 noti 14（物品行 + 金币行）。
	// 重复开封不收费、不重掷（S100 EquipmentService.UnsealEquipment）。费用与属性池先按 S100 回归测试值（150 金、1 条 ID 15），PVF 封印表待核 ----
	private const int UnsealFeeGold = 150;

	private async Task HandleUnsealAsync(Stream stream, GameSession s, byte[] body)
	{
		if (!CurrentPlayer(s)) { _log.Write($"DIAG unseal-unauth"); return; }
		if (body.Length != 4) { _log.Write($"DIAG unseal-badbody len={body.Length}"); return; }
		ushort slot = (ushort)(body[0] | (body[1] << 8));
		ushort toolSlot = (ushort)(body[2] | (body[3] << 8));
		int charId = s.Selected!.Id;
		string account = s.Account!;
		if (toolSlot != 0xFFFF) { _log.Write($"DIAG unseal-tool char={charId} slot={slot} tool={toolSlot}"); return; }
		var row = _store.FindCharacter(charId);
		if (row == null) return;
		var inv = CharStore.GetInventory(row);
		var item = inv.FirstOrDefault(i => i.Slot == slot);
		if (item.ItemId == 0) { _log.Write($"DIAG unseal-noslot char={charId} slot={slot}"); return; }
		if (!CharStore.IsKnownEquipment(item.ItemId)) { _log.Write($"DIAG unseal-notequip char={charId} slot={slot} item={item.ItemId}"); return; }
		var unsealed = CharStore.GetUnsealed(row);
		if (unsealed.ContainsKey(slot)) { _log.Write($"DIAG unseal-already char={charId} slot={slot} item={item.ItemId}"); return; }
		int gold = CharStore.GetGold(row);
		if (gold < UnsealFeeGold) { _log.Write($"DIAG unseal-nogold char={charId} slot={slot} gold={gold} fee={UnsealFeeGold}"); return; }
		// fix-seal-roll: roll the seal from the PVF true table (SealCatalog).
		// The old hardcoded (id=15, w1=w2=10, count=1) was a WEAPON seal
		// (group 1000/1001) copied onto armor; armor group 1002 has no
		// id 15, so the client computed a negative contribution for the
		// piece and unequipping showed green (increase). Fee stays 150.
		var (sealCount, ids, w1, w2) = SealCatalog.Roll(item.ItemId, Random.Shared);
		int sealGroup = SealCatalog.IsArmor(item.ItemId) ? 1002 : 1000;
		_log.Write($"DIAG fix-seal-roll char={charId} slot={slot} item={item.ItemId} group={sealGroup} count={sealCount} ids={string.Join(",", ids)} w1={string.Join(",", w1)} w2={string.Join(",", w2)}");
		var after = _store.SetUnsealed(account, charId, slot, sealCount, ids, w1, w2);
		if (after == null) { _log.Write($"DIAG unseal-save-fail char={charId} slot={slot}"); return; }
		after = _store.SetGold(account, charId, gold - UnsealFeeGold);
		if(after!=null){s.Selected=after;int rosterIndex=s.Roster.FindIndex(c=>c.Id==charId);if(rosterIndex>=0)s.Roster[rosterIndex]=after;}
        var unsealedNow = CharStore.GetUnsealed(after ?? row);
		await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, item.ItemId, item.Count, unsealedNow), "unseal-item14");
		await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(0, 0, Math.Max(0, gold - UnsealFeeGold)), "unseal-gold14");
		_log.Write($"DIAG unseal-ok char={charId} slot={slot} item={item.ItemId} fee={UnsealFeeGold} gold={gold - UnsealFeeGold}");
	}

	// DIAG fix-slot507: quest completion ticket (op507 USE_STACKABLE_ACTION).
	// NOT op44 (USE_STACKABLE, generic consumables). Body 19B:
	// [U16 bagSlot][U8 0][U32 0][U32 action][U32 0][U32 0].
	// S100 QuestService.UseCompletionTicket (QuestService.cs:104-204).
	// Ticket -> quests is hardcoded here; S100 reads the PVF .stk at runtime
	// (QuestCompletionTicketCatalog), FreshRoot has no .stk reader:
	//   490710143 aux ticket    -> [674, 649]  Lv.60, slot bit 1
	//   490710144 magic stone   -> [675, 650]  Lv.65, slot bit 2
	//   490710145 earring       -> [2635, 2636] Lv.90, slot bit 16
	// Awakening tickets (S100 first -> action 119, second -> action 122).
	// One ticket clears the whole chain and advances grow_type:
	//   490710141 1st awakening -> [5154,5155,5156,5157] Lv.50, grow 5->21
	//   490710142 2nd awakening -> [5162,5163,5164,5165,5166,5167] Lv.75, grow 21->37
	// No 3rd-awakening ticket exists (S100 has no "third awaken clear").
	// The prerequisite quest is the first entry of each list, so the
	// "prerequisite in the ticket list" check is satisfied by construction.
	// Completing the [slot expansion] quest sets ex_equip_slot_stat
	// (649->|=1, 650->|=2, 2636->|=16; all three = 19); Mode1 offset 132
	// carries it to the client (S100 CharacterPackets.Mode1:
	// U32(statsLen).Raw(stats).U8(slotState)).
	// Reply order: op507 ACK 8B -> noti 14 (remaining stack) -> noti 2
	// Mode1 full -> noti 561 / 342 / 21. Failure ACK is 10B
	// [0][U16 19][U16 slot][0][U32 action] (S100 format; the U16 19 error
	// code meaning was not found in the decompile).
	// NOT implemented for slot tickets: 1000ms cooldown and packet-seq
	// idempotency (a second use is rejected as already completed and
	// consumes nothing). Awakening tickets DO enforce the 1000ms cooldown
	// (GameSession.LastTicketUse).
	private async Task HandleUseTicketAsync(Stream stream, GameSession s, byte[] body)
	{
		if (!CurrentPlayer(s)) { _log.Write("DIAG ticket507-unauth"); return; }
		if (body.Length != 19) { _log.Write($"DIAG ticket507-badbody len={body.Length}"); return; }
        if(await HandleBattlePassContractAsync(stream,s,body))return;
		int off = 0;
		ushort slot = Wire.ReadU16(body, ref off);
		byte zero0 = body[off++];
		uint zero1 = Wire.ReadU32(body, ref off);
		uint action = Wire.ReadU32(body, ref off);
		uint zero2 = Wire.ReadU32(body, ref off);
		uint zero3 = Wire.ReadU32(body, ref off);
        if(action==292){
            if(body.Length!=19 || zero0!=0 || zero1!=0 || zero2!=0 || zero3!=0)
                await SendTicket507FailAsync(stream,s,slot,action);
            else await UseOzmaStageAsync(stream,s,507,slot,0,0);
            return;
        }
        if(s.Selected != null)
        {
            var source = CharStore.GetInventory(s.Selected).FirstOrDefault(i => i.Slot == slot);
            if (zero0==0 && zero1==0 && zero2==0 && zero3==0 &&
                await TryUseAccountItemAsync(stream,s,slot,source.ItemId,body,action)) return;
            if (await TryUseCapsuleAsync(stream,s,507,body,slot,action,source.ItemId)) return;
        }
        if(action==220)
        {
            if(zero0!=0 || zero1!=0 || zero2!=0 || zero3!=0)
                await SendTicket507FailAsync(stream,s,slot,action);
            else await ExpandAvatarPresetAsync(stream,s,slot);
            return;
        }
        if(await TryArtifactCloneAsync(stream,s,slot,zero0,zero1,action,zero2,zero3))return;
		// 110CN 皮肤仓库券：action 200/203（[add skin storage]）与 264（[use emotion expression]）。
		if (SkinStorageCatalog.IsVoucherAction(action))
		{
			await HandleSkinVoucher507Async(stream, s, slot, zero0, zero1, action, zero2, zero3);
			return;
		}
		if (zero0 == 0 && zero1 == 0 && zero2 == 0 && zero3 == 0 && s.Selected != null && CurrentPlayer(s))
		{
			var expansionRow = _store.FindCharacter(s.Selected.Id);
			var expansionItem = expansionRow == null ? default : CharStore.GetInventory(expansionRow).FirstOrDefault(i => i.Slot == slot);
			if (expansionItem.ItemId > 0 && ExpansionCatalog.Resolve(expansionItem.ItemId) != null
				&& await TryHandleExpansionUse507Async(stream, s, slot, action, expansionRow!, expansionItem)) return;
		}
		if (action is 65 or 66)
		{
			await HandleAvatarConversionAsync(stream, s, slot, zero0, zero1, action, zero2, zero3);
			return;
		}
		if (zero0 != 0 || zero1 != 0 || zero2 != 0 || zero3 != 0)
		{
			_log.Write($"DIAG ticket507-badbody slot={slot} action={action} zeros={zero0}/{zero1}/{zero2}/{zero3}");
			return;
		}
		if (action == WatcherBoxCatalog.UseAction && zero0 == 0 && zero1 == 0 && zero2 == 0 && zero3 == 0)
		{
			await HandleWatcherBox507Async(stream, s, slot, action);
			return;
		}
		// Match the action to the actual inventory item in HandleGenericUse507Async.
		if (zero0 == 0 && zero1 == 0 && zero2 == 0 && zero3 == 0 && s.Selected != null)
		{
			var probeRow = _store.FindCharacter(s.Selected.Id);
			var probeItem = probeRow == null ? default : CharStore.GetInventory(probeRow).FirstOrDefault(i => i.Slot == slot);
			if (probeItem.ItemId > 0 && await TryHandleGrowthBoosterUse507Async(stream, s, slot, action, probeRow!, probeItem)) return;
		}
		if ((action is 193 or 58) && zero0 == 0 && zero1 == 0 && zero2 == 0 && zero3 == 0)
		{
			await HandleGenericUse507Async(stream, s, slot, action);
			return;
		}
		int charId = s.Selected!.Id;
		string account = s.Account!;
		// Ticket actions handled here: 130 slot tickets, 119/122 awakening
		// tickets and 99/183 achievement-title tickets. The [third awaken clear]
		// ticket (10314891) is recognised by item id because its client action
		// number is not part of the reference label table; any action is
		// accepted and echoed back unchanged.
		if (action is not (130 or 119 or 122 or 99 or 183 or 171 or 182 or 181))
		{
			// Known ticket items (main-line 171/182/181, third awakening, etc.)
			// are recognized by item id so the exact client action number does not
			// drop the request before the handler validates the source item.
			var peekRow = _store.FindCharacter(charId);
			var peekItem = peekRow == null ? default : CharStore.GetInventory(peekRow).FirstOrDefault(i => i.Slot == slot);
			if (!CompletionTicketCatalog.IsKnownTicketItem(peekItem.ItemId))
			{
                _log.Write($"DIAG ticket507-unsupported char={charId} slot={slot} item={peekItem.ItemId} action={action}");
                await SendTicket507FailAsync(stream,s,slot,action);
				return;
			}
		}
		if (s.Phase != "Town")
		{
			_log.Write($"DIAG ticket507-notown char={charId} phase={s.Phase}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var row = _store.FindCharacter(charId);
		if (row == null) return;
		var inv = CharStore.GetInventory(row);
		var item = inv.FirstOrDefault(i => i.Slot == slot);
		if (item.ItemId == 0)
		{
			_log.Write($"DIAG ticket507-noslot char={charId} slot={slot}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		// Awakening tickets (S100 QuestCompletionTicketCatalog: first -> 119,
		// second -> 122). One ticket clears the whole awakening chain and
		// advances grow_type; handled separately from the slot tickets.
		if (action == 119 || action == 122)
		{
			await HandleAwakeningTicketAsync(stream, s, slot, action, item.ItemId, charId, account, row);
			return;
		}
		if (action == 99 || action == 183)
		{
			await HandleAchievementTicketAsync(stream, s, slot, action, item.ItemId, charId, account, row);
			return;
		}
		if (CompletionTicketCatalog.TryMainLineTicket(item.ItemId, out var mainKind, out int mainMaxLevel))
		{
			await HandleMainLineTicketAsync(stream, s, slot, action, item.ItemId, charId, row, mainKind, mainMaxLevel);
			return;
		}
		if (CompletionTicketCatalog.IsThirdAwakeningTicket(item.ItemId))
		{
			await HandleThirdAwakeningTicketAsync(stream, s, slot, action, item.ItemId, charId, account, row);
			return;
		}
		if (!CompletionTicketCatalog.TrySlotTicket(item.ItemId, out var quests, out int minLevel, out int slotBit))
		{
			_log.Write($"DIAG ticket507-notticket char={charId} slot={slot} item={item.ItemId} action={action}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		// Explicit [any quest clear] lists may name quests retired from the current
		// quest.lst (old event coupons); only existing quest ids can be marked.
		if (slotBit == 0)
		{
			quests = quests.Where(QuestCatalog.Exists).ToArray();
			if (quests.Length == 0)
			{
				_log.Write($"DIAG ticket507-notarget char={charId} ticket={item.ItemId} action={action}");
				await SendTicket507FailAsync(stream, s, slot, action);
				return;
			}
		}
		if (s.Selected.Level < minLevel)
		{
			_log.Write($"DIAG ticket507-lowlevel char={charId} ticket={item.ItemId} level={s.Selected.Level} need={minLevel}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var completed = CharStore.GetCompletedQuests(row);
		if ((CharStore.GetEquipSlotStat(row) & slotBit) != 0 || quests.All(q => completed.Contains(q)))
		{
			_log.Write($"DIAG ticket507-already char={charId} ticket={item.ItemId} quests=[{string.Join(",", quests)}]");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var committed = _store.CommitCompletionTicket(row,slot,item.ItemId,quests,slotBit,null);
        if(committed.Row==null){await SendTicket507FailAsync(stream,s,slot,action);return;}
        var removed=(Remaining:committed.Remaining, Row:committed.Row);
        int stat=CharStore.GetEquipSlotStat(committed.Row);
        ApplyTicketRow(s,committed.Row);
		// op507 ACK 8B: [1][U16 slot][0][U32 130]
		byte[] ack = new byte[8];
		ack[0] = 1;
		BitConverter.GetBytes(slot).CopyTo(ack, 1);
		ack[3] = 0;
		BitConverter.GetBytes(130u).CopyTo(ack, 4);
		await SendAsync(stream, s, 1, 507, ack, "ack-ticket507");
		// noti 14: remaining stack (empty row when the last ticket is used).
		if (removed.Remaining > 0)
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, item.ItemId, removed.Remaining), "ticket507-item14");
		else
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, 0xFFFFFFFF, 0), "ticket507-item14-empty");
		await ProjectCompletionTicketsAsync(stream,s,quests);
		_log.Write($"DIAG ticket507-ok id={charId} ticket={item.ItemId} slot={slot} quests=[{string.Join(",", quests)}] bit={slotBit} stat={stat} remaining={removed.Remaining}");
	}

	// All applicable class/branch ticket chains and automatic skill floors are
    // extracted from this PVF. Keep the existing branch while advancing stage;
    // publish mode0, mode1 and skills after the single durable ticket commit.
	private async Task HandleAwakeningTicketAsync(Stream stream, GameSession s, ushort slot, uint action, long ticketItemId, int charId, string account, CharRow row)
    {
        int stage=action==119?1:2;
        bool knownTicket=stage==1?CompletionTicketCatalog.FirstAwakeningTicketIds.Contains(ticketItemId):CompletionTicketCatalog.SecondAwakeningTicketIds.Contains(ticketItemId);
        // Single-parameter tickets (1 / 0) declare "外传角色无法使用": jobs 9/10
        // are the 外传 classes (dark knight / creator).
        bool outcastExcluded=row.Job is 9 or 10&&(stage==1?CompletionTicketCatalog.FirstAwakeningNoOutcastIds.Contains(ticketItemId):CompletionTicketCatalog.SecondAwakeningNoOutcastIds.Contains(ticketItemId));
        byte oldGrow=CharStore.GetGrowType(row);var profile=AwakeningProfiles.Get(row.Job,oldGrow&15,stage);
        if(!knownTicket || outcastExcluded || profile==null || profile.Quests.Length==0 || (oldGrow>>4)!=stage-1 || row.Level<profile.MinLevel ||
           (DateTimeOffset.UtcNow-s.LastTicketUse).TotalMilliseconds<1000)
        {await SendTicket507FailAsync(stream,s,slot,action);return;}
        byte newGrow=(byte)((oldGrow&15)|(stage<<4));
        var committed=_store.CommitCompletionTicket(row,slot,ticketItemId,profile.Quests,0,newGrow);
        if(committed.Row==null){await SendTicket507FailAsync(stream,s,slot,action);return;}
        ApplyTicketRow(s,committed.Row);s.LastTicketUse=DateTimeOffset.UtcNow;
        var ack=new byte[8];ack[0]=1;BitConverter.GetBytes(slot).CopyTo(ack,1);BitConverter.GetBytes(action).CopyTo(ack,4);
        await SendAsync(stream,s,1,507,ack,"ack-ticket507-awaken");
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,committed.Remaining>0?ticketItemId:4294967295L,committed.Remaining),"ticket507-awaken-item14");
        await ProjectCompletionTicketsAsync(stream,s,profile.Quests,true);
        _log.Write($"DIAG ticket507-awaken-ok id={charId} job={row.Job} branch={oldGrow&15} stage={stage} grow={oldGrow}->{newGrow} remaining={committed.Remaining}");
    }

	// 99/183 achievement-title ticket. Both actions share the reference rule:
	// complete the title-book general (普通成就) quests whose level is at or
	// below the character, grant only their title items (no exp/gold/other
	// items) and leave every other quest category untouched. Titles go straight
	// into their etc/titlebook.etc general slots; titles already owned (worn, in
	// the bag or already stored) are not duplicated.
	private async Task HandleAchievementTicketAsync(Stream stream, GameSession s, ushort slot, uint action, long ticketItemId, int charId, string account, CharRow row)
	{
		bool achievement = action == 99;
		bool idMatch = achievement ? CompletionTicketCatalog.AchievementTicketIds.Contains(ticketItemId) : CompletionTicketCatalog.SideTicketIds.Contains(ticketItemId);
		if (!idMatch)
		{
			_log.Write($"DIAG ticket507-notticket char={charId} slot={slot} item={ticketItemId} action={action}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var completed = CharStore.GetCompletedQuests(row);
		var targets = CompletionTicketCatalog.GeneralTitleQuests
			.Where(t => t.MinLevel <= row.Level && !completed.Contains(t.QuestId))
			.ToList();
		if (targets.Count == 0)
		{
			_log.Write($"DIAG ticket507-noachievement char={charId} ticket={ticketItemId} action={action} level={row.Level}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var titles = new List<(int Category, int Index, long Item)>();
		var seen = new HashSet<long>();
		foreach (var target in targets)
		{
			if (seen.Contains(target.TitleItemId) || CharStore.OwnsTitle(row, target.TitleItemId)) continue;
			if (!TitleBookCatalog.TryFindItem(target.TitleItemId, out int category, out int index) || category != 0) continue;
			titles.Add((category, index, target.TitleItemId));
			seen.Add(target.TitleItemId);
		}
		var questIds = targets.Select(t => t.QuestId).ToArray();
		var committed = _store.CommitAchievementTicket(row, slot, ticketItemId, questIds, titles);
		if (committed.Row == null)
		{
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		ApplyTicketRow(s, committed.Row);
		// op507 ACK 8B echoes the native action (99 or 183).
		byte[] ack = new byte[8];
		ack[0] = 1;
		BitConverter.GetBytes(slot).CopyTo(ack, 1);
		ack[3] = 0;
		BitConverter.GetBytes(action).CopyTo(ack, 4);
		await SendAsync(stream, s, 1, 507, ack, "ack-ticket507-achievement");
		await SendAsync(stream, s, 0, 14, committed.Remaining > 0
			? Packets.UpdateItem14(slot, ticketItemId, committed.Remaining)
			: Packets.UpdateItem14(slot, 0xFFFFFFFF, 0), "ticket507-achievement-item14");
		await ProjectCompletionTicketsAsync(stream, s, questIds);
		await SendTitleBookAsync(stream, s, "ticket507-titlebook358");
		_log.Write($"DIAG ticket507-achievement-ok id={charId} action={action} ticket={ticketItemId} level={row.Level} completed={questIds.Length} titles={titles.Count} remaining={committed.Remaining}");
	}

	// [third awaken clear] (10314891): level 100 and stage 2 (second awakening)
	// required. Finishes the stage-3 quest chain stored in AwakeningProfiles
	// (6413/12313/6420..6423) and applies the same grow/skill transition as
	// finishing 6423 with Roy, in one durable commit.
	private async Task HandleThirdAwakeningTicketAsync(Stream stream, GameSession s, ushort slot, uint action, long ticketItemId, int charId, string account, CharRow row)
	{
		byte oldGrow = CharStore.GetGrowType(row);
		var profile = AwakeningProfiles.Get(row.Job, oldGrow & 15, 3);
		if (!CompletionTicketCatalog.IsThirdAwakeningTicket(ticketItemId) || profile == null || profile.Quests.Length == 0 ||
			(oldGrow >> 4) != 2 || row.Level < 100 || row.Level < profile.MinLevel ||
			(DateTimeOffset.UtcNow - s.LastTicketUse).TotalMilliseconds < 1000)
		{
			_log.Write($"DIAG ticket507-third-awaken-fail id={charId} ticket={ticketItemId} action={action} job={row.Job} grow={oldGrow} level={row.Level}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var completed = CharStore.GetCompletedQuests(row);
		var quests = profile.Quests.Where(q => !completed.Contains(q)).ToArray();
		if (quests.Length == 0)
		{
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		var committed = _store.CommitThirdAwakeningTicket(row, slot, ticketItemId, profile.Quests);
		if (committed.Row == null)
		{
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		ApplyTicketRow(s, committed.Row);
		s.LastTicketUse = DateTimeOffset.UtcNow;
		byte[] ack = new byte[8];
		ack[0] = 1;
		BitConverter.GetBytes(slot).CopyTo(ack, 1);
		ack[3] = 0;
		BitConverter.GetBytes(action).CopyTo(ack, 4);
		await SendAsync(stream, s, 1, 507, ack, "ack-ticket507-third-awaken");
		await SendAsync(stream, s, 0, 14, committed.Remaining > 0
			? Packets.UpdateItem14(slot, ticketItemId, committed.Remaining)
			: Packets.UpdateItem14(slot, 0xFFFFFFFF, 0), "ticket507-third-awaken-item14");
		await ProjectCompletionTicketsAsync(stream, s, profile.Quests, true);
		_log.Write($"DIAG ticket507-third-awaken-ok id={charId} job={row.Job} branch={oldGrow & 15} action={action} grow={oldGrow}->{CharStore.GetGrowType(committed.Row)} remaining={committed.Remaining}");
	}

	// The client asks to use an ordinary stackable (193) or a fatigue potion (58).
	// Ticket handling above only owns 130/119/122, so without this every normal
	// consumable (growth capsules included) was dropped without a reply.
	private async Task HandleGenericUse507Async(Stream stream, GameSession s, ushort slot, uint action)
	{
		if (s.Selected == null || s.Account == null) return;
		if (s.Phase != "Town") { _log.Write($"DIAG use507-notown char={s.Selected.Id} phase={s.Phase}"); await SendTicket507FailAsync(stream, s, slot, action); return; }
		var row = _store.FindCharacter(s.Selected.Id);
		if (row == null) return;
		var inv = CharStore.GetInventory(row);
		int idx = inv.FindIndex(i => i.Slot == slot && i.Count > 0);
		if (idx < 0) { _log.Write($"DIAG use507-noslot char={row.Id} slot={slot}"); await SendTicket507FailAsync(stream, s, slot, action); return; }
		var item = inv[idx];
		if (GiftCatalog.RetiredEventItem(item.ItemId))
		{
			_log.Write($"DIAG use507-retired char={row.Id} slot={slot} item={item.ItemId}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		if(action==193&&item.ItemId==BladePass2021.PremiumVoucher){
            var state=_store.GetSeason(s.Account);state.Reset(DateTimeOffset.UtcNow);
            if(!CurrentPlayer(s)||s.Phase!="Town"||!Activities.Active(802)||!state.BladePass.Matches(row)||state.BladePass.Premium){
                await SendTicket507FailAsync(stream,s,slot,action);return;
            }
            state.BladePass.Premium=true;
            if(item.Count==1)inv.RemoveAt(idx);else inv[idx]=(slot,item.ItemId,item.Count-1);
            if(!await CommitSeasonAsync(stream,s,state,inv)){await SendTicket507FailAsync(stream,s,slot,action);return;}
            await SendAsync(stream,s,1,507,[1,..BitConverter.GetBytes(slot),0,..BitConverter.GetBytes(action)],"pass21-voucher");
            await SendPass21(stream,s,state);return;
        }
        if (action == 193 && row.AccountId == s.Account && PremiumContracts.TryResolveContractItem(item.ItemId, out byte contractKey, out _))
		{
			var consumed = _store.UseContractItem(row, slot, item.ItemId);
			if (consumed == null) { _log.Write($"DIAG use507-contract-consume-failed char={row.Id} slot={slot} item={item.ItemId}"); await SendTicket507FailAsync(stream, s, slot, action); return; }
			ApplyTicketRow(s, consumed);
			long contractRemaining = item.Count - 1;
			byte[] contractAck = new byte[8];
			contractAck[0] = 1;
			BitConverter.GetBytes(slot).CopyTo(contractAck, 1);
			BitConverter.GetBytes(action).CopyTo(contractAck, 4);
			await SendAsync(stream, s, 1, 507, contractAck, "ack-use507-contract");
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, contractRemaining > 0 ? item.ItemId : uint.MaxValue, contractRemaining, CharStore.GetUnsealed(consumed), CharStore.GetDurability(consumed)), "use507-contract-item14");
			_log.Write($"DIAG use507-contract-ok id={row.Id} slot={slot} item={item.ItemId} key={contractKey} remaining={contractRemaining}");
			await SendPremiumContractsAsync(stream, s);
			return;
		}
		// 复活币（道具 42，coin_general.stk）使用后补充1个复活币：扣 1 个 42 并记入 slot 1 复活币余额。
		// 本客户端通常不会为 42 发 op507（所以发放时已直接记货币），这里兜底处理仍留在背包里的 42。
		if (item.ItemId == 42 && action == 193)
		{
			var used = _store.UseRevivalCoinItem(row, slot, item.ItemId);
			if (used == null) { await SendTicket507FailAsync(stream, s, slot, action); return; }
			ApplyTicketRow(s, used);
			byte[] coinAck = new byte[8];
			coinAck[0] = 1;
			BitConverter.GetBytes(slot).CopyTo(coinAck, 1);
			BitConverter.GetBytes(action).CopyTo(coinAck, 4);
			await SendAsync(stream, s, 1, 507, coinAck, "ack-use507-revival");
			long left = item.Count - 1;
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? 42 : uint.MaxValue, left, CharStore.GetUnsealed(used), CharStore.GetDurability(used)), "use507-revival-item14");
			long coins = CharStore.GetInventory(used).Where(i => i.ItemId == 1).Sum(i => i.Count);
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(1, 1, coins), "use507-revival-coin14");
			_log.Write($"DIAG use507-revival id={row.Id} slot={slot} item=42 remaining={left} coins={coins}");
			return;
		}
		if (CharStore.IsPrionPotionItem(item.ItemId) && action == 193)
		{
			long prionNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			var prionUsed = _store.ActivatePrionPotion(row, slot, prionNowMs / 1000, prionNowMs, out string prionWhy);
			if (prionUsed == null) { _log.Write($"DIAG use507-prion-rejected char={row.Id} slot={slot} item={item.ItemId} why={prionWhy}"); await SendTicket507FailAsync(stream, s, slot, action); return; }
			ApplyTicketRow(s, prionUsed);
			byte[] prionAck = new byte[8]; prionAck[0] = 1; BitConverter.GetBytes(slot).CopyTo(prionAck, 1); BitConverter.GetBytes(action).CopyTo(prionAck, 4);
			await SendAsync(stream, s, 1, 507, prionAck, "ack-use507-prion");
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, item.Count - 1 > 0 ? item.ItemId : uint.MaxValue, item.Count - 1, CharStore.GetUnsealed(prionUsed), CharStore.GetDurability(prionUsed)), "use507-prion-item14");
			await PublishPrionBuffAsync(stream, s, force: true);
			_log.Write($"DIAG use507-prion id={row.Id} slot={slot} item={item.ItemId} remaining={item.Count - 1}");
			return;
		}
		bool fatiguePotion = CharStore.FatiguePotionAmount(item.ItemId)>0;
		// A changed slot must never fall back to a generic decrement.
        if (GrowthCapsules.IsCapsule(item.ItemId) || AeternaCN.Capsule(item.ItemId)>0 || item.ItemId is 10317076 or 490014596)
        { await SendTicket507FailAsync(stream,s,slot,action); return; }
		// 普通消耗品（如成长加速恢复药剂 490025813 等药水）：客户端走 op507 action=193，
		// 扣 1 个并回 ACK/op14，回血回蓝等效果由客户端本地结算（与旧 op44 通用消耗品行为一致）。
		bool ordinary = action == 193 && !fatiguePotion && !Group13(item.ItemId) && !OzmaMark(item.ItemId);
        if (action==58 ? !fatiguePotion || EpicReplay(s,507,s.EpicSequence) : !ordinary)
		{
			_log.Write($"DIAG use507-notutility char={row.Id} slot={slot} item={item.ItemId} action={action}");
			await SendTicket507FailAsync(stream, s, slot, action);
			return;
		}
		if (row.AccountId != s.Account) return;
        long remaining = item.Count - 1;
        CharRow? saved;
        if (fatiguePotion) saved = _store.UseFatiguePotion(row,slot,item.ItemId);
        else
        {
            inv.RemoveAt(idx);
            if (remaining > 0) inv.Add((slot,item.ItemId,remaining));
            saved = _store.ApplyItemMove(s.Account, s.Selected.Id, null, inv, null, null);
        }
        if (saved == null) { await SendTicket507FailAsync(stream, s, slot, action); return; }
		ApplyTicketRow(s, saved);
        if(fatiguePotion)RememberEpic(s,507,s.EpicSequence);
		byte[] ack = new byte[8];
		ack[0] = 1;
		BitConverter.GetBytes(slot).CopyTo(ack, 1);
		BitConverter.GetBytes(action).CopyTo(ack, 4);
		await SendAsync(stream, s, 1, 507, ack, "ack-use507");
		await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "use507-item14");
		_log.Write($"DIAG use507-ok id={row.Id} slot={slot} item={item.ItemId} remaining={remaining}");
		if(fatiguePotion) await ProjectFatiguePotionAsync(stream,s,item.ItemId);
	}

	private async Task SendTicket507FailAsync(Stream stream, GameSession s, ushort slot, uint action)
	{
		// Failure ACK 10B: [0][U16 19][U16 slot][0][U32 action].
		// The action echoes the request (130 slot / 119 1st awaken /
		// 122 2nd awaken); S100 UseCompletionTicket fails the same way.
		byte[] fail = new byte[10];
		fail[0] = 0;
		BitConverter.GetBytes((ushort)19).CopyTo(fail, 1);
		BitConverter.GetBytes(slot).CopyTo(fail, 3);
		fail[5] = 0;
		BitConverter.GetBytes(action).CopyTo(fail, 6);
		await SendAsync(stream, s, 1, 507, fail, "fail-ticket507");
	}

	// DIAG fix5-repair: C2S REPAIR_EQUIPMENT (S100 EquipmentRepairRequest.Read
	// + RepairEquipmentCommand.RequireSupported + EquipmentService.RepairEquipmentAt).
	// Body 7/8B: [U8 List][U16 Slot][U16 ToolSlot][U16 Automatic][U8 Quick?].
	// len==7 ⟺ Automatic==1 (auto-repair-all, premium daily free in S100);
	// len==8 ⟺ Automatic==0 (manual). Manual single: List 0=bag slot, 3=worn
	// actor slot. All: Slot==65535 (List must be 0). RequireSupported:
	// ToolSlot==65535 for gold, otherwise a manual single-item voucher. Automatic<=1, Quick<=1, Automatic==1 ⟹ List==0 &&
	// All && Quick==0; List ∈ {0,3}; All ⟹ List==0; !All && List==0 ⟹ Slot>=3.
	// Town or manual post-clear repair. Durability: current from StateJson "durability" (canonical
	// key: bag=bare slot, worn=65536+EquipSlot), max from PVF [durability].
	// Cost per S100 RepairCatalog.Cost. FreshRoot rows always have
	// reinforcement (raw[10]) == 0 and amplified (raw[19]) == 0, so the
	// multiplier is UpgradeMultipliers[0] == 1.0. S100 repair has NO Fail
	// packet (EquipmentRepairPackets only has Success), so on validation /
	// not-repairable / insufficient-gold we log DIAG and send nothing —
	// do NOT invent a failure format. Already-full items cost 0 and still
	// get a Success reply (S100 skips them from the plan, total stays 0).
	private async Task HandleRepairAsync(Stream stream, GameSession s, byte[] body)
	{
		if (!CurrentPlayer(s)) { _log.Write("DIAG fix5-repair-unauth"); return; }
		if (body.Length != 7 && body.Length != 8) { _log.Write($"DIAG fix5-repair-badlen len={body.Length}"); return; }
		byte list = body[0];
		ushort slot = (ushort)(body[1] | (body[2] << 8));
		ushort toolSlot = (ushort)(body[3] | (body[4] << 8));
		ushort automatic = (ushort)(body[5] | (body[6] << 8));
		byte quick = body.Length == 8 ? body[7] : (byte)0;
		bool all = slot == 65535;
		// len==7 ⟺ Automatic==1 (S100 EquipmentRepairRequest.Read).
		if ((body.Length == 7) != (automatic == 1)) { _log.Write($"DIAG fix5-repair-badlen-auto len={body.Length} auto={automatic}"); return; }
		bool voucher = toolSlot != ushort.MaxValue;
		if ((voucher && (all || automatic != 0 || quick != 0)) || automatic > 1 || quick > 1 || (automatic == 1 && (list != 0 || !all || quick != 0)))
		{ _log.Write($"DIAG fix5-repair-unsupported list={list} slot={slot} tool={toolSlot} auto={automatic} quick={quick}"); return; }
		if ((list != 0 && list != 3) || (all && list != 0) || (!all && list == 0 && slot < 3))
		{ _log.Write($"DIAG fix5-repair-badtarget list={list} slot={slot}"); return; }
		bool auto = automatic == 1;
		// 110 LocalAutomaticRepairRules：自动修理(契约槽6)在城镇或副本内都可触发；
		// 金币修理限城镇和结算商店，修理券另按道具限制检查。
		bool resultShop = !auto && s.Phase == "Dungeon" && s.SettlementStarted && s.SettlementPublished;
		bool phaseOk = s.Phase == "Town" || resultShop || ((auto || voucher) && s.Phase == "Dungeon");
		if (!phaseOk)
		{
			_log.Write($"DIAG repair-unavailable id={s.Selected?.Id} phase={s.Phase} settled={s.SettlementPublished} auto={automatic}");
			if (auto) await SendAsync(stream, s, 1, 23, Packets.RepairRejected(), "reject-repair23-phase");
			return;
		}
		int charId = s.Selected!.Id;
		string account = s.Account!;
		var row = _store.FindCharacter(charId);
		if (row == null || row.AccountId != account) { if (auto) await SendAsync(stream, s, 1, 23, Packets.RepairRejected(), "reject-repair23-char"); return; }
		if (auto) { await HandleAutomaticRepairAsync(stream, s, row); return; }
		var inv = CharStore.GetInventory(row);
		var equip = CharStore.GetEquipment(row);
		// Resolve targets: (list, wireSlot, canonicalKey, itemId, equipSlot or -1).
		var targets = new List<(byte List, ushort WireSlot, int Key, int ItemId, int EquipSlot)>();
		if (!all)
		{
			if (list == 0)
			{
				var it = inv.FirstOrDefault(i => i.Slot == slot);
				if (it.ItemId <= 0 || it.ItemId > int.MaxValue || it.Count != 1 ||
					slot > 64 || inv.Count(x => x.Slot == slot) != 1) { _log.Write($"DIAG fix5-repair-noslot id={charId} slot={slot}"); return; }
				targets.Add((0, slot, slot, (int)it.ItemId, -1));
			}
			else
			{
				int equipSlot = CharStore.InternalSlotForActorSlot(slot);
				var eq = equip.FirstOrDefault(e => e.EquipSlot == equipSlot);
				if (eq.ItemId == 0 || eq.ItemId > int.MaxValue ||
					equipSlot < 11 || equipSlot > CharStore.OffHandSlot ||
					CharStore.ActorSlotForEquipSlot(equipSlot) != slot ||
					equip.Count(x => x.EquipSlot == equipSlot) != 1) { _log.Write($"DIAG fix5-repair-noworn id={charId} actorSlot={slot} equipSlot={equipSlot}"); return; }
				targets.Add((3, slot, 65536 + equipSlot, (int)eq.ItemId, equipSlot));
			}
		}
		else
		{
			foreach (var e in equip)
			{
				if (e.ItemId == 0 || !RepairCatalog.IsRepairable((int)e.ItemId)) continue;
				targets.Add((3, (ushort)CharStore.ActorSlotForEquipSlot(e.EquipSlot), 65536 + e.EquipSlot, (int)e.ItemId, e.EquipSlot));
			}
			foreach (var it in inv)
			{
				if (it.Slot < 3 || it.Slot > 8 || it.ItemId <= 0) continue;
				if (!RepairCatalog.IsRepairable((int)it.ItemId)) continue;
				targets.Add((0, (ushort)it.Slot, it.Slot, (int)it.ItemId, -1));
			}
		}
		if (targets.Count == 0) { _log.Write($"DIAG fix5-repair-notarget id={charId} list={list} slot={slot} all={all}"); return; }
		// Price each target; skip already-full (cost 0) and unknown items.
		var plans = new List<(byte List, ushort WireSlot, int Key, int ItemId, int EquipSlot, int Max, long Cost)>();
		long total = 0;
		foreach (var t in targets)
		{
			var rule = RepairCatalog.Rule(t.ItemId);
			if (rule == null) { _log.Write($"DIAG fix5-repair-notrepairable id={charId} item={t.ItemId} list={t.List} slot={t.WireSlot}"); continue; }
			int cur = CharStore.GetDurabilityFor(row, t.ItemId, t.Key);
			if (cur >= rule.Value.Maximum) continue;
			long cost = voucher ? 0 : RepairCatalog.Cost(t.ItemId, cur, 0, quick == 1);
			plans.Add((t.List, t.WireSlot, t.Key, t.ItemId, t.EquipSlot, rule.Value.Maximum, cost));
			total += cost;
		}
		if (plans.Count == 0)
		{
			if (voucher) return;
			// Everything already at full durability: Success with 0 cost.
			await SendAsync(stream, s, 1, 23, Packets.RepairSuccess((uint)Math.Max(0, CharStore.GetGold(row)), list, slot), "ack-repair23-full");
			_log.Write($"DIAG fix5-repair-ok id={charId} list={list} slot={slot} already-full total=0 gold={CharStore.GetGold(row)}");
			return;
		}
		int gold = CharStore.GetGold(row);
		if (gold < total)
		{ _log.Write($"DIAG fix5-repair-nogold id={charId} total={total} gold={gold}"); return; }
		// Deduct payment only if every durability update can be persisted together.
		var state = CharStore.PlanManualRepair(row, total, plans.Select(p => (p.Key, p.Max)).ToArray(),
			toolSlot, s.Phase, s.DungeonId);
		if (state == null) return;
		var after = _store.CommitState(row, state);
		if (after == null) return;
		ApplyTicketRow(s, after);
		int goldAfter = CharStore.GetGold(after);
		// ACK first (op507 order), then per-item updates, then gold.
		await SendAsync(stream, s, 1, 23, Packets.RepairSuccess((uint)Math.Max(0, goldAfter), list, slot), "ack-repair23");
		var unsealedNow = CharStore.GetUnsealed(after);
		var durNow = CharStore.GetDurability(after);
		foreach (var p in plans)
		{
			if (p.List == 3)
				await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(p.WireSlot, p.EquipSlot, p.ItemId, unsealedNow, durNow), "repair23-worn14");
			else
				await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(p.WireSlot, p.ItemId, 1, unsealedNow, durNow), "repair23-item14");
		}
		if (voucher)
		{
			var left = CharStore.GetInventory(after).FirstOrDefault(x => x.Slot == toolSlot);
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(toolSlot,
				left.Count > 0 ? left.ItemId : uint.MaxValue, left.Count, unsealedNow, durNow), "repair23-voucher14");
		}
		await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, goldAfter)), "repair23-gold14");
		_log.Write($"DIAG fix5-repair-ok id={charId} list={list} slot={slot} plans={plans.Count} total={total} gold={goldAfter} quick={quick}");
	}

	// 110 LocalAutomaticRepairRules：装备/快捷栏任一耐久归零才可触发一次免费全修（含背包内其他受损装备），
	// 每天每角色 6 次；不扣金币，成功后回 ACK23 + 背包 N13 + 穿戴 N13 + 带已用次数的 897 快照。
	private async Task HandleAutomaticRepairAsync(Stream stream, GameSession s, CharRow row)
	{
		var nowUtc = DateTimeOffset.UtcNow;
		long now = nowUtc.ToUnixTimeSeconds();
		var deadlines = GetPremiumDeadlines(s);
		if (!deadlines.TryGetValue(PremiumContracts.ServiceKey(PremiumContracts.AutoRepairSlot), out long until) || until <= now)
		{
			_log.Write($"DIAG repair-auto-inactive id={row.Id}");
			await SendAsync(stream, s, 1, 23, Packets.RepairRejected(), "reject-repair23-inactive");
			return;
		}
		var usage = CharStore.GetServiceUsage(row, nowUtc);
		if (usage[PremiumContracts.AutoRepairSlot] >= PremiumContracts.AutoRepairDailyLimit)
		{
			_log.Write($"DIAG repair-auto-quota id={row.Id} used={usage[PremiumContracts.AutoRepairSlot]}");
			await SendAsync(stream, s, 1, 23, Packets.RepairRejected(), "reject-repair23-quota");
			return;
		}
		var targets = new List<(byte List, ushort WireSlot, int Key, int ItemId, int EquipSlot, int Max)>();
		bool zeroTrigger = false;
		foreach (var e in CharStore.GetEquipment(row))
		{
			if (e.ItemId <= 0 || e.EquipSlot < 11 || e.EquipSlot > 25) continue;
			int max = RepairCatalog.MaxDurability((int)e.ItemId);
			if (max <= 0) continue;
			int key = 65536 + e.EquipSlot;
			int cur = CharStore.GetDurabilityFor(row, (int)e.ItemId, key);
			if (cur <= 0) zeroTrigger = true;
			if (cur < max) targets.Add((3, (ushort)CharStore.ActorSlotForEquipSlot(e.EquipSlot), key, (int)e.ItemId, e.EquipSlot, max));
		}
		foreach (var it in CharStore.GetInventory(row))
		{
			if (it.ItemId <= 0) continue;
			int max = RepairCatalog.MaxDurability((int)it.ItemId);
			if (max <= 0) continue;
			int cur = CharStore.GetDurabilityFor(row, (int)it.ItemId, it.Slot);
			if (cur <= 0 && it.Slot is >= 3 and <= 8) zeroTrigger = true;
			if (cur < max) targets.Add((0, (ushort)it.Slot, it.Slot, (int)it.ItemId, -1, max));
		}
		if (!zeroTrigger)
		{
			_log.Write($"DIAG repair-auto-unchanged id={row.Id}");
			await SendAutomaticRepairPacketsAsync(stream, s, row, "repair-auto-unchanged");
			return;
		}
		string state = row.StateJson;
		foreach (var t in targets) state = CharStore.WithDurability(state, t.Key, t.Max);
		state = CharStore.WithServiceUsage(state, PremiumContracts.AutoRepairSlot, (byte)(usage[PremiumContracts.AutoRepairSlot] + 1), nowUtc);
		var saved = _store.CommitState(row, state);
		if (saved == null)
		{
			_log.Write($"DIAG repair-auto-conflict id={row.Id}");
			await SendAsync(stream, s, 1, 23, Packets.RepairRejected(), "reject-repair23-conflict");
			return;
		}
		ApplyTicketRow(s, saved);
		await SendAutomaticRepairPacketsAsync(stream, s, saved, "repair-auto-ok");
		_log.Write($"DIAG repair-auto-ok id={row.Id} targets={targets.Count} used={usage[PremiumContracts.AutoRepairSlot] + 1} gold={CharStore.GetGold(saved)}");
	}

	private async Task SendAutomaticRepairPacketsAsync(Stream stream, GameSession s, CharRow row, string reason)
	{
		uint gold = (uint)Math.Max(0, CharStore.GetGold(row));
		await SendAsync(stream, s, 1, 23, Packets.RepairSuccess(gold, 0, ushort.MaxValue), reason + "-ack23");
		await SendAsync(stream, s, 0, 13, Packets.ItemMain13(gold, CharStore.GetInventory(row), (ushort)CharStore.GetExpansionExtraSlots(row), CharStore.GetUnsealed(row), CharStore.GetDurability(row), CharStore.GetItemEnchant(row), CharStore.GetBagSortLocks(row)), reason + "-bag13");
		await SendAsync(stream, s, 0, 13, Packets.WornSnapshot13(row), reason + "-worn13");
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		await SendAsync(stream, s, 1, 897, Packets.PremiumServicesSnapshot(GetPremiumDeadlines(s), now, ServiceUsageFor(s, now)), reason + "-services897");
	}

	private async Task SendQuickbarReconcileAsync(Stream stream, GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return;
		}
		List<(int Slot, long ItemId, long Count)> quick = (from i in CharStore.GetInventory(s.Selected)
			where i.Slot >= 3 && i.Slot <= 8
			orderby i.Slot
			select i).ToList();
		foreach (var (slot, itemId, count) in quick)
		{
			await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, itemId, count), "town-quickbar-reconcile-op14");
		}
		if (quick.Count > 0)
		{
			_log.Write($"DIAG quickbar-reconcile id={s.Selected.Id} slots={string.Join(",", quick.Select(((int Slot, long ItemId, long Count) i) => $"{i.Slot}:{i.ItemId}x{i.Count}"))}");
		}
	}

	private static MoveOutcome MoveFail(string error)
	{
		return new MoveOutcome(Ok: false, error, 0L, 0u, 0, MainBagChanged: false, WornChanged: false, new List<int>());
	}

	// V34 etc/jobgrowskillguide.etc [show short cut] entries, keyed by
	// job, first grow type and skill. Several guides have two shortcuts.
	private static readonly HashSet<(int Job, int Branch, int Skill)> GuideShortcuts = new()
	{
		(0,1,38), (0,2,18), (0,3,40), (0,4,52), (0,5,290), (0,5,335),
		(1,1,30), (1,2,37), (1,3,38), (1,4,50),
		(2,1,60), (2,2,62), (2,3,46), (2,4,261), (2,5,365),
		(3,1,29), (3,2,81), (3,3,306), (3,4,41), (3,5,335), (3,5,330),
		(4,1,258), (4,2,35), (4,3,47), (4,3,48), (4,4,131),
		(5,1,60), (5,2,62), (5,3,46), (5,4,261),
		(6,1,235), (6,2,50), (6,3,85), (6,4,101),
		(7,1,36), (7,2,37), (7,3,43), (7,4,50),
		(8,1,28), (8,2,31), (8,3,119), (8,4,75), (8,5,98),
		(11,1,14), (11,2,76), (11,3,32), (11,4,84), (11,5,281),
		(12,1,41), (12,2,80), (12,3,114), (12,4,137),
		(13,1,56), (13,2,11), (13,3,72), (13,4,94),
		(14,1,14), (14,2,44), (14,3,57), (14,4,82),
		(15,1,62), (15,2,46), (15,3,24), (15,4,88)
	};

	// ---- op28 CHANGE_SKILLSLOT (S4 CmdPacketType; S100 SkillProtocolHandler.MoveSkillSlots / ClientRequests.SkillSlot) ----
	// 请求体 8~12B: [U8 tree 0/1/255][U8 src][U8 dst][U32 0xFFFFFFFF][U8 0](+4B 填充)。
	// 换槽：src 与 dst 槽位互换；dst=255 表示移出快捷栏；src=dst 不动。回 S2C op28 4B [1, tree, src, dst]。
	// DIAG fix-op28-skillslot
	private async Task HandleChangeSkillSlotAsync(Stream stream, GameSession s, byte[] body)
	{
		if ((object)s.Selected == null || s.Account == null)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-nochar");
			return;
		}
		if (body.Length < 8 || body.Length > 12)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-badbody");
			return;
		}
		byte tree = body[0];
		byte src = body[1];
		byte dst = body[2];
		bool treeOk = tree == 0 || tree == 1 || tree == 255;
		uint tail = BitConverter.ToUInt32(body, 3);
		if (!treeOk || tail != 0xFFFFFFFFu || body[7] != 0)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-badbody");
			return;
		}
		if (!IsDuelChannel(s) && CharStore.IsSkillTreeExpanded(s.Selected) && tree != CharStore.GetActiveSkillTree(s.Selected))
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-stale-tree");
			return;
		}
		var skills = ActiveSkills(s);
		// 找到 src / dst 槽上的技能（按 Slot 匹配）
		int srcSkill = -1, dstSkill = -1;
		foreach (var kv in skills)
		{
			if (kv.Value.Slot == src) srcSkill = kv.Key;
			if (kv.Value.Slot == dst) dstSkill = kv.Key;
		}
		if (srcSkill < 0 && dstSkill < 0)
		{
			// 两槽都空，无事可做，仍回 ACK 让客户端落位
			await SendAsync(stream, s, 1, 28, new byte[] { 1, tree, src, dst }, "skillslot28-ack-empty");
			return;
		}
		var updated = new Dictionary<int, (int Level, int Slot)>(skills);
		if (srcSkill >= 0 && dstSkill >= 0)
		{
			// 互换
			updated[srcSkill] = (updated[srcSkill].Level, dst);
			updated[dstSkill] = (updated[dstSkill].Level, src);
		}
		else if (srcSkill >= 0)
		{
			// src -> dst（dst 空）；dst=255 即移出快捷栏
			updated[srcSkill] = (updated[srcSkill].Level, dst);
		}
		else
		{
			// 只有 dst 有技能、src 空：把 dst 的技能移到 src（等价于反向拖动）
			updated[dstSkill] = (updated[dstSkill].Level, src);
		}
		long spSpent = IsDuelChannel(s) ? CharStore.GetDuelSpSpent(s.Selected) : CharStore.GetSpSpent(s.Selected);
		var row = IsDuelChannel(s) ? _store.SetDuelSkillsAndSpSpent(s.Account, s.Selected, updated, spSpent) : _store.SetSkillsAndSpSpent(s.Account, s.Selected.Id, updated, spSpent);
		if (row == null)
		{
			await SendAsync(stream, s, 1, 28, Packets.Fail(20), "skillslot28-persistfail");
			return;
		}
		s.Selected = row;
		int idx = s.Roster.FindIndex((CharRow c) => c.Id == row.Id);
		if (idx >= 0) s.Roster[idx] = row;
		_log.Write($"DIAG fix-op28-skillslot id={s.Selected.Id} tree={tree} src={src} dst={dst} srcSkill={srcSkill} dstSkill={dstSkill}");
		await SendAsync(stream, s, 1, 28, new byte[] { 1, tree, src, dst }, "skillslot28-ack");
		// C28 confirms the drag. Republish the saved bindings to the owner's
		// skill UI after that ACK, including when the guided skill was displaced.
		if (s.Phase == "Dungeon" && row.Level <= 49 && !IsDuelChannel(s) &&
			src != dst && (src < 14 || dst < 14))
		{
			int branch = CharStore.GetGrowType(row) & 15;
			if (GuideShortcuts.Contains((row.Job, branch, srcSkill)) ||
				GuideShortcuts.Contains((row.Job, branch, dstSkill)))
				await SendAsync(stream, s, 0, 19, SkillInfoFor(s, false), "skillslot28-guide19");
		}
	}

	private async Task HandleMoveItemspaceAsync(Stream stream, GameSession s, byte[] body)
	{
		if(s.Selected!=null)ApplyTicketRow(s,_store.NormalizeAvatarOptions(s.Selected)??s.Selected);
        byte srcList = body[0];
		int off = 1;
		ushort srcSlot = Wire.ReadU16(body, ref off);
		uint num = Wire.ReadU32(body, ref off);
		uint num2 = Wire.ReadU32(body, ref off);
		byte dstList = body[11];
		off = 12;
		ushort num3 = Wire.ReadU16(body, ref off);
		// DIAG fix5-cube: list 36 is the crystal-warehouse wire alias
		// (S100/A21). Cubes live at fixed main-bag slots 363-367 (wire)
		// in FreshRoot's inventory numbering, so route list 36 as list 0.
		// The ACK still echoes the original list values the client sent.
		// If a client ever sends the S100 internal 354-358, map +9 to wire.
		byte srcListOrig = srcList, dstListOrig = dstList;
		ushort srcSlotOrig = srcSlot, dstSlotOrig = num3;
		if (srcList == 36 && srcSlot >= 354 && srcSlot <= 358) srcSlot = (ushort)(srcSlot + 9);
		if (dstList == 36 && num3 >= 354 && num3 <= 358) num3 = (ushort)(num3 + 9);
		if (srcList == 36 || srcList == 37) srcList = 0;
		if (dstList == 36 || dstList == 37) dstList = 0;
		if (srcListOrig == 36 || dstListOrig == 36)
			_log.Write($"DIAG fix5-cube id={s.Selected?.Id} list36 src={srcListOrig}:{srcSlotOrig} dst={dstListOrig}:{dstSlotOrig} -> list0");
		uint value = Wire.ReadU32(body, ref off);
		uint value2 = Wire.ReadU32(body, ref off);
		uint value3 = Wire.ReadU32(body, ref off);
		_log.Write($"DIAG op19-move id={s.Selected?.Id} src={srcListOrig}:{srcSlotOrig} inst={num} count={num2} dst={dstListOrig}:{dstSlotOrig} dstInst={value} dstStack={value2} actor={value3}");
		if ((object)s.Selected == null || s.Account == null)
		{
			await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcListOrig, dstListOrig, num), "fail-op19-nochar");
			return;
		}
		if(srcList==12||dstList==12){await HandleAccountCargoMoveAsync(stream,s,srcList,srcSlot,dstList,num3,num2,num);return;}
        if(srcList==2||dstList==2){await HandlePersonalCargoMoveAsync(stream,s,srcList,srcSlot,dstList,num3,num2,num);return;}
        // Both Miang pages can send the empty destination first. Validate both
        // ends before swapping so a stale drag cannot move a replacement item.
        if (srcList is 47 or 48 && dstList==srcList)
        {
            var bag=srcList==47 ? JadeInventory.Read(s.Selected) : JadeInventory.ReadCompasses(s.Selected);
            long At(ushort slot)=>bag.FirstOrDefault(i=>i.Slot==slot)?.ItemId ?? 0;
            if (At(srcSlot)!=num || At(num3)!=value || (num==0 && value==0))
            {
                await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,srcList,dstList,num),"stale-miang19");
                if(srcList==47)await SendJadesAsync(stream,s);else await SendCompassesAsync(stream,s);
                return;
            }
            if(num==0){
                (srcSlot,num3)=(num3,srcSlot);
                srcSlotOrig=srcSlot;
                dstSlotOrig=num3;
                num2=value2;
                num=value;
            }
        }
        MoveOutcome outcome;
        if(srcList==38||dstList==38){outcome=MoveMedalItemspace(s,srcList,srcSlot,dstList,num3,num2);}
        else if(srcList==47||dstList==47||srcList==48||dstList==48){outcome=MoveMiangItemspace(s,srcList,srcSlot,dstList,num3,num2);}
        else if(srcList==7 || dstList==7)
        { outcome=MovePet(s,srcList,srcSlot,dstList,num3,num2); }
        else if (srcList == 1 || dstList == 1)
		{
			outcome = MoveAvatarItemspace(s, srcList, srcSlot, dstList, num3, num2);
		}
		else if (IsTalismanMove(srcList, srcSlot, dstList, num3))
		{
			outcome = MoveTalisman(s, srcList, srcSlot, dstList, num3, num2, num, value);
		}
		else if (IsWorn(srcList) != IsWorn(dstList) && (IsWorn(srcList) ? dstList : srcList) == 0)
		{
			// C19 carries the item ids seen by the client. An empty source during
            // town load cannot authorize swapping in an unseen backpack item.
            if (IsWorn(srcList)
                ? num == 0 || !EquipmentMoveMatches(s, num3, value, srcSlot, num)
                : !EquipmentMoveMatches(s, srcSlot, num, num3, value))
            {
                await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcListOrig, dstListOrig, num), "stale-equipment19");
                await SendAsync(stream, s, 0, 13, Packets.WornSnapshot13(s.Selected), "stale-equipment13");
                // Login can report bag 9 as empty even though it is occupied.
                // Restore both ends after the failed move, never apply the swap.
                if (s.Phase == "Town" && num3 == 12 && num == 0)
                {
                    var source = CharStore.GetInventory(s.Selected).FirstOrDefault(i => i.Slot == srcSlot);
                    if (srcSlot is >= 9 and <= 64 && source.ItemId > 0)
                        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(srcSlot, source.ItemId, source.Count,
                            CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected)), "stale-weapon-bag14");
                    await SyncTownWeaponAsync(stream, s, "stale-weapon-worn14");
                }
                _log.Write($"DIAG stale-equipment id={s.Selected.Id} bag={srcSlot} worn={num3} src={num} dst={value}");
                return;
            }
            outcome = MoveEquipmentItemspace(s, srcList, srcSlot, dstList, num3, num2);
		}
		else
		{
			outcome = ((srcList != 0 || dstList != 0 || srcSlot == num3) ? MoveFail($"unsupported route {srcList}->{dstList}") : MoveRearrangeItemspace(s, srcSlot, num3, num2));
		}
		if (!outcome.Ok)
		{
			_log.Write($"DIAG op19-move-reject id={s.Selected?.Id} src={srcList}:{srcSlot} dst={dstList}:{num3} reason={outcome.Error}");
			await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcListOrig, dstListOrig, num), "fail-op19-move");
			return;
		}
		CharRow refreshed = _store.ListCharacters(s.Account).FirstOrDefault((CharRow c) => c.Id == s.Selected.Id);
		if ((object)refreshed != null)
		{
			s.Selected = refreshed;
			int num4 = s.Roster.FindIndex((CharRow c) => c.Id == refreshed.Id);
			if (num4 >= 0)
			{
				s.Roster[num4] = refreshed;
			}
		}
		await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceAck(srcListOrig, srcSlotOrig, outcome.MoveValue, dstListOrig, outcome.DstSlot), "ack-op19-move");
        if(srcListOrig==38||dstListOrig==38)await SendAsync(stream,s,0,13,MedalInventory(s.Selected),"medal-move-bag13");
        if(srcListOrig==47||dstListOrig==47)await SendJadesAsync(stream,s);
        if(srcListOrig==48||dstListOrig==48)await SendCompassesAsync(stream,s);
        if(srcList==7 || dstList==7){await SendPetsAsync(stream,s);
        await SendJadesAsync(stream,s);if(s.Phase=="Town"){await SendAsync(stream,s,0,2,UserInfo637For(s,2),"pet-scene");await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"pet-actor");}}
		if (outcome.MainBagChanged && (object)s.Selected != null)
		{
			uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
			List<(int, long, long)> inventory = CharStore.GetInventory(s.Selected);
			ushort expansionExtraSlots = CharStore.GetExpansionExtraSlots(s.Selected);
			byte[] body2 = ((s.Phase == "Town") ? Packets.ItemMain13Town(gold, inventory, expansionExtraSlots, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected), CharStore.GetItemEnchant(s.Selected), CharStore.GetBagSortLocks(s.Selected)) : Packets.ItemMain13(gold, inventory, expansionExtraSlots, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected), CharStore.GetItemEnchant(s.Selected), CharStore.GetBagSortLocks(s.Selected)));
			await SendAsync(stream, s, 0, 13, body2, "op19-item13-main");
		}
		if (outcome.AvatarBagSlotsChanged.Count > 0 && (object)s.Selected != null)
		{
			List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)> av = CharStore.GetAvatarInventory(s.Selected);
			long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			foreach (int slot in outcome.AvatarBagSlotsChanged)
			{
				(int, long, int, long, long, int) tuple = av.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) a) => a.Slot == slot);
				byte[]? avatarSock = tuple.Item2 > 0 ? CharStore.GetAvatarBagSocket(s.Selected,slot) : null;
				byte[] body3 = ((tuple.Item2 > 0) ? Packets.AvatarRow168(slot, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item6, now, avatarSock) : Packets.AvatarRow168(slot, 0L, 3, 0L, 0, now));
				await SendAsync(stream, s, 0, 14, AvatarTintRows.Bag(body3,CharStore.AvatarTints(s.Selected)), "op19-avatar14-delta");
			}
		}
        if (outcome.AvatarBagSlotsChanged.Count>0 && s.Selected!=null)
        {
            await SendAsync(stream,s,0,1437,AvatarLooks.CloneSources(s.Selected),"op19-clone-sources");
            if(outcome.WornChanged) await SendAsync(stream,s,0,1587,AvatarPresets.ActivePacket(s.Selected),"op19-avatar-preset");
        }
		if (outcome.WornChanged && (object)s.Selected != null)
		{
			if (s.Phase == "Town")
                await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "op19-town-avatar-summary637");
        await RestoreAppearanceAsync(stream,s);
            byte[] body4 = ((s.Phase == "Town") ? TownUserInfo549For(s) : DungeonUserInfo549For(s));
			await SendSelfActorAsync(stream, s, body4, "op19-userinfo549");
            // Send skill state after worn equipment and durability, so the client
            // recalculates armor mastery against the new pieces.
			// DIAG fix-worn14: S100 sends UPDATE_ITEM_LIST (op14) worn-slot
			// delta on equip/unequip (InventoryMovementHandler 378/405-414).
			// FreshRoot only sent op13 + op2; on equip the item leaves the
			// bag (op13 carries no row for it) and the client computes the
			// equip delta from item lists only, so it saw delta 0 and showed
			// nothing. Equipment moves only (list 3/17); avatar/pet moves
			// also set WornChanged but have no worn equipment row.
			// The worn actor slot is outcome.DstSlot on equip (the server
			// computes it for auto-equip, request dstSlot is 0xFFFF) and
			// srcSlot on unequip.
			// 时装穿戴/脱下走 list 1<->3，IsWorn(dstList)=true 也会进入这里；但时装不是153B穿戴装备行，
			// 不能发 WornUpdate14（否则会用错误的装备行覆盖刚由 Mode1 下发的时装 ability/期限）。
			if ((IsWorn(srcList) || IsWorn(dstList)) && !(outcome.ItemId>0 && CharStore.AvatarWornSlot(outcome.ItemId)>=0))
			{
				int wornActorSlot = IsWorn(srcList) ? srcSlot : outcome.DstSlot;
				int wornEquipSlot = CharStore.InternalSlotForActorSlot(wornActorSlot);
				var wornEq = CharStore.GetEquipment(s.Selected).FirstOrDefault(e => e.EquipSlot == wornEquipSlot);
				byte[] worn14 = wornEq.ItemId > 0 && GiftCatalog.AvatarSlot(wornEq.ItemId) >= 0
                    ? WornAvatarDelta(s.Selected, wornEquipSlot, wornEq.ItemId)
                    : (wornEq.ItemId > 0)
					? Packets.WornUpdate14(wornActorSlot, wornEquipSlot, wornEq.ItemId, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected), CharStore.GetCraftState(s.Selected))
					: Packets.WornUpdate14(wornActorSlot, wornEquipSlot, 0, null);
				await SendAsync(stream, s, 0, 14, worn14, "op19-worn14");
				_log.Write($"DIAG op19-worn14 id={s.Selected.Id} actorSlot={wornActorSlot} equipSlot={wornEquipSlot} item={wornEq.ItemId}");
				// DIAG fix5-seal: worn seal canonical key 65536+EquipSlot.
				var sealNow = CharStore.GetUnsealed(s.Selected);
				if (sealNow.TryGetValue(65536 + wornEquipSlot, out var su))
					_log.Write($"DIAG fix5-seal id={s.Selected.Id} equipSlot={wornEquipSlot} key={65536 + wornEquipSlot} count={su.Count}");
				else if (sealNow.TryGetValue(wornEquipSlot, out var suLegacy))
					_log.Write($"DIAG fix5-seal id={s.Selected.Id} equipSlot={wornEquipSlot} legacy-bare-key count={suLegacy.Count}");
			}
            await RefreshTownSkillsAsync(stream,s);
		}
		if (IsTalismanMove(srcListOrig, srcSlotOrig, dstListOrig, dstSlotOrig) && (object)s.Selected != null)
		{
			// DIAG talisman-move-refresh: 成功后重发护石背包（op13/46）；46 列表内整理只刷背包，不碰穿戴列表。
			await SendAsync(stream, s, 0, 13, TalismanInventory(s.Selected), "op19-talisman13");
			if (!(srcListOrig == 46 && dstListOrig == 46))
			{
				await SendAsync(stream, s, 0, 14, TalismanWorn14All(s.Selected), "op19-talisman-worn14");
				int talismanWornSlot = (srcListOrig == 46) ? outcome.DstSlot : srcSlotOrig;
                if (!outcome.WornChanged) await RefreshRuneSkillsAsync(stream,s);
				_log.Write($"DIAG op19-talisman-refresh id={s.Selected.Id} wornSlot={talismanWornSlot}");
			}
		}
		_log.Write($"DIAG op19-move-ok id={s.Selected?.Id} item={outcome.ItemId} value={outcome.MoveValue} src={srcList}:{srcSlot} dst={dstList}:{outcome.DstSlot}");
		static bool IsWorn(byte l)
		{
			if (l == 3 || l == 17)
			{
				return true;
			}
			return false;
		}
	}

	// C2S op44 (USE_STACKABLE, 15 字节): 使用消耗品（快捷栏 3..8 或消耗品栏）.
	// 请求 (Serve100 ClientRequests.UseStackable): [0..1] U16 slot, [2] U8 list, [3..6] U32 instance, [7..10] U32 itemCode, [11..14] U32 reserved.
	// ACK 44 (12 字节): [1][U16 slot][U8 list][U32 instance][U32 itemCode].
	private async Task HandleUseStackableAsync(Stream stream, GameSession s, byte[] body)
	{
		if (s.Selected == null || s.Account == null || body.Length < 15)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-invalid44");
			return;
		}
		ushort slot = BitConverter.ToUInt16(body, 0);
		byte list = body[2];
		uint instance = BitConverter.ToUInt32(body, 3);
		uint itemCode = BitConverter.ToUInt32(body, 7);
        if(list==7 && PetInventory.IsFoodSlot(slot) && PetInventory.Read(s.Selected).Any(x=>x.Slot==slot && x.Item==24))
        { await FeedPetAsync(stream,s,list,slot,body,itemCode); return; }
        if(await TryOpenSixToolAsync(stream,s,list,slot,instance,itemCode))return;
		if (list != 0)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-list44");
			return;
		}
		var inv = CharStore.GetInventory(s.Selected);
		int idx = inv.FindIndex(i => i.Slot == slot && i.Count > 0);
		if (idx < 0)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-empty44");
			return;
		}
		var item = inv[idx];
        if(CharStore.GuardDuration(item.ItemId)>0){await UseGuardAsync(stream,s,slot,instance,item.ItemId,itemCode);return;}
        if(OzmaMark(item.ItemId)){await UseOzmaStageAsync(stream,s,44,slot,instance,itemCode);return;}
        if(Group13(item.ItemId)){await UseCooldownPotionAsync(stream,s,slot,instance,itemCode,item.ItemId);return;}
        if(item.ItemId==24){ await FeedPetAsync(stream,s,list,slot,body,itemCode); return; }
        if(await TryUseAccountItemAsync(stream,s,slot,item.ItemId,body,null))return;
        if(await TryUseCapsuleAsync(stream,s,44,body,slot,0,item.ItemId))return;
        if(item.ItemId==BladePass2021.PremiumVoucher||Stella21.Contents(item.ItemId).Id!=0){await UseSummer21(stream,s,body,slot,item.ItemId,itemCode);return;}
        if(AttendanceStoneCN.StoneRule(item.ItemId)!=0)
        {
            if(!CanOpenStone(s) || (itemCode!=0 && itemCode!=item.ItemId))
            {await SendAsync(stream,s,1,44,Packets.Fail(20),"epic-stone-denied");return;}
            var response=new List<byte>{1};
            Wire.PutU16(response,slot);response.Add(0);
            Wire.PutU32(response,instance);Wire.PutU32(response,(uint)item.ItemId);
            await SendAsync(stream,s,1,44,response.ToArray(),"epic-stone-open");
            return;
        }
        if(item.ItemId is >=FestivalFirst and <FestivalTradeStart){await FestivalUseAsync(stream,s,body,slot,item.ItemId,itemCode);return;}
		if (GiftCatalog.RetiredEventItem(item.ItemId))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"retired-event-item44");
            return;
        }
        if (item.ItemId == CharStore.WisdomBuffPotionItem)
        {
            await UseWisdomBuffAsync(stream,s,slot,list,instance,itemCode,item);
            return;
        }
        if (CharStore.IsPrionPotionItem(item.ItemId))
        {
            await UsePrionPotionAsync(stream,s,slot,list,instance,itemCode,item);
            return;
        }
        if(item.ItemId is >=490710942 and <=490710944)
        {
            var beforeTicket=s.Selected;
            var used=CurrentPlayer(s)&&s.Phase=="Town"&&(itemCode==0||itemCode==item.ItemId)?
                _store.UseRaidExtra(beforeTicket,slot,item.ItemId):null;
            if(used==null){await SendAsync(stream,s,1,44,Packets.Fail(20),"raid-extra-invalid44");return;}
            ApplyTicketRow(s,used);
            await SendAsync(stream,s,1,44,new byte[]{1}.Concat(body.Take(11)).ToArray(),"raid-extra44");
            await SendCraftChangesAsync(stream,s,beforeTicket);
            await SendAsync(stream,s,0,1947,ExileCounts1947(used,DateTimeOffset.UtcNow,_store.UnlimitedEntries),"raid-extra1947");return;
        }
        if(GiftCatalog.IsJar(item.ItemId)||GiftCatalog.IsFixedUse(item.ItemId)){
            if(body.Length!=15||instance!=0){await SendAsync(stream,s,1,44,Packets.Fail(20),"box-bad-request");return;}
            await UseConsumableBoxAsync(stream,s,44,slot,item.ItemId,itemCode);return;
        }
        if(GiftCatalog.WatcherGain(item.ItemId)>0 || WatcherBoxCatalog.IsBox(item.ItemId))

        {
            if(!CurrentPlayer(s) || s.Phase!="Town" || item.Count<1 || (itemCode!=0 && itemCode!=item.ItemId))
            {await SendAsync(stream,s,1,44,Packets.Fail(20),"watcher-box-rejected");return;}
            var st=_store.GetSeason(s.Account);st.Reset(DateTimeOffset.UtcNow);
            int currentLight=st.WatcherGauge.GetValueOrDefault(s.Selected.Id);
            int addLight=GiftCatalog.WatcherGain(item.ItemId);
            if(addLight<=0)addLight=WatcherBoxCatalog.Amount(item.ItemId);
            if(CharStore.IsLockedForOpening(s.Selected,slot)){await SendAsync(stream,s,1,44,Packets.Fail(20),"watcher-box-locked");return;}

            st.WatcherGauge[s.Selected.Id]=currentLight+addLight;
            if(item.Count==1)inv.RemoveAt(idx);else inv[idx]=(slot,item.ItemId,item.Count-1);
            if(currentLight>300000-addLight || !await CommitSeasonAsync(stream,s,st,inv))
            {await SendAsync(stream,s,1,44,Packets.Fail(20),"watcher-box-limit");return;}
            await SendAsync(stream,s,1,44,new byte[]{1}.Concat(body.Take(11)).ToArray(),"watcher-box44");
            await SendAsync(stream,s,0,2086,WatcherInfo(s),"watcher-box2086");
            return;
        }
        if(item.ItemId==490026072)
        {
            if(!CurrentPlayer(s) || s.Phase!="Town" || !Activities.Active(4180) || (itemCode!=0 && itemCode!=item.ItemId))
            {await SendAsync(stream,s,1,44,Packets.Fail(20),"defense-ticket-rejected");return;}
            var st=_store.GetSeason(s.Account);st.Reset(DateTimeOffset.UtcNow);
            if(item.Count==1)inv.RemoveAt(idx);else inv[idx]=(slot,item.ItemId,item.Count-1);
            if(!st.Take("d/extra",3) || !await CommitSeasonAsync(stream,s,st,inv))
            {await SendAsync(stream,s,1,44,Packets.Fail(20),"defense-ticket-limit");return;}
            await SendAsync(stream,s,1,44,new byte[]{1}.Concat(body.Take(11)).ToArray(),"defense-ticket44");
            return;
        }
        if (item.ItemId == AvatarPresets.Ticket)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"avatar-preset-requires507");
            return;
        }
        if (item.ItemId is DanjinJarCatalog.Notebook or DanjinJarCatalog.Jar)
        {
            await UseDanjinAsync(stream,s,body,slot,itemCode,item.ItemId);
            return;
        }
        // Do not consume a selection box as an ordinary potion without a validated choice.
        if(GiftCatalog.Contains(item.ItemId)){
            await SendAsync(stream,s,1,44,Packets.Fail(20),"gift-requires-open");return;
        }
        bool fatiguePotion=CharStore.FatiguePotionAmount(item.ItemId)>0;
        if (fatiguePotion && (!CurrentPlayer(s) || EpicReplay(s,44,s.EpicSequence) || s.Phase!="Town" || s.Selected.AccountId!=s.Account || (itemCode!=0 && itemCode!=item.ItemId)))
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"use-utility-reject44");
            return;
        }
		int template=item.ItemId is >0 and <=int.MaxValue ? (int)item.ItemId : -1;
        var professions=Professions.Catalog.Value;
        bool recipe=professions.Recipes.ContainsKey(template);
        bool tool=professions.Tools.ContainsKey(template);
        bool bead=GuildDungeon.Catalog.Value.BeadItems.Contains(template);
        bool summon=GuildDungeon.Catalog.Value.Dolls.TryGetValue(template,out var doll);
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if((recipe||tool||bead||summon)&&(!CurrentPlayer(s)||s.Selected.AccountId!=s.Account||
           (itemCode!=0&&itemCode!=item.ItemId)||(summon?(s.Phase!="Dungeon"||s.SettlementStarted||s.DollExpires>now):s.Phase!="Town"))){
            await SendAsync(stream,s,1,44,Packets.Fail(20),"profession-invalid44");return;
        }
        bool adjustment = EquipmentInheritance.Device(item.ItemId) || item.ItemId is 490710935 or 490710936 or 490710937 or 490710940 or 2683241 || tool || bead || EnchantCatalog.Contains(item.ItemId) || TitleBeads.Supports(item.ItemId) || EquipmentAdjustments.Data.Value.Quality.ContainsKey(item.ItemId) || item.ItemId==490710296;
		long remaining = item.Count - (adjustment ? 0 : 1);
		if(!adjustment){inv.RemoveAt(idx);if (remaining > 0) inv.Add((item.Slot, item.ItemId, remaining));}
		var saved = summon ? _store.UseDoll(s.Selected,slot,template,now)
            : recipe ? _store.ProfessionAction(s.Selected,"learn",template,sourceSlot:slot)
            : fatiguePotion ? _store.UseFatiguePotion(s.Selected,slot,item.ItemId)
            : adjustment ? s.Selected : _store.ApplyItemMove(s.Account, s.Selected.Id, null, inv, null, null);
		if (saved == null)
		{
			await SendAsync(stream, s, 1, 44, Packets.Fail(20), "use-stackable-savefail44");
			return;
		}
		ApplyTicketRow(s, saved);
        if(fatiguePotion)RememberEpic(s,44,s.EpicSequence);
		var ack = new List<byte> { 1 };
		Wire.PutU16(ack, slot);
		ack.Add(list);
		Wire.PutU32(ack, instance);
		Wire.PutU32(ack, itemCode != 0 ? itemCode : (uint)item.ItemId);
		if(summon){
            s.ActiveDoll=doll.Apc;s.DollExpires=now+doll.Duration;
            _log.Write($"doll-use char={saved.Id} map={s.MapId} apc={doll.Apc} level={doll.Level} duration={doll.Duration}");
        }
        remaining=CharStore.GetInventory(saved).FirstOrDefault(x=>x.ItemId==item.ItemId&&x.Slot==slot).Count;
        await SendAsync(stream, s, 1, 44, ack.ToArray(), "use-stackable-ok44");
        if(recipe)await SendAsync(stream,s,0,205,ExpertJobs.Info(saved),"recipe-learned205");
		await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "use-stackable-update14");
		_log.Write($"DIAG op44-use id={s.Selected.Id} slot={slot} item={item.ItemId} remaining={remaining}");
		if(fatiguePotion) await ProjectFatiguePotionAsync(stream,s,item.ItemId);
	}

	internal static bool EquipmentMoveMatches(GameSession s, ushort bag, uint reportedBag, ushort actor, uint reportedWorn)
    {
        var row = s.Selected;
        if (row == null) return false;
        if (bag != ushort.MaxValue && CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == bag).ItemId != reportedBag)
            return false;
        if (actor == ushort.MaxValue) return reportedBag != 0;
        var equipped = CharStore.GetEquipment(row).FirstOrDefault(e => CharStore.ActorSlotForEquipSlot(e.EquipSlot) == actor);
        // Dragging a bag item onto an already-occupied worn slot (equipment swap) sends
        // dstInst=0, so only validate reportedWorn when the client actually reported one.
        // An empty-source move (reportedBag==0) still cannot replace an occupied slot.
        if (equipped.ItemId != reportedWorn && !(reportedWorn == 0 && reportedBag != 0)) return false;
        // The client can request an unsolicited main-hand removal as it
        // receives appearance data, before the worn inventory has arrived.
        return !(s.Phase == "Town" && actor == 12 && reportedBag == 0 &&
                 DateTimeOffset.UtcNow - s.TownEquipmentSyncStarted < TimeSpan.FromSeconds(3));
    }

    private MoveOutcome MoveEquipmentItemspace(GameSession s, byte srcList, ushort srcSlot, byte dstList, ushort dstSlot, uint moveCount)
	{
		CharRow selected = s.Selected;
		if (moveCount > 1)
		{
			return MoveFail($"equipment move count {moveCount} > 1");
		}
		bool flag = ((srcList == 3 || srcList == 17) ? true : false);
		bool flag2 = flag;
		ushort num = (flag2 ? srcSlot : dstSlot);
		int wornSlot = CharStore.InternalSlotForActorSlot(num);
		int bagSlot = (flag2 ? dstSlot : srcSlot);
		List<(int, uint)> list = CharStore.GetEquipment(selected).ToList();
		List<(int, long, long)> inventory = CharStore.GetInventory(selected);
		if (!flag2 && dstSlot == ushort.MaxValue)
		{
			(int, long, long) tuple = inventory.FirstOrDefault(((int Slot, long ItemId, long Count) i) => i.Slot == srcSlot);
			if (tuple.Item2 <= 0)
			{
				return MoveFail("auto-equip from an empty bag slot");
			}
			int num2 = CharStore.WornSlotForEquipment(tuple.Item2);
			if (num2 < 0)
			{
				return MoveFail($"unknown equipment item {tuple.Item2} (no PVF worn slot)");
			}
			if (CharStore.IsNewDerivationItem(tuple.Item2)) _log.Write($"DIAG fix4-wornslot id={selected.Id} item={tuple.Item2} slot={num2}");
			wornSlot = num2;
			num = (ushort)CharStore.ActorSlotForEquipSlot(num2);
		}
		// DIAG fix-slot507: worn slots now run 11..23 (11-17 old + 18 aux,
		// 19 magic stone, 20 earring, 21 necklace, 22 bracelet, 23 ring).
		if ((wornSlot < 11 || wornSlot > 23) && wornSlot != CharStore.OffHandSlot)
		{
			return MoveFail($"worn slot {num} is not equipment (internal {wornSlot})");
		}
		(int, uint) item = list.FirstOrDefault(((int EquipSlot, uint ItemId) e) => e.EquipSlot == wornSlot);
		bool flag3 = item.Item2 != 0;
		if (flag2 && dstSlot == ushort.MaxValue)
		{
			if (!flag3)
			{
				return MoveFail("auto-unequip from an empty worn slot");
			}
			(int Start, int End) tuple2 = CharStore.CategoryRange(item.Item2);
			int item2 = tuple2.Start;
			int item3 = CharStore.LastOpenSlot(selected,tuple2);
			HashSet<int> used = new HashSet<int>(inventory.Select(((int Slot, long ItemId, long Count) i) => i.Slot));
			bagSlot = CharStore.FirstFreeSlot(used, item2, item3);
			if (bagSlot < 0)
			{
				return MoveFail("backpack is full");
			}
		}
		(int, long, long) item4 = inventory.FirstOrDefault(((int Slot, long ItemId, long Count) i) => i.Slot == bagSlot);
		bool flag4 = item4.Item2 > 0;
		if (!flag3 && !flag4)
		{
			return MoveFail("both equipment move slots are empty");
		}
		if (flag4)
		{
			if (item4.Item3 != 1)
			{
				return MoveFail($"bag item {item4.Item2} count {item4.Item3} != 1");
			}
			int num3 = CharStore.WornSlotForEquipment(item4.Item2);
			if (num3 < 0)
			{
				return MoveFail($"unknown equipment item {item4.Item2} (no PVF worn slot)");
			}
			if (CharStore.IsNewDerivationItem(item4.Item2)) _log.Write($"DIAG fix4-wornslot id={selected.Id} item={item4.Item2} slot={num3}");
			if (wornSlot == 11 && !CharStore.WeaponMatchesJob(selected.Job, item4.Item2))
                return MoveFail($"weapon {item4.Item2} unavailable to job {selected.Job}");
            if (wornSlot == CharStore.OffHandSlot ? !CharStore.CanUseOffHand(selected, item4.Item2) : num3 != wornSlot)
			{
				return MoveFail($"item {item4.Item2} does not fit worn slot {wornSlot} (its slot is {num3})");
			}
		}
		if (flag3)
		{
			ushort expansionExtraSlots = CharStore.GetExpansionExtraSlots(selected);
			if ((bagSlot < 9 || bagSlot > 32 + expansionExtraSlots) && (bagSlot < 3 || bagSlot > 8))
			{
				return MoveFail($"bag slot {bagSlot} does not accept equipment");
			}
		}
		if (flag4)
		{
			// 霸王之契约（type22）：普通装备穿戴等级下限校验，契约生效时允许超 10 级（110 LocalPremiumRules.AllowsLevel/Eligible）。
			if ((wornSlot >= 11 && wornSlot <= 23) || wornSlot == CharStore.OffHandSlot)
			{
				int needLevel = EquipmentMetadata.WearLevel(item4.Item2);
				if (needLevel > 0 && selected.Level < needLevel)
				{
					bool conqueror = s.Account != null && _store.PremiumExpirations(s.Account).TryGetValue(PremiumContracts.ConquerorType, out long cUntil) && cUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
					if (!(conqueror && selected.Level + 10 >= needLevel))
					{
						_log.Write($"DIAG equip-level-rejected char={selected.Id} item={item4.Item2} need={needLevel} level={selected.Level} conqueror={conqueror}");
						return MoveFail($"level requirement {needLevel} > {selected.Level}");
					}
				}
			}
			inventory.Remove(item4);
		}
		if (flag3)
		{
			list.Remove(item);
		}
		if (flag3)
		{
			inventory.Add((bagSlot, item.Item2, 1L));
		}
		if (flag4)
		{
			list.Add((wornSlot, (uint)item4.Item2));
		}
        if (_store.CommitEquipmentMove(selected,list,inventory,bagSlot,wornSlot)==null)
            return MoveFail("persist failed");
		ushort dstSlot2 = (flag2 ? ((ushort)bagSlot) : num);
		long itemId = (flag4 ? item4.Item2 : item.Item2);
		return new MoveOutcome(Ok: true, "", itemId, 1u, dstSlot2, MainBagChanged: true, WornChanged: true, new List<int>());
	}

	private MoveOutcome MoveAvatarItemspace(GameSession s, byte srcList, ushort srcSlot, byte dstList, ushort dstSlot, uint moveCount)
	{
		CharRow selected = s.Selected;
		if (moveCount > 1)
		{
			return MoveFail("avatars are independent instances");
		}
		if (srcList == 1 && dstList == 1)
		{
			if (srcSlot == dstSlot)
			{
				return MoveFail("same avatar bag slot");
			}
			List<(int, long, int, long, long, int)> avatarInventory = CharStore.GetAvatarInventory(selected);
			(int, long, int, long, long, int) item = avatarInventory.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) x) => x.Slot == srcSlot);
			(int, long, int, long, long, int) item2 = avatarInventory.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) x) => x.Slot == dstSlot);
			if (item.Item2 <= 0 && item2.Item2 <= 0)
			{
				return MoveFail("both avatar bag slots are empty");
			}
			if (item.Item2 > 0 && item.Item5 != 1)
			{
				return MoveFail("invalid avatar stack");
			}
			if (item2.Item2 > 0 && item2.Item5 != 1)
			{
				return MoveFail("invalid avatar stack");
			}
			if (item.Item2 > 0)
			{
				avatarInventory.Remove(item);
				avatarInventory.Add((dstSlot, item.Item2, item.Item3, item.Item4, item.Item5, item.Item6));
			}
			if (item2.Item2 > 0)
			{
				avatarInventory.Remove(item2);
				avatarInventory.Add((srcSlot, item2.Item2, item2.Item3, item2.Item4, item2.Item5, item2.Item6));
			}
			if ((object)_store.MoveAvatarWithTint(selected,null,avatarInventory,null,srcSlot,dstSlot) == null)
			{
				return MoveFail("persist failed");
			}
			return new MoveOutcome(Ok: true, "", (item.Item2 > 0) ? item.Item2 : item2.Item2, moveCount, dstSlot, MainBagChanged: false, WornChanged: false, new List<int> { srcSlot, dstSlot });
		}
		bool flag = ((srcList == 3 || srcList == 17) ? true : false);
		bool flag2 = flag;
		List<(int, uint)> list = CharStore.GetEquipment(selected).ToList();
		List<(int, long, int, long, long, int)> avatarInventory2 = CharStore.GetAvatarInventory(selected);
		List<(int, long, int, long, int)> wornAvatars = CharStore.GetWornAvatars(selected);
		int wornSlot;
		ushort num2;
		if (!flag2 && dstSlot == ushort.MaxValue)
		{
			(int, long, int, long, long, int) tuple = avatarInventory2.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) a) => a.Slot == srcSlot);
			if (tuple.Item2 <= 0)
			{
				return MoveFail("auto avatar wear from an empty bag slot");
			}
			int num = CharStore.AvatarWornSlot(tuple.Item2);
			if (num < 0)
			{
				return MoveFail($"unknown avatar item {tuple.Item2} (no PVF avatar slot)");
			}
			wornSlot = num;
			num2 = (ushort)CharStore.ActorSlotForEquipSlot(num);
		}
		else
		{
			num2 = (flag2 ? srcSlot : dstSlot);
			if (num2 > 11)
			{
				return MoveFail($"avatar worn slot {num2} must be 0..11");
			}
			wornSlot = ((num2 == 11) ? 24 : num2);
		}
		if (wornSlot == 24 && (CharStore.GetEquipSlotStat(selected)&8)==0)
		{
			return MoveFail("aura skin slot is locked");
		}
		(int, uint) item3 = list.FirstOrDefault(((int EquipSlot, uint ItemId) e) => e.EquipSlot == wornSlot);
		(int, long, int, long, int) item4 = wornAvatars.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, int Ability) w) => w.Slot == wornSlot);
		bool flag3 = item3.Item2 != 0;
		int bagSlot = (flag2 ? dstSlot : srcSlot);
		if (flag2 && dstSlot == ushort.MaxValue)
		{
			if (!flag3)
			{
				return MoveFail("auto avatar unwear from an empty worn slot");
			}
			HashSet<int> used = new HashSet<int>(avatarInventory2.Select(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) a) => a.Slot));
			bagSlot = CharStore.FirstFreeSlot(used, 0, CharStore.GetAvatarCapacity(selected)-1);
			if (bagSlot < 0)
			{
				return MoveFail("avatar bag is full");
			}
		}
		(int, long, int, long, long, int) item5 = avatarInventory2.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) a) => a.Slot == bagSlot);
		bool flag4 = item5.Item2 > 0;
		if (!flag3 && !flag4)
		{
			return MoveFail("both avatar endpoints are empty");
		}
		if (flag4)
		{
			int num3 = CharStore.AvatarWornSlot(item5.Item2);
            if(!AvatarOptionRules.CanWear(selected,item5.Item2,item5.Item6))return MoveFail("Avatar profession or attribute option is incompatible");
			if (num3 < 0)
			{
				return MoveFail($"unknown avatar item {item5.Item2} (no PVF avatar slot)");
			}
			if (num3 != wornSlot && !(wornSlot==24 && num3==9))
			{
				return MoveFail($"avatar {item5.Item2} does not fit worn slot {wornSlot} (its slot is {num3})");
			}
		}
		if (flag3)
		{
			int num4 = CharStore.AvatarWornSlot(item3.Item2);
			if (num4 < 0)
			{
				return MoveFail($"unknown worn avatar {item3.Item2} (no PVF avatar slot)");
			}
			if (num4 != wornSlot && !(wornSlot==24 && num4==9))
			{
				return MoveFail($"worn avatar {item3.Item2} does not fit worn slot {wornSlot}");
			}
		}
		int item6 = ((item4.Item3 >= 1 && item4.Item3 <= 3) ? item4.Item3 : 3);
		long item7 = ((item4.Item4 > 0) ? item4.Item4 : DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		int item8 = item4.Item5;
		List<int> avatarBagSlotsChanged = new List<int> { bagSlot };
		if (flag2)
		{
			if (flag4)
			{
				return MoveFail($"avatar bag slot {bagSlot} is occupied");
			}
			list.Remove(item3);
			wornAvatars.Remove(item4);
			avatarInventory2.Add((bagSlot, item3.Item2, item6, item7, 1L, item8));
		}
		else
		{
			if (item5.Item5 > 1)
			{
				avatarInventory2.Remove(item5);
				avatarInventory2.Add((bagSlot, item5.Item2, item5.Item3, item5.Item4, item5.Item5 - 1, item5.Item6));
			}
			else
			{
				avatarInventory2.Remove(item5);
			}
			if (flag3)
			{
				list.Remove(item3);
				wornAvatars.Remove(item4);
				avatarInventory2.Add((bagSlot, item3.Item2, item6, item7, 1L, item8));
			}
			list.Add((wornSlot, (uint)item5.Item2));
			wornAvatars.Add((wornSlot, item5.Item2, item5.Item3, item5.Item4, item5.Item6));
		}
		if ((object)_store.MoveAvatarWithTint(selected,list,avatarInventory2,wornAvatars,bagSlot,CharStore.WornTint+wornSlot) == null)
		{
			return MoveFail("persist failed");
		}
		ushort dstSlot2 = (flag2 ? ((ushort)bagSlot) : num2);
		long itemId = (flag4 ? item5.Item2 : item3.Item2);
		return new MoveOutcome(Ok: true, "", itemId, moveCount, dstSlot2, MainBagChanged: false, WornChanged: true, avatarBagSlotsChanged);
	}

	private MoveOutcome MoveRearrangeItemspace(GameSession s, ushort srcSlot, ushort dstSlot, uint moveCount)
	{
		CharRow selected = s.Selected;
		List<(int, long, long)> inventory = CharStore.GetInventory(selected);
		(int, long, long) item = inventory.FirstOrDefault(((int Slot, long ItemId, long Count) i) => i.Slot == srcSlot);
		(int, long, long) item2 = inventory.FirstOrDefault(((int Slot, long ItemId, long Count) i) => i.Slot == dstSlot);
		if (item.Item2 <= 0 && item2.Item2 <= 0)
		{
			return MoveFail("both inventory move slots are empty");
		}
		if (item.Item2 > 0 && !Allowed(item.Item2, dstSlot))
		{
			return MoveFail($"item {item.Item2} cannot move to slot {dstSlot}");
		}
		if (item2.Item2 > 0 && !Allowed(item2.Item2, srcSlot))
		{
			return MoveFail($"item {item2.Item2} cannot move to slot {srcSlot}");
		}
		uint moveValue;
		if (moveCount == 0)
		{
			if (item.Item2 > 0)
			{
				inventory.Remove(item);
				inventory.Add((dstSlot, item.Item2, item.Item3));
			}
			if (item2.Item2 > 0)
			{
				inventory.Remove(item2);
				inventory.Add((srcSlot, item2.Item2, item2.Item3));
			}
			moveValue = 0u;
		}
		else
		{
			if (item.Item2 <= 0)
			{
				return MoveFail("cannot split an empty slot");
			}
			if (moveCount > item.Item3)
			{
				return MoveFail("invalid item move quantity");
			}
			if(item2.Item2==item.Item2 && CharStore.GetCraftState(selected).Any(x=>
                (x.Key==srcSlot || x.Key==dstSlot) && x.Value.EnchantStage>0))
                return MoveFail("upgraded cards require separate slots");
            if (EquipmentMetadata.WornSlot(item.Item2) >= 0 && (item2.Item2 > 0 || moveCount > 1))
                return MoveFail("equipment requires a separate slot");
            if (item2.Item2 > 0 && item2.Item2 != item.Item2)
			{
				return MoveFail("cannot merge different items");
			}
			inventory.Remove(item);
			long num = item.Item3 - moveCount;
			if (num > 0)
			{
				inventory.Add((srcSlot, item.Item2, num));
			}
			long item3 = ((item2.Item2 > 0) ? item2.Item3 : 0) + moveCount;
			inventory.Add((dstSlot, item.Item2, item3));
			moveValue = moveCount;
		}
        // Commit the slot list and craft records together. An intermediate save
        // would treat the destination as newly acquired and reroll its options.
        bool emptied = moveCount != 0 && item.Item2 > 0 && item.Item3 <= (long)moveCount;
        var saved = moveCount == 0 || emptied
            ? _store.SwapBagRecords(s.Account, selected.Id, srcSlot, dstSlot, emptied, inventory)
            : _store.ApplyItemMove(s.Account, selected.Id, null, inventory, null, null);
        if (saved == null) return MoveFail("persist failed");
		long itemId = ((item.Item2 > 0) ? item.Item2 : item2.Item2);
		return new MoveOutcome(Ok: true, "", itemId, moveValue, dstSlot, MainBagChanged: true, WornChanged: false, new List<int>());
		static bool Allowed(long itemId2, int slot)
		{
			return !CharStore.IsRune(itemId2) && !CharStore.IsTalisman(itemId2)
                && CharStore.MatchesTab(slot,CharStore.CategoryRange(itemId2));
		}
	}

    // A standalone worn N14 can trigger playguide_5 before the bag exists.
    // Establish both containers from the same character before entering town.
    private Task RefreshTownSkillsAsync(Stream stream, GameSession s)
    {
        if(s.Selected==null || s.Phase!="Town" || s.Account!=s.Selected.AccountId)return Task.CompletedTask;
        return SendAsync(stream,s,0,19,SkillInfoFor(s,true),"town-actor-skills19");
    }
    private async Task SendTownInventoryBeforeAreaAsync(Stream stream, GameSession s, string reason, bool pickupsSynced=false)
    {
        var row = s.Selected;
        if (row == null) return;
        // Title-book migration: any title still sitting in the bag moves into its
        // etc/titlebook.etc slot before the bag snapshot and NOTI 358 go out.
        var migrated = _store.MigrateTitlesToBook(row);
        if (!ReferenceEquals(migrated, row)) { ApplyTicketRow(s, migrated); row = migrated; }
        // Publish learned passives before the client checks a Vagabond's
        // light saber on town entry. Keep the normal post-load skill refresh.
        if (row.Job == 11 && CharStore.GetEquipment(row).Any(e =>
                e.EquipSlot == 11 && CharStore.CanUseOffHand(row, e.ItemId)))
        {
            await SendAsync(stream, s, 0, 19,
                SkillInfoFor(s, true, AvailableSp(s, row.Level), AvailableTp(s)),
                reason + "-lightsaber-skills19");
        }
        // Pickups already sent item deltas and their N39 acknowledgements. Replaying
        // the main inventory on this transition also replays the client's loot notices.
        if(pickupsSynced)
        {
            await SendAsync(stream,s,0,13,Packets.WornSnapshot13(row),reason+"-worn13");
            return;
        }
        var bag = Packets.ItemMain13Town((uint)Math.Max(0, CharStore.GetGold(row)),
            CharStore.GetInventory(row), (ushort)CharStore.GetExpansionExtraSlots(row),
            CharStore.GetUnsealed(row), CharStore.GetDurability(row),CharStore.GetItemEnchant(row), CharStore.GetBagSortLocks(row));
        var worn = Packets.WornSnapshot13(row);
        await SendAsync(stream, s, 0, 13, bag, reason + "-bag13");
        await SendAsync(stream, s, 0, 13, worn, reason + "-worn13");
        await SendTitleBookAsync(stream, s, reason + "-titlebook358");
    }

    private async Task SyncTownWeaponAsync(Stream stream, GameSession s, string reason)
    {
        var row = s.Selected;
        if (row == null) return;
        var weapon = CharStore.GetEquipment(row).FirstOrDefault(e => e.EquipSlot == 11);
        if (weapon.ItemId == 0) return;
        int actor = CharStore.ActorSlotForEquipSlot(11);
        await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(actor, 11, weapon.ItemId,
            CharStore.GetUnsealed(row), CharStore.GetDurability(row)), reason);
        _log.Write($"DIAG town-weapon char={row.Id} actor={actor} item={weapon.ItemId} reason={reason}");
    }

    private async Task TownBurstAsync(Stream stream, GameSession s)
	{
        if(s.Selected!=null){ApplyTicketRow(s,_store.DeliverPendingBoxItems(s.Selected));ApplyTicketRow(s,_store.NormalizeJadeSlots(s.Selected));ApplyTicketRow(s,_store.NormalizeRevivalCoins(s.Selected));ApplyTicketRow(s,_store.NormalizePetFood(s.Selected));ApplyTicketRow(s,_store.NormalizeCargoTools(s.Selected));ApplyTicketRow(s,_store.NormalizeSeriaDailyQuest(s.Selected));ApplyTicketRow(s,_store.NormalizeDenseOre(s.Selected));ApplyTicketRow(s,_store.MigrateMedals(s.Selected));ApplyTicketRow(s,_store.MigrateSaintCoins(_store.SyncWorldTreeAccount(s.Selected)));ApplyTicketRow(s,_store.NormalizeAccountCommonSlots(s.Selected));ApplyTicketRow(s,_store.NormalizeEmblemSlots(s.Selected));ApplyTicketRow(s,_store.NormalizeMaterialSlots(s.Selected));}
		byte[] array = Packets.UserArea((uint)(s.Selected?.Id ?? 0), s.Town, s.Area, s.X, s.Y, s.Dir);
		_log.Write($"DIAG op23-layout id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} bytes={BitConverter.ToString(array)}");
		var recovered = s.Selected == null ? null : _store.RecoverTrainingCapsules(s.Selected);
		if (recovered != null) ApplyTicketRow(s,recovered);
		await SendTownInventoryBeforeAreaAsync(stream, s, "town-before-area");
		if (recovered != null) await RefreshTrainingBalancesAsync(stream,s);
		await SendAsync(stream, s, 0, 23, array, "town-area23");
		// op24 会按已完成任务重建目标城镇场景（城镇阶段/码头开放等门控）。
		// 必须在 op24 之前重发 op342 完成表，否则切到西海岸后场景按旧状态构建，之后再补发也不生效。
		await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "town-completed342", compressed: true);
		await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(s.Town, s.Area, (uint)(s.Selected?.Id ?? 0), s.X, s.Y, s.Dir), "town-areausers24");
		if (s.PartyId == 0) await SendAsync(stream, s, 0, 9, NativePartyInfo(s), "town-party9");
		await SendAsync(stream, s, 0, 105, S100LogBytes.TownParty105.ToArray(), "town-party105");
		await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "town-userinfo637");
        await RestoreAppearanceAsync(stream,s);
		await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "town-item13-head");
		await SendAsync(stream, s, 0, 1437, AvatarLooks.CloneSources(s.Selected), "town-1437");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47u), "town-item13-c47");
		s.TownEquipmentSyncStarted = DateTimeOffset.UtcNow;
        await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "town-userinfo549");
        await PublishPreviousVillageAsync(stream,s);
		// Lv.100 gear/weapon backfill (2026-11-30): grant BEFORE reading townInv so op13 includes it.
		// Lv.100 满级奖励改走邮件（2026-12-03，用户定）：旧的密制防具/武器背包直发
		// （EnsureLevel100Gear/Weapon）已停用，改发一封最高天装备邮件。
		// 触发点三处共用 TrySendLevel100HighestMailAsync，level100_highest_mail_sent
		// 标记防重复；已满级的老角色进城时回填补发，新升到 100 级的当场发。
		if ((object)s.Selected != null && s.Selected.Level >= 100)
		{
			var mail100 = await TrySendLevel100HighestMailAsync(s.Account, s.Selected.Id);
			if (mail100.Sent)
			{
				if ((object)mail100.Row != null)
				{
					s.Selected = mail100.Row;
					int mi100 = s.Roster.FindIndex((CharRow c) => c.Id == mail100.Row.Id);
					if (mi100 >= 0)
					{
						s.Roster[mi100] = mail100.Row;
					}
				}
				await AlarmMailboxAsync(s.Selected.Id);
			}
		}
        if(CurrentPlayer(s) && s.Selected!=null)
        {
            var corrected=_store.MoveLegacyPets(s.Selected);
            if(corrected!=s.Selected)ApplyTicketRow(s,corrected);
        }
		uint townGold = (((object)s.Selected != null) ? ((uint)Math.Max(0, CharStore.GetGold(s.Selected))) : 0u);
		List<(int Slot, long ItemId, long Count)> townInv = (((object)s.Selected == null) ? new List<(int, long, long)>() : CharStore.GetInventory(s.Selected));
		ushort townExtra = (ushort)(((object)s.Selected != null) ? CharStore.GetExpansionExtraSlots(s.Selected) : 0);
		await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(townGold, townInv, townExtra, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected), CharStore.GetItemEnchant(s.Selected), CharStore.GetBagSortLocks(s.Selected)), "town-item13-main");
		s.BackpackInitSent = true;
		if(s.Selected!=null)
		{
			var account44=Packets.AccountMaterialInventory44(s.Selected);
			s.LastAccountMaterial44=account44;
			await SendAsync(stream, s, 0, 13, account44, "town-item13-c44");
		}
		await SendQuickbarReconcileAsync(stream, s);
		_log.Write($"DIAG town-item13-main id={s.Selected?.Id} count={2 + townInv.Count + ((!townInv.Any(((int Slot, long ItemId, long Count) i) => i.ItemId == 8474)) ? 1 : 0)} gold={townGold} extraSlots={townExtra} (no equip rows, equipped stays in op2)");
        await SendAvatarInventoryAsync(stream, s);
        await SendPetsAsync(stream,s);
		// Pet bag has already been restored above.
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31u), "town-item13-c31");
		await SendAsync(stream, s, 0, 13, MedalInventory(s.Selected), "town-item13-c38");
		await SendAsync(stream, s, 0, 13, TalismanInventory(s.Selected), "town-item13-c46");
		if (s.Selected != null && !IsDuelChannel(s))
			await SendAsync(stream, s, 0, 14, TalismanWorn14All(s.Selected), "town-talisman-worn14");
		else if (s.Selected != null)
		{
			foreach (var wt in CharStore.GetWornTalismans(s.Selected))
			{
				await SendAsync(stream, s, 0, 14, TalismanWorn14(wt), "town-talisman-worn14");
			}
		}
		await SendJadesAsync(stream, s);
		await SendCompassesAsync(stream, s);
		ushort num = (ushort)(((object)s.Selected == null) ? 8 : CharStore.GetCargoCapacity(s.Selected));
        await SendAsync(stream,s,0,13,Packets.PersonalCargo13(s.Selected),"town-item13-c2");
		await SendAsync(stream, s, 0, 13, AccountCargo13(s), "town-item13-c12");
        await SendEpicStateAsync(stream,s);
        await RestoreSixAsync(stream,s);
        await RestoreTransferPanelsAsync(stream,s);
        await RestoreThirdAsync(stream,s);
        await RestoreFourthAsync(stream,s);
        await PublishPrivilegeAsync(stream,s);
        await DimensionPanelAsync(stream,s);
        s.TowerPage=null;
        await TowerPageAsync(stream,s);
		s.CompassBalances=_store.FragmentBalance(s.Selected);
        var common45 = Packets.CommonInventory45(s.Selected,s.CompassBalances);
		s.LastCommonInventory45 = common45;
		await SendAsync(stream, s, 0, 13, common45, "town-item13-c45");
		await SendAsync(stream, s, 0, 205, ExpertJobs.Info(s.Selected), "town-205");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "town-537-0");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "town-537-1");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "town-537-2");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "town-537-3");
		if (s.Selected != null)
		{
			var townNow=DateTimeOffset.UtcNow;var townCounts=_store.DisplayDungeonCounts(s.Selected,townNow);
			await SendAsync(stream, s, 0, 537, BlackCrowRun.EntryCounts537(townCounts), "town-blackcrow-537");
			await SendAsync(stream, s, 0, 1734, OculusRules.RewardCountsPacket(townCounts,_store.SpecialRewardCountRows(s.Selected,townNow)), "town-reward-counts1734");
			await SendRaidEntranceInfoAsync(stream, s);
		}
		await SendAsync(stream, s, 0, 1947, s.Selected==null?S100LogBytes.Town1947.ToArray():ExileCounts1947(s.Selected,DateTimeOffset.UtcNow,_store.UnlimitedEntries), "town-1947");
		if(s.SpecialRunKind==7&&s.Exile!=null)await SendExileProgressAsync(stream,s);
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "town-item14a");
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "town-item14b");
        await PublishPremiumContractsAsync(stream, s, refreshSkills: false); // town-skill19 follows
		await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "town-1617");
		byte[] array2 = S100LogBytes.Town86.ToArray();
		array2[1] = (byte)s.Selected.Id;
		await SendAsync(stream, s, 0, 86, array2, "town-86");
		await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "town-251");
		await SendSkinStorageSyncAsync(stream, s, "town");
		await SendAsync(stream, s, 0, 19, SkillInfoFor(s, true, AvailableSp(s, s.Selected?.Level ?? 1), AvailableTp(s)), "town-skill19");
		await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "town-noti120");
		await SendSkillSwitchAsync(stream, s, "town-1361");
		await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "town-172");
		await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "town-174");
		await SendAsync(stream, s, 0, 528, DailyPotionUses(s.Selected), "town-528");
        if(s.Selected!=null)await SendAsync(stream,s,0,2070,CharStore.OzmaStages(s.Selected)??new byte[3],"town-ozma-stages");
		await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "town-473");
		// Publish after resetting the daily counters below.
		_log.Write($"DIAG auction-service-notify id={s.Selected?.Id}");
		await SendAsync(stream, s, 0, 183, new byte[] { 0, 1 }, "town-auction183");
		// N183: service 0 = item auction, service 1 = gold consignment; state 1 = open.
		await SendAsync(stream, s, 0, 183, new byte[] { 1, 1 }, "town-gold-consignment183");
		s.Phase = "Town";
        s.TownAvatarRefreshPending = false;
        await PublishBattlePassAsync(stream,s);
        await Pass21Fact(stream,s,BladePass2021.Fact.Attendance,publish:true);
        if(Activities.Active(802)&&CurrentPlayer(s))await DeliverPass21(s,_store.GetSeason(s.Account));
        await PublishSeasonAsync(stream,s);
        await StellaBuff(stream,s,false);
        await PublishPanelsAsync(stream,s);
        await PublishSeasonEventAsync(stream,s);
        await PublishBladeSongAsync(stream,s); // 刃影之歌进城 noti1589+2085（活动关着不发）
        await PublishGrowthBoosterAsync(stream,s); // 升级加速作战(368)进城状态
        await PublishWisdomBuffAsync(stream,s);
        await TryAutomaticRepairIfBrokenAsync(stream,s,s.Selected,"town-enter");
	}

    public static bool CanRetryWisdom(GameSession s) =>
        s.Selected!=null && s.Account==s.Selected.AccountId && CharStore.GetFatigue(s.Selected)>0 &&
        (CharStore.HasWisdomPass(s.Selected) || CharStore.WisdomStoneCount(s.Selected)>=18);

    private bool CanRetryGuide(GameSession s)
    {
        if(s.Selected==null || s.Account!=s.Selected.AccountId || CharStore.GetFatigue(s.Selected)<=0)return false;
        var stones=CharStore.WisdomStoneCount(s.Selected);
        return CharStore.HasWisdomPass(s.Selected) || stones>=18 || stones==17 && Activities.Active(4181) && _store.GetSeason(s.Account).ActiveRing(s.Selected.Id)==18;
    }
    private async Task DispatchAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
        try{
            if (_testCommandContext.Value) { await DispatchTestSerializedAsync(stream,s,remote,op,body); return; }
            await _testCommandGate.WaitAsync();
            _testCommandContext.Value = true;
            var command = _activeCommand = new ActiveCommand(op,s.Selected?.Id??0,Environment.TickCount64);
            try { await DispatchTestSerializedAsync(stream,s,remote,op,body); }
            finally
            {
                _activeCommand = null;
                _testCommandContext.Value = false;
                _testCommandGate.Release();
                long duration = Environment.TickCount64-command.Started-command.PausedMs;
                if(duration>=1500)_log.Write($"DIAG slow-command op={op} char={command.Character} elapsedMs={duration}");
            }
        }
        catch(Exception ex) when(ex is not IOException && ex is not OperationCanceledException && ex is not ObjectDisposedException){
            _log.Write($"DIAG dispatch-error op={op} remote={remote} account={s.Account??"-"} char={s.Selected?.Id} error={ex.GetType().Name}: {ex.Message}");
            try{
                if(op==16){
                    await SendAsync(stream,s,1,16,Packets.Fail(20),"dispatch-error16");
                    await SendAsync(stream,s,0,488,CrystalNotice488("副本进入处理异常，请重试。"),"dispatch-error488");
                }else{
                    await SendAsync(stream,s,0,488,CrystalNotice488("服务器处理异常，请稍后重试。"),"dispatch-error488");
                }
            }catch(Exception inner){_log.Write($"DIAG dispatch-error-notify-failed op={op} error={inner.Message}");}
        }
    }
    private async Task DispatchTestSerializedAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
        if(s.TakenOver) return;
        if(op==16 && s.BlackCrow?.CountingDown==true){
            await SendAsync(stream,s,1,16,Packets.Fail(20),"blackcrow-countdown16");
            return;
        }
        if(CurrentPlayer(s) && s.Selected.StateJson.Contains("PrivilegeLease"))
        {
            var clean=_store.ExpirePrivilege(s.Selected,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if(clean==null)
            {
                _log.Write($"rental-mismatch char={s.Selected.Id}");
                if(op is 16 or 19 or 1769){await SendAsync(stream,s,1,op,Packets.Fail(20),"rental-mismatch");return;}
                clean=s.Selected;
            }
            if(op==19 && body.Length==28)
            {
                var marks=CharStore.GetCraftState(clean);
                bool Lease(int at)=>body[at] is 0 or 3 &&
                    marks.GetValueOrDefault(BitConverter.ToUInt16(body,at+1)+(body[at]==3?65536:0))?.PrivilegeLease is 9 or 10;
                if(Lease(0) && body[11] is not (0 or 3) || Lease(11) && body[0] is not (0 or 3))
                {await SendAsync(stream,s,1,op,Packets.Fail(20),"rental-move-denied");return;}
            }
            if(clean!=s.Selected)
            {
                await SendObjectiveAsync(stream,s,clean);
                await SendAsync(stream,s,0,13,Packets.WornSnapshot13(clean),"rental-expired");
            }
        }
        if (s.SkillMasterRefreshAt > 0 && s.Phase == "Town" && CurrentPlayer(s) &&
            s.SkillMasterRefreshAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            await SendPremiumContractsAsync(stream, s);
        var before=s.Selected;
        // Complete the normal result path before exit changes the room. Late C46 is idempotent.
        if(op is 42 or 72 && CurrentPlayer(s) && PendingGuideResult(s))
        {
            await DispatchAsync(stream,s,remote,46,Array.Empty<byte>());
            if(!s.SettlementPublished){await SendAsync(stream,s,1,op,Packets.Fail(20),"guide-save-pending");return;}
        }
        bool clearBefore=s.SettlementPublished;
        int walletBefore=op==64 ? _store.GetCera(before) : 0;
        var run=op==39 && body.Length>=4 && s.Phase=="Dungeon" ? s.StoryParty : null;
        uint actor=run==null ? uint.MaxValue : BitConverter.ToUInt32(body,0);
        bool first=run!=null && actor<=ushort.MaxValue && (!s.KilledByMap.TryGetValue(s.MapId,out var killed)||!killed.Contains(actor));
        await DispatchCoreAsync(stream,s,remote,op,body);
        if(op==34 && before!=null && before.Id==s.Selected?.Id && before.StateJson!=s.Selected.StateJson &&
            CharStore.GetCompletedQuests(s.Selected).Except(CharStore.GetCompletedQuests(before)).Any(CharStore.BookIds.Contains))
            await PublishVolumesAsync(stream,s);
        if(op is 36 or 42 && s.Phase=="Town" && s.Selected!=null && CharStore.RestProtected(s.Selected,DateTimeOffset.UtcNow))
            await SendAsync(stream,s,0,4,[100],"guard-town4");
        await StellaShowAsync(stream,s,DateTimeOffset.UtcNow);
        if(!clearBefore && s.SettlementPublished && CurrentPlayer(s) && op is 39 or 46 or 255 &&
            (s.MiangRun!=null || s.SpecialRunKind==9 || ChallengeCatalog.Rules.Any(r=>r.Kind=="specific dungeon clear" && r.Conditions.Contains((int)s.DungeonId))))
            _store.ChallengeProgress(s.Selected,clear:s);
        if(op==46 && !clearBefore && s.SettlementPublished && s.SpecialRunKind is not (8 or 9 or 10 or 12))
            await WeeklyProgressAsync(stream,s,WeeklyEvent.Clear);
        if(op is 36 or 42 && s.Phase=="Town")await TowerPageAsync(stream,s);
        if(op is 36 or 42 && s.Town==AeternaStory.Town)await PublishExpeditionAsync(stream,s);
        await SyncCommonInventoryAsync(stream,s);
        await SyncAccountMaterialsAsync(stream,s);
        if(first && run==s.StoryParty) await MirrorStoryDeathAsync(s,run!,(ushort)actor,remote,body);
        await MaybeAutomaticCardAsync(stream,s,DateTimeOffset.UtcNow);await MaybePublishOculusAsync(s,DateTimeOffset.UtcNow);await MaybePublishExileAsync(s,DateTimeOffset.UtcNow);
        if(op is 19 or 34 or 507 or 1421 && before!=null && s.Selected?.Id==before.Id && before.StateJson!=s.Selected.StateJson)
        {
            await BladeFactAsync(stream,s);
            await GrowthBoosterFactAsync(stream,s);
        }
        if(before!=null&&s.Selected?.Id==before.Id&&CurrentPlayer(s)&&Activities.Active(802)){
           if(op is 16 or 36 or 37 or 42)await Pass21Fact(stream,s,BladePass2021.Fact.Fatigue,CharStore.GetFatigue(before)-CharStore.GetFatigue(s.Selected));
           if(op==63&&s.Phase=="Town")await Pass21Fact(stream,s,BladePass2021.Fact.Shop);
        }
        if(before==null||s.Selected?.Id!=before.Id||!CurrentPlayer(s)||!BattlePassOpen()||op is 1767 or 1768 or 1772)return;
        if(op==16){int fatigue=CharStore.GetFatigue(before)-CharStore.GetFatigue(s.Selected);if(fatigue>0)await BattlePassFactAsync(stream,s,3,fatigue);}
        if(op is 34 or 507){int completed=CharStore.GetCompletedQuests(s.Selected).Except(CharStore.GetCompletedQuests(before)).Count();if(completed>0)await BattlePassFactAsync(stream,s,13,completed);}
        if(op==23&&before.StateJson!=s.Selected.StateJson)await BattlePassFactAsync(stream,s,18,1);
        if(op==64){long spent=walletBefore-_store.GetCera(s.Selected);if(spent>0){var pass=_store.GetBattlePass(s.Account);BattlePassRefresh(pass);BattlePassGainExperience(pass,(int)Math.Min(int.MaxValue,spent*BattlePassCatalog.Value.CeraConsumptionPercent/100));if(SaveBattlePass(s,pass)&&s.Phase=="Town")await SendBattlePassProjectionAsync(stream,s,pass);}}
    }
    // 背包/大区共享材料变动后同步 op13 list45：客户端商店的材料校验读取该列表，
    // 只在登录和购买后刷新会漏掉邮件领取、开箱、任务奖励等来源。
    private async Task SyncCommonInventoryAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        byte[] body = Packets.CommonInventory45(s.Selected,s.CompassBalances);
        // 没有任何大区共享材料时不必推送空表（避免无意义的多余包）。
        if (s.LastCommonInventory45 == null && body.Length <= 3) { s.LastCommonInventory45 = body; return; }
        if (s.LastCommonInventory45 != null && body.AsSpan().SequenceEqual(s.LastCommonInventory45)) return;
        s.LastCommonInventory45 = body;
        await SendAsync(stream, s, 0, 13, body, "common45-sync");
    }

    // 账号材料（[stack in account inventory] 1，例如不渝之咏）变动后同步 op13 list44。
    // 客户端商店的货币统计读取 list44，不能只靠登录/进图快照。
    private async Task SyncAccountMaterialsAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        byte[] body = Packets.AccountMaterialInventory44(s.Selected);
        if (s.LastAccountMaterial44 == null && body.Length <= 3) { s.LastAccountMaterial44 = body; return; }
        if (s.LastAccountMaterial44 != null && body.AsSpan().SequenceEqual(s.LastAccountMaterial44)) return;
        s.LastAccountMaterial44 = body;
        await SendAsync(stream, s, 0, 13, body, "account44-sync");
    }

    private async Task DispatchCoreAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
	{
        if (s.Selected != null && (s.AcceptedQuests.Contains(3528) || s.AcceptedQuests.Contains(3529) || s.AcceptedQuests.Contains(3533)) &&
            (op is 316 or 326 or 327 || (s.DungeonId == 88 && s.MapId is 92270 or 92271 or 92291 && op is 33 or 37 or 38 or 39 or 42)))
        {
            // Only log bounded fields for this room. Other commands can include account data.
            var detail = op is 316 or 326 or 327 or 33 or 38 && body.Length <= 20
                ? Convert.ToHexString(body) : "-";
            _log.Write($"DIAG ghent-at5t char={s.Selected.Id} phase={s.Phase} dungeon={s.DungeonId} map={s.MapId} op={op} length={body.Length} data={detail}");
        }
        // A claim must match the view that preceded the request, even across reset.
        if(op!=1919)await MaybeAutomaticCardAsync(stream,s,DateTimeOffset.UtcNow);
        if (op == 195)
        {
            bool available = body.Length == 0 && CurrentPlayer(s) && _table?.FreeDuelListening == true;
            await SendAsync(stream, s, 1, op, available ? new byte[] { 1, 0, 0, 0, 0, 0 } : Packets.Fail(21), "duel-channel195");
            return;
        }
        if(op is 296 or 297&&s.Phase=="Dungeon"&&s.SettlementPublished&&s.StellaOwner==s.Selected?.Id&&s.StellaRun==s.DungeonEnteredAt){await StellaSecretAsync(stream,s,op,body);return;}
        if(op is 1107 or 1288 or 681 && await RouteAttendanceAsync(stream,s,op,body)) return;
        if(op is 680 or 681&&body.Length>=4&&BitConverter.ToInt32(body)==426){
            bool valid=CurrentPlayer(s)&&s.Town==39&&s.Area==0&&s.Phase=="Town"&&Activities.Active(426);
            if(valid)await StellaBuff(stream,s,true);
            await SendBladeSongReplyAsync(stream,s,op,valid,eventId:426);return;
        }
        if(op is 680 or 681 && body.Length>=4&&BitConverter.ToInt32(body)==802){await Pass21Request(stream,s,op,body);return;}
        if(op==1832&&body.Length==5&&BitConverter.ToInt32(body,1)==802&&Activities.Active(802)&&CurrentPlayer(s)){
            await SendPass21(stream,s,_store.GetSeason(s.Account));return;
        }
        if(await RouteFifthAsync(stream,s,op,body))return;
        if (await SpecialObjectiveAsync(stream,s,op,body)) return;
        if (IsDuelChannel(s) && await RouteDuelAsync(s, op, body)) return;
        if(await HandleOculusMovieAsync(stream,s,remote,op,body))return;
        if(await HandlePendingMiangAsync(s,remote,op,body))return;
        if(await RouteFourthAsync(stream,s,op,body))return;
        if(await RouteThirdAsync(stream,s,op,body))return;
        if(op==37 && s.MiangLoadCancelled && s.Phase=="Town" && s.DungeonId==0)return;
        if(await RouteMiangPartyAsync(s,remote,op,body))return;
        if(s.Ozma!=null)
        {
            if(op==1900)
            {
                if(body.Length!=13 || !await HandleOzmaPersonalMoveAsync(s,s.Ozma,body))
                    await SendAsync(stream,s,1,op,Packets.Fail(20),"ozma-personal-denied");
                return;
            }
            if(await RouteOzmaPersonalAsync(s,op,body))return;
        }
        if(op==1546 && s.CosmoFiend is {Link.Team:true}){
            await HandleFiendWarWorldReportAsync(s,body);
            return;
        }
        if((op is 16 or 39 or 654) && await RouteRaidLinkAsync(s,op,body))return;
        if(op is 331 or 332){await SkillCommandAsync(stream,s,op,body);return;}
        if(op is 1585 or 1586 or 1587){await HandleAvatarPresetAsync(stream,s,op,body);return;}
        if(await RouteSpecialPartyAsync(stream,s,remote,op,body))return;
        if(op==16 && await RouteStoryEntryAsync(stream,s,remote,body))return;
        if(op is 21 or 707 or 885 && await TryTerraniumAsync(stream,s,op,body))return;
        if(op is 1803 or 1804 or 874 or 1902 or 1903 or 1908 or 1561 or 1857 or 490 or 806 or 1718 or 1810)
        {
            await HandleTransferFeatureAsync(stream,s,op,body);
            return;
        }
		if(op==814 && IsModernRaidChannel(s)){await HandleRaidApplicationAsync(stream,s,body);return;}
        if(op==1634 && IsModernRaidChannel(s)){await HandleRaidMarkerAsync(s,body);return;}
        if(op==825 && IsAnyRaidChannel(s)){await RaidSearchAsync(stream,s,body);return;}
        if(op>=650&&op<=662){await HandleAntonOpAsync(stream,s,op,body);return;}
        if(op is 1793 or 1794 or 1876){await HandleAdventureBattleAsync(stream,s,op,body);return;}
        if (op is 1795 or 1798 or 1799 or 1802 or 1836)
        {
            if (!CurrentPlayer(s) || s.Selected==null || s.Phase!="Town" || IsDuelChannel(s) || EpicReplay(s,op,s.EpicSequence))
                await SendAsync(stream,s,1,op,Packets.Fail(19),"adventure-member-invalid");
            else await AdventureEconomyAsync(stream,s,op,body);
            return;
        }
        // Include short C32 before any NPC, story or reward handler can mutate the character.
        if (op is >=31 and <=34 && (body.Length>=4 || op==32 && body.Length>=2) &&
            QuestCatalog.IsRetired(BitConverter.ToUInt16(body,body.Length>=4?2:0)))
        {
            await SendAsync(stream,s,1,op,Packets.Fail(7),"retired-quest");
            return;
        }
        if (op is 80 or 1721 or 1722 or 1734 or 1738 or 1739 or 1740 or 1854 or 1855 or 1856 or 1923 or 1924)
        {
            var sequence=s.EpicSequence;
            s.EpicSequence=null;
            if (!CurrentPlayer(s) || s.Selected==null || IsDuelChannel(s) || EpicReplay(s,op,sequence) ||
                (op==80 && EpicReplay(s,430,sequence)))
            {
                if(op is 1923 or 1924)await SendPurgatoryError(stream,s,op);
                else await SendAsync(stream,s,1,op,Packets.Fail(19),"gear-denied");
                return;
            }
            RememberEpic(s,op,sequence);
        }
		switch (op)
		{
        case 21: await HandleDaphneBuyAsync(stream,s,body);break;
        case 707: await HandleShopPurchaseCountAsync(stream,s,body);break;
        case 988: await SealCreatureAsync(stream,s,body);break;
        case 272: await HandleBeadEnchantAsync(stream,s,body);break;
        case 404: case 405: await HandleTitleBookOpAsync(stream,s,op,body);break;
        case 1565: await HandleSelectSkinAsync(stream,s,body);break;
        case 1591: await HandleMakeWeaponSkinAsync(stream,s,body);break;
        case 1551: await HandleSendEmoticonAsync(stream,s,body);break;
        case 2038: await HandleEmoticonShortcutAsync(stream,s,body);break;
        case 2139: await HandleUseSprayAsync(stream,s,body);break;
        case 254: await HandleChangeEmotionAsync(stream,s,body);break;
        case 1421: await HandleSkillSwitchAsync(stream,s,body);break;
        case 316 when s.Selected!=null && Packets.RetainGateRoom(s.DungeonId,s.SirocoChainQuest) && s.LoadedStoryRooms.Contains(s.MapId) && body.Length==7 && body[0] is 1 or 2 or 3 && BitConverter.ToUInt32(body,1)==61235 && (s.Phase=="Dungeon" || (s.Phase=="Town" && body[0]==3)):
            await SendAsync(stream,s,1,316,Packets.Ack(),"ghent-at5t-operation316");
            break;
        case 829 when s.Selected!=null && Packets.RetainGateRoom(s.DungeonId,s.SirocoChainQuest) && s.LoadedStoryRooms.Contains(s.MapId) && s.MapId is 92270 or 92271 or 92291 && s.Phase is "Dungeon" or "Town":
            _log.Write($"DIAG ghent-at5t-interact829 char={s.Selected.Id} map={s.MapId} length={body.Length} data={Convert.ToHexString(body)}");
            await SendAsync(stream,s,1,829,Packets.Ack(),"ghent-at5t-interact829");
            break;
        case 1786: await HandleBeastAsync(stream,s,body);break;
        case 1782: case 1783: case 1784: case 1822: case 1823: case 1891: await HandleMiangPacketAsync(stream,s,remote,op,body);break;
        case 817: case 823: case 826: await HandleMedalGemAsync(stream,s,op,body);break;
        case 527: await HandleCrystalSelectionAsync(stream,s,body);break;
        case 201: await HandleAvatarEmblemAsync(stream,s,body);break;
        case 202: await HandleAvatarDisassemblyAsync(stream,s,body);break;
        case 206: await HandleAvatarDrillAsync(stream,s,body);break;
        case 256: await HandleEmblemCompoundAsync(stream,s,body);break;
        case 1788: await HandleEmblemUpgradeAsync(stream,s,body);break;
        case 907: await HandleEquipmentEmblemEmbedAsync(stream,s,body);break;
        case 908: await HandleEquipmentSocketOpenAsync(stream,s,body);break;
        case 880: case 881: case 889: case 890: await HandleEquipmentEmblemAsync(stream,s,op,body);break;
        case 81: case 1538: case 1733: case 1826: await HandleAdjustmentAsync(stream,s,op,body);break;
        case 1898:
            if(body.Length==1) await SyncOzmaMeterAsync(s,"report",body[0]);
            break;
        case 1894: case 1896:await DestinyResultAsync(stream,s,op,body);break;
        case 1895:await DestinyEquipmentAsync(stream,s,body);break;
        case 1920:case 1921:await DestinyAsync(stream,s,op,body);break;
        case 1953:case 1954:case 1955:await DefenseAsync(stream,s,op,body);break;
        case 680 when body.Length>=4 && BitConverter.ToInt32(body) is 374 or 2598:
        case 681 when body.Length>=4 && BitConverter.ToInt32(body)==4170:
        case 613:case 614:case 1710:case 1873:case 1913:case 1949:
            await FestivalPanelActionAsync(stream,s,op,body);break;
        case 680:if (!await TryHandleGrowthBoosterRewardAsync(stream,s,body)) await HandleBladeSongRewardAsync(stream,s,body);break; // 刃影之歌领奖
        case 681:
            if(body.Length>=4 && BitConverter.ToUInt32(body)==4171)await AngelAsync(stream,s,body);
            else if(body.Length>=4 && BitConverter.ToUInt32(body)==4181)await JewelAsync(stream,s,body);
            else if (!await TryHandleGrowthBoosterRequestAsync(stream,s,body)) await HandleBladeSongRequestAsync(stream,s,body);
            break; // 刃影之歌指定角色/偏好/查询
        case 1767:await HandleBattlePassMissionAsync(stream,s,body);break;
        case 1768:await HandleBattlePassRewardAsync(stream,s,body);break;
        case 1772:await HandleBattlePassCommunityAsync(stream,s,body);break;
        case 204:
            await HandlePurifyAsync(stream,s,body);break;
        case 205:
            await HandleAmplifyBookAsync(stream,s,body);break;
        case 80:
            await HandleEquipmentUpgradeAsync(stream,s,body);break;
        case 208:
            await HandleSewingUseAsync(stream,s,body);break;
        case 99:
            await HandleCompoundAvatarAsync(stream,s,body);break;
        case 1113:
            await HandleAbsoluteAvatarCompoundAsync(stream,s,body);break;
        case 1787:
            await HandleUniqueAvatarAsync(stream,s,body);break;
        case 1644: case 1736:
            await StartSpecialDungeonAsync(stream,s,remote,op,body);break;
        case 1816:
            await StartExileAsync(stream,s,remote,body);break;
        case 1852: case 1853: await UseCrowAsync(stream,s,op,body);break;
        case 1851:
            await StartBlackCrowAsync(stream,s,remote,body);break;
        case 1721:await HandleEquipmentCarvingAsync(stream,s,body);break;
        case 1722:await HandleEquipmentInheritanceAsync(stream,s,body);break;
        case 1738: case 1739: case 1740: await HandleAmalgamationAsync(stream,s,op,body);break;
        case 1734:
            await HandleRemodelAsync(stream,s,body);break;
        case 1854:
            await HandleRandomChangeAbilityAsync(stream,s,body);break;
        case 1856: await HandleLightUpgradeAsync(stream,s,body);break;
        case 1855:
            await HandleSetChangeAbilityAsync(stream,s,body);break;
        case 1923:
            await HandleSelectChangeAbilityAsync(stream,s,body);break;
        case 1924:
            await HandleTransferChangeAbilityAsync(stream,s,body);break;
		case 0:
			await SendAsync(stream, s, 1, 0, Packets.Ack(), "ack-check");
			break;
		case 65534:
			if (body.Length == 20)
			{
				byte[] array7 = new byte[32]
				{
					83, 80, 79, 49, 1, 0, 2, 0, 3, 0,
					0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
					0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
					0, 0
				};
				uint sid = (uint)(s.Selected?.Id ?? 0);
				array7[12] = (byte)(sid & 0xFF);
				array7[13] = (byte)((sid >> 8) & 0xFF);
				array7[14] = (byte)((sid >> 16) & 0xFF);
				array7[15] = (byte)((sid >> 24) & 0xFF);
				Array.Copy(new byte[16]
				{
					9, 116, 202, 192, 113, 66, 196, 75, 183, 181,
					18, 208, 133, 132, 169, 97
				}, 0, array7, 16, 16);
				await SendAsync(stream, s, 1, 65534, array7, "spo1-32");
				_log.Write($"DIAG spo1-32 id={sid}");
			}
			else if (body.Length == 28)
			{
				_log.Write("DIAG spo1-28 echo (no reply)");
			}
			else if (body.Length == 30)
			{
				await SendAsync(body: new byte[12]
				{
					83,
					80,
					79,
					49,
					1,
					0,
					8,
					0,
					body[24],
					body[25],
					body[26],
					body[27]
				}, stream: stream, s: s, cls: 1, op: 65534, what: "spo1-12");
				_log.Write($"DIAG spo1-12 counter={body[24] | (body[25] << 8) | (body[26] << 16) | (body[27] << 24)}");
			}
			else
			{
				_log.Write($"op65534 unexpected body={body.Length} (no reply)");
			}
			break;
		case 27:
            await HandleGuideTalismanBoxAsync(stream,s,body);break;
		case 1650:
            await HandleCompoundRuneAsync(stream,s,body);break;
        case 1652: case 1766: case 1818: case 1819: case 1820:
            await RuneWorkshopAsync(stream,s,op,body);break;
		case 1651:
            await HandleEquipRuneAsync(stream,s,body);break;
		case 1817:
            await HandleAutomaticCompoundRuneAsync(stream,s,body);break;
		case 549: case 780: case 1409: case 1411: case 1412:
            await HandleEpicAsync(stream,s,op,body);break;
        case 44:
            await HandleUseStackableAsync(stream,s,body);break;
		case 1542:
		case 1629:
            await HandlePcRoomRewardAsync(stream, s, op);
            break;
		case 2:
			if (body.Length == 31)
			{
				// Some current special channels reconnect via C2 then C4 without C585.
                // Only an active one-use channel handoff authorizes this reconnect.
                if(s.Account==null&&PartyUdp.ParseReport(body)!=null&&body.Length==31&&_handoff!=null){
                    string reconnectMac=Encoding.ASCII.GetString(body,19,12);
                    if(reconnectMac.All(c=>Uri.IsHexDigit(c))&&_handoff.TryTake(reconnectMac,remote,out string reconnectAccount)){
                        s.LauncherAccount=s.Account=reconnectAccount;s.Mac=reconnectMac;s.ChannelReconnect=true;s.Authed=true;
                        TakeAdventureHandoff(s);
                        _store.EnsureAccount(reconnectAccount);s.Roster=CharStore.OrderRoster(_store.ListCharacters(reconnectAccount));
                        _log.Write($"DIAG session-account mid={reconnectAccount} remote={remote} from=channel-handoff-C2");
                    }
                }
                PartyUdp.UdpEndpoint udpEndpoint = PartyUdp.ParseReport(body);
				if ((object)udpEndpoint != null)
				{
					s.UdpEndpoint = udpEndpoint;
					_log.Write($"DIAG udp-report account={s.Account} char={s.Selected?.Id} net={udpEndpoint.NetworkType} addr0={udpEndpoint.Address0} addr1={udpEndpoint.Address1} port={udpEndpoint.PortWord} mtu={udpEndpoint.NativeSize}");
					await RefreshPartyEndpointsAsync(s);
                    if (IsDuelChannel(s)) await RefreshDuelPeersAsync(s);
				}
				else
				{
					_log.Write($"DIAG udp-report-bad body={body.Length} (no endpoint stored)");
				}
				await EnsureBackpackInitAsync(stream, s);
				await SendAsync(stream, s, 1, 2, new byte[1] { 1 }, "ack-op2-31");
			}
			else
			{
				_log.Write($"op2 unexpected body={body.Length} (no reply)");
			}
			break;
		case 20:
            await HandleSortInventoryAsync(stream,s,body);break;
        case 705:
        case 706:
            await HandleBagSortLockAsync(stream,s,op,body);break;
        case 19:
			if (body.Length != 28)
			{
				_log.Write($"op19 unexpected body={body.Length} (no reply)");
			}
			else if (body[0] == 4 || body[11] == 4)
			{
				await HandlePlayerTradeMoveAsync(stream, s, body);
			}
			else
			{
				await HandleMoveItemspaceAsync(stream, s, body);
			}
			break;
		case 23:
			// DIAG fix5-repair: C2S REPAIR_EQUIPMENT (S100). Body 7/8B.
			// (S2C op23 town-transition is the other direction; no clash.)
			await HandleRepairAsync(stream, s, body);
			break;
		case 857:
            await HandlePetSkinUnlockAsync(stream,s,body,false);break;
        case 305:
            await CreateAccountCargoAsync(stream,s,body);break;
        case 306:
            await UpgradeAccountCargoAsync(stream,s,body);break;
        case 307:
            await HandleAccountCargoGoldAsync(stream,s,307,body);break;
        case 308:
            await HandleAccountCargoGoldAsync(stream,s,308,body);break;
        case 467:
            await HandleImageCommunicationAsync(stream, s, body);
            break;
        case 462:
            await AuraTravelAsync(stream,s,body);
            break;
        case 682:
			_log.Write("DIAG op682 client crash reporter signal (no reply)");
			break;
        case 469:
            await SendAsync(stream,s,0,402,new byte[1],"inform-notice402");
            break;
        case 495:
            await HandleSecondNoticeAsync(stream,s,body);
            break;
		case 475:
		{
			await SendAsync(stream, s, 1, 475, new byte[1] { 1 }, "ack-op475");
			int lvl475 = s.Selected?.Level ?? 1;
			ulong totExp475 = 0uL;
			if ((object)s.Selected != null && s.Account != null)
			{
				int level2 = s.Selected.Level;
				ulong expDelta475 = 0uL;
				if (TutorialCatalog.IsTutorial(s.DungeonId) && level2 < 2)
				{
					ulong targetExp475 = CharStore.TotalExpForLevel(2);
					ulong curExp475 = CharStore.GetExp(s.Selected);
					if (targetExp475 > curExp475) expDelta475 = targetExp475 - curExp475;
				}
				(lvl475, totExp475) = _store.AddExp(s.Account, s.Selected.Id, expDelta475);
				var refreshed475 = _store.ListCharacters(s.Account).FirstOrDefault((CharRow c) => c.Id == s.Selected.Id);
				if (refreshed475 != null) ApplyTicketRow(s, refreshed475);
				if (lvl475 != level2)
				{
					_log.Write($"DIAG exp-levelup id={s.Selected.Id} level={level2}->{lvl475} totalExp={totExp475}");
				}
			}
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)lvl475, totExp475, (ushort)AvailableSp(s, lvl475), (ushort)AvailableTp(s)), "op475-exp37");
			byte[] array3 = S100LogBytes.SelectOp21.ToArray();
			array3[7] = (byte)lvl475;
			array3[9] = (byte)lvl475;
			await SendAsync(stream, s, 0, 21, array3, "op475-levelup21");
			// DIAG fix-kill-exp-1337: op1337 REMOVED here too. Same reason as
			// op39: 1337 is adventure progress, not EXP; the 30%-of-total
			// value (16B for Lv.100) was the original "EXP too much" bug.
			// EXP goes only through op37 above.
			_log.Write($"DIAG op475 level={lvl475} totalExp={totExp475} sp={AvailableSp(s, lvl475)}");
			break;
		}
		case 191:
			if (body.Length >= 2)
			{
				ushort noti = (ushort)s.Selected.Id;
				byte[] body2 = new byte[4]
				{
					(byte)(noti & 0xFF),
					(byte)((noti >> 8) & 0xFF),
					body[0],
					body[1]
				};
				await SendAsync(stream, s, 0, 170, body2, "ack-op191-170");
				if (body[0] == 1)
				{
					// Same native 399446A AV guard as finish-op3 (case 37): non-7115 tutorials
					// crash if USER_STATE=1 (op3) is replayed after tutorial bootstrap.
					if (s.DungeonId == 7115 || !TutorialCatalog.IsTutorial(s.DungeonId))
					{
						await SendAsync(stream, s, 0, 3, new byte[4]
						{
							1,
							(byte)(noti & 0xFF),
							(byte)((noti >> 8) & 0xFF),
							1
						}, "ack-op191-op3");
					}
					else
					{
						await CompleteNativeTutorialRoomAsync(stream, s);
					}
				}
				_log.Write($"DIAG op191 body={body[0]:X2}{body[1]:X2} id={s.Selected.Id}");
			}
			else
			{
				_log.Write($"op191 unexpected body={body.Length} (no reply)");
			}
			break;
		case 1:
		{
			LoginRequest loginRequest;
			try
			{
				loginRequest = LoginRequest.Parse(body);
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException) ? true : false)
			{
				_log.Write($"auth login-parse-fail {ex2.Message} body={body.Length}");
				await SendAsync(stream, s, 1, 1, Packets.Fail(1), "fail-login-parse");
				break;
			}
			_log.Write($"auth mid={loginRequest.MidText} sig={loginRequest.GameSignature} ver={loginRequest.VersionFront}/{loginRequest.VersionBack}/{loginRequest.PackedVersion} group={loginRequest.ServerGroup}");
			if (_pending != null && s.Authed && s.Account != "local" && !string.Equals(s.Account, loginRequest.MidText, StringComparison.Ordinal))
			{
				_log.Write($"DIAG rejected account switch bound={s.Account} requested={loginRequest.MidText} remote={remote}");
				throw new InvalidDataException("Game login account differs from authenticated account");
			}
			if ((object)s.Selected != null && !string.Equals(s.Selected.AccountId, loginRequest.MidText, StringComparison.Ordinal))
			{
				throw new InvalidDataException("Cannot change inventory owner after character selection");
			}
			s.Account = loginRequest.MidText;
			_store.EnsureAccount(s.Account);
			s.Authed = true;
			await SendAsync(stream, s, 1, 1, Packets.LoginBody(s.RelayLoginId, _cfg.PublicAddress, _cfg.RelayPort, LoginChannelType(s)), "login54-mid");
			break;
		}
        case 1422:
        case 1449:
            await HandlePastQuestsAsync(stream, s, op, body);
            break;
        case 11:
            await HandlePartyReplyAsync(stream, s, body);
            break;
        case 10:
            await HandlePlayerMenuAsync(stream, s, body);
            break;
        case 24:
            await HandleTradeStateAsync(stream, s, body);
            break;
		case 8:
            if (!s.Authed && s.IsLoopback && s.Account == null && s.Selected == null &&
                _pending != null && stream is NetworkStream connection && body.Length == 3)
            {
                var gameProcess = LocalLaunch.Peer(connection.Socket);
                if (_pending.TryTakeLaunch(gameProcess, out var verifiedAccount, out var verifiedMac))
                {
                    s.LauncherAccount = s.Account = verifiedAccount;
                    s.Mac = verifiedMac;
                    s.Authed = true;
                    _store.EnsureAccount(verifiedAccount);
                    _log.Write($"DIAG session-account from=verified-local-launch pid={gameProcess.Id}");
                }
                else _log.Write($"DIAG local-launch-unmatched pid={gameProcess?.Id} parent={gameProcess?.Parent}");
            }
            // A shared source IP alone cannot identify the player.
            if (!s.Authed)
			{
				await SendAsync(stream, s, 1, 8, Packets.Fail(1), "fail-userinfo-unauth");
			}
			else if (s.Selected != null || (body.Length == 3 && body[2] == 3))
			{
				await HandlePlayerInspectionAsync(stream, s, body);
			}
			else
			{
				await SendRosterAsync(stream, s);
				if (s.Selected == null && s.LastRosterQuestChar != null && s.LastRosterQuestChar.AccountId == s.Account)
					await SendRosterQuestSnapshotAsync(stream, s, s.LastRosterQuestChar, s.LastRosterAcceptedQuests, s.LastRosterTown, s.LastRosterArea);
			}
			break;
		case 3:
		{
			// EXIT: body[0] is the reason (S100: body fixed length 1).
			// reason==1 means channel switch: retire the session and issue a
			// one-time handoff ticket so the new connection can authenticate
			// by MAC (the pending login was already consumed at first login).
			// reason==0 (or empty body) means a normal exit: no ticket.
			int reason = body.Length >= 1 ? body[0] : 0;
			if (reason == 1 && s.Authed && s.Account != null && s.Mac != null && _handoff != null)
			{
                RememberAdventureHandoff(s);
				UnregisterOnline(s);
				await SyncTownPresenceAsync(s, 0, Array.Empty<byte>(), disconnected: true);
				s.Phase = "CharacterList";
				s.Selected = null;
				_handoff.Grant(s.Account, s.Mac, remote);
				_log.Write($"DIAG channel-handoff account={s.Account} mac={s.Mac} ttl=30s one-use");
			}
			await SendAsync(stream, s, 1, 3, new byte[5] { 1, 0, 0, 0, 0 }, "ack-exit");
			_log.Write("exit account=" + s.Account + " reason=0" + reason);
			throw new IOException("client exit (op3)");
		}
		case 5:
		{
			if (!s.Authed)
			{
				break;
			}
			if (body.Length < 9)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-short");
				break;
			}
			int job = body[0];
            if(job > 15) { await SendAsync(stream,s,1,5,Packets.Fail(20),"fail-create-job"); break; }
            var occupied = _store.ListCharacters(s.Account).Select(c=>c.Slot).ToHashSet();
            int slot511 = Enumerable.Range(0, Math.Clamp(_cfg.MaxCharacters, 0, 32)).FirstOrDefault(i=>!occupied.Contains(i), -1);
            if(slot511 < 0) { await SendAsync(stream,s,1,5,Packets.Fail(20),"fail-create-full"); break; }
			int off10 = 1;
			int num43 = (int)Wire.ReadU32(body, ref off10);
			if (num43 < 0 || num43 > body.Length - off10 - 4)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-namelen");
				break;
			}
			string name2 = Encoding.GetEncoding(54936).GetString(body, off10, num43);
			off10 += num43;
			// The first byte is job. The U32 after name belongs to the creation options, not job.
			byte grow;
            try { grow=CharStore.ReadCreationBranch(body.AsSpan(off10)); }
            catch(InvalidDataException){
                _log.Write($"DIAG character-create-options job={job} options={Convert.ToHexString(body.AsSpan(off10))}");
                await SendAsync(stream,s,1,5,Packets.Fail(20),"create-options-unsupported");break;
            }
            _log.Write($"DIAG character-create-decoded job={job} grow={grow} slot={slot511} payload={Convert.ToHexString(body)}");
            CharRow charRow2 = _store.CreateCharacter(s.Account, name2, job, slot511,grow);
			if ((object)charRow2 == null)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create");
				break;
			}
			// The post-create roster must already contain the confirmed name in N1363.
            CommitConfirmedAdventureName(s,"creation");
            // Creating a normal character never consumes the account registration.
            s.NewBladeCandidateId = BladeSongOpen() && IsBladeSongChar(charRow2) ? charRow2.Id : 0;
            List<byte> list11 = new List<byte> { 1 };
			Wire.PutU16(list11, (ushort)charRow2.Id);
			byte[] bytes = Encoding.GetEncoding(54936).GetBytes(charRow2.Name);
			Wire.PutU32(list11, (uint)bytes.Length);
			list11.AddRange(bytes);
			await SendAsync(stream, s, 1, 5, list11.ToArray(), "ack-create");
			await SendRosterAsync(stream, s);
			break;
		}
		case 6:
			if (s.Authed)
			{
				int off2 = 0;
				Wire.ReadU16(body, ref off2);
				int num24 = (int)((body.Length >= off2 + 4) ? Wire.ReadU32(body, ref off2) : 0);
				string name = ((num24 > 0 && off2 + num24 <= body.Length) ? Encoding.GetEncoding(54936).GetString(body, off2, num24) : "");
				// DIAG blade-song-delete: 活动期间活动角色禁删（CharStore 另有兜底）。
				CharRow deleteTarget = string.IsNullOrEmpty(name) ? null : _store.ListCharacters(s.Account).FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
				bool bladeDeleteBlocked = deleteTarget != null && (BladeSongRestrictions.IsRestricted(deleteTarget, BladeSongEventEnded())
                    || (BladeSongOpen() && _store.GetBladeSong(s.Account).CharId == deleteTarget.Id));
				bladeDeleteBlocked |= deleteTarget!=null&&Activities.Active(802)&&_store.GetSeason(s.Account).BladePass.Matches(deleteTarget);
        bool growthDeleteBlocked = deleteTarget != null && GrowthBoosterOpen()
					&& _store.GetGrowthBooster(s.Account).CharId == deleteTarget.Id;
				if (bladeDeleteBlocked || growthDeleteBlocked) _log.Write($"DIAG blade-song-delete-blocked op6 char={deleteTarget.Id} name={name} level={deleteTarget.Level} growth={growthDeleteBlocked}");
				int? deletedId = (string.IsNullOrEmpty(name) || bladeDeleteBlocked || growthDeleteBlocked ? ((int?)null) : _store.DeleteCharacterByName(s.Account, name));
				if (!deletedId.HasValue)
				{
					await SendAsync(stream, s, 1, 6, Packets.Fail(20), "fail-delete");
				}
				else
				{
					List<byte> list3 = new List<byte> { 1 };
					Wire.PutU16(list3, (ushort)deletedId.Value);
					await SendAsync(stream, s, 1, 6, list3.ToArray(), "ack-delete");
					_log.Write($"DIAG delete-char name={name} id={deletedId.Value} account={s.Account}");
				}
				await SendRosterAsync(stream, s);
			}
			break;
		case 4:
		{
			if (!s.Authed || body.Length < 2)
			{
				break;
			}
			int off8 = 0;
			ushort num32 = Wire.ReadU16(body, ref off8);
			if (num32 >= s.Roster.Count || IsNeoChannel(s) && (!Activities.Active(Festival.Other) || !_store.HasNeo(s.Roster[num32])) || ExpeditionChannel(s) && !AeternaStory.Open(s.Roster[num32],0))
			{
				await SendAsync(stream, s, 1, 4, Packets.Fail(20), "fail-select");
				break;
			}
			s.KnownTownActors.Clear();
            s.EntryQuestSyncPending = false;
            s.AuctionSearchRequest = null;
			s.AdventureBattle = null;
            s.PetRenameTarget=null;
            s.LoadedEliteParty=null;
                LeaveExpedition(s);ClearThird(s);s.ExpeditionView=null;s.WeeklyView=null;s.PaidSkillCubes=null;s.LastSkillCast=null;s.PotionReadyAt.Clear();
            s.EliteOwner=0;
            _terraniumWindows.Remove(s);
            s.Selected = s.Roster[num32];
            s.PrivilegeView=null;
            if(s.Selected.StateJson.Contains("PrivilegeLease") &&
                _store.ExpirePrivilege(s.Selected,DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is {} clearedRental)
                s.Selected=s.Roster[num32]=clearedRental;
            s.Season=null;
            s.DefenseStart=default;
            s.DefenseStage=0;
            s.DefenseAction=false;
            s.TicketProjectionCharacter = 0;
            // DIAG blade-song-channel: 选角先做满100/活动结束转换；仍限制中的活动角色
            // 不能进特殊频道（etc [system constraints] [move special channel]）。
            // 普通频道放行，专属城镇落点由核心线处理。
            {
                var (convertedRow, convertedChanged, _) = _store.BladeSongConvertIfNeeded(s.Selected, BladeSongEventEnded());
                if (convertedChanged && convertedRow != null) { s.Selected = convertedRow; s.Roster[num32] = convertedRow; }
                bool specialChannel = SpecialPartyKind(s) != 0 || IsAntonChannel(s)
                    || IsSpecialChannel(s,104) || IsSpecialChannel(s,106)
                    || IsSpecialChannel(s,109) || IsSpecialChannel(s,110) || IsSpecialChannel(s,113)
                    || IsSpecialChannel(s,114) || IsSpecialChannel(s,115);
                if (specialChannel && BladeSongRestricted(s))
                {
                    _log.Write($"DIAG blade-song-channel-rejected char={s.Selected.Id} level={s.Selected.Level} port={s.GamePort}");
                    s.Selected = null;
                    await SendAsync(stream, s, 1, 4, Packets.Fail(20), "blade-song-special-channel-rejected");
                    break;
                }
            }
			UnregisterOnline(s);
            await RegisterOnlineAsync(s);
            ResumeAdventureBattle(s);
            CommitConfirmedAdventureName(s,"selection");
			if ((object)s.Selected != null && s.Account != null)
			{
                await RecoverCompassAsync(s,Guid.Empty);
				var (charRow, flag2) = _store.EnsureStarterEquipment(s.Account, s.Selected.Id);
				if ((object)charRow != null)
				{
					s.ReturnedFromEvildom=false;
					s.Selected = charRow;
				}
				if (flag2)
				{
					_log.Write($"DIAG equip-grant id={s.Selected.Id} job={s.Selected.Job} weapon={CharStore.StarterWeaponForJob(s.Selected.Job)} slots=11-16");
				}
				int expectedLv = CharStore.LevelForTotalExp(CharStore.GetExp(s.Selected));
				if (expectedLv > s.Selected.Level)
				{
					_store.AddExp(s.Account, s.Selected.Id, 0uL);
					var leveledRow = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == s.Selected.Id);
					if (leveledRow != null) { s.Selected = leveledRow; s.Roster[num32] = leveledRow; }
					_log.Write($"DIAG login-level-reconcile id={s.Selected.Id} level={s.Selected.Level} exp={CharStore.GetExp(s.Selected)}");
				}
				int nextEpicMin = QuestCatalog.NextBlockedEpicMinLevel(s.Selected);
				if (nextEpicMin > s.Selected.Level)
				{
					ulong needExp = CharStore.TotalExpForLevel(nextEpicMin);
					ulong curExp = CharStore.GetExp(s.Selected);
					if (needExp > curExp)
					{
						_store.AddExp(s.Account, s.Selected.Id, needExp - curExp);
						var toppedRow = _store.ListCharacters(s.Account).FirstOrDefault(c => c.Id == s.Selected.Id);
						if (toppedRow != null) { s.Selected = toppedRow; s.Roster[num32] = toppedRow; }
						_log.Write($"DIAG login-epic-topup id={s.Selected.Id} level={s.Selected.Level} exp={CharStore.GetExp(s.Selected)}");
					}
				}
			}
            ApplyTicketRow(s,_store.RepairMissingGuideReward(s.Selected));
            ApplyTicketRow(s,_store.RepairOldMapSlot(s.Selected));
            ApplyTicketRow(s,_store.RepairDestructionFragments(s.Selected));
			s.AcceptedQuests = CharStore.GetAcceptedQuests(s.Selected);
            var retained=QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests).ToList();
            ReconcileBladeIntro(s,retained);
            if(!retained.SequenceEqual(s.AcceptedQuests)) {
                var cleaned=_store.SetAcceptedQuests(s.Account,s.Selected.Id,retained);
                if(cleaned==null)throw new IOException("Quest reconciliation failed");
                s.Selected=cleaned;s.AcceptedQuests=retained;s.Roster[num32]=cleaned;
                _log.Write($"DIAG login-quest-reconcile char={cleaned.Id} active={string.Join(",",retained)}");
            }
            _log.Write($"DIAG select-quests id={s.Selected.Id} accepted=[{string.Join(",", s.AcceptedQuests)}]");
			if (s.Selected != null && s.Selected.Level >= 100)
			{
				var effAccepted = QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests);
				_log.Write($"DIAG lv100-quest-override id={s.Selected.Id} level={s.Selected.Level} mainStoryQuests={QuestCatalog.MainStoryQuestIds.Length} effectiveAccepted=[{string.Join(",", effAccepted)}]");
			}
			byte[] array5 = S100LogBytes.SelectAck246.ToArray();
			ushort noti = (ushort)(s.Selected?.Id ?? 0);
			array5[9] = (byte)(noti & 0xFF);
			array5[10] = (byte)(noti >> 8);
			if ((object)s.Selected != null)
			{
				int fatigue = CharStore.GetFatigue(s.Selected);
				int fatigueLimit = CharStore.GetFatigueLimit(s.Selected);
				int num33 = fatigueLimit - fatigue;
				array5[11] = (byte)(num33 & 0xFF);
				array5[12] = (byte)(num33 >> 8);
				array5[13] = (byte)(fatigueLimit & 0xFF);
				array5[14] = (byte)(fatigueLimit >> 8);
			}
			long num34 = (((object)s.Selected == null) ? 0 : CharStore.GetCreated(s.Selected));
			if (num34 > 0)
			{
				uint num35 = (uint)num34;
				array5[5] = (byte)(num35 & 0xFF);
				array5[6] = (byte)((num35 >> 8) & 0xFF);
				array5[7] = (byte)((num35 >> 16) & 0xFF);
				array5[8] = (byte)((num35 >> 24) & 0xFF);
			}
            array5 = BuildNativeEntryState(array5, s.Selected, IsDuelChannel(s));
            if(IsDuelChannel(s))BitConverter.GetBytes(10u).CopyTo(array5,215);
            else if(IsOculusChannel(s))BitConverter.GetBytes(81u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,111))BitConverter.GetBytes(67u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,105))BitConverter.GetBytes(93u).CopyTo(array5,215);
            else if(IsNeoChannel(s))BitConverter.GetBytes(138u).CopyTo(array5,215);
            else if(ExpeditionChannel(s))BitConverter.GetBytes(47u).CopyTo(array5,215);
                else if(IsSpecialChannel(s,107))BitConverter.GetBytes(85u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,110))BitConverter.GetBytes(40u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,115))BitConverter.GetBytes(57u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,114))BitConverter.GetBytes(59u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,113))BitConverter.GetBytes(83u).CopyTo(array5,215);
            else if(IsSpecialChannel(s,109))BitConverter.GetBytes(98u).CopyTo(array5,215);

			_log.Write($"DIAG select-ack246 id={noti} created={num34} char={s.Selected?.Id} name={s.Selected?.Name}");
			await SendAsync(stream, s, 1, 4, array5, "ack-select246");
            // The selection snapshot (and any empty N561 restore) must use
            // the destination of this login, not the previous character's map.
            if (s.Selected != null && !IsDuelChannel(s)) SetChannelEntryTown(s);
			await SelectBurstAsync(stream, s);
            if (s.Selected != null && IsDuelChannel(s))
            {
                await EnterDuelLobbyAsync(s);
                break;
            }
            if (s.Selected != null)
            {
                s.ChannelEntryAreaPending = s.ChannelReconnect;
                s.TownPeerPositionDeadline = s.ChannelReconnect ? Environment.TickCount64 + 2000 : 0;
                s.ChannelReconnect = false;
                s.Phase = "Town";
                s.BackpackInitSent = false;
                s.TownAvatarRefreshPending = false;
                // 重新选角是一次新的角色装载：Buff强化全量恢复要重新推一次，
                // 否则同一连接里换角色后再也收不到 N1361。
                s.SkillSwitchPushed = false;
                await TownBurstAsync(stream, s);
                await SendAsync(stream, s, 0, 1, ChannelOp1For(s), "channel-reconnect-ready");
                // 重新选角会清空客户端好友界面，而客户端只会在首次打开时发 C1676；进城镇后主动推送完整好友快照。
                await SendAccountFriendSnapshotAsync(stream, s, true);
                // Reapply the saved quest snapshot after the client processes entry initialization.
                s.EntryQuestSyncPending = true;
                break;
            }

			break;
		}
		case 7:
            var previousRosterChar = s.Selected;
            var previousRosterAccepted = s.AcceptedQuests.ToArray();
            ParkAdventureBattle(s);
            uint previousRosterTown = s.Town;
            uint previousRosterArea = s.Area;
            s.AuctionSearchRequest = null;
            s.EntryQuestSyncPending = false;
            s.KnownTownActors.Clear();
            s.TownPeerPositionDeadline = 0;
            s.ChannelEntryAreaPending = false;
            await CancelPlayerTradeForSessionAsync(s);
            await ClearPartyOnDisconnectAsync(s);
            s.TownAvatarRefreshPending = false;
            s.Season=null;s.GrowthClearRewards=null;s.DefenseStart=default;s.BackpackInitSent=false;s.DungeonId=0;s.MapId=0;s.Room=0;s.Kills=0;s.Op43Count=0;s.Op31Sent=false;s.PickedDrops.Clear();s.RoomKills.Clear();s.KilledByMap.Clear();s.KillSummary.Reset();
            if(s.SpecialRunKind==6&&s.Oculus!=null)foreach(var group in s.Oculus.Killed.GroupBy(k=>k.Map))s.KilledByMap[group.Key]=group.Select(k=>k.Actor).ToHashSet();s.SettlementStarted=false;
			s.Selected = null;
			s.Phase = "CharacterList";
			UnregisterOnline(s);
			await SendAsync(stream, s, 1, 7, Packets.Ack(), "ack-return");
			await SendRosterAsync(stream, s);
			if (previousRosterChar != null && previousRosterChar.AccountId == s.Account)
			{
				s.LastRosterQuestChar = previousRosterChar;
				s.LastRosterAcceptedQuests = previousRosterAccepted;
				s.LastRosterTown = previousRosterTown;
				s.LastRosterArea = previousRosterArea;
				await SendRosterQuestSnapshotAsync(stream, s, previousRosterChar, previousRosterAccepted, previousRosterTown, previousRosterArea);
			}
			break;
		case 63:
		{
			await SendAsync(stream, s, 1, 63, new byte[1] { 1 }, "ack-63");
			int num26 = (((object)s.Selected != null) ? _store.GetCera(s.Selected) : 0);
			_log.Write($"DIAG cera53 id={s.Selected?.Id} cera={num26}");
			await SendAsync(stream, s, 0, 53, Wallet53(s,num26), "noti-53");
            await SendMileageAsync(stream,s);
            await CompleteEntryQuestSyncAsync(stream, s);
			break;
		}
		case 64:
			await HandleCashShopCartAsync(stream, s, body);
			break;
        case 160:
        case 510:
            await OpenGiftAsync(stream, s, body, op);
            break;
		case 120:
			if(!CurrentPlayer(s)||body.Length!=0)break;
            await SendAsync(stream,s,1,120,ContactBook.NamesPacket(_store.Contacts(s.Selected).Blocked,true),"ack-blacklist120");
            // 城镇同步后重发角色选项：客户端在场景加载阶段会重置三觉绑定等选项，原生协议在 C120 后下发 N376。
            await SendAsync(stream,s,0,376,CharStore.CharacterOptions376(s.Selected),"town-376");
            await BeginTutorialIfPendingAsync(stream,s);
            await RestoreGuildInTownAsync(stream,s);
			break;
		case 1880:
            await ChangeBranchAsync(stream,s,body);break;
        case 483:
            await HandleSkillResetAsync(stream,s,body);
            break;
        case 485:
		{
			int sp = AvailableSp(s, s.Selected?.Level ?? 1);
			await SendAsync(stream, s, 0, 19, SkillInfoFor(s, s.Phase == "Town", sp, AvailableTp(s)), "skill19-on-485");
			break;
		}
		case 28:
			await HandleChangeSkillSlotAsync(stream, s, body);
			break;
		case 260:
			await HandleChangeSkillTreeAsync(stream, s, body);
			break;
		case 400:
			await HandleUpgradeCargoAsync(stream, s, body);
			break;
		case 422:
			await HandleUpgradeInventoryAsync(stream, s, body);
			break;
		case 1111:
			await HandleUpgradeAvatarAsync(stream, s, body);
			break;
        case 29:
            await HandleSkillTrainingAsync(stream,s,body);
            break;
		case 31:
		{
			// DIAG fix-exit-avatar2: client is fully in town now (it sends op31
			// as part of town entry). Re-send UserInfo so the fashion cleared
			// on dungeon entry comes back. Fires once per dungeon exit.
			if (s.NeedTownAvatarResend)
			{
				s.NeedTownAvatarResend = false;
				await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "town-avatar2-resend31");
            await RefreshTownSkillsAsync(stream,s);
				_log.Write($"DIAG fix-exit-avatar2 id={s.Selected?.Id} resent op2 on op31 in town");
			}
            if(body.Length<4 || s.Selected==null || s.Account!=s.Selected.AccountId)
            {await SendAsync(stream,s,1,31,Packets.Fail(20),"quest-invalid31");break;}
			int off13 = 2;
			ushort noti = Wire.ReadU16(body, ref off13);
            // DIAG blade-song-quests: 专属任务只有活动角色可接；限制中只能接 acceptable list；
            // 12486-12497 无原文不可接。
            if ((noti is 8895 or 8896 && !GrowthBoosterOpen()) ||
                (noti is >=8884 and <=8886 && !Activities.Active(4171)) ||
                (noti is >=12211 and <=12217 && !Activities.Active(2552)) ||
                (BladeSongRestrictions.IsBladeQuest(noti) && (!BladeSongOpen() || s.Selected?.Id!=_store.GetBladeSong(s.Account).CharId)))
            {await SendAsync(stream,s,1,31,Packets.Fail(20),"season-quest-closed31");break;}
            if (s.Selected != null && !BladeSongRestrictions.CanAcceptQuest(s.Selected,noti,BladeSongEventEnded()))
            {
                _log.Write($"DIAG blade-song-quest-rejected char={s.Selected.Id} quest={noti} blade={BladeSongRestrictions.IsBladeSongChar(s.Selected)} restricted={BladeSongRestricted(s)}");
                await SendAsync(stream,s,1,31,Packets.Fail(20),"blade-song-quest31-rejected");
                break;
            }
            if (s.Selected == null || (!PastQuests.CanAcceptKnownQuest(s.Selected,noti)||!QuestCatalog.CharacterEligible(s.Selected,noti)))
            {
                await SendAsync(stream,s,1,31,Packets.Fail(20),"quest-accept31-ineligible");
                break;
            }
			if (s.Selected != null && CharStore.GetCompletedQuests(s.Selected).Contains(noti))
			{
				// DIAG fix-op31-completed: 已完成的任务不再回成功 ACK（否则客户端以为接取成功、引导反复恢复）。
				// 只从已接里去掉并持久化，然后回 Fail 让客户端自动取消该引导；手册刷新（345/561/342/21）照常发。
				s.AcceptedQuests.Remove(noti);
				PersistAcceptedQuests(s);
				_log.Write($"DIAG fix-op31-completed id={s.Selected?.Id} quest={noti} already-completed -> Fail, guide auto-cancel");
				await SendAsync(stream, s, 1, 31, Packets.Fail(20), "quest-accept31-completed");
				await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
				await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "quest-snapshot342", compressed: true);
				await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "quest-active561");
				await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.GuidanceOffers(s.Selected)), "quest-list21");
				break;
			}
			bool alreadyAccepted31 = s.AcceptedQuests.Contains(noti);
            if(FactionQuests.Handles(noti)) {
                var choice=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"?_store.PrepareFactionChoice(s.Selected,noti):null;
                if(choice==null){await SendAsync(stream,s,1,31,Packets.Fail(7),"faction-choice-rejected31");break;}
                ApplyTicketRow(s,choice);
            }
            if (!QuestCatalog.CanRequestStory(s.Selected,noti))
            {
                _log.Write($"DIAG story-prerequisite-rejected id={s.Selected.Id} quest={noti}");
                await SendAsync(stream,s,1,31,Packets.Fail(20),"story-prerequisite31");
                await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.GuidanceOffers(s.Selected)),"story-refresh21");
                break;
            }
            if(noti==5654 && !alreadyAccepted31)
            {
                var chalice=_store.AcceptChalice(s.Selected);
                if(chalice.Row==null){await SendAsync(stream,s,1,31,Packets.Fail(7),"chalice-full31");break;}
                ApplyTicketRow(s,chalice.Row);
                if(chalice.Slot>=0) await SendAsync(stream,s,0,14,Packets.UpdateItem14(chalice.Slot,4365,1),"chalice14");
            }
            if (!alreadyAccepted31 && !s.AcceptedQuests.Contains(noti))
            {
                s.AcceptedQuests.Add(noti);
                if(SpecialObjectives.Practice(noti)){s.PracticeAuto=0;s.PracticeRound=null;}
            }
			PersistAcceptedQuests(s);
			if(noti==3509)await SyncFragmentChangesAsync(stream,s,_store.RepairDestructionFragments(s.Selected));
            await SendAsync(stream, s, 1, 31, Packets.AcceptQuestAck(noti, s.Selected), "ack-accept31");
			// A repeated accept may be a stale NPC prompt. Replay current state without granting anything.
			await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
			_log.Write($"DIAG accept-quest561 id={s.Selected?.Id} quest={noti} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "quest-snapshot342", compressed: true);
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "quest-active561");
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.GuidanceOffers(s.Selected)), "quest-list21");
			break;
		}
		case 32:
		{
			if ((object)s.Selected == null || s.Account == null)
			{
				await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-noselect");
				break;
			}
			int num37;
			if (body.Length >= 4)
			{
				num37 = body[2] | (body[3] << 8);
			}
			else
			{
				if (body.Length < 2)
				{
					await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-short");
					break;
				}
				num37 = body[0] | (body[1] << 8);
			}
			if (num37 <= 0 || num37 >= 30000)
			{
				await SendAsync(stream, s, 1, 32, Packets.Fail(20), "fail-giveup32-range");
				break;
			}
            if(s.Selected==null || ClassQuestRules.CannotAbandon((uint)num37) || !s.AcceptedQuests.Contains((uint)num37) || s.Selected.AccountId!=s.Account)
            {await SendAsync(stream,s,1,32,Packets.Fail(7),"quest-locked-or-inactive32");break;}
            if(num37==8736 && s.AcceptedQuests.Contains(8736u)){await SendAsync(stream,s,1,32,Packets.Fail(7),"trial-no-abandon");break;}
            if(num37==CharStore.EnlightenmentQuest||AwakeningDialogue.Handles((uint)num37)){await SendAsync(stream,s,1,32,Packets.Fail(7),"scroll-cant-giveup32");break;}
			if(NpcQuests.Handles((uint)num37)){var reset=_store.ResetQuestNpc(s.Selected,(uint)num37);if(reset==null){await SendAsync(stream,s,1,32,Packets.Fail(7),"npc-reset-failed");break;}ApplyTicketRow(s,reset);}
            // Giving up the dialogue does not change the faction already chosen.
            bool value5 = s.AcceptedQuests.Remove((uint)num37);
			if(CharStore.WisdomQuest((uint)num37))s.Selected=_store.SetWisdomReady(s.Selected,(uint)num37,false)??s.Selected;
			if(EpicQuests.IsHunt((uint)num37))s.Selected=_store.ResetEpicHunt(s.Selected,(uint)num37)??s.Selected;
			if (num37 == SirocoStory.Quest) s.Selected=_store.SetSirocoStoryReady(s.Selected,false)??s.Selected;
			if (num37 == 5154) s.Selected = _store.MarkGhostHunt(s.Account,s.Selected.Id,false) ?? s.Selected;
			PersistAcceptedQuests(s);
			_log.Write($"DIAG giveup-quest32 id={s.Selected.Id} quest={num37} wasActive={value5} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 1, 32, Packets.GiveupQuestAck((uint)num37), "ack-giveup32");
			await SendAsync(stream, s, 0, 345, new byte[20], "giveup-quest-zero345");
			await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "giveup-quest-snapshot342", compressed: true);
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "giveup-quest-active561");
            // Restore the offer for any abandoned quest still eligible.
                await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.GuidanceOffers(s.Selected)),"giveup-available21");
			break;
		}
		case 33:
		{
			if (body.Length is not (6 or 7) || body[0] != 33 || body[1] != 0) break;
			ushort quest = BitConverter.ToUInt16(body,2);
            if (s.Selected != null && s.Account == s.Selected.AccountId && CharStore.GetCompletedQuests(s.Selected).Contains(quest))
            {
                await SendAsync(stream,s,1,33,Packets.Fail(7),"quest-retired33");
                await RefreshStaleGuideAsync(stream,s,quest);
                break;
            }
            if(!FactionQuests.Visible(s.Selected,quest)){await SendAsync(stream,s,1,33,Packets.Fail(7),"faction-conflict33");break;}
            s.InteractionTraceCounts.TryGetValue(33,out int questTrace);if(questTrace<12){s.InteractionTraceCounts[33]=questTrace+1;_log.Write($"DIAG quest-trigger quest={quest} port={s.GamePort} xy={s.X},{s.Y} body={Convert.ToHexString(body)}");}
                        if(quest==12217 && (s.Town!=77 || s.Area!=0 || s.X<0 || s.Y<0 || s.X>2000 || s.Y>2000))
            { await SendAsync(stream,s,1,33,Packets.Fail(7),"dark-range-rejected33");break; }
            if(QuestSeries.Catalog.GetValueOrDefault(quest)?.Mode=="range" && !QuestSeries.InRange(quest,s))
            {await SendAsync(stream,s,1,33,Packets.Fail(7),"series-range-rejected");break;}
            if(quest==12122 || quest is 12451 or 12217 || QuestSeries.Trigger(quest) || EpicQuests.IsSimpleTrigger(quest)){
              var ready=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.AcceptedQuests.Contains(quest)?_store.SetWisdomReady(s.Selected,quest,true):null;
              if(ready==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"epic-simple-rejected33");break;}
              ApplyTicketRow(s,ready);var ack=new List<byte>{1};Wire.PutU16(ack,quest);Wire.PutU32(ack,0);await SendAsync(stream,s,1,33,ack.ToArray(),"epic-simple33");await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,ready),"epic-simple561");
              var layer=StoryEndLayer(s);
              if(layer.End!=0 && s.SirocoChainQuest==quest &&
                 (s.MapId==layer.Boss || s.MapId==layer.End) &&
                 s.Phase is "Dungeon" or "DungeonSelect" && s.LoadedStoryRooms.Contains(layer.Boss)){
                  s.LayerSceneConfirmed=true;
                  await TryClearStorySceneAsync(stream,s,quest);
              }
              if(quest is 3272 or 3599)await TryClearStorySceneAsync(stream,s,quest);
              break;
            }
                        if(quest==12196){
              var ready=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&s.Town==76&&s.Area==0&&s.AcceptedQuests.Contains(quest)&&body[^1]==0?_store.SetWisdomReady(s.Selected,quest,true):null;
              if(ready==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"bilar-ui-rejected33");break;}
              ApplyTicketRow(s,ready);var ack=new List<byte>{1};Wire.PutU16(ack,quest);Wire.PutU32(ack,0);await SendAsync(stream,s,1,33,ack.ToArray(),"bilar-ui33");await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,ready),"bilar-ui561");break;
            }
            if(quest is 12302 or 12312 or 12314||SirocoQuestChain.ExileRange(quest)!=null||EpicQuests.IsNpcRange(quest)){await HandleSirocoRangeAsync(stream,s,quest,body);break;}
            if(quest==12177){await HandleWisdomRangeAsync(stream,s,body);break;}
            if(quest==CharStore.EnlightenmentQuest){await HandleEnlightenmentNpcAsync(stream,s,body);break;}
            if(AwakeningDialogue.Handles(quest)){await HandleRoyDialogueAsync(stream,s,quest,body);break;}
            if(NpcQuests.Handles(quest)){await HandleQuestNpcAsync(stream,s,quest,body);break;}
			if (s.Selected == null || !s.AcceptedQuests.Contains(quest) || !(TitleAchievements.Handles(quest) || CharStore.WisdomReady(s.Selected,quest) || quest == 5154 && CharStore.GhostHuntReady(s.Selected) || quest==SirocoStory.Quest&&CharStore.SirocoStoryReady(s.Selected) || QuestCollectionDrops.Handles(quest) || EpicQuests.IsHunt(quest) || (EpicQuests.IsQuestClear(quest) && EpicQuests.QuestClearReady(s.Selected,quest))))
			{ await SendAsync(stream,s,1,33,Packets.Fail(7),"quest-trigger33-unproven"); break; }
			uint rem33 = TitleAchievements.Handles(quest) ? TitleAchievements.Remaining(s.Selected,quest) : QuestCollectionDrops.Handles(quest) ? QuestCollectionDrops.Remaining(s.Selected,quest) : EpicQuests.IsHunt(quest) ? EpicQuests.HuntProgressBits(s.Selected,quest) : 0u;
			var response=new List<byte>{1};Wire.PutU16(response,quest);Wire.PutU32(response,rem33);
			await SendAsync(stream,s,1,33,response.ToArray(),"hunt-quest-trigger33");
			break;
		}
		case 34:
		{
            if(body.Length<4 || s.Selected==null || s.Account!=s.Selected.AccountId)
            {await SendAsync(stream,s,1,34,Packets.Fail(7),"quest-invalid34");break;}
			int off3 = 2;
			ushort item4 = Wire.ReadU16(body, ref off3);
			ushort rewardChoice = body.Length >= 6 ? BitConverter.ToUInt16(body, 4) : (ushort)0xFFFF;
            uint activeParent=EpicQuests.ParentOf(item4);
            if(!QuestCatalog.Exists(item4) || !s.AcceptedQuests.Contains(item4) ||
                !CharStore.GetAcceptedQuests(s.Selected).Contains(item4) ||
                CharStore.GetCompletedQuests(s.Selected).Contains(item4) ||
                !QuestCatalog.CharacterEligible(s.Selected,item4) ||
                (activeParent!=0 && !s.AcceptedQuests.Contains(activeParent)))
            {
                await SendAsync(stream,s,1,34,Packets.Fail(7),"quest-inactive34");
                if (CharStore.GetCompletedQuests(s.Selected).Contains(item4))
                    await RefreshStaleGuideAsync(stream,s,item4);
                break;
            }
            if(!CanDeliverQuestReward(s.Selected,item4,rewardChoice))
            {
                await SendAsync(stream,s,1,34,Packets.Fail(7),"quest-reward-space34");
                await ActivityFeedbackAsync(stream,s,"奖励未能放入背包，任务已保留。请检查背包和宠物栏的空位后重试。");
                break;
            }
            if(!FactionQuests.Visible(s.Selected,item4)){await SendAsync(stream,s,1,34,Packets.Fail(7),"faction-conflict34");break;}
            if(SeasonCatalog.ProofQuest(item4) && !CharStore.WisdomReady(s.Selected,item4))
            {await SendAsync(stream,s,1,34,Packets.Fail(7),"season-quest-not-ready34");break;}
            if(ExpertJobs.Branch(item4)!=0 && (s.Selected==null || s.Selected.AccountId!=s.Account ||
               !s.AcceptedQuests.Contains(item4) || !QuestCatalog.CharacterEligible(s.Selected,item4))){
                await SendAsync(stream,s,1,34,Packets.Fail(7),"expert-ineligible34");break;
            }
            if (TitleAchievements.Handles(item4))
            {
                var titleRow = CurrentPlayer(s) && s.Selected!=null && s.AcceptedQuests.Contains(item4)
                    ? _store.FinishTitleAchievement(s.Selected,item4) : null;
                if (titleRow==null)
                {
                    await SendAsync(stream,s,1,34,Packets.Fail(7),"title-rejected34");
                    break;
                }
                ApplyTicketRow(s,titleRow);
                uint titleExp = await GrantQuestRewardsAsync(stream,s,item4,rewardChoice,skipItems:true);
                await SendQuestSettlementAsync(stream,s,item4,titleExp,"title34","title561","title342");
                await SendTitleBookAsync(stream,s,"title358");
                await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.GuidanceOffers(s.Selected)),"title21");
                break;
            }
            if(item4==6413 || item4==CharStore.EnlightenmentQuest){await FinishEnlightenmentScrollAsync(stream,s,body);break;}
            if(AwakeningDialogue.Handles(item4)){await FinishRoyDialogueAsync(stream,s,item4,body);break;}
            // Quest 12451 uses the simple trigger proof set by C33, not the NPC counter.
            if(item4!=12451 && NpcQuests.Handles(item4)){await FinishQuestNpcAsync(stream,s,item4,rewardChoice);break;}
            if(item4==3476 || (item4!=12451 && EpicQuests.IsMapChild(item4) && !CharStore.WisdomQuest(item4) && !EpicQuests.IsHunt(item4))) {
                // The map-clear handler is the only source of proof for this child.
                await SendAsync(stream,s,1,34,Packets.Fail(7),"child-map-only34");break;
            }
            if(QuestCollectionDrops.Handles(item4)) {
                var finish=_store.FinishQuestCollection(s.Selected,item4);
                if(finish.Row==null) {await SendAsync(stream,s,1,34,Packets.Fail(7),"collection-finish34-rejected");break;}
                ApplyTicketRow(s,finish.Row);s.AcceptedQuests.Remove(item4);
                foreach(var change in finish.Updates)await SendAsync(stream,s,0,14,Packets.UpdateItem14(change.Slot,change.Item,change.Count),"collection-consume14");
                uint colExp=await GrantQuestRewardsAsync(stream,s,item4,rewardChoice,skipItems:item4 is 3473 or 676 or 677 or 2711);
                await OfferNextEpicAsync(stream,s,item4);
                await SendQuestSettlementAsync(stream,s,item4,colExp,"collection-finish34","collection-finish561","collection-finish342",refreshJob:ExpertJobs.StartType(item4)!=0);
                await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.GuidanceOffers(s.Selected)),"collection-next21");
                break;
            }
            if(EpicQuests.IsHunt(item4)) {
                var hrow=s.Selected!=null&&s.Account==s.Selected.AccountId?_store.FinishEpicHunt(s.Selected,item4):null;
                if(hrow==null){await SendAsync(stream,s,1,34,Packets.Fail(7),"epic-hunt-finish34-rejected");break;}
                ApplyTicketRow(s,hrow);s.AcceptedQuests.Remove(item4);
                uint huntExp=await GrantQuestRewardsAsync(stream,s,item4,rewardChoice);
                await OfferNextEpicAsync(stream,s,item4);
                await SendQuestSettlementAsync(stream,s,item4,huntExp,"epic-hunt-finish34","epic-hunt-finish561","epic-hunt-finish342");
                await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.GuidanceOffers(s.Selected)),"epic-hunt-next21");
                break;
            }
            if(EpicQuests.IsQuestClear(item4)) {
                if(s.Selected==null||!s.AcceptedQuests.Contains(item4)||!EpicQuests.QuestClearReady(s.Selected,item4)){await SendAsync(stream,s,1,34,Packets.Fail(7),"epic-qclear-finish34-rejected");break;}
            } else if(CharStore.WisdomQuest(item4)){await FinishWisdomAsync(stream,s,item4,rewardChoice);break;}
            if(item4==SirocoStory.Quest){await FinishSirocoStoryQuestAsync(stream,s);break;}


			if (s.Selected != null && s.Account == s.Selected.AccountId)
            {
                var toComplete = EpicQuests.RequiredSubs(item4).Prepend((uint)item4).Distinct().ToArray();
                var done34 = _store.CompleteQuests(s.Account,s.Selected.Id,toComplete,settleChildren:true);
                if (done34.Row == null)
                {
                    await SendAsync(stream,s,1,34,Packets.Fail(7),"quest-settlement-rejected34");
                    break;
                }
                foreach(var id in toComplete)s.AcceptedQuests.Remove(id);
                if(item4 is 3458 or 3469)await SyncFragmentChangesAsync(stream,s,done34.Row);
                else ApplyTicketRow(s,done34.Row);
                uint genExp = done34.Completed.Contains(item4)
                    ? await GrantQuestRewardsAsync(stream,s,item4,rewardChoice) : 0u;
                if(done34.Completed.Contains(item4))await OfferNextEpicAsync(stream,s,item4);
				await SendQuestSettlementAsync(stream,s,item4,genExp,item4 == 5154 ? "hunt-finish34" : "ack-finish34","finish-quest-active561","finish-quest-snapshot342");
                _log.Write($"DIAG finish-quest34 id={s.Selected.Id} quest={item4} completed=[{string.Join(",", done34.Completed)}] already=[{string.Join(",", done34.AlreadyCompleted)}]");
			}
			else
			{
				await SendAsync(stream, s, 1, 34, Packets.Ack(), "ack-finish34");
			}
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.GuidanceOffers(s.Selected)), "quest-list21");
			break;
		}
		case 35:
        case 623:
            if ((op == 35 && body.Length != 7) || (op == 623 && body.Length != 13)) break;
            if (IsTownEntryPlaceholder(s, op, body)) break;
            // C35/C623 proves the client has started normal movement in the
            // entered scene. Its next C36 is a portal transition, not replay.
            if (s.ChannelEntryAreaPending && s.Phase == "Town")
            {
                s.ChannelEntryAreaPending = false;
                _log.Write($"DIAG channel-entry-movement-ready char={s.Selected?.Id} op={op}");
            }
			if (body.Length >= 5)
			{
				int off = 0;
				s.X = Wire.ReadU16(body, ref off);
				s.Y = Wire.ReadU16(body, ref off);
				if (body.Length > off)
				{
					s.Dir = body[off];
				}
			}
			break;
		case 1418:
            await ReturnFromSeriaAsync(stream,s,body);
            break;
		case 36:
		{
			if ((object)s.Selected == null)
			{
				await SendAsync(stream, s, 1, 36, Packets.Fail(20), "fail-area-noselect");
				break;
			}
            if (body.Length < 9) break;
            // V34 can replay the boarding C36 between the final N23 and the
            // deferred result. A closed flight has no deck or landing gates.
            if(!s.ChannelEntryAreaPending && s.Town==59 && s.Area==2 &&
               BitConverter.ToUInt32(body,0)==59 && body[4] is 3 or 4 or 5 &&
               (s.Prey is null or {Finished:true} or {Failed:true})){
                _log.Write($"DIAG prey-closed-deck char={s.Selected.Id} keep=59/2 target={body[4]}");
                // The client has loaded the waiting room. Finish its return
                // before rejecting boarding, or V34 retries every frame until N574.
                if(s.RaidDraw is {PreyTeam:true,Stage:2})
                    await CompleteInitialTownAppearanceAsync(stream,s,36,body);
                await SendAsync(stream,s,1,36,Packets.Fail(20),"prey-closed-deck");
                break;
            }
            if(s.Prey is {Flight:not null,Finished:false,Failed:false} && !PreyCanMove(s,body)){
                await SendAsync(stream,s,1,36,Packets.Fail(20),"prey-invalid-area");
                break;
            }
            if(s.CosmoFiend is {Field:not null,Finished:false,Failed:false} fieldRun){
                uint nextArea=body[4];
                if(s.Phase!="Town" || BitConverter.ToUInt32(body,0)!=57 ||
                   !fieldRun.CanStep(s.Area,nextArea) ||
                   (nextArea!=2 && nextArea!=s.Area &&
                    LinkedPlayers(s).Count(m=>m!=s && m.Town==57 && m.Area==nextArea)>=4)){
                    await SendAsync(stream,s,1,36,Packets.Fail(20),"fiendwar-invalid-sector");
                    break;
                }
            }
            bool fromGuideRoom=s.Town is 38 or 132 && s.Area==1;
            if (s.ChannelEntryAreaPending)
            {
                // The first C36 on channel handoff replays the old channel's
                // area. Keep the room sent by entry N23 authoritative once.
                s.ChannelEntryAreaPending = false;
                SetChannelEntryTown(s);
                _log.Write($"DIAG channel-entry-area-reset char={s.Selected.Id}");
            }
            else
            {
                if(s.DisassemblyShop!=null)await CloseNativeShopAsync(stream,s);
                s.VisitingMachine=null;
                uint prevTown = s.Town, prevArea = s.Area; int prevX = s.X, prevY = s.Y; byte prevBladeDir = s.Dir;
                int off12 = 0;
                s.Town = Wire.ReadU32(body, ref off12);
                s.Area = body[off12++];
                s.X = Wire.ReadU16(body, ref off12);
                s.Y = Wire.ReadU16(body, ref off12);
                if (body.Length > off12) s.Dir = body[off12];
                // Arwen's enter-town2 exit can replay the event town as destination.
                // The native C36 tail carries source town/area and the exit NPC.
                if (prevTown == 156 && body.Length >= 20 && BitConverter.ToUInt32(body,16) == 500000173)
                {
                    s.Town=38; s.Area=1; s.X=450; s.Y=234; s.Dir=5;
                    _log.Write($"DIAG elven-town-return char={s.Selected.Id} target=38/1");
                }

                if(s.Town==8){
                    var guild=_store.GuildMembership(s.Selected.Id);
                    if(guild==null||s.Area>11){
                        s.Town=prevTown;s.Area=prevArea;s.X=prevX;s.Y=prevY;
                        if(prevTown==8){s.Town=38;s.Area=1;s.X=450;s.Y=234;}
                        _log.Write($"guild-base-denied char={s.Selected.Id}");
                    }else s.GuildInstance=guild.Id;
                }
                CheckBladeMove(s,prevTown,prevArea,prevX,prevY,prevBladeDir);
                if (BladeSongRestricted(s) && !BladeSongRestrictions.TownAllowed(s.Town))
                {
                    _log.Write($"DIAG blade-song-town-rejected char={s.Selected.Id} target={s.Town}/{s.Area} keep={prevTown}/{prevArea}");
                    s.Town = prevTown; s.Area = prevArea; s.X = prevX; s.Y = prevY;
                }
                else if (BladeSongRestricted(s))
                    _log.Write($"DIAG blade-song-town-move char={s.Selected.Id} town={s.Town}/{s.Area} whitelist={(BladeSongRestrictions.AllowedTowns.Length == 0 ? "unset" : "set")}");
            }
			if(IsNeoChannel(s)&&s.Town!=138||IsOculusChannel(s)&&s.Town!=81||IsSpecialChannel(s,111)&&s.Town!=67||IsSpecialChannel(s,107)&&s.Town!=85){SetChannelEntryTown(s);_log.Write($"DIAG special-portal-route char={s.Selected.Id} target={s.Town}/{s.Area} xy={s.X},{s.Y}");}
            _log.Write($"DIAG op36-set-area id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} dir={s.Dir}");
			RememberVillage(s);
            await SendTownAreaAsync(stream, s);
            if(s.CosmoFiend is {Field:not null,Finished:false,Failed:false})await BroadcastRaidMarksAsync(s);
            if(s.Town==133 && fromGuideRoom && BladeTownGuideEnabled(s))
                await SendBladeRoadArrivalAsync(stream,s);
            if(s.Town==SiroccoChallengeDungeons.WaitingTown&&(s.Area==SiroccoChallengeDungeons.WaitingArea||(IsSpecialChannel(s,110)&&s.Area==SiroccoChallengeDungeons.ReturnArea)))await SendSiroccoChallengeSequentialAsync(stream,s);
            if(SpecialPartyKind(s)==6&&s.PartyId!=0)await RestoreTownPartyMembershipAsync(s);
            if(SpecialPartyKind(s)==11&&s.PartyId!=0)await SendToSessionAsync(s,0,9,NativePartyInfo(s,refresh:true),"blackcrow-area-party9");
			break;
		}
		case 132:
			if ((object)s.Selected != null)
			{
				await SendTownAreaAsync(stream, s);
			}
			break;
		case 143:
			if (body.Length == 6)
			{
				uint flagRaw143 = BitConverter.ToUInt32(body, 1);
				_log.Write($"DIAG cutscene-flag143-raw scope={body[0]} flag={flagRaw143} b5={body[5]} char={s.Selected?.Id}");
			}
			if (body.Length == 6 && body[0] == 0 && body[5] == 1 && s.Selected != null)
			{
				uint flag143 = BitConverter.ToUInt32(body, 1);
				if (flag143 <= 102)
				{
					var seen143 = _store.MarkCutsceneSeen(s.Selected, (byte)flag143);
					if (seen143 != null)
					{
						s.Selected = seen143;
						int ri143 = s.Roster.FindIndex(c => c.Id == seen143.Id);
						if (ri143 >= 0) s.Roster[ri143] = seen143;
					}
					_log.Write($"DIAG cutscene-flag143 char={s.Selected.Id} flag={flag143}");
				}
			}
			if (body.Length == 6 && body[0] == 1 && body[5] == 1 && s.Selected != null && s.Account != null)
			{
				uint flagS1 = BitConverter.ToUInt32(body, 1);
				if (flagS1 < 16)
				{
					bool addedS1 = _store.SetAccountFlag(s.Account, (byte)flagS1);
					_log.Write($"DIAG cutscene-flag143-scope1 account={s.Account} flag={flagS1} added={addedS1}");
				}
			}
			if (s.DungeonId == 7115 && s.Room == 2)
			{
				await SendAsync(stream, s, 1, 143, S100LogBytes.Op143_Room3_12, "ack-tutorial-flag143-room3");
				await SendAsync(stream, s, 0, 13, S100LogBytes.Op13_Room3_464, "tutorial-room3-op13");
				_log.Write($"DIAG op143 room3 char={s.Selected?.Id} sent op13 464B (clear trigger)");
				break;
			}
			if (s.DungeonId != 7115 && TutorialCatalog.IsTutorial(s.DungeonId) && body.Length == 6 && body[0] == 0 && body[5] == 1 && BitConverter.ToUInt32(body, 1) == 38u && s.Selected != null && s.Account != null)
			{
				var grantTut = _store.AddInventoryItem(s.Account, s.Selected.Id, 8474L, 1L);
				if (grantTut.Row != null)
				{
					s.Selected = grantTut.Row;
					int riTut = s.Roster.FindIndex(c => c.Id == grantTut.Row.Id);
					if (riTut >= 0) s.Roster[riTut] = grantTut.Row;
					byte[] ackTut143 = new byte[12]
					{
						1, 1,
						(byte)(grantTut.Slot & 0xFF), (byte)((grantTut.Slot >> 8) & 0xFF),
						0x1A, 0x21, 0x00, 0x00,
						1, 0, 0, 0
					};
					await SendAsync(stream, s, 1, 143, ackTut143, "ack-tutorial-flag143-item38");
					if (grantTut.IsNew)
						await SendAsync(stream, s, 0, 916, Packets.NewItem916(grantTut.Slot, 8474u, grantTut.NewCount), "tutorial-item38-noti916");
					else
						await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(grantTut.Slot, 8474u, grantTut.NewCount), "tutorial-item38-noti14");
					_log.Write($"DIAG op143 tutorial-item38 char={s.Selected.Id} dungeon={s.DungeonId} slot={grantTut.Slot} count={grantTut.NewCount}");
					break;
				}
			}
			await SendAsync(stream, s, 1, 143, new byte[2] { 1, 0 }, "ack-tutorial-flag143");
			await RestoreGuildInTownAsync(stream, s);
			break;
		case 15:
            if(s.Selected!=null && s.Phase=="Selected" && !CharStore.IsTutorialFinished(s.Selected))s.Phase="TutorialPreview";
			if(await HandleAntonSelectEnterAsync(stream,s))break;
			await SendAsync(stream, s, 1, 15, new byte[3] { 1, 1, 0 }, "ack-enter-dungeon15");
			StorySelector.RememberSelection(s,body);
            await SendStoryPermissionsAsync(stream, s);
            if(s.Town==54 && s.Area==4 && CharStore.HopeUnlocked(s.Selected))
                await SendAsync(stream,s,0,537,CharStore.HopeEntryCounts(s.Selected,DateTimeOffset.UtcNow),"hope-selector537");
			await SendAsync(stream, s, 0, 27, await TrialSelectorAsync(stream,s), "dungeon-list27-zeros");
            if(s.Town==SiroccoChallengeDungeons.WaitingTown && s.Area==SiroccoChallengeDungeons.WaitingArea)await SendSiroccoChallengeSequentialAsync(stream,s);
			break;
		case 16:
		{
			if (body.Length < 5 || body[4] > 4)
			{
				_log.Write($"DIAG dungeon-select-invalid length={body.Length}");
				await SendAsync(stream, s, 1, 16, new byte[] { 0, 0, 0 }, "reject-dungeon-difficulty16");
				break;
			}
			            if(body.Length>=5 && s.Selected!=null && (s.Phase=="Selected"||s.Phase=="TutorialPreview") && !CharStore.IsTutorialFinished(s.Selected)){
                uint reqTutDungeon=BitConverter.ToUInt32(body,0);
                bool validTutRoute=TutorialCatalog.Routes.Any(x=>x.Job==s.Selected.Job&&x.Dungeon==reqTutDungeon);
                if(!validTutRoute){await SendAsync(stream,s,1,16,Packets.Fail(20),"tutorial-route-mismatch16");break;}
                s.Phase="Town";
            }
            bool ozmaTransfer=_specialDispatch.Value==s && CanTransferOzma(s,BitConverter.ToUInt32(body,0));
            if(s.Phase!="Town" && !ozmaTransfer)break;
            var entry=StorySelector.Resolve(s,body);
            if(entry.Dungeon!=BitConverter.ToUInt32(body,0)){
                _log.Write($"DIAG story-route char={s.Selected?.Id} requested={BitConverter.ToUInt32(body,0)} dungeon={entry.Dungeon} hint={entry.Hint}");
                body=(byte[])body.Clone();
                BitConverter.GetBytes(entry.Dungeon).CopyTo(body,0);
            }
            if (!BladeSelectionAllowed(s,BitConverter.ToUInt32(body,0)))
            {
                await SendAsync(stream,s,1,16,Packets.Fail(20),"blade-gate-rejected16");
                break;
            }
            if(await HandleAntonEnterAsync(stream,s,body))break;
            // DIAG blade-song: 刃影图无特殊玩法 run, 跳过 ValidateSpecialSelection (否则 Find 命中被拒); 单人限制见下方 blade-song 分支.
            if(!BladeSongDungeons.IsBladeSongDungeon(System.BitConverter.ToUInt32(body,0))&&!await ValidateSpecialSelectionAsync(stream,s,body))break;
            if(SiroccoChallengeDungeons.IsChallengeDungeon(System.BitConverter.ToUInt32(body,0))){if(!await ValidateSiroccoChallengeEntryAsync(stream,s,body))break;}
            if(SpecialObjectives.Tower(BitConverter.ToUInt32(body,0)) && (!CurrentPlayer(s) || s.Phase!="Town" || s.Selected.Level<95 ||
                _parties.Members(s.PartyId).Count>1 || !SpecialObjectives.CanEnterTower(s.Selected)))
            {await SendAsync(stream,s,1,16,Packets.Fail(20),"tower-limit");break;}
            uint fatigueId=BitConverter.ToUInt32(body,0);
            int stageNeo=body.Length>=7?BitConverter.ToUInt16(body,5):0;
            s.DimensionEntry=null;
            if(NeoDimensionCN.Dungeon(fatigueId) && stageNeo!=0)
            {
                if(stageNeo>NeoDimensionCN.Gates.Length || !DimensionOpen(s) || s.Phase!="Town" ||
                    s.Town!=138 || s.Area is not (2 or 4) || s.PartyId!=0 || s.SpecialRunKind!=0 ||
                    _store.Dimension(s.Selected) is not {} progressNeo ||
                    progressNeo.Level<NeoDimensionCN.Gates[stageNeo-1].Min ||
                    progressNeo.Level>NeoDimensionCN.Gates[stageNeo-1].Max ||
                    progressNeo.Power(s.Selected.Id)<NeoDimensionCN.Gates[stageNeo-1].Power)
                {await SendAsync(stream,s,1,16,Packets.Fail(20),"dimension-denied");break;}
            }
            if(s.Selected!=null && DungeonFatigue.Standard(fatigueId) && CharStore.GetFatigue(s.Selected)<DungeonFatigue.Minimum(fatigueId)){
                await SendAsync(stream,s,1,16,Packets.Fail(20),"insufficient-fatigue16");break;
            }
            if(!await PrepareSeasonAsync(stream,s,fatigueId))break;
            s.DungeonDifficulty = body[4];
			_log.Write($"DIAG dungeon-difficulty id={s.Selected?.Id} difficulty={s.DungeonDifficulty}");
			int off4 = 0;
			s.DungeonId = Wire.ReadU32(body, ref off4);
            s.Sirocco?.ChooseGate(s.DungeonId);
            if(s.DungeonId==AwakeningTrial.Dungeon&&(!AwakeningDialogue.Eligible(s.Selected,6422)||s.DungeonDifficulty!=0||s.Account!=s.Selected.AccountId)){await SendAsync(stream,s,1,16,new byte[]{0,4,0,0},"awakening-trial-entry-rejected16");break;}

            
            if(s.DungeonId==5100 && (s.Selected==null || s.PartyId!=0 || s.Selected.Level<75 ||
               !s.AcceptedQuests.Any(id=>ClassQuestRules.Stage(id)==2 && QuestCatalog.CharacterEligible(s.Selected,id))))
            {await SendAsync(stream,s,1,16,Packets.Fail(20),"second-awakening-entry16");break;}
            uint requestedDungeon=s.DungeonId;
            s.DungeonId=EnlightenmentScene.Destination(s.Selected,requestedDungeon);
            if(Packets.IsStorm(s.DungeonId))
            {
                s.DungeonId=Packets.NextStorm(s.RecentStorm);
                s.DungeonDifficulty=4;
                _log.Write($"DIAG storm-route char={s.Selected?.Id} dungeon={s.DungeonId}");
            }
            // 流放者山脉: 必须先 op1816 建战役 (SpecialRunKind==7), 再按解锁链选图.
            // 黑鸦之境: 单人 (拦截未建 run 的队伍) 在这里建 run + 扣费; 已有 run 的
            // 队伍由 RouteSpecialPartyAsync 在 fan-out 前建好, 这里只校验.
            if(ExileRun.IsExileDungeon(s.DungeonId)){
             if(s.SpecialRunKind!=7||s.Exile==null||!s.Exile.CanEnterMap(s.DungeonId,DateTimeOffset.UtcNow)){await SendAsync(stream,s,1,16,Packets.Fail(20),"exile-entry-denied16");break;}
             if(s.Exile.ActiveDungeon==0){s.Exile.ActiveDungeon=s.DungeonId;s.Exile.ActiveBattle=Guid.NewGuid();}
            }
            if(BlackCrowRun.IsBlackCrowDungeon(s.DungeonId)&&!BlackCrowRun.IsDailyDungeon(s.DungeonId)){
             if(s.SpecialRunKind==0){
              if(!await TryStartBlackCrowEntryAsync(stream,s,s.DungeonId,new[]{s})){await SendAsync(stream,s,1,16,Packets.Fail(20),"blackcrow-entry-denied16");break;}
             }else if(s.SpecialRunKind!=11||s.BlackCrow==null||!s.BlackCrow.CanEnter(s.DungeonId)){await SendAsync(stream,s,1,16,Packets.Fail(20),"blackcrow-entry-denied16");break;}
            }
            if(s.DungeonId!=requestedDungeon)_log.Write($"DIAG scroll-scene-route char={s.Selected?.Id} requested={requestedDungeon} actual={s.DungeonId} maze=1 map=100000443");
            // 外传任务/事件任务等特殊副本按任务布局（SirocoQuestChain）解析，不进入主线副本房间表。
            var sirocoLayout=SirocoQuestChain.ForDungeon(s.DungeonId,
                QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests)
                    .Where(id=>!EpicQuests.IsQuestClear(id)||!EpicQuests.QuestClearReady(s.Selected,id)),entry.Hint);
            bool dungeonReady=sirocoLayout!=null
                ? sirocoLayout.Rooms.Length>0&&sirocoLayout.Rooms.All(r=>Packets.IsMapDataReady(r.Id))
                : s.Season?.Dungeon.Id==s.DungeonId || Packets.IsDungeonSupported(s.DungeonId);
            if(!dungeonReady){
                _log.Write($"DIAG dungeon-unsupported char={s.Selected?.Id} requested={requestedDungeon} dungeon={s.DungeonId} rooms={Packets.DungeonRooms(s.DungeonId).Length} quest={sirocoLayout?.Quest??0}");
                await SendAsync(stream,s,1,16,Packets.Fail(20),"dungeon-unsupported16");
                await SendAsync(stream,s,0,488,CrystalNotice488("该副本暂不支持进入，请选择其他副本。"),"dungeon-unsupported488");
                s.DungeonId=0;s.DungeonDifficulty=0;
                break;
            }
            if(sirocoLayout!=null)_log.Write($"DIAG story-layout char={s.Selected?.Id} dungeon={s.DungeonId} hint={entry.Hint} quest={sirocoLayout.Quest} first={sirocoLayout.First} boss={sirocoLayout.Boss}");
            bool guideFatiguePaid = s.DungeonId is 100002511u or 100002512u && s.Season?.Dungeon.Id == s.DungeonId;
            DungeonRewards.WisdomPlan wisdomPlan=null;
            if(s.DungeonId==100000151u){
                int effect=0;bool potion=false;
                var paid=s.Selected!=null&&s.Account==s.Selected.AccountId
                    ? _store.ChargeGuide(s.Selected,100000151,Activities.Active(4181),_parties.Members(s.PartyId).Count<=1,out effect,out potion):null;
                if(paid==null){s.DungeonId=0;s.DungeonDifficulty=0;await SendAsync(stream,s,1,16,new byte[]{0,4,0,0},"wisdom-ticket-rejected16");break;}
                ApplyTicketRow(s,paid);
                guideFatiguePaid = true;
var wisdomDrops=Drops.Read();
                wisdomPlan=DungeonRewards.PrepareWisdom(body[4],luckyRing:effect==14,potion:potion,
                    epicPerTenThousand:wisdomDrops.Value("wisdom","epicWeight"),mythicPerTenThousand:wisdomDrops.Value("wisdom","mythicWeight"));
                if(potion)_log.Write($"DIAG wisdom-entry-buff char={paid.Id} solo=true boosted=true remaining={CharStore.WisdomBuffRemaining(paid,DateTimeOffset.UtcNow.ToUnixTimeSeconds())}");
            }
            if(s.Season?.Dungeon.Id != s.DungeonId && s.DungeonId is 100002511u or 100002512u){
                var watcherBlocked=CharStore.WatcherEntryBlockReason(s.Selected);
                if(watcherBlocked!=null){_log.Write($"DIAG watcher-entry-denied char={s.Selected?.Id} dungeon={s.DungeonId} reason={watcherBlocked}");await SendAsync(stream,s,1,16,Packets.Fail(20),"watcher-entry-denied16");await SendAsync(stream,s,0,488,CrystalNotice488($"无法进入：{watcherBlocked}。"),"watcher-entry-denied488");s.DungeonId=0;s.DungeonDifficulty=0;break;}
                var watcherEntry=s.Selected!=null&&s.Account==s.Selected.AccountId?_store.SpendWatcherEntry(s.Selected):null;
                if(watcherEntry==null){_log.Write($"DIAG watcher-ticket-rejected char={s.Selected?.Id} dungeon={s.DungeonId} stones={(s.Selected==null?0:CharStore.WisdomStoneCount(s.Selected))}");await SendAsync(stream,s,1,16,Packets.Fail(20),"watcher-ticket-rejected16");await SendAsync(stream,s,0,488,CrystalNotice488("入场材料不足：需要27个时间引导石，或1个裂缝注视者通行证。"),"watcher-ticket-rejected488");s.DungeonId=0;s.DungeonDifficulty=0;break;}
                ApplyTicketRow(s,watcherEntry.Row);
                guideFatiguePaid = true;
                _log.Write($"DIAG watcher-entry char={watcherEntry.Row.Id} dungeon={s.DungeonId} source={watcherEntry.Source} item={watcherEntry.ItemId} consumed={watcherEntry.Count} reusable={watcherEntry.Reusable} remaining={CharStore.WisdomStoneCount(watcherEntry.Row)} fatigue={CharStore.GetFatigue(watcherEntry.Row)}");
            }

			// DIAG fix-exit-return: remember the town spot before entering, so
			// op42 can send the player back to the pre-entry position.
			if(s.DisassemblyShop!=null)await CloseNativeShopAsync(stream,s);
            s.VisitingMachine=null;
            if(!ozmaTransfer){
            s.PreDungeonTown = s.Town;
			s.PreDungeonArea = s.Area;
			s.PreDungeonX = s.X;
			s.PreDungeonY = s.Y;
			s.PreDungeonDir = s.Dir;
            }else{
                s.OzmaPersonal=null;
                s.MapId=0;s.Room=0;
                _log.Write($"DIAG ozma-side-transfer char={s.Selected.Id} to={s.DungeonId}");
            }
            if (TutorialCatalog.IsTutorial(s.DungeonId) && (object)s.Selected != null && CharStore.IsTutorialFinished(s.Selected))
			{
				var introRoute = BladeIntroExit(s);
                s.Town = (uint)(introRoute?.Town[0] ?? 38);
                s.Area = (uint)(introRoute?.Town[1] ?? 1);
                s.X = introRoute?.Position[0] ?? 450;
                s.Y = introRoute?.Position[1] ?? 234;
				s.Dir = 5;
				s.Phase = "Town";
				List<byte> list4 = new List<byte> { 1, 3 };
				Wire.PutU16(list4, (ushort)s.Selected.Id);
				await SendAsync(stream, s, 1, 16, list4.ToArray(), "ack-select-dungeon16");
				_log.Write($"DIAG op16 tutorial-finished redirect id={s.Selected.Id} -> town={s.Town}/{s.Area} xy={s.X},{s.Y}");
				await TownBurstAsync(stream, s);
				break;
			}
            // DIAG blade-song: 专属地下城单人限制 (.dgn [limit party count] 1 / etc [party] 约束).
            var bladeLayout=BladeSongDungeons.Find(s.DungeonId);
            if(bladeLayout!=null&&_parties.Members(s.PartyId).Count>bladeLayout.LimitParty){_log.Write($"DIAG blade-song-party-rejected char={s.Selected?.Id} dungeon={s.DungeonId} members={_parties.Members(s.PartyId).Count} limit={bladeLayout.LimitParty}");await SendAsync(stream,s,1,16,Packets.Fail(20),"blade-song-party-rejected16");break;}
            if(bladeLayout!=null)_log.Write($"DIAG blade-song-enter char={s.Selected?.Id} dungeon={s.DungeonId} kind={bladeLayout.Kind} stage={bladeLayout.Stage} area={bladeLayout.Area} basis={bladeLayout.BasisLevel} rooms={bladeLayout.Rooms.Length} fatiguePerRoom={BladeSongDungeons.FatiguePerRoom(s.DungeonId)}");
			int cargoNewCapacity64 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigue(s.Selected));
			int cargoNewStage64 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigueLimit(s.Selected));
			s.ProductionFatiguePaid=guideFatiguePaid;
            bool ordinaryPrey=s.SpecialRunKind==0 && s.Prey==null && s.DungeonId is >=400000032 and <=400000046 && s.Town==118;
            if (!guideFatiguePaid && s.Selected!=null && (ordinaryPrey || DungeonFatigue.Standard(s.DungeonId) && DungeonFatigue.Cost(s.DungeonId)!=0))
			{
                var tuple3 = _store.ChargeFatigue(s.Account,s.Selected.Id,ordinaryPrey?10:Math.Abs(DungeonFatigue.Cost(s.DungeonId)));
				s.ProductionFatiguePaid=tuple3.Item1<cargoNewCapacity64;
				cargoNewCapacity64 = tuple3.Item1;
				int item5 = tuple3.Item2;
				cargoNewStage64 = CharStore.GetFatigueLimit(s.Selected);
				_log.Write($"DIAG fatigue-charge id={s.Selected.Id} dungeon={s.DungeonId} remaining={cargoNewCapacity64} used={item5} limit={cargoNewStage64}");
				CharRow refreshed = _store.ListCharacters(s.Account).FirstOrDefault((CharRow c) => c.Id == s.Selected.Id);
				if ((object)refreshed != null)
				{
					s.Selected = refreshed;
					int num25 = s.Roster.FindIndex((CharRow c) => c.Id == refreshed.Id);
					if (num25 >= 0)
					{
						s.Roster[num25] = refreshed;
					}
				}
			}
			s.WisdomBossMap=s.DungeonId==100000151u?new uint[]{100000222u,100000491u,100000492u,100000493u}[Random.Shared.Next(4)]:0u;
            s.SirocoChainQuest=sirocoLayout?.Quest??0;
            s.LoadedStoryRooms.Clear();
            s.StoryObjectReports.Clear();
            s.LayerBossConfirmed=s.LayerSceneConfirmed=false;
            s.MapId = s.SpecialRunKind==6&&s.Oculus!=null?s.Oculus.EntryMap:s.SpecialRunKind==11&&s.BlackCrow!=null&&s.BlackCrow.LastMapId!=0?s.BlackCrow.LastMapId:s.Season?.Dungeon.First??sirocoLayout?.First??Packets.DungeonFirstRoom(s.DungeonId);
            if(s.ActiveFiendMaze!=0)s.MapId+=FiendWarMaps.Offset(s.ActiveFiendMaze);
            // DIAG delos-enter: 切斯特小镇 4 副本（德洛斯矿山/记忆之地/痛苦地下室/黑暗神殿 _0/_1/_2）
            // 的首房来自 PVF 真实 .dgn（DungeonRooms），不再回落到副本 ID 本身（100000176 曾误取洞察之眼房间数据致闪退）。
            if(s.DungeonId is 100000176u or 100000177u or 100000178u or 100000179u or 100000180u or 100000181u)_log.Write($"DIAG delos-enter id={s.Selected?.Id} dungeon={s.DungeonId} firstRoom={s.MapId} rooms={Packets.DungeonRooms(s.DungeonId).Length}");
			// fix-card-autoflip-exit: 进新图前补翻（安全网；正常流程已在 op42 补翻过）。
			await ClaimFreeCardOnExitAsync(stream,s,"exit");
			s.AutoCardDue=default;s.GroundDrops.Clear();s.GroundDropCounter=0;s.WisdomLootGranted=false;s.WatcherPrionDropped=false;s.EndGuideLootDropped=false;s.WisdomLootPlan=wisdomPlan?.Rewards;s.WisdomRewardPlan=wisdomPlan;s.WisdomPillarInitialized=false;s.CardEquipment=0;s.SpecialRewards=Array.Empty<(uint,uint)>();s.PlayerDead = false; s.Kills = 0;
			s.Room = sirocoLayout==null?0:Math.Max(0,Array.FindIndex(sirocoLayout.Rooms,r=>r.Id==sirocoLayout.First));
			s.Op43Count = 0;
			s.PickedDrops.Clear();
			s.RoomKills.Clear();
			s.KilledByMap.Clear(); s.KillSummary.Reset(); s.Blade21Settled=false;
			if(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.BlackCrow.SavedKills.Count>0){
				foreach(var kv in s.BlackCrow.SavedKills)s.KilledByMap[kv.Key]=new HashSet<uint>(kv.Value);
			}
			s.SettlementStarted = false;
			s.SettlementPublished = false;
			s.StellaEncounter=false;s.StellaOwner=0;
        s.CardScrollReady = s.CardLayoutReady = s.FreeCardClaimed = s.PaidCardRevealed = false;
            ResetRaidCards(s);
            s.FreeCardIndex=s.PaidCardIndex=-1;s.CardRound=null;s.ReturnedFromEvildom=false;
			s.ActiveDoll=0;s.DollExpires=0;
            s.DungeonEnteredAt = DateTimeOffset.UtcNow;
            if(NeoDimensionCN.Dungeon(s.DungeonId) && stageNeo!=0)
                s.DimensionEntry=(s.Selected.Id,s.DungeonId,stageNeo,CharStore.DimensionDay(),s.DungeonEnteredAt.UtcTicks);
            EnterStoryParty(s);
			s.Op31Sent = false;
            // 进副本加载完成后重推一次 Buff强化全量（N1361），否则客户端只收到 N1360 行表，
            // Buff强化技能等级按未完整恢复计算，城镇 Lv20 / 地下城 Lv16 不一致。
            s.SkillSwitchPushed = false;
            s.SpecialPeerActorsInitialized=false;
            s.OzmaRoomTransition=false;
            s.ThroneVisibleActors.Clear();
            s.ThroneInitializedActors.Clear();
            s.SpecialPeerReadyMap=s.SpecialPeerPublishedMap=0;
			s.Phase = "DungeonSelect";
			await SendAsync(stream, s, 0, 9, SpecialDungeons.Find(s.DungeonId)!=null?NativePartyInfo(s,refresh:s.PartyId!=0):S100LogBytes.DungeonOp9.ToArray(), "dungeon-op9");
			List<byte> list5 = new List<byte> { 1, 3 };
			Wire.PutU16(list5, (ushort)(s.Selected?.Id ?? 0));
			await SendAsync(stream, s, 1, 16, list5.ToArray(), "ack-select-dungeon16");
			var dungeonPermission = S100LogBytes.DungeonOp5.ToArray();
			System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dungeonPermission.AsSpan(2), s.DungeonId);
			await SendAsync(stream, s, 0, 5, dungeonPermission, "dungeon-op5");
			await SendAsync(stream, s, 0, 105, new byte[1], "dungeon-105");
			await SendAsync(stream, s, 0, 2, DungeonUserInfo637For(s), "dungeon-userinfo637");
        await RestoreAppearanceAsync(stream,s);
			await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "dungeon-item13-head");
			await SendAsync(stream, s, 0, 1437, AvatarLooks.CloneSources(s.Selected), "dungeon-1437");
			await SendJadesAsync(stream, s);
			await SendSelfActorAsync(stream, s, DungeonUserInfo549For(s), "dungeon-userinfo549");
			uint sid = (((object)s.Selected != null) ? ((uint)Math.Max(0, CharStore.GetGold(s.Selected))) : 0u);
			List<(int Slot, long ItemId, long Count)> dungeonInv = (((object)s.Selected == null) ? new List<(int, long, long)>() : CharStore.GetInventory(s.Selected));
			ushort noti = (ushort)(((object)s.Selected != null) ? CharStore.GetExpansionExtraSlots(s.Selected) : 0);
			await SendAsync(stream, s, 0, 13, Packets.ItemMain13(sid, dungeonInv, noti, CharStore.GetUnsealed(s.Selected), CharStore.GetDurability(s.Selected), CharStore.GetItemEnchant(s.Selected), CharStore.GetBagSortLocks(s.Selected)), "dungeon-item13-main");
			s.BackpackInitSent = true;
			if(s.Selected!=null)
			{
				var account44=Packets.AccountMaterialInventory44(s.Selected);
				s.LastAccountMaterial44=account44;
				await SendAsync(stream, s, 0, 13, account44, "dungeon-item13-c44");
			}
			_log.Write($"DIAG dungeon-item13-main id={s.Selected?.Id} count={2 + dungeonInv.Count} gold={sid} extraSlots={noti} (no equip rows, equipped stays in op2)");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(7u), "dungeon-item13-c7");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31u), "dungeon-item13-c31");
			await SendAsync(stream, s, 0, 13, MedalInventory(s.Selected), "dungeon-item13-c38");
			await SendDungeonGearAsync(stream, s);
			await SendCompassesAsync(stream, s);
			await SendAsync(stream, s, 0, 205, ExpertJobs.Info(s.Selected), "dungeon-205");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "dungeon-537-0");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "dungeon-537-1");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "dungeon-537-2");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "dungeon-537-3");
			await SendAsync(stream, s, 0, 1947, s.Selected==null?S100LogBytes.Town1947.ToArray():ExileCounts1947(s.Selected,DateTimeOffset.UtcNow,_store.UnlimitedEntries), "dungeon-1947");
			await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "dungeon-item14a");
			await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "dungeon-item14b");
			await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "dungeon-1617");
			byte[] array = S100LogBytes.Town86.ToArray();
			array[1] = (byte)s.Selected.Id;
			await SendAsync(stream, s, 0, 86, array, "dungeon-86");
			await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "dungeon-251");
			await SendSkinStorageSyncAsync(stream, s, "dungeon");
			byte[] dungeonInfo28 = Packets.DungeonInfo(s.DungeonId, s.DungeonDifficulty);
            SirocoQuestChain.ApplyDungeonInfo(dungeonInfo28,sirocoLayout);
            if(sirocoLayout==null&&AutogenDungeons.TryGeneric(s.DungeonId,out var autogenInfo))dungeonInfo28[7]=autogenInfo.Maze;
            SpecialDungeons.ApplyInfo(dungeonInfo28,s.DungeonId);
            if(s.SpecialRunKind==12 && s.CosmoFiend?.Field!=null && CosmoFiendWarRun.IsRaidMap(s.DungeonId)){
                dungeonInfo28[7]=s.ActiveFiendMaze;
                _log.Write($"DIAG fiendwar-layout char={s.Selected.Id} dungeon={s.DungeonId} maze={s.ActiveFiendMaze} first={s.MapId}");
            }
            TutorialCatalog.ApplyInfo(dungeonInfo28,s.DungeonId);
            if(s.Season is {} season)
            {
                var boss=season.Dungeon.At(season.Dungeon.Boss);
                dungeonInfo28[7]=season.Dungeon.Maze;
                dungeonInfo28[8]=boss.X;dungeonInfo28[9]=boss.Y;
            }
            if(EnlightenmentScene.IsCurrent(s))dungeonInfo28[7]=1; // PVF maze1, not the old initial cinematic.
			_log.Write($"DIAG fix-minimap-boss28 dungeon={s.DungeonId} bossX={dungeonInfo28[8]} bossY={dungeonInfo28[9]}");
			await SendAsync(stream, s, 0, 28, dungeonInfo28, "dungeon-info28");
            if(s.DungeonId==100000151u)await SendAsync(stream,s,0,1774,new byte[]{s.WisdomRewardPlan!.NativeType,s.WisdomRewardPlan.PillarType},"wisdom-pillar-prepared1774");
			if(s.SpecialRunKind==6)await SendSpecialRunningAsync(stream,s);
            if(s.StoryParty!=null || (SpecialDungeons.Find(s.DungeonId)!=null&&!s.SpecialPeerActorsInitialized))await SendPreMap29PeersAsync(s);
            s.FatigueRooms.Clear();
            s.FatigueRooms.Add(s.MapId);
            var firstRoomPacket=BladeSongDungeons.ApplyMonsterLevel(StartMapFor(s,s.MapId,null),s.DungeonId);
            if (s.DungeonId == 88 && s.MapId is 92270 or 92271 or 92291)
                _log.Write($"DIAG ghent-at5t spawn char={s.Selected?.Id} map={s.MapId} packet={Convert.ToHexString(firstRoomPacket)}");
            await SendAsync(stream, s, 0, 29, firstRoomPacket, "start-map29"); // DIAG blade-song: 怪物等级按 basis 改写
            // The free Blade tutorial already has the character-select balance.
            // Replaying room fatigue notices there triggers a misleading deduction message.
            if(s.DungeonId!=100002457u)
                await SendAsync(stream, s, 0, 36, Packets.Fatigue(cargoNewStage64 - cargoNewCapacity64, cargoNewStage64), "dungeon-fatigue36");
			await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "dungeon-noti120");
			await PublishWisdomBuffAsync(stream,s);
			await PublishPrionBuffAsync(stream,s);
			break;
		}
		case 37:
		{
			s.Phase = "Dungeon";
                _terraniumWindows.Remove(s);
                if(s.LoadedEliteParty!=null)RecordEliteEntry(s);
			if (s.SpecialRunKind is 0 or 10 || s.SirocoChainQuest!=0) s.LoadedStoryRooms.Add(s.MapId);
            if(s.SpecialRunKind==8 && s.Ozma!=null && OzmaRun.IsOzmaDungeon(s.DungeonId))
                await SyncOzmaMeterAsync(s,"enter");
            if(s.BlackCrow!=null)await CrowRoomAsync(s,true);
            // All room transitions converge here, including story layers and seasonal layouts.
            if (s.MapId != 0 && s.FatigueRooms.Count > 0 && s.FatigueRooms.Add(BladeSongDungeons.FatigueRoom(s.MapId))
                && s.Selected != null && s.Account == s.Selected.AccountId
                && DungeonFatigue.Standard(s.DungeonId) && DungeonFatigue.Cost(s.DungeonId)<0)
            {
                var paid = _store.ChargeFatigue(s.Account,s.Selected.Id,1);
                ApplyTicketRow(s,_store.FindCharacter(s.Selected.Id) ?? s.Selected);
                _log.Write($"DIAG room-fatigue char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} remaining={paid.Remaining}");
            }
            await SendAsync(stream, s, 1, 37, Packets.Ack(), "ack-finish-loading37");
            if(s.MapId!=0 && RoomClearedFor(s))await SeriesFactAsync(stream,s,"map",s.MapId);
			if(s.OzmaRoomTransition)await SendOzmaRoomBeforeFinishAsync(s);
            // V34 Prey navigation reads N773 (U32 seconds), not the N584 raid clock.
            // Initialize it before N30 lets this client render the room.
            if(s.Prey is {Flight:{} flight,Finished:false,Failed:false} && s.SpecialRunKind==9 &&
               s.SpecialRunPartyId==s.PartyId && flight.DungeonSeconds(s.PartyId,s.DungeonId,DateTimeOffset.UtcNow) is int secondsLeft)
                await SendAsync(stream,s,0,773,BitConverter.GetBytes((uint)secondsLeft),
                    $"prey-dungeon773 char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} left={secondsLeft}");
            await SendAsync(stream, s, 0, 30, new byte[5], "finish-loading30-zeros");

			await SendAsync(stream, s, 0, 19, SkillInfoFor(s, false, AvailableSp(s, s.Selected?.Level ?? 1), AvailableTp(s)), "finish-skill19");
			await SendSkillSwitchAsync(stream, s, "finish-1361");
			await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "finish-noti120");
            if(s.DungeonId!=100002457u)
                await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "finish-fatigue36");
			byte[] array2 = S100LogBytes.DungeonOp3.ToArray();
			array2[1] = (byte)(s.Selected.Id & 0xFF);
			array2[2] = (byte)((s.Selected.Id >> 8) & 0xFF);
			await SendAsync(stream, s, 0, 3, array2, "finish-op3");
			await SendAsync(stream, s, 0, 172, s.PotionTimer(false), "finish-172");
			await SendAsync(stream, s, 0, 174, s.PotionTimer(true), "finish-174");
			await SendAsync(stream, s, 0, 528, DailyPotionUses(s.Selected), "finish-528");
			await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "finish-473");
            await SendSpecialDungeonPeersAsync(s);
            await SendRaidClockAsync(s,DateTimeOffset.UtcNow,force:false);
            await RaidRoomLoadedAsync(s);
            await AntonLoadedAsync(stream,s);
            await CompleteNativeTutorialRoomAsync(stream,s);
            await SeasonLoadedAsync(stream,s);
            if(s.PlayerDead)await SendAsync(stream,s,0,32,PlayerLife32(s),"finish-preserve-dead32");
            if(s.SpecialRunKind is 5 or 6)await SendSpecialRunningAsync(stream,s);
            if(s.SpecialRunKind==6&&s.Oculus!=null){s.OculusGridReplayMap=s.MapId;s.OculusGridReplayDue=DateTimeOffset.UtcNow.AddSeconds(1);}
            if(s.LayerSceneConfirmed && StoryEndLayer(s).End==s.MapId)
                await TryClearStorySceneAsync(stream,s,s.SirocoChainQuest);
            if(!s.SettlementStarted&&s.SirocoChainQuest!=0&&SirocoQuestChain.ForQuest(s.SirocoChainQuest) is { Target: > 0 } zl&&zl.Target==s.MapId&&Packets.RoomMonsterCount(s.MapId)==0&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.AcceptedQuests.Contains(s.SirocoChainQuest)){
                var zready=_store.SetWisdomReady(s.Selected,s.SirocoChainQuest,true);
                if(zready!=null){ApplyTicketRow(s,zready);await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,zready),"zero-enemy-clear561");}
                s.SettlementStarted=true;
                await SendAsync(stream,s,0,31,new byte[1],"zero-enemy-clear31");
            }
            // 自动生成副本的空首领房（PVF里怪物由剧情事件生成）：进场即视为可通关，避免卡在无怪房间。
            if(!s.SettlementStarted&&AutogenDungeons.TryGeneric(s.DungeonId,out var zeroBoss)&&zeroBoss.Boss==s.MapId&&Packets.RoomMonsterCount(s.MapId)==0){
                s.SettlementStarted=true;
                _log.Write($"DIAG zero-enemy-boss id={s.Selected?.Id} dungeon={s.DungeonId} map={s.MapId}");
                await SendAsync(stream,s,0,31,new byte[1],"zero-enemy-boss31");
            }
            await TryAutomaticRepairIfBrokenAsync(stream, s, s.Selected, "dungeon-enter");
			break;
		}
		case 40:
            if(s.Phase=="Dungeon" && !s.SettlementStarted && s.Selected!=null && body.Length==6){
                bool firstReport = !s.PlayerDead;
                s.PlayerDead = true;
                s.CooldownPotion=0;
                await PublishPlayerLifeAsync(s);
                if (firstReport) await ApplyEquipmentWearAsync(stream, s, death: true);
            }
            break;
        case 41:
                        if(s.Phase=="Dungeon"&&s.PlayerDead&&!(s.SpecialRunKind==5&&s.SettlementStarted)&&s.Selected!=null&&s.Account==s.Selected.AccountId&&body.Length==2&&System.BitConverter.ToUInt16(body,0)==(ushort)s.Selected.Id){
              var beforeCoins=CharStore.GetInventory(s.Selected);
              if(s.SpecialRunKind==6&&s.Oculus!=null&&s.Oculus.CoinsUsed>=s.Oculus.CoinLimit){_log.Write($"DIAG oculus-coin-limit id={s.Selected.Id} used={s.Oculus.CoinsUsed} limit={s.Oculus.CoinLimit}");await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41-oculus-limit");break;}
              if(s.SiroccoChallenge!=null&&SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId)&&s.SiroccoChallenge.CoinsUsed>=SiroccoChallengeDungeons.CoinLimit){_log.Write($"DIAG sirocco-challenge-coin-limit id={s.Selected.Id} used={s.SiroccoChallenge.CoinsUsed} limit={SiroccoChallengeDungeons.CoinLimit}");await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41-sirocco-limit");break;}
              if(s.SpecialRunKind==10&&s.Sirocco!=null&&s.Sirocco.CoinsUsed>=SiroccoDungeons.CoinLimitFor(s.DungeonId)){_log.Write($"DIAG sirocco-raid-coin-limit id={s.Selected.Id} used={s.Sirocco.CoinsUsed} limit={SiroccoDungeons.CoinLimitFor(s.DungeonId)}");await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41-sirocco-raid-limit");break;}
              if(s.SpecialRunKind==9&&s.Prey!=null&&s.Prey.UsedCoins(s.PartyId)>=PreyRun.CoinLimit){_log.Write($"DIAG prey-coin-limit id={s.Selected.Id} used={s.Prey.UsedCoins(s.PartyId)} limit={PreyRun.CoinLimit}");await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41-prey-limit");break;}
              if(s.SpecialRunKind==12&&s.CosmoFiend!=null&&s.CosmoFiend.CoinsUsed>=CosmoFiendWarRun.CoinLimit){_log.Write($"DIAG cosmofiend-coin-limit id={s.Selected.Id} used={s.CosmoFiend.CoinsUsed} limit={CosmoFiendWarRun.CoinLimit}");await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41-cosmofiend-limit");break;}
              if(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.BlackCrow.CoinsUsed>=s.BlackCrow.CoinLimit){_log.Write($"DIAG blackcrow-coin-limit id={s.Selected.Id} used={s.BlackCrow.CoinsUsed} limit={s.BlackCrow.CoinLimit}");await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41-blackcrow-limit");break;}
              var revived=_store.SpendRevivalCoin(s.Selected);
              if(revived!=null){ApplyTicketRow(s,revived);if(s.Ozma!=null){s.Ozma.NoteThroneRevive(s.DungeonId);await SyncOzmaMeterAsync(s,"coin");}if(s.Oculus!=null){s.Oculus.CoinsUsed++;_log.Write($"DIAG oculus-coin-used id={s.Selected.Id} used={s.Oculus.CoinsUsed} limit={s.Oculus.CoinLimit}");}if(s.SiroccoChallenge!=null){s.SiroccoChallenge.CoinsUsed++;_log.Write($"DIAG sirocco-challenge-coin-used id={s.Selected.Id} used={s.SiroccoChallenge.CoinsUsed} limit={SiroccoChallengeDungeons.CoinLimit}");}if(s.Sirocco!=null){s.Sirocco.CoinsUsed++;_log.Write($"DIAG sirocco-raid-coin-used id={s.Selected.Id} used={s.Sirocco.CoinsUsed} limit={SiroccoDungeons.CoinLimitFor(s.DungeonId)}");}if(s.Prey!=null){s.Prey.UseCoin(s.PartyId);_log.Write($"DIAG prey-coin-used id={s.Selected.Id} used={s.Prey.UsedCoins(s.PartyId)} limit={PreyRun.CoinLimit}");}if(s.CosmoFiend!=null){s.CosmoFiend.CoinsUsed++;_log.Write($"DIAG cosmofiend-coin-used id={s.Selected.Id} used={s.CosmoFiend.CoinsUsed} limit={CosmoFiendWarRun.CoinLimit}");}if(s.BlackCrow!=null){s.BlackCrow.CoinsUsed++;var bc2002=BuildBlackCrowState2002(s.BlackCrow,2);foreach(var bcMember in SpecialMembers(s))await SendAsync(bcMember.Stream,bcMember,0,2002,bc2002,"blackcrow-coin2002");_log.Write($"DIAG blackcrow-coin-used id={s.Selected.Id} used={s.BlackCrow.CoinsUsed} limit={s.BlackCrow.CoinLimit}");}s.PlayerDead=false;await SendAsync(stream,s,1,41,new byte[]{1,(byte)revived.Id,(byte)(revived.Id>>8),0},"coin-accepted41");await PublishPlayerLifeAsync(s);await SendAsync(stream,s,0,14,Packets.UpdateItem14(1,1,CharStore.GetInventory(revived).Where(i=>i.ItemId==1).Sum(i=>i.Count)),"revival-balance14");foreach(var oldCoin in beforeCoins.Where(i=>i.ItemId==1&&i.Slot!=1)){var next=CharStore.GetInventory(revived).FirstOrDefault(i=>i.Slot==oldCoin.Slot);if(next!=oldCoin)await SendAsync(stream,s,0,14,Packets.UpdateItem14(oldCoin.Slot,next.Count>0?1:uint.MaxValue,next.Count),"revival-coin14");}break;}
            }
            await SendAsync(stream,s,1,41,new byte[]{0,0,0},"coin-rejected41");break;
        case 39:
		{
            if(s.SpecialRunKind==6&&s.Oculus?.Expired(DateTimeOffset.UtcNow)==true)break;
            if(await HandleAwakeningTrialDeathAsync(stream,s,body))break;
            if(await HandleEnlightenmentSceneDeathAsync(stream,s,body))break;
            if(await HandleSirocoStoryDeathAsync(stream,s,body))break;
			if (s.Phase != "Dungeon" || body.Length < 4) break;
			int off16 = 0;
			uint sid = Wire.ReadU32(body, ref off16);
            // 13749/13750 can report a retired actor several doors later.
            // Acknowledge it against its original scene only, never credit the live room.
            if(s.DungeonId==100002463 && sid<=ushort.MaxValue)
            {
                var source=BladeSongDungeons.Layers.FirstOrDefault(l=>l.Dungeon==s.DungeonId &&
                    l.Main!=s.MapId && s.LoadedStoryRooms.Contains(l.Main) && s.LoadedStoryRooms.Contains(l.Layer) &&
                    Packets.TryGetRoomMonster(l.Main,(ushort)sid,out _,out _,out _)).Main;
                if(source!=0)
                {
                    if(!s.KilledByMap.TryGetValue(source,out var retired))s.KilledByMap[source]=retired=new HashSet<uint>();
                    if(retired.Add(sid))_log.Write($"DIAG blade-retire source={source} current={s.MapId} actor={sid}");
                    await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)sid,0,[]),"blade-scene-retire38");
                    break;
                }
            }
            if(await HandleStoryObjectAsync(stream,s,sid,body))break;
            if(!await GrantWisdomLootAsync(stream,s,sid))break;
            _log.Write($"DIAG death-report dungeon={s.DungeonId} map={s.MapId} actor={sid} owner={(body.Length>=6?BitConverter.ToUInt16(body,4):0)} phase={s.Phase}");
			            // Replay a death notification when the client retries; never re-award EXP or drops.
            if(sid<=ushort.MaxValue&&s.KilledByMap.TryGetValue(s.MapId,out var confirmed)&&confirmed.Contains(sid)){
              _log.Write($"DIAG death-replay38 dungeon={s.DungeonId} map={s.MapId} actor={sid}");
              await SendAsync(stream,s,0,38,new byte[]{(byte)sid,(byte)(sid>>8),0,0,0,0,255,0,0},"oculus-death-replay38");break;
            }
            // Ignore duplicate reports and actors absent from the current room.
			// A repeat must never grant another monster's experience.
			if (sid > ushort.MaxValue || (s.KilledByMap.TryGetValue(s.MapId, out var alreadyKilled) && alreadyKilled.Contains(sid)) ||
				(s.DungeonId != 7115 && !TryGetRoomMonsterFor(s, (ushort)sid, out _, out _, out _)))
			{
				_log.Write($"DIAG monster-death-ignored id={s.Selected?.Id} map={s.MapId} actor={sid}");
				break;
			}
            // Cinematic removals must not award kills, hunt progress or settlement credit.
            if(Packets.IsStoryExtra(s.MapId,sid)){
                if(!s.KilledByMap.TryGetValue(s.MapId,out var removed)) s.KilledByMap[s.MapId]=removed=new HashSet<uint>();
                removed.Add(sid);
                await SendAsync(stream,s,0,38,new byte[]{(byte)sid,(byte)(sid>>8),0,0,0,0,255,0,0},"story-cast-remove38");
                break;
            }
            if(s.MiangRun!=null && !RecordCompassKill(s,(ushort)sid))break;
            if (s.LastCombatWearRun != s.DungeonEnteredAt && !Packets.IsExtendedFriend(s.MapId, sid)
                && (s.DungeonId != 7115 || TryGetRoomMonsterFor(s, (ushort)sid, out _, out _, out _)))
                await ApplyEquipmentWearAsync(stream, s, death: false);
			s.Kills++;
			// DIAG fix-kill-exp-formula: per-kill EXP from the S100 formula
			// (Packets.MonsterKillExp: monsterexp.tbl[monsterLevel] x dungeon
			// mult x difficulty 1.3 x LevelPenalty). Special-passive objects
			// (Cyclops 56716 elevator) and the treasure object (56718) give 0.
			// Lv.100 in dungeon 53 (Lv.50, normal) = 2850 x 1.0 x 1.3 x 0.05 = 185.
			ulong killExp = 46uL;
			if (TryGetRoomMonsterFor(s, (ushort)sid, out uint monCode, out byte monLevel, out byte monSpecial))
			{
				if (monSpecial == 1 || monCode == 56718u)
				{
					killExp = 0;
				}
				else
				{
					killExp = Packets.MonsterKillExp(monLevel, s.Selected?.Level ?? 1, 1.0, s.DungeonDifficulty);
					if (killExp > 0) killExp = (uint)Math.Min(uint.MaxValue, (ulong)killExp * 2uL);
					// DIAG blade-song: 击杀经验走 etc 修正表 (basis 等级 + exp bonus/penalty).
					if(BladeSongDungeons.IsBladeSongDungeon(s.DungeonId)&&monSpecial!=1&&monCode!=56718u){killExp=Packets.BladeKillExp(BladeSongDungeons.BasisLevel(s.DungeonId),s.Selected?.Level??1,s.DungeonDifficulty);_log.Write($"DIAG blade-song-kill-exp char={s.Selected?.Id} dungeon={s.DungeonId} basis={BladeSongDungeons.BasisLevel(s.DungeonId)} charLevel={s.Selected?.Level} killExp={killExp}");}
				}
			}
            killExp=JewelExperience(s,killExp);
            // The scripted boss in Q6210 is a dummy: credit its actual death
            // without turning neutral cinematic actors into combat targets.
            if(s.SirocoChainQuest==6210 && s.MapId==292106200 && monCode==107009977 &&
               CurrentPlayer(s) && s.AcceptedQuests.Contains(6210)){
                var progress=_store.RecordEpicHuntKill(s.Selected,s.DungeonId,monCode);
                if(progress.Row!=null){
                    ApplyTicketRow(s,progress.Row);
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,s.Selected),"story-dummy561");
                }
            }
            if(s.Selected!=null && !Packets.IsExtendedFriend(s.MapId,sid) && TryGetRoomMonsterFor(s,(ushort)sid,out var dropMonster,out _,out _)) {
                var drops=_store.GrantQuestCollections(s.Selected,s.DungeonId,s.DungeonDifficulty,dropMonster,
                    growthActive: PremiumActive(s, PremiumContracts.GrowthType, DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                    helperActive: PremiumActive(s, PremiumContracts.ServiceKey(PremiumContracts.QuestHelperSlot), DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                if(drops.Row!=null && drops.Updates.Count>0) {
                    s.Selected=drops.Row;
                    foreach(var change in drops.Updates)await SendAsync(stream,s,0,14,Packets.UpdateItem14(change.Slot,change.Item,change.Count),"quest-collection-drop14");
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"quest-collection-drop561");
                }
                var dropKind=RoomMonstersFor(s).FirstOrDefault(m=>m.Item1==sid).Item4;
                var ehunt=_store.RecordEpicHuntKill(s.Selected,s.DungeonId,dropMonster,difficulty:s.DungeonDifficulty,kind:dropKind);
                if(ehunt.Changed && ehunt.Row!=null) {
                    ApplyTicketRow(s,ehunt.Row);
                    await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"epic-hunt-kill561");
                }
            }
			if(s.SpecialRunKind==6&&s.SpecialPartyMode==3&&s.Selected!=null&&s.Oculus!=null&&!s.Oculus.Expired(DateTimeOffset.UtcNow)&&TryGetRoomMonsterFor(s,(ushort)sid,out var ezraCode,out _,out _)&&ezraCode==109011047u){
				int souls=Random.Shared.Next(3,9);
				var beforeEzra=CharStore.GetInventory(s.Selected);
				var ezraRow=_store.GrantDungeonLoot(s.Selected,$"oculus-ezra:{s.DungeonEnteredAt.UtcTicks}:{sid}",new List<(long,long)>{(10315126L,souls)});
				if(ezraRow==null)_log.Write($"DIAG oculus-ezra-souls-full id={s.Selected.Id} souls={souls} map={s.MapId} actor={sid}");
				else if(!ReferenceEquals(ezraRow,s.Selected)){ApplyTicketRow(s,ezraRow);var ezraNext=CharStore.GetInventory(ezraRow).FirstOrDefault(i=>i.ItemId==10315126&&!beforeEzra.Contains(i));if(ezraNext.ItemId==10315126)await SendAsync(stream,s,0,14,Packets.UpdateItem14(ezraNext.Slot,ezraNext.ItemId,ezraNext.Count),"oculus-ezra-souls14");_log.Write($"DIAG oculus-ezra-souls id={s.Selected.Id} souls={souls} map={s.MapId} actor={sid}");}
				else _log.Write($"DIAG oculus-ezra-souls-dup id={s.Selected.Id} actor={sid}");
			}
			bool cappedKill = s.Selected?.Level>=100;
            long adventureKill = sid<=ushort.MaxValue && monCode!=0 && !Packets.IsExtendedFriend(s.MapId,sid) ? (long)killExp : 0;
            if (s.Selected?.Level >= 100 || Packets.IsExtendedFriend(s.MapId,sid)) killExp = 0;
			// 成长之契约（type84）：普通副本击杀经验 +20%（110 GrowthContractBonusPercent）。
			if (killExp > 0 && PremiumActive(s, PremiumContracts.GrowthType, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
				killExp = (uint)Math.Min(uint.MaxValue, killExp * 120UL / 100UL);
			ushort noti = 0;
			byte clearCtr = 0;
			if (s.DungeonId == 7115)
			{
				switch (sid)
				{
				case 412u:
					noti = 415;
					clearCtr = 1;
					break;
				case 416u:
					noti = 421;
					clearCtr = 2;
					break;
				}
			}
			// Normal and story elevators share the final special summon.
			if (s.DungeonId == 53 && (s.MapId == 16408 || (s.MapId == 76384 && s.SirocoChainQuest == 3352))
			    && monSpecial == 1 && monCode == 56716)
			{
				await SendAsync(stream, s, 0, 254, new byte[2] { 0, 1 }, "elevator-clear254");
				_log.Write($"DIAG fix-elevator53 id={s.Selected?.Id} map={s.MapId} cyclops-dead actor={sid} noti254");
			}
			// Publish Oculus state before N38 invokes native death/UI observers.
            // All viewers must read the new defeated flag during that callback.
            if(s.SpecialRunKind==6&&s.Oculus!=null){
             if(!s.KilledByMap.TryGetValue(s.MapId,out var oculusDead))s.KilledByMap[s.MapId]=oculusDead=new HashSet<uint>();
             oculusDead.Add(sid);await RecordOculusDeathAsync(s,sid);
            }
            if(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.BlackCrow.TryRecordEmpowerment(s.MapId)){
             var state2002=BuildBlackCrowState2002(s.BlackCrow,2);
             foreach(var p in SpecialMembers(s))if(p.Stream!=null){
                 await SendToSessionAsync(p,0,2002,state2002,"blackcrow-empower2002");
                 if(s.BlackCrow.InvasionTriggered && p.BlackCrow==s.BlackCrow)
                     await SendToSessionAsync(p,0,2003,s.BlackCrow.IntrusionFlags(),"crow-invasion");
             }
             _log.Write($"DIAG blackcrow-empower party={s.PartyId} map={s.MapId} stage={s.BlackCrow.RewardStage}");
            }
            if(await SendWatcherDropsAsync(stream,s,(ushort)sid)){}
            else if(await SendEndGuideStoneDropsAsync(stream,s,(ushort)sid)){}
            else if(await SendEndGuideEquipmentDropsAsync(stream,s,(ushort)sid)){}
            else if(await SendEvildomBossDropsAsync(stream,s,(ushort)sid)){}
            else if(await SendExileBossDropsAsync(stream,s,(ushort)sid)){}
            else if(await SendBlackCrowBossDropsAsync(stream,s,(ushort)sid)){}
            else if(await SendStormMaterialsDeathAsync(stream,s,(ushort)sid)){}
            else if(await HandleMiangMonsterDropsAsync(stream,s,(ushort)sid)){}
            else if (noti != 0)
			{
				await SendAsync(stream, s, 0, 38, S100LogBytes.Op38_Clear170((ushort)sid, noti, clearCtr, (byte)s.Selected.Id), "die-monster38-clear170");
				_log.Write($"DIAG op38 clear170 actor={sid} echo={noti} ctr={clearCtr} id={s.Selected.Id}");
			}
			else
			{
				var loot = Blade2021.Enabled && BladeSongDungeons.IsActivityDungeon(s.DungeonId)
                    ? RollJournalDrops(s,(ushort)sid) : RollStoryDrops(s, (ushort)sid);
                StellaDrop(s,loot);
				await SendAsync(stream, s, 0, 38, GroundDeathWithPot(s,(ushort)sid, 0, loot),
					loot.Count == 0 ? "die-monster38" : "story-ground38");
			}
			int num59 = s.Selected?.Level ?? 1;
			ulong advExpb = (ulong)s.Kills * killExp;
			if ((object)s.Selected != null)
			{
				int level3 = s.Selected.Level;
				(num59, advExpb) = _store.AddExp(s.Account, s.Selected.Id, killExp);
                // At cap show the pre-cap kill credit without adding character EXP.
                {
                    var mob = RoomMonstersFor(s).FirstOrDefault(m => m.Item1 == sid);
                    if (mob.Item2 != 0 && mob.Item5 != 1)
                        s.KillSummary.Record(mob.Item4==8 ? (byte)3 : mob.Item4,
                            cappedKill ? (uint)adventureKill : (uint)killExp, mob.Item2, sid,
                            Packets.IsStorm(s.DungeonId) && StormMaterials.IsAioliteEnemy(s.MapId, mob.Item2));
                }
				if (num59 != level3)
				{
					_log.Write($"DIAG exp-levelup id={s.Selected.Id} level={level3}->{num59} totalExp={advExpb} sp={AvailableSp(s, num59)}");
				}
				// Keep the persisted snapshot after EXP writes so subsequent quest/item
                // compare-and-swap commits do not use stale StateJson.
                s.Selected = _store.FindCharacter(s.Selected.Id) ?? (s.Selected with { Level = num59 });
				int num60 = s.Roster.FindIndex((CharRow c) => c.Id == s.Selected.Id);
				if (num60 >= 0)
				{
					s.Roster[num60] = s.Selected;
				}
				if (num59 == 100 && level3 < 100)
				{
					// Lv.100 满级奖励改走邮件（2026-12-03，用户定）：旧的密制防具/武器背包直发
					// （EnsureLevel100Gear/Weapon）已停用，改发一封最高天装备邮件。
					// 触发点三处共用 TrySendLevel100HighestMailAsync，level100_highest_mail_sent
					// 标记防重复；新升到 100 级的当场发，已满级的老角色进城时回填补发。
					var mail100 = await TrySendLevel100HighestMailAsync(s.Account, s.Selected.Id);
					if (mail100.Sent)
					{
						if ((object)mail100.Row != null)
						{
							s.Selected = mail100.Row;
							int mi100 = s.Roster.FindIndex((CharRow c) => c.Id == mail100.Row.Id);
							if (mi100 >= 0)
							{
								s.Roster[mi100] = mail100.Row;
							}
						}
						await AlarmMailboxAsync(s.Selected.Id);
					}
				}
			}
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)num59, advExpb, (ushort)AvailableSp(s, num59), (ushort)AvailableTp(s)), "exp37");
            await AdventureEconomyAsync(stream,s,1337,Array.Empty<byte>(),adventureKill,cappedKill);
            // Character EXP stays on 37. Only the account progress structure goes on 1337.
			_log.Write($"DIAG op39 fix-kill-exp-1337 id={s.Selected.Id} killExp={killExp} totalExp={advExpb}");
			s.RoomKills.Add(sid);
			// DIAG fix-cleared-room: remember this actor as dead in this room.
			if (!s.KilledByMap.TryGetValue(s.MapId, out HashSet<uint>? killedInRoom))
			{
				killedInRoom = new HashSet<uint>();
				s.KilledByMap[s.MapId] = killedInRoom;
			}
			killedInRoom.Add(sid);
            if(s.SirocoChainQuest==6210 && monCode==107009977 && EpicQuests.HuntRemaining(s.Selected,6210)==0)
                await TryClearStorySceneAsync(stream,s,6210);
            await RecordOculusDeathAsync(s,sid);
            if(s.BlackCrow!=null)await CrowRoomAsync(s,false);
            if(RoomClearedFor(s))await SeriesFactAsync(stream,s,"map",s.MapId);
            if(Activities.Active(802)&&Packets.SeasonRecommended(s.Selected,s.DungeonId))await Pass21Fact(stream,s,BladePass2021.Fact.RecommendedKill);
        await BattlePassFactAsync(stream,s,1,1);
            await CompleteNativeTutorialRoomAsync(stream,s);
			if (!s.Op31Sent && s.DungeonId == 7115 && s.Room == 3 && s.RoomKills.Count >= 5)
			{
				s.Op31Sent = true;
				_log.Write($"DIAG op31 dungeon-clear room4 kills={s.RoomKills.Count}");
				await SendAsync(stream, s, 0, 31, new byte[1], "dungeon-clear31");
			}
			// DIAG fix-boss-clear: boss room fully cleared -> noti 31 opens the
			// dungeon-clear (settlement) screen. S100 sends ENABLE_CLEAR_DUNGEON
			// (noti 31, 1-byte body) when RoomCleared && BossRoom.
            // Some story bosses (Arden 3597) have normal rank. Use only the
            // active maze's boss, and let an explicit objective take precedence.
            var clearRoute = s.SirocoChainQuest == 0 ? null : SirocoQuestChain.ForQuest(s.SirocoChainQuest);
            bool clearRoom = s.Season is {} eventRun ? eventRun.Dungeon.Id!=SeasonCatalog.Destiny && eventRun.Dungeon.Boss==s.MapId :
                BladeSongDungeons.IsBladeSongDungeon(s.DungeonId) ? BladeSongDungeons.ClearTarget(s) : s.MiangRun!=null ? s.MiangRun.IsBoss(s.Room) : clearRoute is { Target: > 0 }
                ? clearRoute.Dungeon == s.DungeonId && clearRoute.Target == s.MapId
                : Packets.IsBossRoom(s.MapId) || BladeSongDungeons.IsBossRoom(s.DungeonId,s.MapId)
                  || (clearRoute is { Boss: > 0 } && clearRoute.Dungeon == s.DungeonId && clearRoute.Boss == s.MapId)
                  || (AutogenDungeons.TryGeneric(s.DungeonId,out var autogenClear) && autogenClear.Boss == s.MapId);
            if (!s.SettlementStarted && s.DungeonId != 7115 && clearRoom)
			{
				int roomCount = Packets.RoomMonsterCount(s.MapId);
				if (BladeSongDungeons.IsEndingLayer(s.DungeonId,s.MapId) ? BladeSongDungeons.EndingComplete(s)
                    : s.MiangRun!=null || s.Season!=null ? RoomMonstersFor(s).Length>0 && RoomMonstersFor(s).All(m=>killedInRoom.Contains(m.Item1)) : roomCount > 0 && Packets.ClearedEnemyCount(s.MapId,killedInRoom) >= roomCount)
				{
					uint wisdomQuest=s.DungeonId==100000195u&&s.MapId==100000482u?12174u:s.DungeonId==100000197u&&s.MapId==100000656u?12176u:s.DungeonId==100000163u&&s.MapId==100000301u?6226u:s.DungeonId==100000164u&&s.MapId==100000306u?6227u:s.DungeonId==100000165u&&s.MapId==100000311u?6228u:s.DungeonId==100000196u&&s.MapId==100000548u?12171u:s.DungeonId==400000186u&&s.MapId==400000708u?8720u:s.DungeonId==100000618u&&s.MapId==100002276u?12384u:s.DungeonId==100002576u&&s.MapId==100003512u?12483u:0u;
                    if(SirocoQuestChain.ForQuest(s.SirocoChainQuest)?.Target==s.MapId)wisdomQuest=s.SirocoChainQuest;
                    if(wisdomQuest!=0&&CharStore.WisdomQuest(wisdomQuest)&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.AcceptedQuests.Contains(wisdomQuest)) {
                        var ready=_store.SetWisdomReady(s.Selected,wisdomQuest,true);
                        if(ready==null)break;
                        ApplyTicketRow(s,ready);
                        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,ready),"wisdom-clear561");
                    }
                    if(s.Selected!=null&&s.Account==s.Selected.AccountId) {
                        var subClears=EpicQuests.FindSubMapClears(s.MapId,s.SirocoChainQuest,
                            SirocoQuestChain.ForQuest(s.SirocoChainQuest)?.Boss??0u,
                            SirocoQuestChain.RouteIds(s.AcceptedQuests),s.DungeonId);
                        if(subClears.Count>0) {
                            var completedSubs=subClears.Select(x=>x.SubQuest).Distinct().ToArray();
                            var doneSub=_store.CompleteQuests(s.Account,s.Selected.Id,completedSubs,settleChildren:true);
                            if(doneSub.Row==null)
                            {
                                _log.Write($"DIAG sub-map-clear deferred char={s.Selected.Id} map={s.MapId}");
                            }
                            else
                            {
                            if(completedSubs.Contains(3476u))await SyncFragmentChangesAsync(stream,s,doneSub.Row);
                            else ApplyTicketRow(s,doneSub.Row);
                            bool droppedAny=false;
                            foreach(var sc in subClears) {
                                if(s.AcceptedQuests.Remove(sc.SubQuest))droppedAny=true;
                                foreach(uint sib in sc.Siblings)if(s.AcceptedQuests.Remove(sib))droppedAny=true;
                            }
                            if(droppedAny)PersistAcceptedQuests(s);
                            _log.Write($"DIAG sub-map-clear id={s.Selected.Id} map={s.MapId} subs=[{string.Join(",",completedSubs)}]");
                            await SendAsync(stream,s,0,342,QuestSnapshot(s, s.Selected,s.Town,s.Area),"sub-clear-snapshot342",compressed:true);
                            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"sub-clear-active561");
                            }
                        }
                    }
                    if(SpecialObjectives.Tower(s.DungeonId))await TowerClearAsync(stream,s);
                    if(s.ProductionFatiguePaid && CurrentPlayer(s) && s.Selected.Level>=55 &&
                       (s.AcceptedQuests.Any(id=>id is 10024 or 10026 && !CharStore.WisdomReady(s.Selected,id)) ||
                        (s.SpecialRunKind==0 && s.MiangRun==null && SpecialDungeons.Find(s.DungeonId)==null &&
                         EpicProductionCN.Read(s.Selected,DateTimeOffset.UtcNow) is {Target:>0})) &&
                       RoomMonstersFor(s).Any(m=>m.Item3>=55 && m.Item4 is 3 or 8) &&
                       QuestCollectionDrops.Held(s.Selected,10163135)==0)
                    {
                        var carbon=_store.AddInventoryItem(s.Account,s.Selected.Id,10163135,1).Row;
                        if(carbon!=null)await SendObjectiveAsync(stream,s,carbon);
                    }
                    await SeriesFactAsync(stream,s,"clear",s.DungeonId);
                    await SeasonQuestClearAsync(stream,s);
                    s.SettlementStarted = true;
                    OnMiangDungeonCleared(s);
                    await ReviveClearedPartyAsync(s);
                    await MarkEvildomClearAsync(s);
                    await MarkOzmaClearAsync(s);
                    await MarkPreyClearAsync(s);
                    await MarkCosmoFiendClearAsync(s);
                    await MarkSiroccoClearAsync(s);
                    await MarkExileClearAsync(s);
                    _log.Write($"DIAG fix-boss-clear id={s.Selected?.Id} dungeon={s.DungeonId} mapId={s.MapId} kills={killedInRoom.Count}/{roomCount} noti31");
					await SendAsync(stream, s, 0, 31, new byte[1], "boss-clear31");
				}
			}
			break;
		}
		case 45:
		{
            if(await SeasonMoveAsync(stream,s,body))break;
            if(SpecialObjectives.Tower(s.DungeonId) && (body.Length<2 || s.Phase!="Dungeon" || s.PlayerDead || s.SettlementStarted ||
                !s.LoadedStoryRooms.Contains(s.MapId) || !RoomClearedFor(s) || body[1]!=0 || Math.Abs(s.Room-body[0])!=1))
            {await SendAsync(stream,s,1,45,Packets.Fail(20),"tower-move");break;}
            if(Packets.StormRoute(s.DungeonId) !=null)
            {
                int next=body.Length>=2 ? Packets.RoomAt(s.DungeonId,body[0],body[1]).Index : -1;
                if(next<0 || Math.Abs(next-s.Room)!=1 || s.PlayerDead || s.Phase!="Dungeon" || s.SettlementStarted ||
                   !s.LoadedStoryRooms.Contains(s.MapId) || !RoomClearedFor(s))
                {
                    await SendAsync(stream,s,1,45,Packets.Fail(20),"storm-move-rejected45");
                    break;
                }
            }
            if(BladeSongDungeons.Find(s.DungeonId) is {Kind:"activity"} bladeRun)
            {
                var from=bladeRun.Rooms.FirstOrDefault(r=>r.Id==s.MapId);
                if(body.Length<2 || from==null || s.Phase!="Dungeon" || s.PlayerDead || s.SettlementStarted ||
                    !s.LoadedStoryRooms.Contains(s.MapId) || !RoomClearedFor(s) ||
                    Math.Abs(from.X-body[0])+Math.Abs(from.Y-body[1])!=1)
                {
                    await SendAsync(stream,s,1,45,Packets.Fail(20),"blade-move-rejected45");
                    break;
                }
            }
            if(await HandleMiangRoomMoveAsync(stream,s,body))break;
            if(await HandleSirocoChainMoveAsync(stream,s,body))break;
            if(await HandleAwakeningTrialMoveAsync(stream,s,body))break;
            if(await HandleWisdomMoveAsync(stream,s,body))break;
            if(await HandleBladeLayerAsync(stream,s,body))break;
            if(await HandleExtendedQuestMoveAsync(stream,s,body))break;
			if (body.Length < 2)
			{
				_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} bodyLen={body.Length} (<2)");
				break;
			}
			byte b2 = body[0];
			byte b3 = body[1];
			byte[] room29;
			if (s.DungeonId == 7115)
			{
				room29 = b2 switch
				{
					1 => S100LogBytes.DungeonRoom2_Op29, 
					2 => S100LogBytes.DungeonRoom3_Op29, 
					3 => S100LogBytes.DungeonRoom4_Op29, 
					_ => null, 
				};
				if (room29 == null)
				{
					_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon=7115 tx={b2} ty={b3} (no room)");
					break;
				}
				s.Room = b2;
			}
			else
			{
				var (num62, num63) = s.RoomForSession(b2,b3);

				if (num63 < 0)
				{
					_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} tx={b2} ty={b3} (no room at coords)");
					break;
				}
				if(s.DungeonId==100000151u&&b2==1&&b3==0&&Packets.IsWisdomBossMap(s.WisdomBossMap))num62=s.WisdomBossMap;
				int prevRoom63=s.Room;
                s.MapId = num62;
				s.Room = num63;
				// 自动生成副本里同一张地图可能占多个格子：换格子时清掉该地图旧击杀，重新刷怪。
				if(AutogenDungeons.MapRepeats(s.DungeonId,prevRoom63,num63,num62))s.KilledByMap.Remove(num62);
				// DIAG fix-cleared-room: omit monsters already killed in this room.
				s.KilledByMap.TryGetValue(num62, out HashSet<uint>? killedForRoom);
				if (killedForRoom != null && killedForRoom.Count > 0)
				{
					_log.Write($"DIAG fix-cleared-room id={s.Selected?.Id} mapId={num62} excluded={killedForRoom.Count}");
				}
				bool resumeRoom = s.SpecialRunKind==0 && s.MiangRun==null && s.DungeonId!=100000151u
                    && Packets.CanResumeLoadedRoom(s.DungeonId,num62,s.LoadedStoryRooms);
				room29 = resumeRoom
                    ? Packets.ResumeStoryRoom(b2,b3,523124044u)
                    : StartMapFor(s,num62,killedForRoom,s.DungeonId==100000151u?s.WisdomRewardPlan?.NativeType??(byte)0:(byte)0);
				_log.Write($"DIAG next-room45 id={s.Selected?.Id} dungeon={s.DungeonId} tx={b2} ty={b3} roomIdx={num63} mapId={num62} create={(resumeRoom?0:1)} resume={resumeRoom}");
                room29=BladeSongDungeons.ApplyMonsterLevel(room29,s.DungeonId); // DIAG blade-song: 怪物等级按 basis 改写
			}
			s.RoomKills.Clear();
            s.SpecialPeerReadyMap=s.SpecialPeerPublishedMap=0;
			s.OzmaRoomTransition=s.SpecialRunKind==8 && s.Ozma!=null && SpecialDungeons.OzmaIndividualRoom(s.DungeonId);
            await SendAsync(stream, s, 1, 45, new byte[1] { 1 }, "ack-next-room45");
			if(s.DungeonId==100000151u&&Packets.IsWisdomBossMap(s.MapId)&&!s.WisdomPillarInitialized&&s.WisdomRewardPlan!=null){
                await SendAsync(stream,s,0,1774,new byte[]{s.WisdomRewardPlan.NativeType,s.WisdomRewardPlan.PillarType},"wisdom-pillar-room1774");s.WisdomPillarInitialized=true;
            }
            if(s.SpecialRunKind==6||(s.SpecialRunKind==11&&s.BlackCrow!=null))await SendSpecialRunningAsync(stream,s);
            if(s.StoryParty!=null || (SpecialDungeons.Find(s.DungeonId)!=null&&!s.SpecialPeerActorsInitialized))await SendPreMap29PeersAsync(s);
            if(s.SpecialRunKind==SiroccoDungeons.Kind)await SendGateObjectsBeforeSpawnAsync(s);
            await SendAsync(stream, s, 0, 29, room29.ToArray(), $"start-map29-room{s.Room}");
            if(s.DungeonId!=100002457u)
                await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "next-room-fatigue36");
			break;
		}
		case 43:
		{
            if(await HandleDungeonPickupAsync(stream,s,body))break;
			int off6 = 0;
			uint sid = ((body.Length >= 4) ? Wire.ReadU32(body, ref off6) : 0u);
			ushort noti = (ushort)(s.Selected?.Id ?? 0);
			int num29 = (((object)s.Selected != null) ? CharStore.GetGold(s.Selected) : 0);
			int cargoNewStage64 = num29;
			bool flag = !s.PickedDrops.Add(sid);
			if (!flag && (object)s.Selected != null && s.Account != null)
			{
				long val = (long)num29 + 17L;
				cargoNewStage64 = (int)Math.Min(val, 2147483647L);
				CharRow updated2 = _store.SetGold(s.Account, s.Selected.Id, cargoNewStage64);
				if ((object)updated2 != null)
				{
					s.Selected = updated2;
					int num30 = s.Roster.FindIndex((CharRow c) => c.Id == updated2.Id);
					if (num30 >= 0)
					{
						s.Roster[num30] = updated2;
					}
				}
				_log.Write($"DIAG gold-pickup43 id={s.Selected.Id} obj={sid} amount=17 before={num29} total={cargoNewStage64}");
			}
			else if (flag)
			{
				_log.Write($"DIAG gold-pickup43-dup id={noti} obj={sid} total={num29} (already picked this run, no grant)");
			}
			s.Op43Count++;
			await SendAsync(stream, s, 1, 43, new byte[1] { 1 }, "ack-43");
			await SendAsync(stream, s, 0, 39, Packets.PickupGoldResult39(sid, noti, 17u), "op43-39");
			await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, cargoNewStage64)), "op43-14");
			if (s.Op43Count == 3 && !s.Op31Sent)
			{
				s.Op31Sent = true;
				_log.Write($"DIAG op43 #{s.Op43Count} obj={sid} room={s.Room} sending op31 dungeon-clear (fallback)");
				await SendAsync(stream, s, 0, 31, new byte[1], "dungeon-clear31");
			}
			break;
		}
		case 46:
		{
			// DIAG fix-settle46: the 3-byte op46 ACK is deleted. S100 never
			// sends a standalone op46 ACK (SettlementProtocolHandler goes
			// straight to PublishSettlementResult), and client decompile
			// proves opcode 46 on the client is noti DIE_PVP_CHARACTER,
			// not a settlement ACK — the ACK was parsed as a PvP death
			// notice. Removing it aligns with S100.
			// NOTE: the decompile also proves the ACK is NOT why the
			// settlement screen stays hidden (noti 34 gate()<=20); deleting
			// it only clears a misdirected packet, the gate still needs a
			// live debugger read (gate() 0x1439b7b30, ASLR off).
			if (TutorialCatalog.IsTutorial(s.DungeonId))
            {
                if(s.DungeonId==7115||s.Op31Sent)MarkTutorialFinished(s);
                break;
            }
			// DIAG fix-settle31: op46 SET_PLAY_RESULT. The client sends it
			// right after noti 31 (boss clear); S100 answers with
			// PublishSettlementResult. The old code only ACKed, so the
			// settlement screen (noti 34) never opened and "return to town"
			// did nothing (the client waits for noti 34). Publish the
			// settlement only when this run actually cleared (SettlementStarted).
			if (!s.SettlementStarted || s.SettlementPublished || (object)s.Selected == null || s.Account == null)
			{
				_log.Write($"DIAG op46-settle-skip id={s.Selected?.Id} dungeon={s.DungeonId} settled={s.SettlementStarted}");
				break;
			}
			if(s.DungeonId==100000151u&&!await GrantWisdomLootAsync(stream,s,Packets.WisdomRewardActor(s.MapId)))break;
            if(!await SeasonClearAsync(stream,s))break;
            await HandleAntonClearAsync(stream,s);
            if(s.DimensionEntry is {} mission && mission.Character==s.Selected.Id && mission.Dungeon==s.DungeonId &&
                mission.Ticks==s.DungeonEnteredAt.UtcTicks && DimensionOpen(s) &&
                _store.DimensionWin(s.Selected,s.DungeonId,mission.Stage,mission.Day) is {} prizeNeo)
            {
                await SendObjectiveAsync(stream,s,prizeNeo);
                await DimensionPanelAsync(stream,s);
            }
            OnMiangDungeonCleared(s);
            if(GuildDungeon.Find(s.DungeonId)!=null)await CreditGuildClearAsync(stream,s);
            await AwardGuildDungeonClearAsync(stream,s);
            await ReviveClearedPartyAsync(s);
            s.SettlementPublished = true;
            await StellaResultAsync(stream,s,Random.Shared.Next(10000));
            await BattlePassClearAsync(stream,s,body.Length>10 ? body[10] : (byte)0);
            if(s.Season?.Dungeon.NoCards==true)
            {
                // 成长加速作战/成长资源活动地下城（400002101-104）不翻牌，但客户端需要 N34/N35 通关结算
                // 才会播放通关动画并给出“返回城镇”；奖励已由 SeasonClearAsync 入包，这里只投影结算界面。
                if (IsGrowthDungeon(s.DungeonId))
                {
                    s.FreeCardClaimed = true;
                    byte growthRank = body.Length > 10 ? body[10] : (byte)0;
                    long growthElapsed = s.DungeonEnteredAt == default ? 0 : (long)Math.Clamp((DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds, 0, 2147483647L);
                    var growthSlot = CardMemberSlot(s);
                    var growthRewards = (s.GrowthClearRewards ?? GrowthDungeonRewards.Roll(s.DungeonId))
                        .Select(x => (x.Item, x.Count)).ToArray();
                    await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)s.Selected.Id, (uint)growthElapsed, growthRank, new[] { (ushort)s.Selected.Id }), "growth-settle34");
                    await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)s.Selected.Level, CharStore.GetExp(s.Selected), (ushort)AvailableSp(s, s.Selected.Level), (ushort)AvailableTp(s)), "growth-settle37");
                    await SendAsync(stream, s, 0, 35, Packets.ClearReward(0u, 0u, growthSlot,
                        new Dictionary<int, uint> { [growthSlot] = 0u }, new Dictionary<int, (uint, uint)[]> { [growthSlot] = growthRewards },
                        new Dictionary<int, uint>(), new Dictionary<int, uint>(), 0u, null, s.KillSummary), "growth-settle35");
                    await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "growth-settle36");
                    break;
                }
                s.FreeCardClaimed=true;
                await SendAsync(stream,s,0,31,new byte[]{1},"season-complete31");
                break;
            }
            // Oculus: entry counts were taken at start (PlanSpecialRun); settlement only
            // records the reward quota — weekly flip reward (modes 0/2/6) or the daily
            // special reward (mode 3) — and grants the matching souls. Other special
            // dungeons still skip RecordDungeonClear (for Fiend War the entry IS the limit).
            CharRow counted;
            if(s.SpecialRunKind==6&&CharStore.IsOculusDungeon(s.DungeonId))counted=await GrantOculusLootAsync(stream,s);
            else if(BlackCrowRun.IsDailyDungeon(s.DungeonId))counted=await GrantBlackCrowLootAsync(stream,s);
            else if(s.SpecialRunKind==7&&ExileRun.IsExileDungeon(s.DungeonId))counted=await GrantExileLootAsync(stream,s);
            else if(s.SpecialRunKind==11&&BlackCrowRun.IsBlackCrowDungeon(s.DungeonId))counted=await GrantBlackCrowLootAsync(stream,s);
            else if(s.SpecialRunKind==8&&s.Ozma!=null&&OzmaRun.IsOzmaDungeon(s.DungeonId))counted=await GrantOzmaLootAsync(stream,s);
            else if(s.SiroccoChallenge!=null&&SiroccoChallengeDungeons.IsChallengeDungeon(s.DungeonId))counted=await GrantSiroccoChallengeLootAsync(stream,s);
            else if(s.SpecialRunKind==9&&s.Prey!=null&&PreyRun.IsPreyDungeon(s.DungeonId))counted=await GrantPreyLootAsync(stream,s);
            else if((s.SpecialRunKind==12&&s.CosmoFiend!=null&&CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId))||CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId))counted=await GrantCosmoFiendLootAsync(stream,s);
            else if(s.SpecialRunKind==10&&s.Sirocco!=null&&SiroccoDungeons.IsRaidDungeon(s.DungeonId))counted=await GrantSiroccoRaidLootAsync(stream,s);
            else if(AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId))counted=s.Selected;
            else if(SpecialRewardCatalog.TryGet(s.DungeonId,out _))counted=await GrantSpecialRewardLootAsync(stream,s);
            else if(BladeSongDungeons.IsBladeSongDungeon(s.DungeonId)){counted=_store.RecordDungeonClear(s.Selected,s.DungeonId,DateTimeOffset.UtcNow);_log.Write($"DIAG blade-song-clear char={s.Selected.Id} dungeon={s.DungeonId} basis={BladeSongDungeons.BasisLevel(s.DungeonId)}");} // DIAG blade-song: 通关计数照常记录 (探险记/阶段进度用), 不吃特殊图跳过
            else counted=SpecialDungeons.Find(s.DungeonId)!=null?s.Selected:_store.RecordDungeonClear(s.Selected,s.DungeonId,DateTimeOffset.UtcNow);
            if(counted==null)_log.Write($"DIAG dungeon-count-save-failed id={s.Selected.Id} dungeon={s.DungeonId}");
            else if(!ReferenceEquals(counted,s.Selected)){s.Selected=counted;int ri=s.Roster.FindIndex((CharRow c)=>c.Id==s.Selected.Id);if(ri>=0)s.Roster[ri]=s.Selected;_log.Write($"DIAG dungeon-count-clear id={s.Selected.Id} dungeon={s.DungeonId}");}
            if(SpecialRewardCatalog.TryGet(s.DungeonId,out _)||BlackCrowRun.IsBlackCrowDungeon(s.DungeonId)){var scNow=DateTimeOffset.UtcNow;await SendAsync(stream,s,0,1734,OculusRules.RewardCountsPacket(_store.DisplayDungeonCounts(s.Selected,scNow),_store.SpecialRewardCountRows(s.Selected,scNow)),"settle-special-counts1734");}
            if(s.SpecialRunKind==12 && s.CosmoFiend is {Field:not null} completedField &&
                CosmoFiendWarRun.IsRaidMap(s.DungeonId)){
                await FinishFiendWarRoomAsync(s,completedField);
                break;
            }
            if(s.Sirocco?.Finished==true && SiroccoRun.IsTeamMap(s.DungeonId)){
                s.FreeCardClaimed=true;
                await SendAsync(stream,s,0,31,new byte[]{1},"sirocco-team-return31");
                break;
            }
            EnsureCardRound(s);
            // Modern raid stage rewards are granted by the 588/587 flip flow with their own gold.
            if(s.RaidFinalKey!=null)s.CardRound!.Gold[CardMemberSlot(s)]=0;
            // EnsureCardRound freezes rewards for every member before anyone sees N35.
            if(s.DungeonId is 100000151u or 100002511u or 100002512u)s.FreeCardClaimed=true;
            if(s.CardRound!=null)s.CardRound.Rewards[CardMemberSlot(s)]=s.CardEquipment;
			// Native result rank is U8 at offset 10 (42+7*n / 46+7*n).
			byte rankPoint = body.Length > 10 ? body[10] : (byte)0;
            if(Activities.Active(802)&&Packets.SeasonRecommended(s.Selected,s.DungeonId))
                await Pass21Fact(stream,s,BladePass2021.Fact.RecommendedClear);
            if(IsClearRankS(rankPoint))await Pass21Fact(stream,s,BladePass2021.Fact.RankS);

			long elapsedMs = 0;
			if (s.DungeonEnteredAt != default)
			{
				elapsedMs = (long)(DateTimeOffset.UtcNow - s.DungeonEnteredAt).TotalMilliseconds;
				if (elapsedMs < 0) elapsedMs = 0;
				if (elapsedMs > 2147483647L) elapsedMs = 2147483647L;
			}
			uint adventureClear = BladeSongDungeons.IsBladeSongDungeon(s.DungeonId) ? Packets.BladeClearExp(s.DungeonId,s.Selected.Level,s.DungeonDifficulty) : (uint)Math.Min(uint.MaxValue, (ulong)Packets.ClearExpFor(s.DungeonId, 1.0, s.DungeonDifficulty) * 3uL); // DIAG blade-song: 通关经验按 basis+etc修正
            adventureClear=(uint)JewelExperience(s,adventureClear);
			uint clearExp=s.Selected.Level>=100?0u:adventureClear;
			// 成长之契约（type84）：通关经验 +20%（110 GrowthContractBonusPercent）。
			if (clearExp > 0 && PremiumActive(s, PremiumContracts.GrowthType, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
				clearExp = (uint)Math.Min(uint.MaxValue, (ulong)clearExp * 120UL / 100UL);
            int oldLevel46 = s.Selected.Level;
			int newLevel = s.Selected.Level;
			ulong newTotalExp = CharStore.GetExp(s.Selected);
			if (clearExp > 0)
			{
				(newLevel, newTotalExp) = _store.AddExp(s.Account, s.Selected.Id, clearExp);
				var refreshedExp = _store.ListCharacters(s.Account).FirstOrDefault((CharRow c) => c.Id == s.Selected.Id);
				s.Selected = refreshedExp ?? (s.Selected with { Level = newLevel });
				int ri = s.Roster.FindIndex((CharRow c) => c.Id == s.Selected.Id);
				if (ri >= 0) s.Roster[ri] = s.Selected;
			}
			_log.Write($"DIAG op46-settle id={s.Selected.Id} dungeon={s.DungeonId} clearExp={clearExp} totalExp={newTotalExp} rank={rankPoint} elapsedMs={elapsedMs}");
			// Native result state must be installed before experience/reward projection.
			await SendAsync(stream, s, 0, 34, Packets.PlayResult((ushort)s.Selected.Id, (uint)elapsedMs, rankPoint,CardMembers(s).Select(p=>(ushort)p.Selected.Id).ToArray()), "settle-play34");
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)newLevel, newTotalExp, (ushort)AvailableSp(s, newLevel), (ushort)AvailableTp(s)), "settle-exp37");
            await AdventureEconomyAsync(stream,s,1337,Array.Empty<byte>(),adventureClear,oldLevel46>=100);
			var clearMaterials = s.SpecialRunKind==6
				? CardMembers(s).Select((p,i)=>(i,p.OculusRewards)).ToDictionary(x=>x.i,x=>x.OculusRewards)
				: s.SpecialRunKind==7
					? CardMembers(s).Select((p,i)=>(i,p.ExileRewards)).ToDictionary(x=>x.i,x=>x.ExileRewards)
					: CardMembers(s).Any(p=>p.BlackCrowRewards.Length>0)
						? CardMembers(s).Select((p,i)=>(i,p.BlackCrowRewards)).ToDictionary(x=>x.i,x=>x.BlackCrowRewards)
						: s.SpecialRunKind==10 && CardMembers(s).Any(p=>p.SiroccoRewards.Length>0)
							? CardMembers(s).Select((p,i)=>(i,p.SiroccoRewards)).ToDictionary(x=>x.i,x=>x.SiroccoRewards)
							: s.SpecialRunKind==8 && CardMembers(s).Any(p=>p.OzmaRewards.Length>0)
								? CardMembers(s).Select((p,i)=>(i,p.OzmaRewards)).ToDictionary(x=>x.i,x=>x.OzmaRewards)
								: s.SpecialRunKind==9 && CardMembers(s).Any(p=>p.PreyRewards.Length>0)
									? CardMembers(s).Select((p,i)=>(i,p.PreyRewards)).ToDictionary(x=>x.i,x=>x.PreyRewards)
									: (s.SpecialRunKind==12 || CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId)) && CardMembers(s).Any(p=>p.CosmoFiendRewards.Length>0)
										? CardMembers(s).Select((p,i)=>(i,p.CosmoFiendRewards)).ToDictionary(x=>x.i,x=>x.CosmoFiendRewards)
										: CardMembers(s).Any(p=>p.SpecialRewards.Length>0)
											? CardMembers(s).Select((p,i)=>(i,p.SpecialRewards)).ToDictionary(x=>x.i,x=>x.SpecialRewards)
											: null;
			var clearGroup5 = s.SpecialRunKind==7
				? CardMembers(s).Select((p,i)=>(i,p.ExileTalismanRewards)).ToDictionary(x=>x.i,x=>x.ExileTalismanRewards)
				: null;
			await SendAsync(stream, s, 0, 35, Packets.ClearReward(clearExp,s.CardEquipment,CardMemberSlot(s),s.CardRound!.Rewards,clearMaterials,s.CardRound.Gold,s.CardRound.PaidRewards,SettlementCardRound.PaidCost,clearGroup5,s.KillSummary), "settle-clear35");

            if(s.StellaEncounter)await SendAsync(stream,s,0,280,SummerNative.Stock(),"stella-stock280");
            _log.Write($"DIAG settlement-exp char={s.Selected?.Id} dungeon={s.DungeonId} champion={s.KillSummary.Champion} super={s.KillSummary.SuperChampion} boss={s.KillSummary.Boss} named={s.KillSummary.Named} total={s.KillSummary.Total}");
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "settle-quest561");
			if (newLevel > oldLevel46)
				await SendAsync(stream, s, 0, 21, Packets.QuestList(newLevel, QuestCatalog.GuidanceOffers(s.Selected)), "settle-levelup21");
			await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "settle-fatigue36");
			break;
		}
		case 69:
            if(s.Sirocco?.Finished==true && SiroccoRun.IsTeamMap(s.DungeonId))break;
			if (!s.SettlementPublished || s.Phase != "Dungeon" || s.Season?.Dungeon.NoCards==true || body.Length != 0) break;
			s.CardScrollReady = true;
			await SendAsync(stream, s, 1, 69, new byte[] { 1 }, "settle-scroll69");
			break;
		case 70:
			if (!s.CardScrollReady || s.Phase != "Dungeon" || body.Length != 0) break;
			s.CardLayoutReady = true;
            if(s.FreeCardIndex<0){EnsureCardRound(s);if(s.CardRound!.Deadline==default)s.CardRound.Deadline=DateTimeOffset.UtcNow.AddSeconds(8);s.AutoCardDue=s.CardRound.Deadline;}
            // C70 opens a fresh native card layout; restore this viewer from the full round.
            s.CardRound!.PublishedFree.Remove(s);s.CardRound.PublishedPaid.Remove(s);
            await SendAsync(stream,s,1,70,BuildCardLayout(s),"settle-party-layout70");
            await SendAsync(stream,s,0,261,new byte[]{SettlementOptions(s)},"settle-options261");
            if(s.CardRound!.FreeOwners.Count>0||s.CardRound.PaidOwners.Count>0)await SendCardOwnersAsync(stream,s);
			break;
        case 71:
            if(s.Season?.Dungeon.NoCards==true)break;
            await SelectSettlementCardAsync(stream,s,body);
            break;
		case 72:
            s.InteractionTraceCounts.TryGetValue(72,out int choiceTrace);if(choiceTrace<12){s.InteractionTraceCounts[72]=choiceTrace+1;_log.Write($"DIAG settlement-choice char={s.Selected?.Id} body={Convert.ToHexString(body)} published={s.SettlementPublished} card={s.FreeCardClaimed}");}
            if(s.SettlementPublished&&s.CardLayoutReady&&s.Phase=="Dungeon"&&!s.FreeCardClaimed){if(!await ClaimFreeCardAsync(stream,s,"continue")){await SendAsync(stream,s,1,72,new byte[]{0,22,0,body.Length>1?body[1]:(byte)0},"card-full72");break;}await SendCardOwnersAsync(stream,s);}
            if(s.DungeonId==100000151u&&s.Phase=="Dungeon"&&s.SettlementPublished&&body.Length is 2 or 3&&body[0] is 1 or 2&&body[1]==0){
             if(!CanRetryGuide(s)){_log.Write($"wisdom retry denied fatigue={CharStore.GetFatigue(s.Selected)} stones={CharStore.WisdomStoneCount(s.Selected)}");await SendAsync(stream,s,1,72,new byte[]{0,4,0,0},"wisdom-retry-rejected72");break;}
             if(body[0]==2){if(body.Length==3&&body[2]==1)await SendAsync(stream,s,1,72,new byte[]{1,2,0},"wisdom-retry-preview72");break;}
             byte difficulty=s.DungeonDifficulty;await SendAsync(stream,s,1,72,new byte[]{1,1,0},"wisdom-retry72");s.Phase="Town";
             await SendAsync(stream,s,0,27,new byte[47],"wisdom-retry-selector27");
             var enter=new byte[25];BitConverter.GetBytes(100000151u).CopyTo(enter,0);enter[4]=difficulty;await DispatchAsync(stream,s,remote,16,enter);break;
            }
			if (!s.SettlementPublished || !s.FreeCardClaimed || s.Phase != "Dungeon" ||
				(body.Length != 2 && body.Length != 3) || (body[0] != 1 && body[0] != 2) || body[1] > 3 ||
				(body[0] == 2 && (body.Length != 3 || body[2] != 1))) break;
			if (body[0] == 2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"settle-preview72");break;}
			await SendAsync(stream, s, 1, 72, new byte[] { 1, body[0], body[1] }, "settle-exit72");
			goto case 42; // Native choice ACK followed by the existing town scene teardown.
		case 507:
			if(body.Length==19&&BitConverter.ToUInt32(body,7)==230){await HandlePetSkinUnlockAsync(stream,s,body,true);break;}
            await HandleUseTicketAsync(stream, s, body);
			break;
		case 117:
		{
            // The cinematic terminal, not a premature client boss check, proves this story clear.
            if((s.DungeonId==SirocoStory.Dungeon||s.DungeonId==AwakeningTrial.Dungeon||EnlightenmentScene.IsCurrent(s))&&!s.Op31Sent)break;
			// DIAG fix-settle31: op117 BOSS_DIE_CHECK. The client sends it
			// right after the boss dies (39 bytes, actor at offset 2);
			// S100 replies noti 115 BOSS_DIE_CHECK [1,1,actor] (4 bytes).
			// The client sends op46 even without it, but the confirm is part
			// of the boss-death flow, so answer it.
			ushort bossActor = 0;
			if (body.Length >= 4)
			{
				int off117 = 2;
				bossActor = Wire.ReadU16(body, ref off117);
			}
			_log.Write($"DIAG op117-bossdiecheck id={s.Selected?.Id} dungeon={s.DungeonId} actor={bossActor}");
			await SendAsync(stream, s, 0, 115, new byte[4] { 1, 1, (byte)(bossActor & 0xFF), (byte)(bossActor >> 8) }, "ack-bossdiecheck115");
			// The boss verification can arrive while loading the next layer.
            var endLayer=StoryEndLayer(s);
            if (bossActor!=0 && bossActor==endLayer.Actor &&
                (s.MapId==endLayer.Boss || s.MapId==endLayer.End) &&
                s.Phase is "Dungeon" or "DungeonSelect" &&
                s.LoadedStoryRooms.Contains(endLayer.Boss) && CurrentPlayer(s)){
                s.LayerBossConfirmed=true;
                await TryClearStorySceneAsync(stream,s,s.SirocoChainQuest);
            }
            if (s.DungeonId != 7115 && TutorialCatalog.IsTutorial(s.DungeonId) && bossActor != 0)
			{
				s.RoomKills.Add(bossActor);
				await CompleteNativeTutorialRoomAsync(stream, s);
			}
			break;
		}
		case 42:
		{
			// fix-card-autoflip-exit: 离开结算界面（回城）时，没翻的免费牌不能丢。
			// 10 秒超时自动翻只在 Phase=="Dungeon" 时触发；这里 Phase 一变成 Town 就再也不会触发。
			await ClaimFreeCardOnExitAsync(stream,s,"exit");
			await TryIssueDamagedCompassMailAsync(s);
            if(s.Ozma!=null)await SyncOzmaMeterAsync(s,"camp");
			if (TutorialCatalog.IsTutorial(s.DungeonId))
			{
				MarkTutorialFinished(s);
			}
			if (s.Anton != null && s.Anton.Visit != null && AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId))
			{
				await AntonAbortVisitAsync(stream, s);
				s.PreDungeonTown = AntonRaidCatalog.WaitingTown;
				s.PreDungeonArea = AntonRaidCatalog.WaitingArea;
				s.PreDungeonX = AntonRaidCatalog.WaitingX;
				s.PreDungeonY = AntonRaidCatalog.WaitingY;
				s.PreDungeonDir = 5;
			}
			uint exitTown;
			uint exitArea;
			int exitX;
			int exitY;
			byte exitDir;
			var bladeExit = TutorialCatalog.IsTutorial(s.DungeonId) ? BladeIntroExit(s) : null;
            if (bladeExit!=null || (s.DungeonId!=7115 && TutorialCatalog.IsTutorial(s.DungeonId)))
            {
                var route=bladeExit ?? TutorialCatalog.Routes.Single(r=>r.Dungeon==s.DungeonId);
                exitTown=(uint)route.Town[0];exitArea=(uint)route.Town[1];exitX=route.Position[0];exitY=route.Position[1];exitDir=5;
            }
            else if (s.DungeonId == 7115)
			{
				exitTown = 38u;
				exitArea = 0u;
				exitX = 1677;
				exitY = 222;
				exitDir = 5;
			}
			else
			{
				// DIAG fix-exit-return: back to the pre-entry position.
				exitTown = s.PreDungeonTown;
				exitArea = s.PreDungeonArea;
				exitX = s.PreDungeonX;
				exitY = s.PreDungeonY;
				exitDir = s.PreDungeonDir;
				_log.Write($"DIAG fix-exit-return id={s.Selected?.Id} dungeon={s.DungeonId} -> town={exitTown} area={exitArea} x={exitX} y={exitY}");
			}
			BladeClearExit(s,ref exitTown,ref exitArea,ref exitX,ref exitY);
			s.Town = exitTown;
			s.Area = exitArea;
			s.X = exitX;
			s.Y = exitY;
			s.Dir = exitDir;
			s.StoryParty = null;
            if(s.Sirocco is {GatesOpen:false,GateProgress:>0} linkRun && SiroccoRun.IsGate(s.DungeonId))
                await ResetDoorSignalAsync(linkRun,LinkedPlayers(s));
            if(s.Prey is {Finished:false} preyRun && PreyRun.IsSkyNest(s.DungeonId))
                preyRun.NestEntered=LinkedPlayers(s).Any(p=>p.PartyId!=s.PartyId && Visiting(p) && PreyRun.IsSkyNest(p.DungeonId));
            s.Phase = "Town";
            s.Season=null;
            await BroadcastRaidMarksAsync(s);
			_log.Write($"DIAG exit-phase id={s.Selected?.Id} phase=Town (exit-dungeon, was Dungeon)");
			byte[] body4 = Packets.UserArea((uint)s.Selected.Id, exitTown, exitArea, exitX, exitY, exitDir);
			_log.Write($"DIAG exit-dungeon id={s.Selected.Id} dungeon={s.DungeonId} -> town={exitTown} area={exitArea} x={exitX} y={exitY}");
			// Shield cleanup clears the dungeon id, so capture the pickup state first.
            bool pickupsSynced=(s.DungeonId is 100000151 or 100002511) &&
                s.GroundDrops.Values.Any(d=>d.Picked && d.Item>0);
            if(Packets.HasMichelleShield(s.DungeonId))
            {
                s.DungeonId=0;s.MapId=0;s.Room=0;s.DungeonEnteredAt=default;s.CooldownPotion=0;
            }
            await SendTownInventoryBeforeAreaAsync(stream, s, "exit-before-area", pickupsSynced);
		await SendAsync(stream, s, 0, 23, body4, "exit-area23");
			await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "exit-precompleted342", compressed: true);
			await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(exitTown, exitArea, (uint)s.Selected.Id, exitX, exitY, exitDir), "exit-areausers24");
			await SendAsync(stream, s, 0, 2086, WatcherInfo(s), "exit-2086");
			await SendAsync(stream, s, 0, 1734, s.Selected!=null?OculusRules.RewardCountsPacket(_store.DisplayDungeonCounts(_store.FindCharacter(s.Selected.Id)??s.Selected,DateTimeOffset.UtcNow),_store.SpecialRewardCountRows(_store.FindCharacter(s.Selected.Id)??s.Selected,DateTimeOffset.UtcNow)):S100LogBytes.ExitOp1734.ToArray(), "exit-1734");
			await SendAsync(stream, s, 0, 345, S100LogBytes.ExitOp345.ToArray(), "exit-345");
			_log.Write($"DIAG exit-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 342, QuestSnapshot(s, s.Selected,s.Town,s.Area), "exit-snapshot342", compressed: true);
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "exit-quest561");
			_log.Write($"DIAG exit-quest21 id={s.Selected?.Id} level={s.Selected?.Level} quests=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.GuidanceOffers(s.Selected)), "exit-questlist21");
			// DIAG fix-exit-avatar: re-send UserInfo on dungeon exit so the client
			// restores avatar (fashion) data cleared on dungeon entry.
			await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "exit-userinfo2-avatar");
			_log.Write($"DIAG fix-exit-avatar id={s.Selected?.Id} resent op2 after exit-dungeon");
			// DIAG fix-exit-avatar2: also flag a re-send on the client's first
			// op31 in town (the op42 op2 above is discarded mid-transition).
			s.NeedTownAvatarResend = true;
			// DIAG fix-exit-avatar3: also raise TownAvatarRefreshPending so
			// CompleteInitialTownAppearanceAsync fires on the client's first
			// heartbeat (op1715) after town entry. That line never ran:
			// TownAvatarRefreshPending is never set true anywhere in the
			// tree (only cleared), so the flag stayed false and the full
			// avatar sequence (op2 637 + op2 549 + avatar inv + pets) was
			// never re-sent. op31 alone is not a reliable trigger — a user
			// who returns to town and just walks around never sends op31.
			// Keep NeedTownAvatarResend (op31 path) as a fallback.
			s.TownAvatarRefreshPending = true;
			_log.Write($"DIAG fix-exit-avatar3 id={s.Selected?.Id} TownAvatarRefreshPending set on exit-dungeon");
			await SendAsync(stream, s, 1, 42, new byte[1] { 1 }, "ack-exit42");
			await PublishWisdomBuffAsync(stream,s);
			await PublishPrionBuffAsync(stream,s);
			if (_specialDispatch.Value != s && s.SpecialRunKind == 7 && s.Exile != null)
			{
				s.Exile.ActiveDungeon = 0;
				s.Exile.ActiveBattle = Guid.Empty;
				await SendExileProgressAsync(stream, s);
				await SendExileCounts1947Async(stream, s);
				if (s.Exile.Phase == ExileRun.PhaseCompleted)
				{
					s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Exile = null;
				}
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 11 && s.BlackCrow != null)
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.BlackCrow = null;
				await SendAsync(stream, s, 0, 2002, BuildBlackCrowState2002(0), "blackcrow-state2002-exit");
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 10 && s.Sirocco != null && (s.Sirocco.Finished || s.Sirocco.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Sirocco = null;
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 8 && s.Ozma != null && (s.Ozma.Finished || s.Ozma.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Ozma = null;
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 9 && s.Prey != null && (s.Prey.Finished || s.Prey.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.Prey = null;
				await SendDungeonCountsAsync(stream, s);
			}
			else if (_specialDispatch.Value != s && s.SpecialRunKind == 12 && s.CosmoFiend != null && (s.CosmoFiend.Finished || s.CosmoFiend.Failed))
			{
				s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0; s.CosmoFiend = null;
				await SendDungeonCountsAsync(stream, s);
			}
			break;
		}
        case 12:
            await HandlePartyCreateAsync(stream,s,body);
            break;
        case 13:
            await HandlePartyLeaveAsync(stream,s,body);
            break;
		case 166:
		{
			List<(uint, int, int)> members = (from m in _parties.Members(s.PartyId)
				select (m.Item2, X: s.X, Y: s.Y)).ToList();
			await SendAsync(stream, s, 0, 153, Packets.PartyRealtime(s.PartyId, members), "party-realtime153");
			break;
		}
        case 1833: case 1834: case 1835:
            await HandleConquestAsync(stream,s,op,body);break;
        case 1406: case 1491: case 1800: case 1801: case 1805:
            await AdventureEconomyAsync(stream,s,op,body);
            break;
        case 781: case 782: case 783:
                await HandleWeeklyDungeonsAsync(stream,s,op,body);
                break;
            case 1015: case 1016: case 1017: case 1018:
                await HandleCollectBoxAsync(stream,s,op,body);
                break;
            case 100: await RenamePetAsync(stream,s,body); break;
            case 430: await HandleForgeWeaponAsync(stream,s,body); break;
            case 451: await ChangeAvatarOptionAsync(stream,s,body); break;
            case 1395: case 1468: case 1469: case 1470:
            await SendAdventureAsync(stream,s,op,body);
            break;
		case 1430:
		{
			var candidate = s.PendingAdventureName;
            s.PendingAdventureName = null;
            int off9 = 0;
			int num38 = (int)Wire.ReadU32(body, ref off9);
			if (num38 < 0 || off9 + num38 > body.Length)
			{
				await SendAsync(stream, s, 1, 1430, Packets.Fail(1), "fail-check-name1430");
				break;
			}
			string text5 = Encoding.GetEncoding(54936).GetString(body, off9, num38);
			if (s.Authed && s.Selected == null && candidate is {} match &&
                match.Account == s.Account && match.Name == text5 && off9 + num38 == body.Length)
                s.PendingAdventureName = (s.Account, text5, true);
            _log.Write("check-name1430 account=" + s.Account + " name=" + text5);
			List<byte> list8 = new List<byte> { 1 };
			Wire.PutU32(list8, (uint)num38);
			list8.AddRange(Encoding.GetEncoding(54936).GetBytes(text5));
			await SendAsync(stream, s, 1, 1430, list8.ToArray(), "ack-check-name1430");
			break;
		}
		case 1436:
		{
			s.PendingAdventureName = null;
            int off7 = 0;
			int num31 = (int)Wire.ReadU32(body, ref off7);
			if (num31 < 0 || off7 + num31 > body.Length)
			{
				await SendAsync(stream, s, 1, 1436, Packets.Fail(1), "fail-check-name");
				break;
			}
			string text4 = Encoding.GetEncoding(54936).GetString(body, off7, num31);
			if (s.Authed && s.Selected == null && !string.IsNullOrEmpty(s.Account) &&
                num31 is > 0 and <= 16 && off7 + num31 == body.Length &&
                !string.IsNullOrWhiteSpace(text4) && !text4.Any(char.IsControl) &&
                Encoding.GetEncoding(54936).GetBytes(text4).AsSpan().SequenceEqual(body.AsSpan(off7)))
                s.PendingAdventureName = (s.Account, text4, false);
            _log.Write("check-adventure-group-name account=" + s.Account + " name=" + text4);
			List<byte> list6 = new List<byte> { 1 };
			Wire.PutU32(list6, (uint)num31);
			list6.AddRange(Encoding.GetEncoding(54936).GetBytes(text4));
			await SendAsync(stream, s, 1, 1436, list6.ToArray(), "ack-check-name1436");
			break;
		}
        case 684:
        {
            // V34 sends the character name here before C5. Only C1436/C1430
            // followed by character selection may initialize an adventure group.
            if (body.Length < 4 || BitConverter.ToUInt32(body,0) != (uint)(body.Length - 4))
            {
                await SendAsync(stream,s,1,684,Packets.Fail(1),"invalid-character-name684");
                break;
            }
            await SendAsync(stream,s,1,684,new byte[]{1},"ack-character-name684");
            break;
        }
		case 1715:
            await FestivalClockAsync(stream,s);
            await PublishPrionBuffAsync(stream,s);
            await SendRaidClockAsync(s,DateTimeOffset.UtcNow,force:false);
            if(s.Phase=="Town"&&IsOculusChannel(s))await SendDungeonCountsAsync(stream,s,false);
			if (body.Length >= 16)
			{
				await SendAsync(stream, s, 1, 1715, new byte[5]
				{
					1,
					body[13],
					body[14],
					body[15],
					0
				}, "heartbeat1715");
                await CompleteEntryQuestSyncAsync(stream, s);
                if(s.AdventureRegionDay>0 && s.Selected!=null && s.Phase=="Town" &&
                   s.AdventureRegionDay!=AdventureLedger.Day(DateTimeOffset.UtcNow))
                    await SendAdventureRegionsAsync(stream,s);
                if(s.ConquestWake>0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds()>=s.ConquestWake)await RefreshConquestAsync(stream,s);
			}
			break;
		case 585:
		{
			if (s.Account != null)
			{
				break;
			}
			string text = ((body.Length >= 20) ? Encoding.ASCII.GetString(body, 8, 12) : "");
			_log.Write("DIAG op585 mac=" + text + " remote=" + remote);
			string handoffAccount = "";

			bool handoffTaken = _handoff != null && _handoff.TryTake(text, remote, out handoffAccount);
			if (handoffTaken)
			{
                s.Mac = text;
				s.LauncherAccount = s.Account = handoffAccount;
                s.ChannelReconnect = true;
				s.Authed = true;
				TakeAdventureHandoff(s);
                _store.EnsureAccount(handoffAccount);
				// Channel switch: the new session never receives op8, so the
				// roster must be inherited here (S100: new session inherits
				// roster only). Without this, op4 select fails with
				// num32(0) >= Roster.Count(0).
				s.Roster = CharStore.OrderRoster(_store.ListCharacters(handoffAccount));
				_log.Write($"DIAG roster-inherited-from-handoff account={handoffAccount} chars={s.Roster.Count}");
				_log.Write($"DIAG session-account mid={handoffAccount} remote={remote} mac={text} from=channel-handoff");
				break;
			}
            var loginPeer = s.IsLoopback && stream is NetworkStream loginStream
                ? LocalLaunch.Peer(loginStream.Socket) : null;
            string account = "";
            var match = _pending?.Take(text, remote, loginPeer, out account) ?? AuthPending.Match.Missing;
            if (match is AuthPending.Match.Direct or AuthPending.Match.Roaming)
            {
                s.Mac = text;
				s.LauncherAccount = s.Account = account;
				s.Authed = true;
				_store.EnsureAccount(account);
				string source = match == AuthPending.Match.Roaming ? "launcher-login-roaming" : "pending-login-by-mac";
				_log.Write($"DIAG session-account mid={account} remote={remote} mac={text} from={source}");
				break;
			}
            _log.Write($"DIAG session-account rejected remote={remote} reason={match}");
            string notice = match switch
            {
                AuthPending.Match.Ambiguous => "同一设备有多个登录请求，请分别重新登录。",
                _ => "登录验证已失效，请退出游戏后从登录器重新登录。"
            };
            await SendAsync(stream, s, 0, 488, CrystalNotice488(notice), "login-rejected488");
            break;
        }
        case 60:
        case 61:
        case 118:
        case 119:
        case 136:
        case 290:
            await HandleContactAsync(stream,s,op,body);
            break;
        case 1676:
            await HandleFriendRefreshAsync(stream,s,body);
            break;
        case 798:
            await HandleRequestUserChannelAsync(stream,s,body);
            break;
        case 1431:
        case 1432:
        case 1433:
        case 1434:
        case 1435:
        case 1675:
            await HandleAccountFriendAsync(stream,s,op,body);
            break;
        case 379:
            if(body.Length<=16)await ListTownPartiesAsync(stream,s);
            break;
        case 105:
            await ListTownPartiesAsync(stream,s);
			await SendAsync(stream, s, 0, 9, NativePartyInfo(s), "party-info9");
			break;
		case 439:
        {
            if (!CurrentPlayer(s) || !CharStore.ValidCharacterOptions(body)) break;
            var selected = s.Selected!;
            var previous = CharStore.CharacterOptions376(selected);
            if (body.AsSpan().SequenceEqual(previous)) break;
            var savedOptions = _store.SaveCharacterOptions439(selected,body);
            if (savedOptions != null) {
                s.Selected=savedOptions;
                int slot=s.Roster.FindIndex(c=>c.Id==savedOptions.Id);
                if(slot>=0)s.Roster[slot]=savedOptions;
                var changed=Enumerable.Range(0,256).Where(i=>BitConverter.ToUInt16(previous,4+i*2)!=BitConverter.ToUInt16(body,4+i*2)).ToArray();
                _log.Write($"DIAG char-options439 id={selected.Id} changedWords={changed.Length} offsets={string.Join(",",changed.Take(12))}");
            }
            break;
        }
        case 197:
        case 198:
        case 368:
        case 1932:
            await SaveMenuAsync(stream,s,op,body);
			break;
		case 295:
			await HandleRosterLayoutAsync(stream,s,body);
			break;
		case 18:
			await HandleDeleteItemAsync(stream, s, body);
			break;
		case 22:
			await HandleSellAsync(stream, s, body);
			break;
		case 236:
        case 603:
            await HandleShopRepairAsync(stream,s,op,body);
            break;
        case 590:
        case 591:
        case 592:
        case 593:
            await HandleNativeShopAsync(stream,s,op,body);
            break;
        case 235:
		case 26:
			var previousDisassembly=s.Selected;
            await HandleDisassembleAsync(stream, s, body, op);
            if(previousDisassembly!=null && previousDisassembly!=s.Selected &&
                CharStore.GetInventory(previousDisassembly).Any(i=>EpicPieceCN.Material(i.ItemId)!=0))
                await SyncEpicPiecesAsync(previousDisassembly.AccountId);
			break;
        case 595: // S100 (same numbering family as C507 / N528)
        case 604 when s.Phase=="Town" && body.Length>=7 && body[0]==0 && body.Length==4+3*body[3]: // alternate V34 command table
            await UpgradeMonsterCardAsync(stream,s,op,body);
            break;
        case 47:
            await SendAsync(stream,s,1,op,[0,19,0,body.Length==12?body[4]:(byte)0],"drop-to-ground-denied");
            break;
		case 95:
			await HandleMailboxExtractAsync(stream, s, body);
			break;
		case 96:
			await HandleMailboxOpenAsync(stream, s, body);
			break;
		case 134:
			await HandleMailboxChangeStateAsync(stream, s, body);
			break;
		case 393:
			await HandleUnsealAsync(stream, s, body);
			break;
		case 182:
			await HandleAuctionAskPriceAsync(stream, s, body);
			break;
		case 183:
			await HandleAuctionRegisterAsync(stream, s, body);
			break;
		case 184:
			await HandleAuctionCancelAsync(stream, s, body);
			break;
		case 185:
			await HandleAuctionBidAsync(stream, s, body);
			break;
		case 186:
			await HandleAuctionSearchByItemAsync(stream, s, body);
			break;
		case 187:
			await HandleAuctionSearchAllAsync(stream, s, body);
			break;
		case 188:
			await HandleAuctionMyListingsAsync(stream, s, body);
			break;
		case 189:
			await HandleAuctionMyBidsAsync(stream, s, body);
			break;
		case 190:
			await HandleAuctionMyHistoryAsync(stream, s, body);
			break;
		case 334:
			await HandleAuctionBuyAsync(stream, s, body);
			break;
		case 897:
			await HandleCharacterServiceRequestAsync(stream, s, body);
			break;
        case 1498: case 1499: case 1774: case 1775: case 1294: case 1296: case 1297: case 1298:
            await GuildExtrasAsync(stream,s,op,body);
            break;
        case 17:
			await HandleGuildChatAsync(stream, s, body);
			break;
		case 67: case 68: case 73: case 126: case 140: case 151: case 152: case 153: case 154: case 155: case 156: case 158:
		case 224: case 247: case 248: case 249: case 261: case 262: case 265: case 303: case 339: case 346: case 348: case 349: case 350:
		case 351: case 352: case 365: case 731: case 732: case 733: case 734: case 735: case 736: case 737: case 753: case 824:
		case 1445: case 1446: case 1447: case 1761: case 1762:
			await HandleClientGuildAsync(stream, s, op, body);
			break;
		case 863:
			await HandleSequentialDungeonInfoAsync(stream, s, body);
			break;
        case 1353:
            await SendRaidInfoAsync(stream,s,body);
            break;
		case 1361:
			await SendAsync(stream, s, 1, 1361, Packets.Ack(), "raid-entrance-ack1361");
			await SendRaidEntranceInfoAsync(stream, s);
			break;
		case 662:
		case 663:
		case 667:
		case 668:
		case 669:
		case 670:
		case 696:

			if (op == 669 && ModernRun(s) == null &&
                (body.Length != 4 || !await RestoreRaidSeatAsync(s, BitConverter.ToUInt32(body, 0))))
            {
                await SendAsync(stream, s, 1, op, Packets.Fail(20), "raid-rejoin-denied669");
                break;
            }
            // Raid ops (shared S4 raid protocol): Ozma (kind 8) and Prey (kind 9).
			// In-run ops route by active run; op 667 creation routes by channel
			// (Ozma channel 109 -> Ozma, otherwise Prey if the player holds the
			// Prey ticket — the client only sends 667 from a raid channel UI).
			if (s.Prey != null) { if (await HandlePreyRaidAsync(stream, s, remote, op, body)) break; break; }
			if (s.CosmoFiend != null) { if (await HandleCosmoFiendWarAsync(stream, s, remote, op, body)) break; break; }
			if (s.Sirocco != null) { if (await HandleSiroccoRaidAsync(stream, s, remote, op, body)) break; break; }
			if (op == 667 && IsSpecialChannel(s, 115) && await HandleCosmoFiendWarAsync(stream, s, remote, op, body)) break;
			if (op == 667 && IsSpecialChannel(s, 114) && await HandlePreyRaidAsync(stream, s, remote, op, body)) break;
			if (op == 667 && IsSpecialChannel(s, 113) && await HandleSiroccoRaidAsync(stream, s, remote, op, body)) break;
			if (op == 667 && IsSpecialChannel(s, 109) && await HandleOzmaRaidAsync(stream, s, remote, op, body)) break;
			if (op == 667 && s.Ozma == null && !IsSpecialChannel(s, 109) && await HandleSiroccoRaidAsync(stream, s, remote, op, body)) break;
			if (op == 667 && s.Ozma == null && !IsSpecialChannel(s, 109) && await HandlePreyRaidAsync(stream, s, remote, op, body)) break;
			if (op == 667 && s.Ozma == null && !IsSpecialChannel(s, 109) && await HandleCosmoFiendWarAsync(stream, s, remote, op, body)) break;
			if (await HandleOzmaRaidAsync(stream, s, remote, op, body)) break;
			break;
		default:
			_log.Write($"game unknown opcode={op} from={remote} account={s.Account ?? "-"} body={body.Length} (no reply)");
			break;
		case 38:
            if(s.Phase=="Dungeon" && !s.PlayerDead && !s.SettlementStarted &&
               body.Length>=15 && (body.Length-15)%161==0)
            {
                ushort castSkill=BitConverter.ToUInt16(body,1);
                if(IsBladeSongChar(s.Selected) && castSkill is 297 or 300 &&
                   SkillsForClient(s).TryGetValue(castSkill,out var bladeCast) && bladeCast.Level>0)
                    await BladeFactAsync(stream,s,cast:castSkill);
                if(CurrentPlayer(s) && s.Selected!=null && SkillBranches.AwakeningStage(s.Selected.Job,castSkill)>0)
                    await GrowthBoosterFactAsync(stream,s,cast:castSkill);
            }
            await HandleGaleBuffAsync(stream,s,body);
            break;
		case 433:
		case 1256:
		case 1270:
		case 1314:
		case 1929:
		case 1957:
		case 1959:
			break;
		}
	}

	public static bool SharesTown(GameSession a, GameSession b)
	{
        if(a.Town==8&&(a.GuildInstance==0||a.GuildInstance!=b.GuildInstance))return false;
        // The same Seria interior has different town/area IDs on special
        // channels (e.g. Evildom 67/0). Party membership never shares a room.
        if (SeriaExits.ContainsKey((a.Town, a.Area)) || SeriaExits.ContainsKey((b.Town, b.Area))) return false;
		if (a != b && a.Selected != null && b.Selected != null && a.Stream != null && b.Stream != null && a.Phase == "Town" && b.Phase == "Town" && a.GamePort == b.GamePort && a.Town == b.Town)
		{
			return a.Area == b.Area;
		}
		return false;
	}

	public static byte[] TownAreaUsers(GameSession owner, IEnumerable<GameSession> others)
	{
		GameSession[] array = (from s in new GameSession[1] { owner }.Concat(others)
			where s.Selected != null
			select s).ToArray();
		List<byte> list = new List<byte>();
		Wire.PutU32(list, owner.Town);
		list.Add((byte)owner.Area);
		Wire.PutU16(list, checked((ushort)array.Length));
		GameSession[] array2 = array;
		foreach (GameSession gameSession in array2)
		{
			Wire.PutU16(list, checked((ushort)gameSession.Selected.Id));
			Wire.PutU16(list, (ushort)gameSession.X);
			Wire.PutU16(list, (ushort)gameSession.Y);
			list.Add(gameSession.Dir);
			list.Add(0);
			list.Add(1);
		}
		return list.ToArray();
	}

	// Channel reconnect can queue a zero C35 before the scene has loaded.
    private static bool IsTownEntryPlaceholder(GameSession s, ushort op, byte[] body) =>
        s.Phase == "Town" && (s.TownPeerPositionDeadline != 0 || s.ChannelEntryAreaPending) &&
        ((op == 35 && body.Length == 7) || (op == 623 && body.Length == 13)) &&
        BitConverter.ToUInt32(body, 0) == 0;

    private async Task SyncTownPresenceAsync(GameSession source, ushort op, byte[] body, bool disconnected = false)
	{
		await _townGate.WaitAsync();
		try
		{
			// Dispatch has already applied C35/C623. Publish its coordinates once in N24.
            bool movement = (op == 35 && body.Length == 7) || (op == 623 && body.Length == 13);
            movement &= !IsTownEntryPlaceholder(source, op, body);
            bool landing = source.TownPeerPositionDeadline != 0 && movement && source.Phase == "Town";
            if (source.TownPeerPositionDeadline != 0 && (landing || disconnected || source.Phase != "Town" ||
                Environment.TickCount64 >= source.TownPeerPositionDeadline))
            {
                source.TownPeerPositionDeadline = 0;
                if (!disconnected && source.Phase == "Town")
                    _log.Write($"DIAG town-handoff-position char={source.Selected?.Id} x={source.X} y={source.Y} op={op} fallback={!landing}");
            }
            if (disconnected)
			{
				RemoveTownView(source);
			}
            var sessions=await RefreshTownViewsLockedAsync(source,op);
			if (disconnected || landing || !movement || source.Phase != "Town" || source.Selected == null)
			{
				return;
			}
			List<byte> move = new List<byte>();
			Wire.PutU16(move, (ushort)source.Selected.Id);
			move.AddRange(body.AsSpan(0, 7).ToArray());
			foreach (GameSession item2 in sessions.Where((GameSession s) => SharesTown(source, s)))
			{
				await SendToSessionAsync(item2, 0, 22, move.ToArray(), $"town-peer-position22 char={source.Selected.Id} to={item2.Selected.Id}");
			}
		}
		finally
		{
			_townGate.Release();
		}
	}

    private async Task<GameSession[]> RefreshTownViewsLockedAsync(GameSession source,ushort op)
    {
			GameSession[] sessions = (from s in _online.Values.Distinct()
				where s.Selected != null && s.Stream != null
				select s).ToArray();
			PlanTownRobots(sessions);
			foreach (GameSession target in sessions)
			{
				if (target.Phase != "Town")
				{
					RemoveTownView(target);
					continue;
				}
				GameSession[] peers = sessions.Where((GameSession s) => s.TownPeerPositionDeadline == 0 && SharesTown(target, s))
                    .Concat(VisibleRobots(target).Select(bot=>bot.Actor)).ToArray();
				_townViews.TryGetValue(target, out TownView value);
				HashSet<int> ids = peers.Select((GameSession s) => s.Selected.Id).ToHashSet();
				bool flag = target == source;
				if (flag)
				{
					bool flag2;
					switch (op)
					{
					case 36:
					case 42:
					case 120:
					case 132:
					case 143:
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = flag2;
				}
				bool reload = flag;
				reload |= value != null && (value.Town != target.Town || value.Area != target.Area || value.Port != target.GamePort);
				HashSet<int> known = value?.Peers ?? new HashSet<int>();
				bool refreshOzmaMembers=false;
                foreach (int item in known.Except(ids))
				{
					List<byte> list = new List<byte>();
                    // N6 erases the raid identity on V34. A different squad on the
                    // same flight can move to another deck or land without logging out.
                    // N24 removes its town sprites, N571 and N752 carry raid state.
                    if(target.Prey is {Flight:not null,Finished:false,Failed:false} flight &&
                        _online.TryGetValue(item,out var raider) && raider.PartyId!=target.PartyId &&
                        LivePreyMember(raider,flight,target.GamePort)){
                        target.KnownTownActors.TryRemove(item,out _);
                        continue;
                    }
                    // N6 means exit game on V34. A live squadmate walking to the
                    // next raid area stays in the party and keeps the same relay.
                    // N24 updates visibility. Replay N2 on reunion, never N9/N11.
                    if (_online.TryGetValue(item,out var moved) && moved.Phase=="Town" &&
                        moved.Stream!=null && moved.Selected?.Id==item && SameActiveParty(target,moved) &&
                        target.Anton!=null && ReferenceEquals(target.Anton,moved.Anton) &&
                        IsAnyRaidChannel(target) && (moved.Town!=target.Town || moved.Area!=target.Area))
                    {
                        target.KnownTownActors.TryRemove(item,out _);
                        if(moved==source)
                            await SendToSessionAsync(target,0,23,Packets.UserArea((uint)item,moved.Town,moved.Area,moved.X,moved.Y,moved.Dir),
                                $"raid-peer-area23 char={item} to={target.Selected.Id}");
                        _log.Write($"DIAG raid-peer-area viewer={target.Selected.Id} peer={item} party={target.PartyId} keep-relay");
                        continue;
                    }
                    Wire.PutU16(list, (ushort)item);
					await SendToSessionAsync(target, 0, 6, list.ToArray(), $"town-peer-leave6 char={item} to={target.Selected.Id}");
                    // Always drop the cached actor on leave, even for a party member:
                    // the client clears the actor on op6, so a reunion must replay op2.
                    // (2026-11-29 room-switch fix: same-party exemption kept the actor
                    // cached and op2 was skipped on reunion, leaving the peer invisible.)
                    if (_online.TryGetValue(item,out var departed) && SameActiveParty(target,departed))
                    {
                        _log.Write($"DIAG town-peer-replay id={target.Selected.Id} peer={item} party={target.PartyId}");
                        await SendTownPeerInfoAsync(target, departed);
                        await RefreshPartyEndpointsAsync(target, includeHosts: false);
                        await SendToSessionAsync(target, 0, 9, NativePartyInfo(target, refresh: true), $"party-keep9 self={target.Selected.Id} peer={item}");
                        target.LastUdpHostSlot = byte.MaxValue;
                        await SendPartyHostAsync(target, _parties.Members(target.PartyId));
                    }
                    if(target.Ozma is {Link.Team:true} oz && oz.Link.Seats.ContainsKey(item))
                    {
                        // N6 also removes the actor used by the raid roster. N752 carries
                        // a state byte only. Restore the identity of a live raider, not
                        // a town position, party host, or a second participation event.
                        if(departed!=null && !SameActiveParty(target,departed) &&
                           !oz.Finished && !oz.Failed && BattleMember(target,oz,target.GamePort) &&
                           BattleMember(departed,oz,target.GamePort) && Visiting(departed))
                        {
                            await SendTownPeerInfoAsync(target,departed);
                            _log.Write($"DIAG ozma-identity2 viewer={target.Selected.Id} peer={item} after=leave6");
                        }
                        refreshOzmaMembers=true;
                    }
                    target.KnownTownActors.TryRemove(item,out _);
				}
				if(refreshOzmaMembers && target.Ozma is { } raid)await SyncRaidMarksAsync(target,raid,replay:true);
                foreach (GameSession peer in peers.Where((GameSession s) => reload || !known.Contains(s.Selected.Id)))
				{
                    if (!SameActiveParty(target,peer) || !target.KnownTownActors.ContainsKey(peer.Selected.Id))
                        await SendTownPeerInfoAsync(target,peer);
                    if(peer.DisassemblyShop is {} shop && shop.Visible(peer))
                        await SendToSessionAsync(target,0,525,shop.Opened(peer.Selected),"peer-shop525");
				}
				if ((reload || !known.SetEquals(ids)) && (ids.Count > 0 || known.Count > 0))
				{
					await SendToSessionAsync(target, 0, 24, TownAreaUsers(target, peers), $"town-peers24 self={target.Selected.Id} peers=[{string.Join(",", ids)}] port={target.GamePort}");
				}
				_townViews[target] = new TownView(target.Town, target.Area, target.GamePort, ids);
			}
            return sessions;
	}
}


















