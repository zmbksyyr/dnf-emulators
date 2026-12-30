using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// 公会（G1）客户端封包处理器。
///
/// 只承载**已定案**的三个 op：
/// <list type="bullet">
/// <item><see cref="Cn115GuildWire.SettingsOpCode"/> 会长设置；已证 ACK 仅在事务持久化之后发送。</item>
/// <item><see cref="Cn115GuildWire.SnapshotOpCode"/> 公会公开资料查询；不写入申请、访问数或会员状态。</item>
/// <item><see cref="Cn115GuildWire.HallOpCode"/> 大厅 NPC 动作，body 57B 定长（动作 1=升级 / 2=契约 / 3=训练确认 / 6=训练选择）。</item>
/// </list>
/// B 级候选号（<see cref="Cn115GuildWire.CandidateOps"/>）**不注册**：注册了就会把
/// "不知道语义的包"当成"已知动作"执行，比不处理更危险。
///
/// 内部 GuildStatus 不能直接作为客户端线码。C732 使用已证 1B/3B 回复；大厅状态走 N1810；
/// C737 公开投影与 C365 会员快照相互独立，不构造 C1763 未知业务提示码。
/// </summary>
public sealed class Cn115GuildHandler : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode { get; }

	public Cn115GuildHandler(Cn115GuildService guild, IProtocolLog log, ushort opCode)
	{
		this.guild = guild;
		this.log = log;
		OpCode = opCode;
	}

	private readonly Cn115GuildService guild;

	private readonly IProtocolLog log;

	private sealed class RequestGate
	{
		public readonly SemaphoreSlim Serial = new(1, 1);
	}
	private static readonly ConditionalWeakTable<GameConnectionState, RequestGate> RequestGates = new();

	// One audience per actual guild service, never a process-wide list of players.
	// Entries are weak and hold the exact selection generation that registered them.
	private static readonly ConditionalWeakTable<Cn115GuildService, NoticeAudience> NoticeAudiences = new();
	private sealed record NoticeSelection(WeakReference<GameConnectionState> Connection,
		long Account, long Character, string Token, byte[] Key,
		Cn115TitleSync.SelectionToken Selection, byte Server, byte Channel)
	{
		public bool TryCurrent(out GameConnectionState connection)
		{
			connection = null!;
			if (!Connection.TryGetTarget(out var current) || current.Disconnected.IsCancellationRequested
				|| current.Session.State != SessionState.CharacterSelected
				|| current.Session.AccountId != Account || current.Session.SelectedCharacterId != Character
				|| !ReferenceEquals(current.Session.Token, Token) || !ReferenceEquals(current.Cn115KeyMaterial, Key)
				|| current.Cn115ServerNo != Server || current.Cn115ChannelNo != Channel
				|| !Cn115TitleSync.IsCurrentSelection(current, Account, Character, Selection)) return false;
			connection = current; return true;
		}
	}
	private sealed class NoticeAudience
	{
		private readonly object gate = new();
		private readonly List<NoticeSelection> members = new();
		public void Track(NoticeSelection entry)
		{
			lock (gate)
			{
				entry.Connection.TryGetTarget(out var connection);
				members.RemoveAll(m => !m.TryCurrent(out var current) || ReferenceEquals(current, connection));
				members.Add(entry);
			}
		}
		public NoticeSelection[] Snapshot()
		{
			lock (gate)
			{
				members.RemoveAll(m => !m.TryCurrent(out _));
				return members.ToArray();
			}
		}
	}
	private static NoticeSelection NoticeTarget(GameConnectionState connection, long account,
		long character, string token, byte[] key, Cn115TitleSync.SelectionToken selection)
		=> new(new(connection), account, character, token, key, selection,
			connection.Cn115ServerNo, connection.Cn115ChannelNo);

	private byte[]? Key(GameConnectionState connection) =>
		connection.Cn115KeyMaterial is { Length: 334 } key ? key : null;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length < Cn115GuildWire.HeaderLength || frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1, 2)) != OpCode
			|| BinaryPrimitives.ReadInt32LittleEndian(frame.Span.Slice(3, 4)) != frame.Length)
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", "invalid guild frame header; no mutation", connection.ConnectionId);
			return;
		}
		if (OpCode == Cn115GuildWire.SettingsOpCode
			&& (frame.Length <= Cn115GuildWire.HeaderLength
				|| (frame.Length - Cn115GuildWire.HeaderLength) % Cn115GuildWire.SettingsRequest.CipherBlockSize != 0
				|| frame.Length - Cn115GuildWire.HeaderLength > Cn115GuildWire.SettingsRequest.MaxEncryptedLength))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", "C732 incomplete or oversized encrypted frame; no mutation", connection.ConnectionId);
			return;
		}
		if (OpCode == Cn115GuildWire.NoticeOpCode
			&& (frame.Length <= Cn115GuildWire.HeaderLength
				|| (frame.Length - Cn115GuildWire.HeaderLength) % Cn115GuildWire.NoticeRequest.CipherBlockSize != 0
				|| frame.Length - Cn115GuildWire.HeaderLength > Cn115GuildWire.NoticeRequest.MaxEncryptedLength))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", "C154 incomplete or oversized encrypted frame; no mutation", connection.ConnectionId);
			return;
		}
		if (OpCode == Cn115GuildWire.HallOpCode && frame.Length != Cn115GuildWire.HeaderLength + Cn115GuildWire.HallEncryptedBodyLength)
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", "C1763 incomplete encrypted frame; no mutation", connection.ConnectionId);
			return;
		}
		if (OpCode == Cn115GuildMemberSnapshotWire.RequestOpCode
			&& frame.Length != Cn115GuildWire.HeaderLength
			&& frame.Length != Cn115GuildWire.HeaderLength + 8)
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", "C365 rejected encrypted length", connection.ConnectionId);
			return;
		}
		byte[]? key = Key(connection);
		if (key is null || connection.Session.State != SessionState.CharacterSelected)
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"op {OpCode} without selected character; no reply", connection.ConnectionId);
			return;
		}

		long characterId = connection.Session.SelectedCharacterId ?? 0L;
		if (characterId <= 0L)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		string? sessionToken = connection.Session.Token;
		var selection = Cn115TitleSync.CaptureSelection(connection);
		using var selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
		ct = selectedRequest.Token;
		EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);

		byte[] body;
		try
		{
			body = Cn115PacketCipher.Transform(key, OpCode, frame.Span.Slice(Cn115GuildWire.HeaderLength), encrypt: false);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"op {OpCode} decrypt failed: {ex.GetType().Name}", connection.ConnectionId);
			return;
		}

		// C2S sequence is a u16 at header offset 11, not the S2C CRC field.
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));
		// Capture before waiting on the per-connection request gate. A queued
		// request must keep its observed stream generation, not a later one.
		long noticeSerial = OpCode == Cn115GuildWire.NoticeOpCode
			? GameDispatcher.ObserveRequestSequence(connection, sequence) : sequence;
		long settingsSerial = OpCode == Cn115GuildWire.SettingsOpCode
			? GameDispatcher.ObserveRequestSequence(connection, sequence) : sequence;
		var requestGate = RequestGates.GetValue(connection, _ => new RequestGate());
		await requestGate.Serial.WaitAsync(ct).ConfigureAwait(false);
		try
		{
		// A request may have waited while another operation/selection was in flight.
		// Never execute it for the character captured before that wait.
		if (connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.SelectedCharacterId != characterId
			|| connection.Session.AccountId != accountId
			|| !ReferenceEquals(connection.Session.Token, sessionToken)
			|| !ReferenceEquals(connection.Cn115KeyMaterial, key))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", "session changed while guild request queued; no mutation", connection.ConnectionId);
			return;
		}
		EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
        if (OpCode == Cn115GuildBasePreflight.OpCode)
        {
            if (!Cn115GuildBasePreflight.IsEmptyRequest(body))
            {
                log.Write(ProtocolLogLevel.Warn, "GUILD", "C228 malformed request; no reply or mutation", connection.ConnectionId);
                return;
            }
            var content = PvfGameContent.Current;
            if (content is null)
            {
                log.Write(ProtocolLogLevel.Warn, "GUILD", "C228 current PVF unavailable; no reply or mutation", connection.ConnectionId);
                return;
            }
            var funds = guild.Store.ReadBasePreflight(accountId!.Value, characterId);
            var decision = Cn115GuildBasePreflight.Evaluate(funds,content.GuildBase);
            void CurrentTown()
            {
                EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
                if (!connection.QuestTownId.HasValue || connection.QuestDungeonMenu || connection.QuestAdventure!=null ||
                    (connection.SceneEntrySent && !connection.TutorialReturnSent))
                    throw new OperationCanceledException("Guild construction requires town");
            }
            bool built = false;
            if (decision.Error==0 && funds is {} cost && guild.Training is {} training)
            {
                var result = training.Construct(accountId.Value,characterId,cost.GuildId,content.GuildBase,CurrentTown);
                built = result.Ok && result.Code=="built";
                decision = new(built ? (ushort)0 : result.Code switch
                {
                    "tickets"=>Cn115GuildBasePreflight.InsufficientTickets,
                    "gold"=>Cn115GuildBasePreflight.InsufficientGold,
                    "points"=>Cn115GuildBasePreflight.InsufficientPoints,
                    _=>Cn115GuildBasePreflight.Unavailable
                }, result.Code??"unavailable");
            }
            EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
            ushort error = !built && decision.Error==0 ? Cn115GuildBasePreflight.Unavailable : decision.Error;
            log.Write(ProtocolLogLevel.Info, "GUILD", $"C228 character={characterId} status={decision.Status} built={built} error={error}", connection.ConnectionId);
            byte[] response = built ? new byte[]{1} : Cn115GuildWire.EncodeFailure(error);
            await connection.Sink.SendAsync(DNF115CN.Protocol.Game.GamePacketCn115.Seal(Category, OpCode,
                Cn115PacketCipher.Transform(key, OpCode, response, encrypt: true)),"CN115 guild base result",ct).ConfigureAwait(false);
            if (built && guild.Training is {} projection)
                await projection.SendAsync(connection,ct).ConfigureAwait(false);
            return;
        }

		if (OpCode == Cn115GuildMemberSnapshotWire.RequestOpCode)
		{
			if (!Cn115GuildMemberSnapshotWire.IsEmptyRequest(body))
			{
				log.Write(ProtocolLogLevel.Warn, "GUILD", "C365 rejected nonempty request", connection.ConnectionId);
				return;
			}
			if (guild.MemberProjection is null)
				throw new InvalidOperationException("C365 requires the host member projection");
			await guild.MemberProjection.RefreshAsync(connection, ct).ConfigureAwait(false);
			log.Write(ProtocolLogLevel.Info, "GUILD", $"C365 char={characterId} current member snapshot projected", connection.ConnectionId);
			return;
		}
		if (OpCode == Cn115GuildWire.NoticeOpCode)
		{
			await HandleNoticeAsync(connection, body, noticeSerial, accountId, characterId,
				sessionToken, key, selection, ct).ConfigureAwait(false);
			return;
		}
		if (OpCode == Cn115GuildWire.SettingsOpCode)
		{
			// C732 uses a durable SQLite receipt. Do not let the hall's in-memory
			// cache swallow an ACK or bypass a current membership/master recheck.
			await HandleSettingsAsync(connection, body, settingsSerial, accountId, characterId,
				sessionToken, key, selection, ct).ConfigureAwait(false);
			return;
		}
		if (OpCode == Cn115GuildWire.HallOpCode)
			await HandleHallAsync(connection, body, sequence, accountId, characterId, sessionToken, key, selection, ct).ConfigureAwait(false);
		else if (OpCode == Cn115GuildWire.SnapshotOpCode)
			await HandleSnapshotAsync(connection, body, accountId, characterId, sessionToken, key, selection, ct).ConfigureAwait(false);
		else log.Write(ProtocolLogLevel.Warn, "GUILD", $"op {OpCode} has no guild handler", connection.ConnectionId);
		}
		finally { requestGate.Serial.Release(); }
	}

	private static void EnsureSelection(GameConnectionState connection, long? accountId, long characterId,
		string? sessionToken, byte[] key, Cn115TitleSync.SelectionToken selection, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (accountId is not long account || connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.AccountId != accountId || connection.Session.SelectedCharacterId != characterId
			|| !ReferenceEquals(connection.Session.Token, sessionToken)
			|| !Cn115TitleSync.IsCurrentSelection(connection, account, characterId, selection)
			|| !ReferenceEquals(connection.Cn115KeyMaterial, key))
			throw new InvalidOperationException("Guild selected session changed; committed state will resynchronize on retry");
	}

	/// <summary>Called only after a successful selection; members recover the current,
	/// validated nonempty notice. No mutation, synthetic guild, or stale ACK is made.</summary>
	public async Task RestoreNoticeAsync(GameConnectionState connection, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
			|| connection.Cn115KeyMaterial is not { Length: 334 } key || string.IsNullOrEmpty(connection.Session.Token)) return;
		string token = connection.Session.Token;
		var selection = Cn115TitleSync.CaptureSelection(connection);
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
		ct = linked.Token;
		EnsureSelection(connection, account, character, token, key, selection, ct);
		var target = NoticeTarget(connection, account, character, token, key, selection);
		// Track even an empty/no notice: otherwise the first later announcement would
		// still require a second selection before this ordinary member could receive it.
		NoticeAudiences.GetValue(guild, _ => new NoticeAudience()).Track(target);
		if (guild.MemberProjection is not null)
			await guild.MemberProjection.RefreshAsync(connection, ct).ConfigureAwait(false);
		var current = guild.Store.ReadNoticeProjectionForMember(character);
		if (current is not null)
			await SendNoticeProjectionAsync(target, current.GuildId, ct).ConfigureAwait(false);
		// Recover persisted hall state on each selected session. Each guarded
		// projection rechecks the current member and the exact NPC row at write time.
		// Clear the previous role's training map even if the new role is guildless.
		if (guild.Training is {} training)
			await SendTrainingStateAsync(target, training, ct).ConfigureAwait(false);
		if (guild.Store.GuildOf(character) is not long hallGuild) return;
		using var hallDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
		hallDeadline.CancelAfter(TimeSpan.FromSeconds(2));
		foreach (long npcId in guild.Store.ReadHallNpcIds(hallGuild))
			await SendHallProjectionAsync(target, hallGuild, npcId, hallDeadline.Token).ConfigureAwait(false);
	}

	private async Task HandleNoticeAsync(GameConnectionState connection, byte[] body, long requestSerial,
		long? accountId, long characterId, string? sessionToken, byte[] key,
		Cn115TitleSync.SelectionToken selection, CancellationToken ct)
	{
		byte[] reply; long committedGuild = 0; byte sourceServer = connection.Cn115ServerNo;
		if (!Cn115GuildWire.NoticeRequest.TryParse(body, out var request, out ushort nativeError, out string error))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"C154 rejected: {error}", connection.ConnectionId);
			reply = Cn115GuildWire.EncodeFailure(nativeError);
		}
		else if (accountId is not long account || string.IsNullOrEmpty(sessionToken)) reply = Cn115GuildWire.EncodeFailure(7);
		else
		{
			// Preserve the existing u16 wire, v6 schema, public identity ABI and
			// cycle-zero legacy digest. Only later complete ordered-stream cycles
			// get a domain-separated namespace in the opaque session digest.
			if (requestSerial < 0) throw new InvalidOperationException("C154 sequence precedes the observed stream");
			byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken));
			long cycle = requestSerial >> 16;
			if (cycle != 0)
			{
				byte[] domain = Encoding.ASCII.GetBytes("CN115:C154:ordered-cycle:v1");
				byte[] scoped = new byte[domain.Length + digest.Length + sizeof(long)];
				domain.CopyTo(scoped, 0); digest.CopyTo(scoped, domain.Length);
				BinaryPrimitives.WriteInt64LittleEndian(scoped.AsSpan(domain.Length + digest.Length), cycle);
				digest = SHA256.HashData(scoped);
			}
			var identity = new Cn115GuildStore.NoticeIdentity(account,
				digest, unchecked((ushort)requestSerial), selection.Epoch);
			Cn115GuildStore.NoticeResult result;
			try
			{
				result = guild.SetNotice(characterId, identity, request,
					() => EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct));
			}
			catch (SqliteException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "GUILD", $"C154 transaction failed: sqlite={ex.SqliteErrorCode}", connection.ConnectionId);
				result = new(GuildStatus.Conflict);
			}
			reply = result.Ok ? new byte[] { 1 } : Cn115GuildWire.EncodeFailure(result.Status switch
			{ GuildStatus.NotMaster => (ushort)36, GuildStatus.NotInGuild or GuildStatus.NotFound => (ushort)34, _ => (ushort)7 });
			if (result.Ok) committedGuild = result.GuildId;
			log.Write(result.Ok ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "GUILD",
				$"C154 char={characterId} result={result.Status} replay={result.Replayed}", connection.ConnectionId);
		}
		try
		{
			// A still-connected sender can be stuck behind its serialized writer.
			// Bound and cancel the actual queued ACK/N141 work before awaiting it;
			// no abandoned write task may append an old ACK after this deadline.
			using var senderDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
			senderDeadline.CancelAfter(TimeSpan.FromSeconds(2));
			var senderToken = senderDeadline.Token;
			await SendCurrentAsync(connection, key, 1, Cn115GuildWire.NoticeOpCode, reply,
				"CN115 C154 persisted guild notice result", accountId, characterId, sessionToken, selection, senderToken).ConfigureAwait(false);
			if (committedGuild > 0 && accountId is long account && sessionToken is not null)
				await SendNoticeProjectionAsync(NoticeTarget(connection, account, characterId, sessionToken, key, selection),
					committedGuild, senderToken).ConfigureAwait(false);
		}
		finally
		{
			// The transaction already committed. A disconnected master cannot undo the
			// announcement or cancel delivery to the other independently selected members.
			if (committedGuild > 0)
				await BroadcastNoticeAsync(connection, committedGuild, sourceServer).ConfigureAwait(false);
		}
	}

	private async Task BroadcastNoticeAsync(GameConnectionState source, long guildId, byte sourceServer)
	{
		var sends = new List<Task>();
		foreach (var target in NoticeAudiences.GetValue(guild, _ => new NoticeAudience()).Snapshot())
		{
			if (target.Server != sourceServer || !target.TryCurrent(out var member)
				|| ReferenceEquals(member, source)) continue;
			sends.Add(SendNoticeToMemberAsync(target, guildId));
		}
		await Task.WhenAll(sends).ConfigureAwait(false);
	}

	private async Task SendNoticeToMemberAsync(NoticeSelection target, long guildId)
	{
		try { await SendNoticeProjectionAsync(target, guildId, CancellationToken.None).ConfigureAwait(false); }
		catch (Exception ex)
		{
			// Failure belongs only to this recipient. Other members still receive their
			// current notice, and SQLite/receipt state is never rolled back by delivery.
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"N141 member delivery deferred: {ex.GetType().Name}", null);
		}
	}

	private async Task<bool> SendNoticeProjectionAsync(NoticeSelection target, long guildId, CancellationToken ct)
	{
		if (!target.TryCurrent(out var connection)) return false;
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, target.Selection.Cancellation, connection.Disconnected);
		linked.CancelAfter(TimeSpan.FromSeconds(2));
		ct = linked.Token;
		Cn115GuildStore.NoticeProjection? ReadCurrent()
		{
			try { return guild.Store.ReadNoticeProjectionForMember(target.Character); }
			catch (Exception ex)
			{
				// A predicate executes inside the serialized socket writer. Database
				// errors must drop this projection, never escape and poison that stream.
				log.Write(ProtocolLogLevel.Warn, "GUILD", $"N141 member read deferred: {ex.GetType().Name}", connection.ConnectionId);
				return null;
			}
		}
		var projection = ReadCurrent();
		if (projection is null || projection.GuildId != guildId
			|| !new Cn115GuildWire.NoticeRequest(projection.Text).Validate(out _)) return false;
		bool Current()
		{
			if (ct.IsCancellationRequested || !target.TryCurrent(out var current) || !ReferenceEquals(current, connection)) return false;
			var now = ReadCurrent();
			return now is not null && now.GuildId == guildId && now.Text.AsSpan().SequenceEqual(projection.Text);
		}
		byte[] packet = GamePacketCn115.Seal(0, Cn115GuildWire.NoticeUpdateOpCode,
			Cn115PacketCipher.Transform(target.Key, Cn115GuildWire.NoticeUpdateOpCode,
				Cn115GuildWire.EncodeNoticeUpdate(projection.Text), encrypt: true));
		if (connection.Sink is IGuardedPacketSink guarded)
			return await guarded.SendGuardedAsync(packet, "CN115 guild N141 current member notice", Current, ct).ConfigureAwait(false);
		if (!Current()) return false;
		await connection.Sink.SendAsync(packet, "CN115 guild N141 current member notice", ct).ConfigureAwait(false);
		return true;
	}

	private async Task HandleSettingsAsync(GameConnectionState connection, byte[] body, long requestSerial,
		long? accountId, long characterId, string? sessionToken, byte[] key,
		Cn115TitleSync.SelectionToken selection, CancellationToken ct)
	{
		byte[] reply;
		if (!Cn115GuildWire.SettingsRequest.TryParse(body, out var request, out ushort nativeError, out string error))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"C732 rejected: {error}", connection.ConnectionId);
			reply = Cn115GuildWire.EncodeFailure(nativeError);
		}
		else if (accountId is not long account || string.IsNullOrEmpty(sessionToken))
		{
			reply = Cn115GuildWire.EncodeFailure(8);
		}
		else
		{
			// Keep the v6/public u16 identity and cycle-zero session digest intact.
			// Only a later complete ordered stream cycle gets a distinct opaque
			// namespace. Capture happened before the connection request-gate wait.
			if (requestSerial < 0) throw new InvalidOperationException("C732 sequence precedes the observed stream");
			byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken));
			long cycle = requestSerial >> 16;
			if (cycle != 0)
			{
				byte[] domain = Encoding.ASCII.GetBytes("CN115:C732:ordered-cycle:v1");
				byte[] scoped = new byte[domain.Length + digest.Length + sizeof(long)];
				domain.CopyTo(scoped, 0); digest.CopyTo(scoped, domain.Length);
				BinaryPrimitives.WriteInt64LittleEndian(scoped.AsSpan(domain.Length + digest.Length), cycle);
				digest = SHA256.HashData(scoped);
			}
			var identity = new Cn115GuildStore.SettingsIdentity(account,
				digest, unchecked((ushort)requestSerial), selection.Epoch);
			Cn115GuildStore.SettingsResult result;
			try
			{
				result = guild.SetSettings(characterId, identity, request,
					() => EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct));
			}
			catch (SqliteException ex)
			{
				// The transaction is already disposed/rolled back. A database failure
				// must never emit native success, including a failed receipt INSERT.
				log.Write(ProtocolLogLevel.Warn, "GUILD", $"C732 transaction failed: sqlite={ex.SqliteErrorCode}", connection.ConnectionId);
				result = new Cn115GuildStore.SettingsResult(GuildStatus.Conflict);
			}
			// DX proved these native error display meanings; never cast GuildStatus.
			reply = result.Ok ? new byte[] { 1 }
				: Cn115GuildWire.EncodeFailure(result.Status is GuildStatus.NotMaster or GuildStatus.NotInGuild ? (ushort)7 : (ushort)8);
			log.Write(result.Ok ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "GUILD",
				$"C732 char={characterId} mask=0x{request.ChangeMask:x} result={result.Status} replay={result.Replayed}; manager refresh gated", connection.ConnectionId);
		}
		EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
		await SendCurrentAsync(connection, key, 1, Cn115GuildWire.SettingsOpCode, reply,
            "CN115 C732 persisted guild settings result", accountId, characterId, sessionToken, selection, ct).ConfigureAwait(false);
	}

	private async Task BroadcastHallAsync(GameConnectionState source, long guildId,
		IReadOnlyList<long> npcIds, byte sourceServer)
	{
		var sends = new List<Task>();
		foreach (var target in NoticeAudiences.GetValue(guild, _ => new NoticeAudience()).Snapshot())
		{
			if (target.Server != sourceServer || !target.TryCurrent(out var member)
				|| ReferenceEquals(member, source)) continue;
			sends.Add(SendHallStatesToMemberAsync(target, guildId, npcIds));
		}
		await Task.WhenAll(sends).ConfigureAwait(false);
	}

	private async Task SendHallStatesToMemberAsync(NoticeSelection target, long guildId, IReadOnlyList<long> npcIds)
	{
		using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
		try
		{
			foreach (long npcId in npcIds)
				await SendHallProjectionAsync(target, guildId, npcId, deadline.Token).ConfigureAwait(false);
		}
		catch (Exception ex)
		{ log.Write(ProtocolLogLevel.Warn, "GUILD", $"N1810 member delivery deferred: {ex.GetType().Name}", null); }
	}

	private async Task SendTrainingStateAsync(NoticeSelection target, Cn115GuildTraining training, CancellationToken ct)
	{
		if (!target.TryCurrent(out var connection) || connection.Session.AccountId is not long account) return;
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, target.Selection.Cancellation, connection.Disconnected);
		deadline.CancelAfter(TimeSpan.FromSeconds(2));
		byte[] state = training.TrainingSlots(account, target.Character);
		bool Current() => !deadline.IsCancellationRequested && target.TryCurrent(out var active)
			&& ReferenceEquals(active, connection) && active.Session.AccountId == account
			&& state.AsSpan().SequenceEqual(training.TrainingSlots(account, target.Character));
		const ushort op = Cn115GuildWire.TrainingStateOpCode;
		byte[] packet = GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(target.Key, op, state, encrypt: true));
		const string label = "CN115 N1814 guild training selection";
		if (connection.Sink is IGuardedPacketSink guarded)
			await guarded.SendGuardedAsync(packet, label, Current, deadline.Token).ConfigureAwait(false);
		else if (Current())
			await connection.Sink.SendAsync(packet, label, deadline.Token).ConfigureAwait(false);
	}

	private async Task<bool> SendHallProjectionAsync(NoticeSelection target, long guildId, long npcId, CancellationToken ct)
	{
		if (!target.TryCurrent(out var connection)) return false;
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, target.Selection.Cancellation, connection.Disconnected);
		linked.CancelAfter(TimeSpan.FromSeconds(2));
		ct = linked.Token;
		Cn115GuildStore.HallProjection? ReadCurrent()
		{
			try
			{
				return guild.Store.ReadHallProjectionForMember(target.Character, npcId);
			}
			catch (Exception ex)
			{
				log.Write(ProtocolLogLevel.Warn, "GUILD", $"N1810 member read deferred: {ex.GetType().Name}", connection.ConnectionId);
				return null;
			}
		}
		var projection = ReadCurrent();
		if (projection is null || projection.GuildId != guildId) return false;
		byte[] state;
		try { state = Cn115GuildWire.EncodeNpcState(projection.Npc); }
		catch (ArgumentException) { return false; }
		bool Current() => !ct.IsCancellationRequested && target.TryCurrent(out var current)
			&& ReferenceEquals(current, connection) && ReadCurrent() == projection;
		async Task<bool> Send(byte category, ushort op, byte[] body, string label)
		{
			byte[] packet = GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(target.Key, op, body, encrypt: true));
			if (connection.Sink is IGuardedPacketSink guarded)
				return await guarded.SendGuardedAsync(packet, label, Current, ct).ConfigureAwait(false);
			if (!Current()) return false;
			await connection.Sink.SendAsync(packet, label, ct).ConfigureAwait(false);
			return true;
		}
		// Refresh the server-second origin per recipient, including replay/recovery.
		if (!await Send(1, Cn115GuildWire.ClockSyncOpCode,
			Cn115GuildWire.EncodeClockSync(guild.Clock.GetUtcNow().ToUnixTimeSeconds()),
			"CN115 guild C1960 current member clock").ConfigureAwait(false)) return false;
		return await Send(0, Cn115GuildWire.HallNpcStateOpCode, state,
			"CN115 guild N1810 current member NPC state").ConfigureAwait(false);
	}

    // Identity is rechecked inside the actual serialized writer, not merely before queueing.
    // A stale projection never undoes its already-committed guild receipt.
    private async Task SendCurrentAsync(GameConnectionState connection, byte[] key, byte category,
        ushort opcode, byte[] body, string label, long? accountId, long characterId, string? sessionToken,
        Cn115TitleSync.SelectionToken selection, CancellationToken ct)
    {
        bool Current() => !ct.IsCancellationRequested && !connection.Disconnected.IsCancellationRequested
            && accountId is long account && connection.Session.State == SessionState.CharacterSelected
            && connection.Session.AccountId == accountId && connection.Session.SelectedCharacterId == characterId
            && ReferenceEquals(connection.Session.Token, sessionToken)
            && ReferenceEquals(connection.Cn115KeyMaterial, key)
            && Cn115TitleSync.IsCurrentSelection(connection, account, characterId, selection);
        EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
        byte[] packet = GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(key, opcode, body, encrypt: true));
        if (connection.Sink is IGuardedPacketSink guarded)
        {
            if (!await guarded.SendGuardedAsync(packet, label, Current, ct).ConfigureAwait(false))
                throw new OperationCanceledException("Guild projection selection changed while queued");
        }
        else
        {
            EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
            await connection.Sink.SendAsync(packet, label, ct).ConfigureAwait(false);
        }
    }

