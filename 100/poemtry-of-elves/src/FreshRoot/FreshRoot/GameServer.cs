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

	private readonly CharStore _store;

	private readonly ConcurrentDictionary<int, GameSession> _online = new ConcurrentDictionary<int, GameSession>();

	private readonly FileLog _log;

	private readonly PartyHub _parties = new PartyHub();

	private int _peerCounter;

    private int _peerHandshakeSamples;

	private readonly AuthPending? _pending;
	private readonly ChannelTable? _table;
	private readonly ChannelHandoff? _handoff;

	private readonly SemaphoreSlim _townGate = new SemaphoreSlim(1, 1);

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

	private void RegisterOnline(GameSession s)
	{
		if ((object)s.Selected != null)
		{
			if (!string.Equals(s.Selected.AccountId, s.Account, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("Selected character does not belong to the authenticated account");
			}
			if (!_online.TryAdd(s.Selected.Id, s) && (!_online.TryGetValue(s.Selected.Id, out GameSession value) || value != s))
			{
				throw new InvalidOperationException("Character already has an active session; close the old client before logging in again");
			}
			_log.Write($"DIAG online-character account={s.Account} char={s.Selected.Id} port={s.GamePort}");
		}
	}

	private void UnregisterOnline(GameSession s)
	{
		foreach (KeyValuePair<int, GameSession> item in _online)
		{
			if (item.Value == s)
			{
				_online.TryRemove(item.Key, out GameSession _);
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

	public async Task RunAsync(TcpListener listener, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			TcpClient client;
			try
			{
				client = await listener.AcceptTcpClientAsync(ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			HandleAsync(client, ct);
		}
	}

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
					int peerId = (session.Peer = Interlocked.Increment(ref _peerCounter));
					session.IsLoopback = IPAddress.IsLoopback(((IPEndPoint)client.Client.RemoteEndPoint).Address);
					session.Account = null;
					session.Authed = false;
					await SendAsync(stream, session, 1, 1, Packets.LoginBody(peerId, _cfg.PublicAddress, _cfg.RelayPort), "login54-connect");
					while (!ct.IsCancellationRequested)
					{
						byte[] incomingFrame = await Wire.ReadClientFrameAsync(stream, ct);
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
						_log.LogOp("C2S", "game", op, body.Length, "from=" + remote + " account=" + (session.Account ?? "-"));
						await RefreshDailyFatigueAsync(stream,session);
                        TracePlayerInteraction(session, op, body);
                        await DispatchAsync(stream, session, remote, op, body);
                    await CompleteInitialTownAppearanceAsync(stream, session, op);
						await SyncTownPresenceAsync(session, op, body);
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is OperationCanceledException || ex is InvalidDataException) ? true : false)
				{
					_log.Write($"game session closed {remote} account={session.Account ?? "-"} {ex.Message}");
				}
				catch (Exception ex2)
				{
					_log.Write($"DIAG game session handler error {remote} account={session.Account ?? "-"} {ex2.GetType().Name}: {ex2.Message}");
				}
			}
			finally
			{
				session.Stream = null;
                await ClearPartyOnDisconnectAsync(session);
				UnregisterOnline(session);
				await SyncTownPresenceAsync(session, 0, Array.Empty<byte>(), disconnected: true);
			}
		}
	}

	private async Task SendAsync(Stream stream, GameSession s, byte cls, ushort op, byte[] body, string what, bool compressed = false)
	{
		await s.SendLock.WaitAsync();
		try
		{
			ushort num = (ushort)((!compressed) ? s.Seq++ : 0);
			byte[] array = Wire.EncodeServer(cls, op, num, body, compressed);
			_log.LogOp("S2C", "game", op, body.Length, what + (compressed ? " compressed seq=0" : $" seq={num}"));
			await stream.WriteAsync(array);
		}
		finally
		{
			s.SendLock.Release();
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

    private async Task SendPartyHostAsync(GameSession target, List<(string, uint)> members)
    {
        byte slot = HostSlotFor(target, members);
        if (target.LastUdpHostSlot == slot) return;
        target.LastUdpHostSlot = slot;
        await SendToSessionAsync(target, 0, 26, PartyUdp.BuildHost26(slot), "udp-host-26");
    }

	private static bool SameUdpContext(GameSession a, GameSession b)
	{
		bool flag = a.Phase == "Dungeon";
		bool flag2 = b.Phase == "Dungeon";
		if (flag != flag2)
		{
			return false;
		}
		if (flag && a.DungeonId != b.DungeonId)
		{
			return false;
		}
		return true;
	}

	private byte HostSlotFor(GameSession target, List<(string Account, uint CharId)> members)
	{
		byte b = 0;
		while (b < members.Count && b <= 3)
		{
			uint item = members[b].CharId;
			if (_online.TryGetValue((int)item, out GameSession value) && SameUdpContext(target, value))
			{
				return b;
			}
			b++;
		}
		return 0;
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
		_log.Write($"DIAG tutorial-finished char={updated.Id} name={updated.Name} account={s.Account}");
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
		return (int)Math.Max(0L, CharStore.TotalSpForLevel(level) - (((object)s.Selected == null) ? 0 : CharStore.GetSpSpent(s.Selected)));
	}

	private static List<(int Slot, int Skill, int Level)> SkillList(GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return Packets.DefaultSkills.Select(((ushort Slot, uint Skill, ushort Level) d) => ((int, int, int))(d.Slot, (int)d.Skill, d.Level)).ToList();
		}
		return (from kv in CharStore.GetSkills(s.Selected)
			orderby kv.Value.Slot
			select (Slot: kv.Value.Slot, Key: kv.Key, Level: kv.Value.Level)).ToList();
	}

	private async Task SendRosterAsync(Stream stream, GameSession s)
	{
		s.Roster = _store.ListCharacters(s.Account);
		await SendAsync(stream, s, 0, 2, Packets.Roster(s.Roster), "roster");
		await SendAsync(stream, s, 0, 108, Convert.FromHexString("789C6361286064644002C1CC28DCCD9C28DC2DA85C06004EAC0249"), "roster-burst108", compressed: true);
		await SendAsync(stream, s, 0, 1588, Convert.FromHexString("0000FFFFFFFF000000"), "roster-burst1588");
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
		await SendAsync(stream, s, 0, 1767, Convert.FromHexString("00000000"), "roster-burst1767");
	}

	private static void FillMode0Shoulder(byte[] b, GameSession s)
	{
		if ((object)s.Selected != null)
		{
			(int, uint) tuple = CharStore.GetEquipment(s.Selected).FirstOrDefault(((int EquipSlot, uint ItemId) e) => e.EquipSlot == 12);
			if (tuple.Item2 != 0)
			{
				Array.Copy(BitConverter.GetBytes(tuple.Item2), 0, b, 487, 4);
			}
		}
	}

	private static byte[] FillTownAvatarSummary(byte[] packet, GameSession session)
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
            if (((item.EquipSlot >= 0 && item.EquipSlot <= 10) || item.EquipSlot == 24) && item.ItemId != 0)
                avatars[CharStore.ActorSlotForEquipSlot(item.EquipSlot)] = item.ItemId;
        foreach (var item in CharStore.GetWornAvatars(session.Selected))
            if (item.Slot >= 0 && item.Slot <= 11 && item.ItemId > 0 && item.ItemId < uint.MaxValue)
                avatars[item.Slot] = (uint)item.ItemId;
        for (int slot = 0; slot <= 11; slot++)
            BitConverter.GetBytes(avatars.TryGetValue(slot, out uint item) ? item : uint.MaxValue)
                .CopyTo(packet, rows + slot * 25 + 1);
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

    private static byte[] FillActorName(byte[] packet, GameSession session)
    {
        if (session.Selected == null) return packet;
        if (packet.Length < 151) throw new InvalidDataException("Truncated actor name header");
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

    private byte[] UserInfo637For(GameSession s, byte phase)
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
        array = FillTownAvatarSummary(array, s);
        if(s.Selected!=null)array=PetInventory.Scene(array,s.Selected);
		_log.Write($"DIAG userinfo637 id={num} level={value} phase={phase} name={s.Selected?.Name}");
		return FillActorName(array, s);
	}

	private byte[] DungeonUserInfo637For(GameSession s)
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
		_log.Write($"DIAG dungeon-userinfo637 id={num} level={value} name={s.Selected?.Name}");
		return FillActorName(array, s);
	}

	private byte[] DungeonUserInfo549For(GameSession s)
	{
		IReadOnlyList<(int, uint)> readOnlyList = (((object)s.Selected == null) ? CharStore.StarterEquipmentForJob(0) : CharStore.GetEquipment(s.Selected));
		List<(int, int)> list = Mode1SkillsFor(s);
		ulong num = (((object)s.Selected == null) ? 0 : CharStore.GetExp(s.Selected));
		byte[] array = Packets.Mode1Dynamic(readOnlyList, list, num, S100LogBytes.DungeonOp2_549, ((object)s.Selected == null) ? null : CharStore.GetWornAvatars(s.Selected));
        FillUserChannel(array, s);
		if(s.Selected!=null)array=PetInventory.Actor(array,s.Selected);
        ushort num2 = (ushort)(s.Selected?.Id ?? 0);
		array[26] = (byte)(num2 & 0xFF);
		array[27] = (byte)(num2 >> 8);
		_log.Write($"DIAG dungeon-userinfo549 id={num2} name={s.Selected?.Name} equip={readOnlyList.Count} exp={num} skills=[{string.Join(",", list.Select(((int Skill, int Level) x) => $"{x.Skill}:{x.Level}"))}]");
		return array;
	}

	private byte[] TownUserInfo549For(GameSession s)
	{
		IReadOnlyList<(int, uint)> readOnlyList = (((object)s.Selected == null) ? CharStore.StarterEquipmentForJob(0) : CharStore.GetEquipment(s.Selected));
		List<(int, int)> list = Mode1SkillsFor(s);
		ulong num = (((object)s.Selected == null) ? 0 : CharStore.GetExp(s.Selected));
		byte[] array = Packets.Mode1Dynamic(readOnlyList, list, num, S100LogBytes.TownUserInfo549, ((object)s.Selected == null) ? null : CharStore.GetWornAvatars(s.Selected));
        FillUserChannel(array, s);
		if(s.Selected!=null)array=PetInventory.Actor(array,s.Selected);
        ushort num2 = (ushort)(s.Selected?.Id ?? 0);
		array[26] = (byte)(num2 & 0xFF);
		array[27] = (byte)(num2 >> 8);
		_log.Write($"DIAG town-userinfo549 id={num2} name={s.Selected?.Name} equip={readOnlyList.Count} exp={num} skills=[{string.Join(",", list.Select(((int Skill, int Level) x) => $"{x.Skill}:{x.Level}"))}]");
		return array;
	}

	private static List<(int Skill, int Level)> Mode1SkillsFor(GameSession s)
	{
		if ((object)s.Selected == null)
		{
			return (from t in SkillCatalog.InitialSkills
				orderby t[0]
				select (t[0], t[1])).ToList();
		}
		return (from kv in CharStore.GetSkills(s.Selected)
			orderby kv.Key
			select (Key: kv.Key, Level: kv.Value.Level)).ToList();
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
		// noti 1 CHANNELINFO: copy the S100 28B template, only rewrite the
		// protobuf group (byte[7]) and channel id (byte[9]) from the session's
		// real GamePort. Group/id are single-byte varints (<128), so the total
		// length stays 28 and the length prefix stays 24.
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
		return array;
	}

	private async Task SelectBurstAsync(Stream stream, GameSession s)
	{
        await RefreshDailyFatigueAsync(stream,s);
		await SendAsync(stream, s, 0, 376, S100LogBytes.Select376.ToArray(), "select-376");
		await SendAsync(stream, s, 0, 440, S100LogBytes.Select440.ToArray(), "select-440");
		await SendAsync(stream, s, 0, 402, S100LogBytes.Select402.ToArray(), "select-402");
		await SendAsync(stream, s, 0, 426, S100LogBytes.Select426.ToArray(), "select-426");
		await SendAsync(stream, s, 0, 397, S100LogBytes.Select397.ToArray(), "select-397");
		await SendAsync(stream, s, 0, 1372, S100LogBytes.Select1372.ToArray(), "select-1372");
		await SendAsync(stream, s, 0, 715, CharStore.AccountTutorialFlagsPacket(_store.GetAccountTutorialFlags(s.Account ?? "")), "select-715");
        // The current native STORY_DIGEST_INFO is1370, not1375 (ONE_COLOR_BALL).
		await SendAsync(stream, s, 0, 2086, new byte[4], "select-2086");
		await SendAsync(stream, s, 1, 897, S100LogBytes.Select897.ToArray(), "select-897");
		await SendAsync(stream, s, 0, 1370, BitConverter.GetBytes((uint)(s.Selected?.Level ?? 1)), "story-digest1370-login-level");
		await SendAsync(stream, s, 0, 99, new byte[2], "select-mailbox99");
        // ENTER_SELECT_DUNGEON is acknowledged only in response to C15.
		await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "select-fatigue36");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_0.ToArray(), "select-344-0");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_1.ToArray(), "select-344-1");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_2.ToArray(), "select-344-2");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_3.ToArray(), "select-344-3");
		await SendAsync(stream, s, 0, 344, S100LogBytes.Select344_4.ToArray(), "select-344-4");
		await SendAsync(stream, s, 0, 1585, S100LogBytes.Select1585.ToArray(), "select-1585");
		await SendAsync(stream, s, 0, 362, S100LogBytes.Select362.ToArray(), "select-362");
		await SendAsync(stream, s, 0, 1, ChannelOp1For(s), "select-op1-28");
		await SendAsync(stream, s, 0, 105, new byte[1], "select-105");
		await SendAsync(stream, s, 0, 2, UserInfo637For(s, 1), "select-userinfo637");
		byte[] array = S100LogBytes.SelectOp2_204.ToArray();
		array[26] = (byte)s.Selected.Id;
		array[140] = (byte)s.Selected.Id;
		await SendAsync(stream, s, 0, 2, array, "select-userinfo204");
		await SendAsync(stream, s, 0, 345, new byte[20], "select-345");
		_log.Write($"DIAG select-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
		await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests)), "select-quest561");
		await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(s.Selected), "select-snapshot342", compressed: true);
		await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected)), "select-questlist21");
		List<byte> list = new List<byte>();
		Wire.PutU32(list, (uint)(s.Selected?.Id ?? 0));
		await SendAsync(stream, s, 0, 124, list.ToArray(), "select-complete124");
		// Fixed horn announcement disabled at user request.
		s.Phase = "Selected";
	}

	private async Task CompleteInitialTownAppearanceAsync(Stream stream, GameSession session, ushort readiness)
    {
        if (readiness is not (143 or 1715) || !session.TownAvatarRefreshPending || session.Selected == null || session.Phase != "Town") return;
        // Position packets can precede scene construction. Use the same complete
        // scene/actor inventory sequence as a successful area transition.
        // The room already exists after readiness. Refresh appearance without
        // sending area23/areausers24 again, which rebuild the local actor.
        await SendAsync(stream, session, 0, 2, UserInfo637For(session, 2), "initial-avatar-summary");
        await SendAsync(stream, session, 0, 2, TownUserInfo549For(session), "initial-avatar-details");
        await SendAvatarInventoryAsync(stream, session);
        await SendPetsAsync(stream,session);
        session.TownAvatarRefreshPending = false;
        _log.Write($"DIAG town-initial-avatar-ready id={session.Selected.Id} town={session.Town} area={session.Area}");
    }

	private async Task EnsureBackpackInitAsync(Stream stream, GameSession s)
	{
		if (!s.BackpackInitSent && (object)s.Selected != null && !(s.Phase != "Town"))
		{
			if (s.Selected.Level >= 100 && !CharStore.HasLevel100Gear(s.Selected))
			{
				var gearBackfill = _store.EnsureLevel100Gear(s.Account, s.Selected.Id);
				if (gearBackfill.Granted != null)
				{
					if ((object)gearBackfill.Row != null)
					{
						s.Selected = gearBackfill.Row;
						int giBackfill = s.Roster.FindIndex((CharRow c) => c.Id == gearBackfill.Row.Id);
						if (giBackfill >= 0)
						{
							s.Roster[giBackfill] = gearBackfill.Row;
						}
					}
					_log.Write($"DIAG level100-gear-backfill id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} items=[{string.Join(",", gearBackfill.Granted.Select(g => g.ItemId))}]");
				}
				else
				{
					_log.Write($"DIAG level100-gear-backfill-skipped id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)}");
				}
			}
			if (s.Selected.Level >= 100 && !CharStore.HasLevel100Weapon(s.Selected))
			{
				var weaponBackfill = _store.EnsureLevel100Weapon(s.Account, s.Selected.Id);
				if (weaponBackfill.Granted != null)
				{
					if ((object)weaponBackfill.Row != null)
					{
						s.Selected = weaponBackfill.Row;
						int wiBackfill = s.Roster.FindIndex((CharRow c) => c.Id == weaponBackfill.Row.Id);
						if (wiBackfill >= 0)
						{
							s.Roster[wiBackfill] = weaponBackfill.Row;
						}
					}
					_log.Write($"DIAG level100-weapon-backfill id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} item={weaponBackfill.Granted.Value.ItemId}");
				}
				else
				{
					_log.Write($"DIAG level100-weapon-backfill-skipped id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)}");
				}
			}
			await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-userinfo549-lazy");
			uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
			List<(int Slot, long ItemId, long Count)> inv = CharStore.GetInventory(s.Selected);
			ushort extra = CharStore.GetExpansionExtraSlots(s.Selected);
			await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(gold, inv, extra), "town-item13-main-lazy");
			await SendQuickbarReconcileAsync(stream, s);
			await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, s.Selected.Level), SkillList(s)), "town-skill19-lazy");
			s.BackpackInitSent = true;
			_log.Write($"DIAG backpack-init-lazy id={s.Selected?.Id} op2=dynamic op13 count={2 + inv.Count + ((!inv.Any(((int Slot, long ItemId, long Count) i) => i.ItemId == 8474)) ? 1 : 0)} gold={gold} extraSlots={extra} op19 sp={AvailableSp(s, s.Selected.Level)}");
		}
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

	private async Task HandleMoveItemspaceAsync(Stream stream, GameSession s, byte[] body)
	{
		byte srcList = body[0];
		int off = 1;
		ushort srcSlot = Wire.ReadU16(body, ref off);
		uint num = Wire.ReadU32(body, ref off);
		uint num2 = Wire.ReadU32(body, ref off);
		byte dstList = body[11];
		off = 12;
		ushort num3 = Wire.ReadU16(body, ref off);
		uint value = Wire.ReadU32(body, ref off);
		uint value2 = Wire.ReadU32(body, ref off);
		uint value3 = Wire.ReadU32(body, ref off);
		_log.Write($"DIAG op19-move id={s.Selected?.Id} src={srcList}:{srcSlot} inst={num} count={num2} dst={dstList}:{num3} dstInst={value} dstStack={value2} actor={value3}");
		if ((object)s.Selected == null || s.Account == null)
		{
			await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcList, dstList, num), "fail-op19-nochar");
			return;
		}
		MoveOutcome outcome;
		if(srcList==7 || dstList==7)
        { outcome=MovePet(s,srcList,srcSlot,dstList,num3,num2); }
        else if (srcList == 1 || dstList == 1)
		{
			outcome = MoveAvatarItemspace(s, srcList, srcSlot, dstList, num3, num2);
		}
		else if (IsWorn(srcList) != IsWorn(dstList) && (IsWorn(srcList) ? dstList : srcList) == 0)
		{
			outcome = MoveEquipmentItemspace(s, srcList, srcSlot, dstList, num3, num2);
		}
		else
		{
			outcome = ((srcList != 0 || dstList != 0 || srcSlot == num3) ? MoveFail($"unsupported route {srcList}->{dstList}") : MoveRearrangeItemspace(s, srcSlot, num3, num2));
		}
		if (!outcome.Ok)
		{
			_log.Write($"DIAG op19-move-reject id={s.Selected?.Id} src={srcList}:{srcSlot} dst={dstList}:{num3} reason={outcome.Error}");
			await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceFail(2, srcList, dstList, num), "fail-op19-move");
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
		await SendAsync(stream, s, 1, 19, Packets.MoveItemspaceAck(srcList, srcSlot, outcome.MoveValue, dstList, outcome.DstSlot), "ack-op19-move");
        if(srcList==7 || dstList==7){await SendPetsAsync(stream,s);if(s.Phase=="Town"){await SendAsync(stream,s,0,2,UserInfo637For(s,2),"pet-scene");await SendAsync(stream,s,0,2,TownUserInfo549For(s),"pet-actor");}}
		if (outcome.MainBagChanged && (object)s.Selected != null)
		{
			uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
			List<(int, long, long)> inventory = CharStore.GetInventory(s.Selected);
			ushort expansionExtraSlots = CharStore.GetExpansionExtraSlots(s.Selected);
			byte[] body2 = ((s.Phase == "Town") ? Packets.ItemMain13Town(gold, inventory, expansionExtraSlots) : Packets.ItemMain13(gold, inventory, expansionExtraSlots));
			await SendAsync(stream, s, 0, 13, body2, "op19-item13-main");
		}
		if (outcome.AvatarBagSlotsChanged.Count > 0 && (object)s.Selected != null)
		{
			List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)> av = CharStore.GetAvatarInventory(s.Selected);
			long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			foreach (int slot in outcome.AvatarBagSlotsChanged)
			{
				(int, long, int, long, long, int) tuple = av.FirstOrDefault(((int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability) a) => a.Slot == slot);
				byte[] body3 = ((tuple.Item2 > 0) ? Packets.AvatarRow168(slot, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item6, now) : Packets.AvatarRow168(slot, 0L, 3, 0L, 0, now));
				await SendAsync(stream, s, 0, 14, body3, "op19-avatar14-delta");
			}
		}
		if (outcome.WornChanged && (object)s.Selected != null)
		{
			if (s.Phase == "Town")
                await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "op19-town-avatar-summary637");
            byte[] body4 = ((s.Phase == "Town") ? TownUserInfo549For(s) : DungeonUserInfo549For(s));
			await SendAsync(stream, s, 0, 2, body4, "op19-userinfo549");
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
			wornSlot = num2;
			num = (ushort)CharStore.ActorSlotForEquipSlot(num2);
		}
		if (wornSlot < 11 || wornSlot > 17)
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
			int item3 = tuple2.End;
			HashSet<int> used = new HashSet<int>(inventory.Select(((int Slot, long ItemId, long Count) i) => i.Slot));
			bagSlot = CharStore.FirstFreeSlot(used, item2, item3);
			if (bagSlot < 0)
			{
				bagSlot = CharStore.FirstFreeSlot(used, 3, 65535);
			}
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
			if (num3 != wornSlot)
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
		if ((object)_store.ApplyItemMove(s.Account, selected.Id, list, inventory, null, null) == null)
		{
			return MoveFail("persist failed");
		}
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
			if ((object)_store.ApplyItemMove(s.Account, selected.Id, null, null, avatarInventory, null) == null)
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
		if (wornSlot == 24)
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
			bagSlot = CharStore.FirstFreeSlot(used, 0, 511);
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
			if (num3 < 0)
			{
				return MoveFail($"unknown avatar item {item5.Item2} (no PVF avatar slot)");
			}
			if (num3 != wornSlot)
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
			if (num4 != wornSlot)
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
		if ((object)_store.ApplyItemMove(s.Account, selected.Id, list, null, avatarInventory2, wornAvatars) == null)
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
		if ((object)_store.ApplyItemMove(s.Account, selected.Id, null, inventory, null, null) == null)
		{
			return MoveFail("persist failed");
		}
		long itemId = ((item.Item2 > 0) ? item.Item2 : item2.Item2);
		return new MoveOutcome(Ok: true, "", itemId, moveValue, dstSlot, MainBagChanged: true, WornChanged: false, new List<int>());
		static bool Allowed(long itemId2, int slot)
		{
			if (slot >= 3 && slot <= 8)
			{
				return true;
			}
			var (num2, num3) = CharStore.CategoryRange(itemId2);
			if (slot >= num2)
			{
				return slot <= num3;
			}
			return false;
		}
	}

	private async Task TownBurstAsync(Stream stream, GameSession s)
	{
		byte[] array = Packets.UserArea((uint)(s.Selected?.Id ?? 0), s.Town, s.Area, s.X, s.Y, s.Dir);
		_log.Write($"DIAG op23-layout id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} bytes={BitConverter.ToString(array)}");
		await SendAsync(stream, s, 0, 23, array, "town-area23");
		await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(s.Town, s.Area, (uint)(s.Selected?.Id ?? 0), s.X, s.Y, s.Dir), "town-areausers24");
		if (s.PartyId == 0) await SendAsync(stream, s, 0, 9, NativePartyInfo(s), "town-party9");
		await SendAsync(stream, s, 0, 105, S100LogBytes.TownParty105.ToArray(), "town-party105");
		await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "town-userinfo637");
		await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "town-item13-head");
		await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "town-1437");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47u), "town-item13-c47");
		await SendAsync(stream, s, 0, 2, TownUserInfo549For(s), "town-userinfo549");
		uint townGold = (((object)s.Selected != null) ? ((uint)Math.Max(0, CharStore.GetGold(s.Selected))) : 0u);
		List<(int Slot, long ItemId, long Count)> townInv = (((object)s.Selected == null) ? new List<(int, long, long)>() : CharStore.GetInventory(s.Selected));
		ushort townExtra = (ushort)(((object)s.Selected != null) ? CharStore.GetExpansionExtraSlots(s.Selected) : 0);
		await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(townGold, townInv, townExtra), "town-item13-main");
		s.BackpackInitSent = true;
		await SendQuickbarReconcileAsync(stream, s);
		_log.Write($"DIAG town-item13-main id={s.Selected?.Id} count={2 + townInv.Count + ((!townInv.Any(((int Slot, long ItemId, long Count) i) => i.ItemId == 8474)) ? 1 : 0)} gold={townGold} extraSlots={townExtra} (no equip rows, equipped stays in op2)");
        await SendAvatarInventoryAsync(stream, s);
        await SendPetsAsync(stream,s);
		// Pet bag has already been restored above.
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31u), "town-item13-c31");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(38u), "town-item13-c38");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(46u), "town-item13-c46");
		await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(48u), "town-item13-c48");
		ushort num = (ushort)(((object)s.Selected == null) ? 8 : CharStore.GetCargoCapacity(s.Selected));
		await SendAsync(stream, s, 0, 13, new byte[6]
		{
			2,
			(byte)(num & 0xFF),
			(byte)(num >> 8),
			0,
			0,
			0
		}, "town-item13-c2");
		await SendAsync(stream, s, 0, 13, new byte[9] { 12, 0, 0, 0, 0, 0, 0, 0, 0 }, "town-item13-c12");
		await SendAsync(stream, s, 0, 205, S100LogBytes.Town205.ToArray(), "town-205");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "town-537-0");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "town-537-1");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "town-537-2");
		await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "town-537-3");
		await SendAsync(stream, s, 0, 1947, S100LogBytes.Town1947.ToArray(), "town-1947");
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "town-item14a");
		await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "town-item14b");
		await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "town-1617");
		byte[] array2 = S100LogBytes.Town86.ToArray();
		array2[1] = (byte)s.Selected.Id;
		await SendAsync(stream, s, 0, 86, array2, "town-86");
		await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "town-251");
		await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_0.ToArray(), "town-1546-0");
		await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_1.ToArray(), "town-1546-1");
		await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_2.ToArray(), "town-1546-2");
		await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_3.ToArray(), "town-1546-3");
		await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, s.Selected?.Level ?? 1), SkillList(s)), "town-skill19");
		await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "town-noti120");
		await SendAsync(stream, s, 0, 1361, S100LogBytes.Town1361.ToArray(), "town-1361");
		await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "town-172");
		await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "town-174");
		await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "town-528");
		await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "town-473");
		_log.Write($"DIAG town-worldtree2163 id={s.Selected?.Id} bytes=238");
		await SendAsync(stream, s, 0, 2163, Packets.WorldTreeState(), "town-worldtree2163");
		s.Phase = "Town";
        s.TownAvatarRefreshPending = false;
	}

	private async Task DispatchAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
	{
		switch (op)
		{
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
		case 2:
			if (body.Length == 31)
			{
				PartyUdp.UdpEndpoint udpEndpoint = PartyUdp.ParseReport(body);
				if ((object)udpEndpoint != null)
				{
					s.UdpEndpoint = udpEndpoint;
					_log.Write($"DIAG udp-report account={s.Account} char={s.Selected?.Id} net={udpEndpoint.NetworkType} addr0={udpEndpoint.Address0} addr1={udpEndpoint.Address1} port={udpEndpoint.PortWord} mtu={udpEndpoint.NativeSize}");
					await RefreshPartyEndpointsAsync(s);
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
		case 19:
			if (body.Length != 28)
			{
				_log.Write($"op19 unexpected body={body.Length} (no reply)");
			}
			else
			{
				await HandleMoveItemspaceAsync(stream, s, body);
			}
			break;
		case 462:
            await AuraTravelAsync(stream,s,body);
            break;
        case 682:
			_log.Write("DIAG op682 give-up-signal (no reply, S100 behaviour)");
			break;
		case 469:
		case 495:
		{
			ushort noti = (ushort)((op == 469) ? 402u : 426u);
			await SendAsync(stream, s, 0, noti, new byte[1], $"inform-notice-{noti}");
			_log.Write($"DIAG inform-notice op={op} -> noti {noti} [00]");
			break;
		}
		case 475:
		{
			await SendAsync(stream, s, 1, 475, new byte[1] { 1 }, "ack-op475");
			int lvl475 = 1;
			ulong totExp475 = 0uL;
			if ((object)s.Selected != null)
			{
				int level2 = s.Selected.Level;
				(lvl475, totExp475) = _store.AddExp(s.Account, s.Selected.Id, 0uL);
				if (lvl475 != level2)
				{
					_log.Write($"DIAG exp-levelup id={s.Selected.Id} level={level2}->{lvl475} totalExp={totExp475}");
				}
			}
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)lvl475, totExp475, (ushort)AvailableSp(s, lvl475)), "op475-exp37");
			byte[] array3 = S100LogBytes.SelectOp21.ToArray();
			array3[7] = (byte)lvl475;
			array3[9] = (byte)lvl475;
			await SendAsync(stream, s, 0, 21, array3, "op475-levelup21");
			byte[] array4 = new byte[50];
			ushort num28 = (ushort)(s.Selected?.Id ?? 0);
			array4[0] = (byte)(num28 & 0xFF);
			array4[1] = (byte)((num28 >> 8) & 0xFF);
			array4[2] = 40;
			array4[6] = 1;
			ulong advExpb = (ulong)Math.Floor((double)totExp475 * 0.3);
			BitConverter.GetBytes(advExpb).CopyTo(array4, 14);
			array4[23] = 101;
			array4[24] = 205;
			array4[25] = 29;
			await SendAsync(stream, s, 0, 1337, array4, "op475-1337");
			_log.Write($"DIAG op475 level={lvl475} totalExp={totExp475} advExp={advExpb} sp={AvailableSp(s, lvl475)}");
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
					await SendAsync(stream, s, 0, 3, new byte[4]
					{
						1,
						(byte)noti,
						0,
						1
					}, "ack-op191-op3");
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
			await SendAsync(stream, s, 1, 1, Packets.LoginBody(s.Peer, _cfg.PublicAddress, _cfg.RelayPort), "login54-mid");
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
		case 8:
			if (!s.Authed)
			{
				await SendAsync(stream, s, 1, 8, Packets.Fail(1), "fail-userinfo-unauth");
			}
			else
			{
				await SendRosterAsync(stream, s);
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
			if (reason == 1 && s.Account != null && s.Mac != null && _handoff != null)
			{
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
			byte slot511 = body[0];
			int off10 = 1;
			int num43 = (int)Wire.ReadU32(body, ref off10);
			if (num43 < 0 || off10 + num43 + 4 > body.Length)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create-namelen");
				break;
			}
			string name2 = Encoding.GetEncoding(54936).GetString(body, off10, num43);
			off10 += num43;
			int job = (int)Wire.ReadU32(body, ref off10);
			byte grow=CharStore.ReadCreationBranch(body.AsSpan(off10));
            CharRow charRow2 = _store.CreateCharacter(s.Account, name2, job, slot511,grow);
			if ((object)charRow2 == null)
			{
				await SendAsync(stream, s, 1, 5, Packets.Fail(20), "fail-create");
				break;
			}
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
				int? deletedId = (string.IsNullOrEmpty(name) ? ((int?)null) : _store.DeleteCharacterByName(s.Account, name));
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
			if (!s.Authed)
			{
				break;
			}
			int off8 = 0;
			ushort num32 = Wire.ReadU16(body, ref off8);
			if (num32 >= s.Roster.Count)
			{
				await SendAsync(stream, s, 1, 4, Packets.Fail(20), "fail-select");
				break;
			}
			s.KnownTownActors.Clear();
			s.Selected = s.Roster[num32];
			UnregisterOnline(s);
			RegisterOnline(s);
			if ((object)s.Selected != null && s.Account != null)
			{
				var (charRow, flag2) = _store.EnsureStarterEquipment(s.Account, s.Selected.Id);
				if ((object)charRow != null)
				{
					s.Selected = charRow;
				}
				if (flag2)
				{
					_log.Write($"DIAG equip-grant id={s.Selected.Id} job={s.Selected.Job} weapon={CharStore.StarterWeaponForJob(s.Selected.Job)} slots=11-16");
				}
			}
			s.AcceptedQuests = CharStore.GetAcceptedQuests(s.Selected);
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
            array5 = BuildNativeEntryState(array5, s.Selected);

			_log.Write($"DIAG select-ack246 id={noti} created={num34} char={s.Selected?.Id} name={s.Selected?.Name}");
			await SendAsync(stream, s, 1, 4, array5, "ack-select246");
			await SelectBurstAsync(stream, s);
            if (s.Selected != null && (s.ChannelReconnect || CharStore.IsTutorialFinished(s.Selected)))
            {
                s.ChannelEntryAreaPending = s.ChannelReconnect;
                s.ChannelReconnect = false;
                s.Town = 38; s.Area = 1; s.X = 450; s.Y = 234; s.Dir = 5;
                s.Phase = "Town";
                s.BackpackInitSent = false;
                s.TownAvatarRefreshPending = false;
                await TownBurstAsync(stream, s);
                await SendAsync(stream,s,0,342,QuestCatalog.Completed(s.Selected),"entry-ready-completed342",compressed:true);
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests),"entry-ready-active561");
                await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.Available(s.Selected)),"entry-ready-quests21");
                await SendAsync(stream, s, 0, 1, ChannelOp1For(s), "channel-reconnect-ready");
                break;
            }

			break;
		}
		case 7:
            s.KnownTownActors.Clear();
            s.ChannelEntryAreaPending = false;
            await ClearPartyOnDisconnectAsync(s);
            s.TownAvatarRefreshPending = false;
            s.BackpackInitSent=false;s.DungeonId=0;s.MapId=0;s.Room=0;s.Kills=0;s.Op43Count=0;s.Op31Sent=false;s.PickedDrops.Clear();s.RoomKills.Clear();
			s.Selected = null;
			s.Phase = "CharacterList";
			UnregisterOnline(s);
			await SendAsync(stream, s, 1, 7, Packets.Ack(), "ack-return");
			await SendRosterAsync(stream, s);
			break;
		case 63:
		{
			await SendAsync(stream, s, 1, 63, new byte[1] { 1 }, "ack-63");
			int num26 = (((object)s.Selected != null) ? CharStore.GetCera(s.Selected) : 0);
			_log.Write($"DIAG cera53 id={s.Selected?.Id} cera={num26}");
			await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(num26), "noti-53");
			break;
		}
		case 64:
		{
			await EnsureBackpackInitAsync(stream, s);
			int num44 = 0;
			uint num45 = 0u;
			bool flag4 = body.Length < 4 || body[1] != 0 || body[3] != 0 || body[2] < 1 || body[2] > 32 || body.Length < 4 + 15 * body[2];
			if (!flag4)
			{
				num44 = body[2];
				int off14 = 7;
				num45 = Wire.ReadU32(body, ref off14);
				for (int num46 = 1; num46 < num44; num46++)
				{
					int off15 = 4 + 15 * num46 + 3;
					if (Wire.ReadU32(body, ref off15) != num45)
					{
						flag4 = true;
						break;
					}
				}
			}
			int lvl475 = (((object)s.Selected != null) ? CharStore.GetCera(s.Selected) : 0);
			if (flag4)
			{
				_log.Write($"DIAG buy-cerashop64-malformed id={s.Selected?.Id} body={body.Length} count={num44} commodity={num45} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-malformed");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			CashShopCatalog.Offer offer64 = null;
			int period64 = 0;
			int ability64 = 0;
			bool isAvatar64 = false;
			CashShopCatalog.AvatarOffer offer66;
			if (CashShopCatalog.TryGet(num45, out CashShopCatalog.Offer offer65) && (object)offer65 != null)
			{
				offer64 = offer65;
			}
			else if (CashShopCatalog.TryGetAvatar(num45, out offer66) && (object)offer66 != null)
			{
				int num47 = body[5];
				int num48 = body[6];
				bool flag5 = num48 < 1 || num48 > 3 || offer66.Period != num48 || num47 == 255;
				if (!flag5)
				{
					for (int num49 = 1; num49 < num44; num49++)
					{
						int num50 = 4 + 15 * num49;
						if (body[num50 + 1] != num47 || body[num50 + 2] != num48)
						{
							flag5 = true;
							break;
						}
					}
				}
				if (flag5)
				{
					_log.Write($"DIAG buy-cerashop64-avatar-period id={s.Selected?.Id} commodity={num45} rowPeriod={offer66.Period} reqPeriod={num48} ability={num47} -> Rejected(20)");
					await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-avatar-period");
					await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
					break;
				}
				offer64 = new CashShopCatalog.Offer(offer66.Item, 1L, offer66.Cera);
				period64 = num48;
				ability64 = num47;
				isAvatar64 = true;
			}
			if ((object)offer64 == null)
			{
				_log.Write($"DIAG buy-cerashop64-unknown id={s.Selected?.Id} commodity={num45} count={num44} cera={lvl475} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-unknown");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			if (offer64.Cera <= 0)
			{
				_log.Write($"DIAG buy-cerashop64-no-cera-price id={s.Selected?.Id} commodity={num45} item={offer64.Item} count={offer64.Count} cera={offer64.Cera} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-noprice");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			long num51 = offer64.Cera * num44;
			if (num51 > lvl475)
			{
				_log.Write($"DIAG buy-cerashop64-insufficient id={s.Selected?.Id} commodity={num45} item={offer64.Item} count={num44} price={offer64.Cera} total={num51} cera={lvl475} -> Rejected(11)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(11, num45), "buy-cerashop64-rejected-insufficient");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			int num52 = num45 switch
			{
				101098u => 0, 
				102046u => 1, 
				102531u => 2, 
				_ => -1, 
			};
			bool isExpansion64 = num52 >= 0 && (object)s.Selected != null;
			if (isExpansion64 && num44 != 1)
			{
				_log.Write($"DIAG buy-cerashop64-expansion-count id={s.Selected?.Id} commodity={num45} count={num44} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-expansion-count");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			if (isExpansion64 && CharStore.GetExpansionStage(s.Selected) != num52)
			{
				_log.Write($"DIAG buy-cerashop64-expansion-stage id={s.Selected?.Id} commodity={num45} stage={CharStore.GetExpansionStage(s.Selected)} want={num52} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-expansion-stage");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			int num53 = num45 switch
			{
				100063u => 0, 
				100064u => 1, 
				100065u => 2, 
				100066u => 3, 
				100067u => 4, 
				100068u => 5, 
				100069u => 6, 
				101062u => 7, 
				101063u => 8, 
				103662u => 9, 
				103663u => 10, 
				103664u => 11, 
				104889u => 12, 
				104890u => 13, 
				104891u => 14, 
				104892u => 15, 
				_ => -1, 
			};
			bool isCargo64 = num53 >= 0 && (object)s.Selected != null;
			if (isCargo64 && num44 != 1)
			{
				_log.Write($"DIAG buy-cerashop64-cargo-count id={s.Selected?.Id} commodity={num45} count={num44} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-cargo-count");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			if (isCargo64 && CharStore.GetCargoStage(s.Selected) != num53)
			{
				_log.Write($"DIAG buy-cerashop64-cargo-stage id={s.Selected?.Id} commodity={num45} stage={CharStore.GetCargoStage(s.Selected)} want={num53} -> Rejected(20)");
				await SendAsync(stream, s, 1, 64, Packets.CashShopRejected(20, num45), "buy-cerashop64-rejected-cargo-stage");
				await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(lvl475), "buy-cerashop64-noti53");
				break;
			}
			int newCera64 = (int)(lvl475 - num51);
			int grantSlot64 = -1;
			long grantCount64 = 0L;
			bool grantIsNew64 = false;
			long grantPurchasedAt64 = 0L;
			int expansionNewStage64 = -1;
			int expansionExtra64 = 0;
			int cargoNewStage64 = -1;
			int cargoNewCapacity64 = 0;
			if ((object)s.Selected != null && s.Account != null)
			{
				CharRow updated511 = _store.SetCera(s.Account, s.Selected.Id, newCera64);
				if ((object)updated511 != null)
				{
					s.Selected = updated511;
					int num54 = s.Roster.FindIndex((CharRow c) => c.Id == updated511.Id);
					if (num54 >= 0)
					{
						s.Roster[num54] = updated511;
					}
				}
				if (isExpansion64)
				{
					(CharRow? Row, int NewStage) adv64 = _store.AdvanceExpansionStage(s.Account, s.Selected.Id, num52);
					if ((object)adv64.Row != null)
					{
						s.Selected = adv64.Row;
						int num55 = s.Roster.FindIndex((CharRow c) => c.Id == adv64.Row.Id);
						if (num55 >= 0)
						{
							s.Roster[num55] = adv64.Row;
						}
						expansionNewStage64 = adv64.NewStage;
						expansionExtra64 = adv64.NewStage * 8;
					}
				}
				else if (isCargo64)
				{
					(CharRow? Row, int NewStage) advCargo64 = _store.AdvanceCargoStage(s.Account, s.Selected.Id, num53);
					if ((object)advCargo64.Row != null)
					{
						s.Selected = advCargo64.Row;
						int num56 = s.Roster.FindIndex((CharRow c) => c.Id == advCargo64.Row.Id);
						if (num56 >= 0)
						{
							s.Roster[num56] = advCargo64.Row;
						}
						cargoNewStage64 = advCargo64.NewStage;
						cargoNewCapacity64 = 8 + advCargo64.NewStage * 16;
					}
				}
				else if (isAvatar64)
				{
					(CharRow? Row, int Slot, long NewCount, bool IsNew, long PurchasedAt) grantAv64 = _store.AddAvatarItem(s.Account, s.Selected.Id, offer64.Item, period64, num44, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ability64);
					if ((object)grantAv64.Row != null)
					{
						s.Selected = grantAv64.Row;
						int num57 = s.Roster.FindIndex((CharRow c) => c.Id == grantAv64.Row.Id);
						if (num57 >= 0)
						{
							s.Roster[num57] = grantAv64.Row;
						}
						grantSlot64 = grantAv64.Slot;
						grantCount64 = grantAv64.NewCount;
						grantIsNew64 = grantAv64.IsNew;
						grantPurchasedAt64 = grantAv64.PurchasedAt;
					}
				}
				else
				{
					(CharRow? Row, int Slot, long NewCount, bool IsNew) grant64 = _store.AddInventoryItem(s.Account, s.Selected.Id, offer64.Item, offer64.Count * num44, CashShopCatalog.IsPackageCommodity(num45));
					if ((object)grant64.Row != null)
					{
						s.Selected = grant64.Row;
						int num58 = s.Roster.FindIndex((CharRow c) => c.Id == grant64.Row.Id);
						if (num58 >= 0)
						{
							s.Roster[num58] = grant64.Row;
						}
						grantSlot64 = grant64.Slot;
						grantCount64 = grant64.NewCount;
						grantIsNew64 = grant64.IsNew;
					}
				}
			}
			_log.Write($"DIAG buy-cerashop64 id={s.Selected?.Id} commodity={num45} item={offer64.Item} itemCount={offer64.Count} count={num44} price={offer64.Cera} total={num51} cera={lvl475}->{newCera64} -> Purchased");
			if (isExpansion64)
			{
				_log.Write($"DIAG buy-cerashop64-expansion-granted commodity={num45} stage={num52}->{expansionNewStage64} extraSlots={expansionExtra64}");
			}
			else if (isCargo64)
			{
				_log.Write($"DIAG buy-cerashop64-cargo-granted commodity={num45} stage={num53}->{cargoNewStage64} capacity={cargoNewCapacity64}");
			}
			else if (isAvatar64)
			{
				var (value6, value7) = Packets.AvatarExpiry(period64, grantPurchasedAt64, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				_log.Write($"DIAG buy-cerashop64-avatar-granted commodity={num45} item={offer64.Item} period={period64} ability={ability64} slot={grantSlot64} slotCount={grantCount64} isNew={grantIsNew64} avatarValue={value6} expiresAt={value7}");
			}
			else
			{
				_log.Write($"DIAG buy-cerashop64-item-granted commodity={num45} item={offer64.Item} count={offer64.Count * num44} slot={grantSlot64} slotCount={grantCount64} isNew={grantIsNew64}");
			}
			int total = ((num44 != 1) ? num44 : 0);
			int completed = ((num44 != 1) ? num44 : 0);
			await SendAsync(stream, s, 1, 64, Packets.CashShopPurchased(num45, total, completed), "buy-cerashop64-purchased");
			if (isExpansion64)
			{
				if (expansionNewStage64 >= 1)
				{
					await SendAsync(stream, s, 0, 66, Packets.InventoryExpanded66((ushort)expansionExtra64), "buy-cerashop64-noti66-expanded");
				}
			}
			else if (isCargo64)
			{
				if (cargoNewStage64 >= 1)
				{
					await SendAsync(stream, s, 0, 66, Packets.CargoExpanded66((ushort)cargoNewCapacity64), "buy-cerashop64-noti66-cargo-expanded");
				}
			}
			else if (grantSlot64 >= 0)
			{
				if (isAvatar64)
				{
					long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
					if (!grantIsNew64)
					{
						await SendAsync(stream, s, 0, 14, Packets.UpdateAvatar14(grantSlot64, offer64.Item, period64, grantPurchasedAt64, ability64, nowUnix), "buy-cerashop64-noti14-avatar");
					}
					else
					{
						await SendAsync(stream, s, 0, 916, Packets.NewAvatar916(grantSlot64, offer64.Item, period64, grantPurchasedAt64, ability64, nowUnix), "buy-cerashop64-noti916-avatar");
					}
				}
				else if (!grantIsNew64)
				{
					await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(grantSlot64, offer64.Item, grantCount64), "buy-cerashop64-noti14");
				}
				else
				{
					await SendAsync(stream, s, 0, 916, Packets.NewItem916(grantSlot64, offer64.Item, grantCount64), "buy-cerashop64-noti916");
				}
			}
			await SendAsync(stream, s, 0, 53, Packets.CeraWallet53(newCera64), "buy-cerashop64-noti53");
			break;
		}
        case 160:
        case 510:
            await OpenGiftAsync(stream, s, body, op);
            break;
		case 120:
			await SendAsync(stream, s, 1, 120, new byte[3] { 1, 0, 0 }, "ack-blacklist120");
			break;
		case 1880:
            await ChangeBranchAsync(stream,s,body);break;
        case 485:
		{
			int sp = AvailableSp(s, s.Selected?.Level ?? 1);
			await SendAsync(stream, s, 0, 19, (s.Phase == "Town") ? Packets.SkillInfoTown(sp, SkillList(s)) : Packets.SkillInfo(sp, SkillList(s)), "skill19-on-485");
			break;
		}
		case 29:
		{
			if ((object)s.Selected == null || s.Account == null)
			{
				await FailBuySkill(217, "no-selected-character");
				break;
			}
			if (s.Phase != "Town")
			{
				await FailBuySkill(217, "not-in-town phase=" + s.Phase);
				break;
			}
			if (s.Selected.Job != 0)
			{
				await FailBuySkill(217, $"unsupported-job job={s.Selected.Job}");
				break;
			}
			if (body.Length < 3)
			{
				await FailBuySkill(217, $"body-too-short len={body.Length}");
				break;
			}
			int num = body[0];
			int num2 = body[1];
			if (num != 0)
			{
				await FailBuySkill(217, $"unsupported-tree tree={num}");
				break;
			}
			if (num2 <= 0 || num2 > 20)
			{
				await FailBuySkill(217, $"bad-count count={num2}");
				break;
			}
			if (body.Length < 2 + 4 * num2 + 1)
			{
				await FailBuySkill(217, $"body-too-short len={body.Length} count={num2}");
				break;
			}
			int num3 = body[2 + 4 * num2];
			if (num3 != 0 && num3 != 1 && num3 != 3)
			{
				await FailBuySkill(217, $"unsupported-mode mode={num3}");
				break;
			}
			int level = s.Selected.Level;
			Dictionary<int, (int, int)> skills = CharStore.GetSkills(s.Selected);
			long spSpent = CharStore.GetSpSpent(s.Selected);
			long num4 = CharStore.TotalSpForLevel(level) - spSpent;
			List<(int, int, int, long)> list = new List<(int, int, int, long)>();
			HashSet<int> hashSet = new HashSet<int>(skills.Values.Select(((int Level, int Slot) v) => v.Slot));
			long num5 = 0L;
			string text2 = null;
			for (int num6 = 0; num6 < num2; num6++)
			{
				int num7 = 2 + 4 * num6;
				int num8 = body[num7] | (body[num7 + 1] << 8);
				byte b = body[num7 + 2];
				int num9 = body[num7 + 3];
				if (b != 0)
				{
					text2 = $"refund-not-supported skill={num8}";
					break;
				}
				if (num9 <= 0)
				{
					text2 = $"bad-levels skill={num8} levels={num9}";
					break;
				}
				SkillCatalog.Def def = SkillBranches.Get(num8,CharStore.GetGrowType(s.Selected));
				if ((object)def == null)
				{
					text2 = $"unknown-skill skill={num8}";
					break;
				}
				if (def.UsesTp)
				{
					text2 = $"tp-skill skill={num8}";
					break;
				}
				int num10;
				if (skills.TryGetValue(num8, out var value2))
				{
					(num10, _) = value2;
				}
				else
				{
					num10 = 0;
				}
				int num11 = num10;
				int num12 = num11 + num9;
				int num13 = SkillCatalog.Cap(def, level);
				if (num12 > num13)
				{
					text2 = $"over-cap skill={num8} new={num12} cap={num13} charLevel={level}";
					break;
				}
				for (int num14 = 0; num14 + 1 < def.Prereq.Length; num14 += 2)
				{
					int num15 = def.Prereq[num14];
					int num16 = def.Prereq[num14 + 1];
					int num17;
					if (skills.TryGetValue(num15, out var value3))
					{
						(num17, _) = value3;
					}
					else
					{
						num17 = 0;
					}
					int num18 = num17;
					if (num18 < num16)
					{
						text2 = $"prereq skill={num8} needs {num15}>={num16} have={num18}";
						break;
					}
				}
				if (text2 != null)
				{
					break;
				}
				long num19 = 0L;
				for (int num20 = num11 + 1; num20 <= num12; num20++)
				{
					num19 += SkillCatalog.Cost(def, num20);
				}
				int num21;
				if (skills.TryGetValue(num8, out var value4))
				{
					num21 = value4.Item2;
				}
				else
				{
					try
					{
						num21 = SkillCatalog.AllocateSlot(hashSet, def.Active);
					}
					catch (InvalidDataException)
					{
						text2 = $"no-free-slot skill={num8}";
						break;
					}
				}
				hashSet.Add(num21);
				list.Add((num8, num12, num21, num19));
				num5 += num19;
			}
			if (text2 != null)
			{
				await FailBuySkill(217, text2);
				break;
			}
			if (num5 > num4)
			{
				await FailBuySkill(217, $"insufficient-sp need={num5} have={num4}");
				break;
			}
			foreach (var item8 in list)
			{
				int item = item8.Item1;
				int item2 = item8.Item2;
				int item3 = item8.Item3;
				skills[item] = (item2, item3);
			}
			long num22 = spSpent + num5;
			CharRow updated = _store.SetSkillsAndSpSpent(s.Account, s.Selected.Id, skills, num22);
			if ((object)updated == null)
			{
				await FailBuySkill(217, "persist-failed");
				break;
			}
			s.Selected = updated;
			int num23 = s.Roster.FindIndex((CharRow c) => c.Id == updated.Id);
			if (num23 >= 0)
			{
				s.Roster[num23] = updated;
			}
			int cargoNewCapacity64 = (int)Math.Max(0L, CharStore.TotalSpForLevel(level) - num22);
			List<(int, int, int)> list2 = list.Select(((int Skill, int NewLevel, int Slot, long Cost) p) => (Slot: p.Slot, Skill: p.Skill, NewLevel: p.NewLevel)).ToList();
			_log.Write($"DIAG buy-skill29 OK id={s.Selected.Id} tree={num} mode={num3} changed=[{string.Join(",", list2.Select(((int Slot, int Skill, int NewLevel) c) => $"{c.Skill}->{c.NewLevel}"))}] cost={num5} sp={cargoNewCapacity64} (was {num4})");
			await SendAsync(stream, s, 1, 29, Packets.BuySkillAck(num, cargoNewCapacity64, 0, list2, num3), "buy-skill29-ack");
			await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(cargoNewCapacity64, SkillList(s)), "buy-skill29-skill19");
			break;
		}
		case 31:
		{
			int off13 = 2;
			ushort noti = Wire.ReadU16(body, ref off13);
            if (s.Selected == null || !PastQuests.CanAcceptKnownQuest(s.Selected,noti))
            {
                await SendAsync(stream,s,1,31,Packets.Fail(20),"quest-accept31-ineligible");
                break;
            }
			if (s.Selected != null && CharStore.GetCompletedQuests(s.Selected).Contains(noti))
                s.AcceptedQuests.Remove(noti);
            else if (!s.AcceptedQuests.Contains(noti)) s.AcceptedQuests.Add(noti);
			PersistAcceptedQuests(s);
			await SendAsync(stream, s, 1, 31, Packets.AcceptQuestAck(noti), "ack-accept31");
			await SendAsync(stream, s, 0, 345, new byte[20], "quest-zero345");
			_log.Write($"DIAG accept-quest561 id={s.Selected?.Id} quest={noti} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests)), "quest-active561");
			await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(s.Selected), "quest-snapshot342", compressed: true);
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected)), "quest-list21");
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
			bool value5 = s.AcceptedQuests.Remove((uint)num37);
			PersistAcceptedQuests(s);
			_log.Write($"DIAG giveup-quest32 id={s.Selected.Id} quest={num37} wasActive={value5} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 1, 32, Packets.GiveupQuestAck((uint)num37), "ack-giveup32");
			await SendAsync(stream, s, 0, 345, new byte[20], "giveup-quest-zero345");
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests)), "giveup-quest-active561");
			await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(s.Selected), "giveup-quest-snapshot342", compressed: true);
			break;
		}
		case 34:
		{
			int off3 = 2;
			ushort item4 = Wire.ReadU16(body, ref off3);
			s.AcceptedQuests.Remove(item4);
			PersistAcceptedQuests(s);
			await SendAsync(stream, s, 1, 34, Packets.Ack(), "ack-finish34");
			if ((object)s.Selected != null && s.Account != null)
			{
				var done34 = _store.CompleteQuests(s.Account, s.Selected.Id, new uint[]{ (uint)item4 });
				if ((object)done34.Row != null)
				{
					s.Selected = done34.Row;
					int idx34 = s.Roster.FindIndex((CharRow c) => c.Id == done34.Row.Id);
					if (idx34 >= 0)
					{
						s.Roster[idx34] = done34.Row;
					}
				}
				_log.Write($"DIAG finish-quest34 id={s.Selected.Id} quest={item4} completed=[{string.Join(",", done34.Completed)}] already=[{string.Join(",", done34.AlreadyCompleted)}]");
				await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(s.Selected), "finish-quest-snapshot342", compressed: true);
				await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests)), "finish-quest-active561");
			}
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected)), "quest-list21");
			break;
		}
		case 35:
        case 623:
            if ((op == 35 && body.Length != 7) || (op == 623 && body.Length != 13)) break;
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
		case 36:
		{
			if ((object)s.Selected == null)
			{
				await SendAsync(stream, s, 1, 36, Packets.Fail(20), "fail-area-noselect");
				break;
			}
            if (body.Length < 9) break;
            if (s.ChannelEntryAreaPending)
            {
                // The first C36 on channel handoff replays the old channel's
                // area. Keep the room sent by entry N23 authoritative once.
                s.ChannelEntryAreaPending = false;
                s.Town = 38; s.Area = 1; s.X = 450; s.Y = 234; s.Dir = 5;
                _log.Write($"DIAG channel-entry-area-reset char={s.Selected.Id}");
            }
            else
            {
                int off12 = 0;
                s.Town = Wire.ReadU32(body, ref off12);
                s.Area = body[off12++];
                s.X = Wire.ReadU16(body, ref off12);
                s.Y = Wire.ReadU16(body, ref off12);
                if (body.Length > off12) s.Dir = body[off12];
            }
			_log.Write($"DIAG op36-set-area id={s.Selected?.Id} town={s.Town} area={s.Area} x={s.X} y={s.Y} dir={s.Dir}");
			await SendTownAreaAsync(stream, s);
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
			if (s.DungeonId != 7115 || s.Room != 2)
			{
				await SendAsync(stream, s, 1, 143, new byte[2] { 1, 0 }, "ack-tutorial-flag143");
				break;
			}
			await SendAsync(stream, s, 1, 143, S100LogBytes.Op143_Room3_12, "ack-tutorial-flag143-room3");
			await SendAsync(stream, s, 0, 13, S100LogBytes.Op13_Room3_464, "tutorial-room3-op13");
			_log.Write($"DIAG op143 room3 char={s.Selected?.Id} sent op13 464B (clear trigger)");
			break;
		case 15:
			await SendAsync(stream, s, 1, 15, new byte[3] { 1, 1, 0 }, "ack-enter-dungeon15");
			await SendAsync(stream, s, 0, 27, new byte[47], "dungeon-list27-zeros");
			break;
		case 16:
		{
			int off4 = 0;
			s.DungeonId = Wire.ReadU32(body, ref off4);
			if (s.DungeonId == 7115 && (object)s.Selected != null && CharStore.IsTutorialFinished(s.Selected))
			{
				s.Town = 38u;
				s.Area = 1u;
				s.X = 450;
				s.Y = 234;
				s.Dir = 5;
				s.Phase = "Town";
				List<byte> list4 = new List<byte> { 1, 3 };
				Wire.PutU16(list4, (ushort)s.Selected.Id);
				await SendAsync(stream, s, 1, 16, list4.ToArray(), "ack-select-dungeon16");
				_log.Write($"DIAG op16 tutorial-finished redirect id={s.Selected.Id} -> town 38 seria-room area1 (450,234)");
				await TownBurstAsync(stream, s);
				break;
			}
			int cargoNewCapacity64 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigue(s.Selected));
			int cargoNewStage64 = (((object)s.Selected == null) ? 156 : CharStore.GetFatigueLimit(s.Selected));
			if (s.DungeonId != 7115 && (object)s.Selected != null)
			{
				(int, int) tuple3 = _store.ChargeFatigue(s.Account, s.Selected.Id);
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
			s.MapId = Packets.DungeonFirstRoom(s.DungeonId);
			s.Kills = 0;
			s.Room = 0;
			s.Op43Count = 0;
			s.PickedDrops.Clear();
			s.RoomKills.Clear();
			s.Op31Sent = false;
			s.Phase = "DungeonSelect";
			await SendAsync(stream, s, 0, 9, S100LogBytes.DungeonOp9.ToArray(), "dungeon-op9");
			List<byte> list5 = new List<byte> { 1, 3 };
			Wire.PutU16(list5, (ushort)(s.Selected?.Id ?? 0));
			await SendAsync(stream, s, 1, 16, list5.ToArray(), "ack-select-dungeon16");
			await SendAsync(stream, s, 0, 5, S100LogBytes.DungeonOp5.ToArray(), "dungeon-op5");
			await SendAsync(stream, s, 0, 105, new byte[1], "dungeon-105");
			await SendAsync(stream, s, 0, 2, DungeonUserInfo637For(s), "dungeon-userinfo637");
			await SendAsync(stream, s, 0, 13, Packets.ItemHead13(), "dungeon-item13-head");
			await SendAsync(stream, s, 0, 1437, S100LogBytes.Town1437.ToArray(), "dungeon-1437");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(47u), "dungeon-item13-c47");
			await SendAsync(stream, s, 0, 2, DungeonUserInfo549For(s), "dungeon-userinfo549");
			uint sid = (((object)s.Selected != null) ? ((uint)Math.Max(0, CharStore.GetGold(s.Selected))) : 0u);
			List<(int Slot, long ItemId, long Count)> dungeonInv = (((object)s.Selected == null) ? new List<(int, long, long)>() : CharStore.GetInventory(s.Selected));
			ushort noti = (ushort)(((object)s.Selected != null) ? CharStore.GetExpansionExtraSlots(s.Selected) : 0);
			await SendAsync(stream, s, 0, 13, Packets.ItemMain13(sid, dungeonInv, noti), "dungeon-item13-main");
			s.BackpackInitSent = true;
			_log.Write($"DIAG dungeon-item13-main id={s.Selected?.Id} count={2 + dungeonInv.Count} gold={sid} extraSlots={noti} (no equip rows, equipped stays in op2)");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(7u), "dungeon-item13-c7");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(31u), "dungeon-item13-c31");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(38u), "dungeon-item13-c38");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(46u), "dungeon-item13-c46");
			await SendAsync(stream, s, 0, 13, Packets.ItemContainer13(48u), "dungeon-item13-c48");
			await SendAsync(stream, s, 0, 205, S100LogBytes.Town205.ToArray(), "dungeon-205");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_0.ToArray(), "dungeon-537-0");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_1.ToArray(), "dungeon-537-1");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_2.ToArray(), "dungeon-537-2");
			await SendAsync(stream, s, 0, 537, S100LogBytes.Town537_3.ToArray(), "dungeon-537-3");
			await SendAsync(stream, s, 0, 1947, S100LogBytes.Town1947.ToArray(), "dungeon-1947");
			await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14A(), "dungeon-item14a");
			await SendAsync(stream, s, 0, 14, Packets.ItemUpdate14B(), "dungeon-item14b");
			await SendAsync(stream, s, 0, 1617, S100LogBytes.Town1617.ToArray(), "dungeon-1617");
			byte[] array = S100LogBytes.Town86.ToArray();
			array[1] = (byte)s.Selected.Id;
			await SendAsync(stream, s, 0, 86, array, "dungeon-86");
			await SendAsync(stream, s, 0, 251, S100LogBytes.Town251.ToArray(), "dungeon-251");
			await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_0.ToArray(), "dungeon-1546-0");
			await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_1.ToArray(), "dungeon-1546-1");
			await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_2.ToArray(), "dungeon-1546-2");
			await SendAsync(stream, s, 0, 1546, S100LogBytes.Town1546_3.ToArray(), "dungeon-1546-3");
			await SendAsync(stream, s, 0, 28, Packets.DungeonInfo(s.DungeonId), "dungeon-info28");
			await SendAsync(stream, s, 0, 29, Packets.StartMap(s.MapId, 523124044u), "start-map29");
			await SendAsync(stream, s, 0, 36, Packets.Fatigue(cargoNewStage64 - cargoNewCapacity64, cargoNewStage64), "dungeon-fatigue36");
			await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "dungeon-noti120");
			break;
		}
		case 37:
		{
			s.Phase = "Dungeon";
			await SendAsync(stream, s, 1, 37, Packets.Ack(), "ack-finish-loading37");
			await SendAsync(stream, s, 0, 30, new byte[5], "finish-loading30-zeros");
			await SendAsync(stream, s, 0, 19, Packets.SkillInfo(AvailableSp(s, s.Selected?.Level ?? 1), SkillList(s)), "finish-skill19");
			await SendAsync(stream, s, 0, 1361, S100LogBytes.Town1361.ToArray(), "finish-1361");
			await SendAsync(stream, s, 0, 120, S100LogBytes.TownOp120Noti.ToArray(), "finish-noti120");
			await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "finish-fatigue36");
			byte[] array2 = S100LogBytes.DungeonOp3.ToArray();
			array2[1] = (byte)s.Selected.Id;
			await SendAsync(stream, s, 0, 3, array2, "finish-op3");
			await SendAsync(stream, s, 0, 172, S100LogBytes.Town172.ToArray(), "finish-172");
			await SendAsync(stream, s, 0, 174, S100LogBytes.Town174.ToArray(), "finish-174");
			await SendAsync(stream, s, 0, 528, S100LogBytes.Town528.ToArray(), "finish-528");
			await SendAsync(stream, s, 0, 473, S100LogBytes.Town473.ToArray(), "finish-473");
			break;
		}
		case 39:
		{
			int off16 = 0;
			uint sid = Wire.ReadU32(body, ref off16);
			s.Kills++;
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
			if (noti != 0)
			{
				await SendAsync(stream, s, 0, 38, S100LogBytes.Op38_Clear170((ushort)sid, noti, clearCtr, (byte)s.Selected.Id), "die-monster38-clear170");
				_log.Write($"DIAG op38 clear170 actor={sid} echo={noti} ctr={clearCtr} id={s.Selected.Id}");
			}
			else
			{
				List<byte> list12 = new List<byte>();
				Wire.PutU16(list12, (ushort)sid);
				Wire.PutU32(list12, 0u);
				list12.Add(byte.MaxValue);
				Wire.PutU16(list12, 0);
				await SendAsync(stream, s, 0, 38, list12.ToArray(), "die-monster38");
			}
			int num59 = s.Selected?.Level ?? 1;
			ulong advExpb = (ulong)s.Kills * 46uL;
			if ((object)s.Selected != null)
			{
				int level3 = s.Selected.Level;
				(num59, advExpb) = _store.AddExp(s.Account, s.Selected.Id, 46uL);
				if (num59 != level3)
				{
					_log.Write($"DIAG exp-levelup id={s.Selected.Id} level={level3}->{num59} totalExp={advExpb} sp={AvailableSp(s, num59)}");
				}
				s.Selected = s.Selected with
				{
					Level = num59
				};
				int num60 = s.Roster.FindIndex((CharRow c) => c.Id == s.Selected.Id);
				if (num60 >= 0)
				{
					s.Roster[num60] = s.Selected;
				}
				if (num59 == 100 && level3 < 100)
				{
					var gear100 = _store.EnsureLevel100Gear(s.Account, s.Selected.Id);
					if (gear100.Granted != null)
					{
						if ((object)gear100.Row != null)
						{
							s.Selected = gear100.Row;
							int gi100 = s.Roster.FindIndex((CharRow c) => c.Id == gear100.Row.Id);
							if (gi100 >= 0)
							{
								s.Roster[gi100] = gear100.Row;
							}
						}
						foreach (var (item100, slot100) in gear100.Granted)
						{
							await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot100, item100, 1), "level100-gear14");
						}
						_log.Write($"DIAG level100-gear-granted id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} items=[{string.Join(",", gear100.Granted.Select(g => g.ItemId))}]");
					}
					else
					{
						_log.Write($"DIAG level100-gear-skipped id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} level={level3}->{num59}");
					}
					var weapon100 = _store.EnsureLevel100Weapon(s.Account, s.Selected.Id);
					if (weapon100.Granted != null)
					{
						if ((object)weapon100.Row != null)
						{
							s.Selected = weapon100.Row;
							int wi100 = s.Roster.FindIndex((CharRow c) => c.Id == weapon100.Row.Id);
							if (wi100 >= 0)
							{
								s.Roster[wi100] = weapon100.Row;
							}
						}
						await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(weapon100.Granted.Value.Slot, weapon100.Granted.Value.ItemId, 1), "level100-weapon14");
						_log.Write($"DIAG level100-weapon-granted id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} item={weapon100.Granted.Value.ItemId}");
					}
					else
					{
						_log.Write($"DIAG level100-weapon-skipped id={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} level={level3}->{num59}");
					}
				}
			}
			await SendAsync(stream, s, 0, 37, Packets.ExpBody((byte)num59, advExpb, (ushort)AvailableSp(s, num59)), "exp37");
			byte[] array6 = new byte[50];
			ushort num61 = (ushort)s.Selected.Id;
			array6[0] = (byte)(num61 & 0xFF);
			array6[1] = (byte)((num61 >> 8) & 0xFF);
			array6[2] = 40;
			array6[6] = 1;
			ulong totExp475 = (ulong)Math.Floor((double)advExpb * 0.3);
			BitConverter.GetBytes(totExp475).CopyTo(array6, 14);
			array6[23] = 101;
			array6[24] = 205;
			array6[25] = 29;
			await SendAsync(stream, s, 0, 1337, array6, "kill1337");
			_log.Write($"DIAG op1337 id={s.Selected.Id} advExp={totExp475} totalExp={advExpb}");
			s.RoomKills.Add(sid);
			if (!s.Op31Sent && s.DungeonId == 7115 && s.Room == 3 && s.RoomKills.Count >= 5)
			{
				s.Op31Sent = true;
				_log.Write($"DIAG op31 dungeon-clear room4 kills={s.RoomKills.Count}");
				await SendAsync(stream, s, 0, 31, new byte[1], "dungeon-clear31");
			}
			break;
		}
		case 45:
		{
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
				var (num62, num63) = Packets.RoomAt(s.DungeonId, b2, b3);
				if (num63 < 0)
				{
					_log.Write($"DIAG next-room45 DROP id={s.Selected?.Id} dungeon={s.DungeonId} tx={b2} ty={b3} (no room at coords)");
					break;
				}
				s.MapId = num62;
				s.Room = num63;
				room29 = Packets.StartMap(num62, 523124044u);
				_log.Write($"DIAG next-room45 id={s.Selected?.Id} dungeon={s.DungeonId} tx={b2} ty={b3} roomIdx={num63} mapId={num62}");
			}
			s.RoomKills.Clear();
			await SendAsync(stream, s, 1, 45, new byte[1] { 1 }, "ack-next-room45");
			await SendAsync(stream, s, 0, 29, room29.ToArray(), $"start-map29-room{s.Room}");
			await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "next-room-fatigue36");
			break;
		}
		case 43:
		{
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
			await SendAsync(stream, s, 1, 46, new byte[3], "ack-clear46");
			if (s.DungeonId == 7115)
			{
				MarkTutorialFinished(s);
			}
			break;
		case 42:
		{
			if (s.DungeonId == 7115)
			{
				MarkTutorialFinished(s);
			}
			uint exitTown = 38u;
			uint exitArea;
			int exitX;
			int exitY;
			byte exitDir;
			if (s.DungeonId == 7115)
			{
				exitArea = 0u;
				exitX = 1677;
				exitY = 222;
				exitDir = 5;
			}
			else
			{
				exitArea = 2u;
				exitX = 131;
				exitY = 249;
				exitDir = 5;
			}
			s.Town = exitTown;
			s.Area = exitArea;
			s.X = exitX;
			s.Y = exitY;
			s.Dir = exitDir;
			s.Phase = "Town";
			_log.Write($"DIAG exit-phase id={s.Selected?.Id} phase=Town (exit-dungeon, was Dungeon)");
			byte[] body4 = Packets.UserArea((uint)s.Selected.Id, exitTown, exitArea, exitX, exitY, exitDir);
			_log.Write($"DIAG exit-dungeon id={s.Selected.Id} dungeon={s.DungeonId} -> town={exitTown} area={exitArea} x={exitX} y={exitY}");
			await SendAsync(stream, s, 0, 23, body4, "exit-area23");
			await SendAsync(stream, s, 0, 24, Packets.AreaUsersSelf(exitTown, exitArea, (uint)s.Selected.Id, exitX, exitY, exitDir), "exit-areausers24");
			await SendAsync(stream, s, 0, 2086, S100LogBytes.ExitOp2086.ToArray(), "exit-2086");
			await SendAsync(stream, s, 0, 1734, S100LogBytes.ExitOp1734.ToArray(), "exit-1734");
			await SendAsync(stream, s, 0, 345, S100LogBytes.ExitOp345.ToArray(), "exit-345");
			_log.Write($"DIAG exit-quest561 id={s.Selected?.Id} active=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests)), "exit-quest561");
			await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(s.Selected), "exit-snapshot342", compressed: true);
			_log.Write($"DIAG exit-quest21 id={s.Selected?.Id} level={s.Selected?.Level} quests=[{string.Join(",", s.AcceptedQuests)}]");
			await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected?.Level ?? 1, s.Selected==null?Array.Empty<uint>():QuestCatalog.Available(s.Selected)), "exit-questlist21");
			await SendAsync(stream, s, 1, 42, new byte[1] { 1 }, "ack-exit42");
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
		case 1430:
		{
			int off9 = 0;
			int num38 = (int)Wire.ReadU32(body, ref off9);
			if (num38 < 0 || off9 + num38 > body.Length)
			{
				await SendAsync(stream, s, 1, 1430, Packets.Fail(1), "fail-check-name1430");
				break;
			}
			string text5 = Encoding.GetEncoding(54936).GetString(body, off9, num38);
			_log.Write("check-name1430 account=" + s.Account + " name=" + text5);
			List<byte> list8 = new List<byte> { 1 };
			Wire.PutU32(list8, (uint)num38);
			list8.AddRange(Encoding.GetEncoding(54936).GetBytes(text5));
			await SendAsync(stream, s, 1, 1430, list8.ToArray(), "ack-check-name1430");
			break;
		}
		case 1436:
		{
			int off7 = 0;
			int num31 = (int)Wire.ReadU32(body, ref off7);
			if (num31 < 0 || off7 + num31 > body.Length)
			{
				await SendAsync(stream, s, 1, 1436, Packets.Fail(1), "fail-check-name");
				break;
			}
			string text4 = Encoding.GetEncoding(54936).GetString(body, off7, num31);
			_log.Write("check-adventure-group-name account=" + s.Account + " name=" + text4);
			List<byte> list6 = new List<byte> { 1 };
			Wire.PutU32(list6, (uint)num31);
			list6.AddRange(Encoding.GetEncoding(54936).GetBytes(text4));
			await SendAsync(stream, s, 1, 1436, list6.ToArray(), "ack-check-name1436");
			break;
		}
		case 684:
		{
			int off5 = 0;
			int num27 = (int)Wire.ReadU32(body, ref off5);
			if (num27 < 0 || off5 + num27 > body.Length)
			{
				await SendAsync(stream, s, 1, 684, Packets.Fail(1), "fail-adventure-group");
				break;
			}
			string text3 = Encoding.GetEncoding(54936).GetString(body, off5, num27);
			s.AdventureGroup = text3;
			_store.SetAdventureGroup(s.Account, text3);
			_log.Write("adventure-group account=" + s.Account + " name=" + text3);
			await SendAsync(stream, s, 1, 684, new byte[1] { 1 }, "ack-adventure-group");
			break;
		}
		case 1715:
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
			}
			break;
		case 585:
		{
			if (s.Account != null)
			{
				break;
			}
			string text = ((body.Length >= 20) ? Encoding.ASCII.GetString(body, 8, 12) : "");
			s.Mac = text;
			_log.Write("DIAG op585 mac=" + text + " remote=" + remote);
			if (_handoff != null && _handoff.TryTake(text, remote, out string handoffAccount))
			{
				s.Account = handoffAccount;
                s.ChannelReconnect = true;
				s.Authed = true;
				_store.EnsureAccount(handoffAccount);
				// Channel switch: the new session never receives op8, so the
				// roster must be inherited here (S100: new session inherits
				// roster only). Without this, op4 select fails with
				// num32(0) >= Roster.Count(0).
				s.Roster = _store.ListCharacters(handoffAccount);
				_log.Write($"DIAG roster-inherited-from-handoff account={handoffAccount} chars={s.Roster.Count}");
				_log.Write($"DIAG session-account mid={handoffAccount} remote={remote} mac={text} from=channel-handoff");
				break;
			}
			if (_pending != null && _pending.TryTake(text, out string account))
			{
				s.Account = account;
				s.Authed = true;
				_store.EnsureAccount(account);
				_log.Write($"DIAG session-account mid={account} remote={remote} mac={text} from=pending-login-by-mac");
				break;
			}
			if (!s.IsLoopback)
			{
				_log.Write($"DIAG session-account rejected remote={remote} mac={text} missing matching authentication; login again");
				throw new InvalidDataException("missing matching authentication; login again");
			}
			s.Account = "local";
			s.Authed = true;
			_store.EnsureAccount("local");
			_log.Write($"DIAG session-account mid=local remote={remote} mac={text} from=loopback-fallback");
			break;
		}
		case 105:
			await SendAsync(stream, s, 0, 9, NativePartyInfo(s), "party-info9");
			break;
		case 197:
			await SendAsync(stream, s, 0, 343, new byte[3] { 1, 0, 4 }, "ack-197-op343");
			break;
		default:
			_log.Write($"game unknown opcode={op} from={remote} account={s.Account ?? "-"} body={body.Length} (no reply)");
			break;
		case 38:
		case 433:
		case 1256:
		case 1270:
		case 1314:
		case 1929:
		case 1957:
		case 1959:
			break;
		}
		async Task FailBuySkill(ushort code, string why)
		{
			_log.Write($"DIAG buy-skill29 FAIL id={s.Selected?.Id} code={code} {why}");
			await SendAsync(stream, s, 1, 29, Packets.BuySkillFail(code), "buy-skill29-fail");
			if ((object)s.Selected != null)
			{
				await SendAsync(stream, s, 0, 19, Packets.SkillInfoTown(AvailableSp(s, s.Selected.Level), SkillList(s)), "buy-skill29-fail-resync19");
			}
		}
	}

	public static bool SharesTown(GameSession a, GameSession b)
	{
        // Town38/area1 is each character's private Seria room. Membership
        // in the same party does not grant shared scene visibility there.
        if ((a.Town == 38 && a.Area == 1) || (b.Town == 38 && b.Area == 1)) return false;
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

	private async Task SyncTownPresenceAsync(GameSession source, ushort op, byte[] body, bool disconnected = false)
	{
		await _townGate.WaitAsync();
		try
		{
			if (disconnected)
			{
				_townViews.Remove(source);
			}
			GameSession[] sessions = (from s in _online.Values.Distinct()
				where s.Selected != null && s.Stream != null
				select s).ToArray();
			GameSession[] array = sessions;
			foreach (GameSession target in array)
			{
				if (target.Phase != "Town")
				{
					_townViews.Remove(target);
					continue;
				}
				GameSession[] peers = sessions.Where((GameSession s) => SharesTown(target, s)).ToArray();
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
				foreach (int item in known.Except(ids))
				{
					List<byte> list = new List<byte>();
					Wire.PutU16(list, (ushort)item);
					await SendToSessionAsync(target, 0, 6, list.ToArray(), $"town-peer-leave6 char={item} to={target.Selected.Id}");
                    // Always drop the cached actor on leave, even for a party member:
                    // the client clears the actor on op6, so a reunion must replay op2.
                    // (2026-11-29 room-switch fix: same-party exemption kept the actor
                    // cached and op2 was skipped on reunion, leaving the peer invisible.)
                    if (_online.TryGetValue(item,out var departed) && SameActiveParty(target,departed)) _log.Write($"DIAG town-peer-replay id={target.Selected.Id} peer={item} party={target.PartyId}");
                    target.KnownTownActors.TryRemove(item,out _);
				}
				foreach (GameSession peer in peers.Where((GameSession s) => reload || !known.Contains(s.Selected.Id)))
				{
                    if (!SameActiveParty(target,peer) || !target.KnownTownActors.ContainsKey(peer.Selected.Id))
                        await SendTownPeerInfoAsync(target,peer);
				}
				if ((reload || !known.SetEquals(ids)) && (ids.Count > 0 || known.Count > 0))
				{
					await SendToSessionAsync(target, 0, 24, TownAreaUsers(target, peers), $"town-peers24 self={target.Selected.Id} peers=[{string.Join(",", ids)}] port={target.GamePort}");
				}
				_townViews[target] = new TownView(target.Town, target.Area, target.GamePort, ids);
			}
			if (disconnected || (op != 35 && op != 623) || (op == 35 ? body.Length != 7 : body.Length != 13) || !(source.Phase == "Town") || !(source.Selected != null))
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
}