#nullable enable annotations
	private async Task HandleSnapshotAsync(GameConnectionState connection, byte[] body,
		long? accountId, long characterId, string? sessionToken, byte[] key,
		Cn115TitleSync.SelectionToken selection, CancellationToken ct)
	{
		if (!Cn115GuildWire.SnapshotRequest.TryParse(body, out var request, out string error)
			|| !Cn115GuildText.TryDecode(request.NameBytes, Cn115GuildWire.ApplyRequest.MaxNameBytes, out _, out error))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"C737 invalid profile request: {error}", connection.ConnectionId);
			return;
		}

		// C737 is a public read, never an application. Keep one generic negative result for
		// missing, mismatched or unrepresentable profiles. The client handles error 34.
		var input = guild.Store.ReadSnapshotInput(request.NameBytes);
		byte[] reply = Array.Empty<byte>();
		bool ok = guild.Rules is { IsAvailable: true } rules &&
			Cn115GuildPublicProfile.TryEncode(request, input, rules, out reply);
		if (!ok) reply = Cn115GuildWire.EncodeFailure(34);
		EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct);
		await SendCurrentAsync(connection, key, 1, Cn115GuildWire.SnapshotOpCode, reply,
			"CN115 guild public profile", accountId, characterId, sessionToken, selection, ct).ConfigureAwait(false);
		log.Write(ProtocolLogLevel.Info, "GUILD", $"C737 {request.Variant} public profile success={ok}; read only", connection.ConnectionId);
	}
#nullable restore annotations

	private async Task HandleHallAsync(GameConnectionState connection, byte[] body, ushort sequence,
		long? accountId, long characterId, string? sessionToken, byte[] key,
		Cn115TitleSync.SelectionToken selection, CancellationToken ct)
	{
		if (!Cn115GuildWire.HallRequest.TryParse(body, out Cn115GuildWire.HallRequest request, out string error))
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"hall body rejected: {error}", connection.ConnectionId);
			return;
		}
		if (accountId is not long account || string.IsNullOrEmpty(sessionToken)) return;
		var source = NoticeTarget(connection, account, characterId, sessionToken, key, selection);
		var identity = new Cn115GuildStore.HallIdentity(account, SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken)), sequence, selection.Epoch);
		if ((request.Action is Cn115GuildWire.HallRequest.ActionTraining or Cn115GuildWire.HallRequest.ActionLearnTraining) && guild.Training is {} training)
		{
			try
			{
				var outcome = training.Purchase(account, characterId, identity, request, body,
					() => EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct));
				log.Write(outcome.Ok ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "GUILD",
					$"C1763 training char={characterId} -> {outcome.Code}; changed={outcome.Value}", connection.ConnectionId);
				if (outcome.Ok && source.TryCurrent(out _))
                {
                    await training.SendAsync(connection, ct).ConfigureAwait(false);
                    await SendTrainingStateAsync(source, training, ct).ConfigureAwait(false);
                }
			}
			catch (SqliteException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "GUILD", $"C1763 training transaction failed: sqlite={ex.SqliteErrorCode}", connection.ConnectionId);
			}
			return;
		}
		Cn115GuildStore.HallResult result;
		try
		{
			result = guild.ExecuteHall(characterId, identity, request, body,
				() => EnsureSelection(connection, accountId, characterId, sessionToken, key, selection, ct));
		}
		catch (SqliteException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "GUILD", $"C1763 transaction failed: sqlite={ex.SqliteErrorCode}; no success", connection.ConnectionId);
			return;
		}
		log.Write(result.Ok ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "GUILD",
			$"hall char={characterId} action={request.Action} npc={request.NpcId} -> {result.Status}; replay={result.Replayed}", connection.ConnectionId);
		if (result.Ok && result.Npc is { } npc)
		{
			byte sourceServer = source.Server;
			// CompleteDue settles every expired NPC in this guild, including rows other
			// than request.NpcId. Recover existing current rows on both commit and replay,
			// so a lost delivery is not made permanent by the durable receipt.
			IReadOnlyList<long> npcIds = new[] { npc.NpcId };
			try
			{
				var currentIds = guild.Store.ReadHallNpcIds(result.GuildId);
				if (currentIds.Count > 0) npcIds = currentIds;
			}
			catch (Exception ex)
			{
				// Enumeration is post-commit recovery, not a reason to lose the
				// previously supported requested-NPC projection or member fanout.
				log.Write(ProtocolLogLevel.Warn, "GUILD",
					$"N1810 NPC enumeration deferred: {ex.GetType().Name}; fallbackNpc={npc.NpcId}", connection.ConnectionId);
			}
			try
			{
				using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
				deadline.CancelAfter(TimeSpan.FromSeconds(2));
				foreach (long npcId in npcIds)
					await SendHallProjectionAsync(source, result.GuildId, npcId, deadline.Token).ConfigureAwait(false);
			}
			finally
			{
				// Commit is final even if the requesting master disconnects or its
				// serialized writer stalls. Other current members recover independently.
				await BroadcastHallAsync(connection, result.GuildId, npcIds, sourceServer).ConfigureAwait(false);
			}
		}
	}
}
