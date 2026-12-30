using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

























public enum AvatarOptionChangeStatus
{
	Applied = 1,
	NotOwned = 2,
	TicketMissing = 3,
	OptionNotAllowed = 4,
	SameOption = 5,
	LayoutUnknown = 6,
	InventoryChanged = 7,
	PartNotUsable = 8
}

public sealed record AvatarOptionChangeOutcome(AvatarOptionChangeStatus Status, byte[]? NewAvatarState = null, byte[]? NewTicketState = null)
{
	public bool Ok => Status == AvatarOptionChangeStatus.Applied;
}

public sealed class Cn115AvatarOptionChanges(PvfContentStore equipment, PvfContentStore stackables, SqliteConnectionFactory factory, PvfAvatarAbilityCatalog? abilities, IProtocolLog log)
{
	/// <summary>最近一次变更能选的属性集合上限（PVF 只定义到 255）。</summary>
	public const int OptionCeiling = 256;

	/// <summary>「当前已选属性」在 212B state 里的偏移。</summary>
	/// <summary>[SERVER_POLICY] Current CN115 avatar option is the u16 at state[11..13).
	/// Environment override remains available for a future client revision.</summary>
	public int OptionOffset { get; init; } = ReadServerPolicyOffset();

	private static int ReadServerPolicyOffset()
	{
		string? raw = Environment.GetEnvironmentVariable("CN115_AVATAR_OPTION_OFFSET");
		return string.IsNullOrWhiteSpace(raw) ? 11 : (int.TryParse(raw, out int offset) && offset >= 0 && offset + 1 < AvatarDyeLayout.AvatarStateLength ? offset : -1);
	}

	/// <summary>属性变更券允许作用的部位（1-based）区间；读自 [usable avatar index]，无该段时不限。</summary>
	public static (int First, int Last)? UsableParts(PvfContentRecord ticket)
	{
		if (!ticket.Sections.TryGetProperty("[usable avatar index]", out JsonElement value))
		{
			return null;
		}
		List<int> flat = AvatarDyeRule.Scalars(value);
		if (flat.Count == 0)
		{
			return null;
		}
		if (flat.Count == 1)
		{
			return (flat[0], flat[0]);
		}
		return (flat[0], flat[1]);
	}

	public static bool IsTicket(PvfContentRecord item)
	{
		return item.Sections.TryGetProperty("[avatar select ability change]", out _);
	}

	/// <summary>枚举某件时装（按职业过滤）当前可选的属性号。</summary>
	public IReadOnlyList<byte> AllowedOptions(PvfContentRecord avatar, string? jobToken)
	{
		List<byte> allowed = new List<byte>();
		for (int option = 0; option < OptionCeiling; option++)
		{
			if (PvfAvatarOptions.Allows(avatar, (byte)option, abilities, jobToken))
			{
				allowed.Add((byte)option);
			}
		}
		return allowed;
	}

	public byte CurrentOption(byte[] avatarState)
	{
		if (OptionOffset < 0 || OptionOffset + 2 > avatarState.Length)
		{
			throw new NotSupportedException("Avatar option offset is not established yet");
		}
		return checked((byte)BinaryPrimitives.ReadUInt16LittleEndian(avatarState.AsSpan(OptionOffset, 2)));
	}

	/// <summary>主流程：归属 → 券类型 → 部位可用 → 选项合法 → 与现值不同 → 写 state + 扣券（同事务）。</summary>
	public AvatarOptionChangeOutcome Change(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, long avatarInstance, long ticketInstance, byte option, string? jobToken)
	{
		InventoryItemRecord? avatar = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == avatarInstance && i.Address.Space == 1);
		if (avatar is null)
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.NotOwned);
		}
		InventoryItemRecord? ticket = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == ticketInstance && i.Address.Space == 0);
		if (ticket is null)
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.NotOwned);
		}
		if (avatar.State.Length != AvatarDyeLayout.AvatarStateLength || ticket.State.Length != AvatarDyeLayout.AvatarStateLength)
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.LayoutUnknown);
		}
		PvfContentRecord avatarPvf = equipment.FindEquipment(avatar.Item) ?? throw new InvalidDataException("Missing avatar PVF");
		PvfContentRecord ticketPvf = stackables.FindStackable(ticket.Item) ?? throw new InvalidDataException("Missing ticket PVF");
		if (!IsTicket(ticketPvf))
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.TicketMissing);
		}
		(int First, int Last)? parts = UsableParts(ticketPvf);
		if (parts is { } range && (avatar.Address.Slot < range.First || avatar.Address.Slot > range.Last))
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.PartNotUsable);
		}
		if (!PvfAvatarOptions.Allows(avatarPvf, option, abilities, jobToken))
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.OptionNotAllowed);
		}
		if (OptionOffset < 0 || OptionOffset + 2 > avatar.State.Length)
		{
			// 没布局就不动数据：宁可回失败，也不写一个可能错位的字节。
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.LayoutUnknown);
		}
		if (BinaryPrimitives.ReadUInt16LittleEndian(avatar.State.AsSpan(OptionOffset, 2)) == option)
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.SameOption);
		}
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6));
		if (count == 0)
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.TicketMissing);
		}
		byte[] nextAvatar = avatar.State.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(nextAvatar.AsSpan(OptionOffset, 2), option);
		byte[] nextTicket = ticket.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(nextTicket.AsSpan(6), count - 1);
		bool committed = new Cn115AvatarDyeStore(factory).Commit(character.AccountId, character.Id, avatarInstance, avatar.State, nextAvatar, ticketInstance, ticket.State, (count - 1 == 0) ? null : nextTicket);
		if (!committed)
		{
			return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.InventoryChanged);
		}
		log.Write(ProtocolLogLevel.Info, "AVATAR-OPTION", $"instance={avatarInstance} item={avatar.Item} option={option} job={jobToken ?? "[unknown]"}", 0L);
		return new AvatarOptionChangeOutcome(AvatarOptionChangeStatus.Applied, nextAvatar, (count - 1 == 0) ? null : nextTicket);
	}
}

public sealed class Cn115AvatarOptionChangesHandler(Cn115AvatarOptionChanges service, Cn115Inventory inventory, ICharacterStore characters, IProtocolLog log)
{
	
	// 取证 2026-10-27（rebuild\guild\evidence\opcode_attribution.json，置信度 A）：
	//   0x08BC3B7 时装选项 sendResult body u8 u8 u32 u32
	public const ushort RequestOpCode = 1450;

	/// <summary>
	/// IDA-confirmed C2S body: <c>u8 control, u8 result, u32 lookupKey1, u32 lookupKey2</c>
	/// (10 bytes). The two u32 values are lookup keys consumed by the native option
	/// resolver; they are not inventory instance IDs. The server-policy mapping may
	/// translate an observed pair to owned instances and a target option.
	/// </summary>
	public readonly record struct AvatarOptionLookupPair(uint Key1, uint Key2)
	{
		public string PairKey => $"{Key1}:{Key2}";
	}

	public readonly record struct AvatarOptionWireRequest(byte Status, byte PairCount, IReadOnlyList<AvatarOptionLookupPair> Pairs, byte[] ReplyBody);

	public static AvatarOptionWireRequest ParseRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length < 2)
		{
			throw new InvalidDataException($"Avatar option-change request must be u8 status,u8 count,count*(u32,u32), got {body.Length} bytes");
		}
		int pairCount = body[1];
		int logicalLength = checked(2 + (pairCount * 8));
		if (logicalLength > body.Length)
		{
			throw new InvalidDataException($"Avatar option-change pair count exceeds body: header={body[1]} bytes={body.Length}");
		}
		ReadOnlySpan<byte> padding = body.Slice(logicalLength);
		if (padding.Length > 7 || padding.IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException($"Avatar option-change body has invalid cipher padding: logical={logicalLength} actual={body.Length}");
		}
		List<AvatarOptionLookupPair> pairs = new List<AvatarOptionLookupPair>(pairCount);
		for (int i = 0; i < pairCount; i++)
		{
			int offset = 2 + (i * 8);
			pairs.Add(new AvatarOptionLookupPair(
				BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4)),
				BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 4, 4))));
		}
		return new AvatarOptionWireRequest(
			body[0],
			body[1],
			pairs,
			body[..logicalLength].ToArray());
	}

	private static bool TryResolveServerPolicy(
		AvatarOptionLookupPair pair,
		out long avatarInstance,
		out long ticketInstance,
		out byte option)
	{
		avatarInstance = ticketInstance = 0;
		option = 0;
		string? raw = Environment.GetEnvironmentVariable("CN115_OPTION_WIRE_MAP");
		if (string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(raw);
			if (!doc.RootElement.TryGetProperty(pair.PairKey, out JsonElement entry)
				|| entry.ValueKind != JsonValueKind.Object
				|| !entry.TryGetProperty("avatarInstance", out JsonElement avatar)
				|| !avatar.TryGetInt64(out avatarInstance)
				|| avatarInstance <= 0
				|| !entry.TryGetProperty("ticketInstance", out JsonElement ticket)
				|| !ticket.TryGetInt64(out ticketInstance)
				|| ticketInstance <= 0
				|| !entry.TryGetProperty("option", out JsonElement target)
				|| !target.TryGetInt32(out int optionValue)
				|| optionValue < byte.MinValue
				|| optionValue > byte.MaxValue)
			{
				return false;
			}
			option = (byte)optionValue;
			return true;
		}
		catch (JsonException)
		{
			return false;
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (Cn115AvatarFamilyWire.IsPending(RequestOpCode))
		{
			throw new InvalidOperationException("Avatar option-change C2S opcode is not established yet; do not register this handler");
		}
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			return;
		}
		CharacterRecord? character = characters.Find(accountId, characterId);
		if (character is null)
		{
			return;
		}
		byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span);
		AvatarOptionWireRequest request;
		try
		{
			request = ParseRequest(body);
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-OPTION", "Not applied: " + ex.Message, connection.ConnectionId);
			return;
		}
		byte[] replyBody = request.ReplyBody;
		if (string.Equals(Environment.GetEnvironmentVariable("CN115_OPTION_SHAPE_PROBE"), "1", StringComparison.Ordinal))
		{
			// 独立的形状探针：与 DFO_REPLY_OPTION=2 的业务拒绝回包分离，避免负测被探针短路。
			await ReplyAsync(connection, replyBody, "probe-no-write", changed: true, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		AvatarOptionChangeOutcome outcome;
		try
		{
			if (request.Status is not (1 or 2)
				|| request.PairCount != 1
				|| request.Pairs.Count != 1
				|| !TryResolveServerPolicy(request.Pairs[0], out long avatarInstance, out long ticketInstance, out byte option))
			{
				string pairSummary = string.Join(",", request.Pairs.Select(static p => p.PairKey));
				log.Write(ProtocolLogLevel.Warn, "AVATAR-OPTION", $"SERVER_POLICY unresolved status={request.Status} pairCount={request.PairCount} pairs={pairSummary}; write=0", connection.ConnectionId);
				if (Cn115AvatarReplySender.Forced(Cn115AvatarReplyKind.Option))
				{
					await ReplyAsync(connection, replyBody, "policy-map-missing", changed: false, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				return;
			}
			outcome = service.Change(character, inventory.Items(character), avatarInstance, ticketInstance, option, inventory.JobToken(character));
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException or NotSupportedException)
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-OPTION", "Not applied: " + ex.Message, connection.ConnectionId);
			await ReplyAsync(connection, replyBody, "request-unparsed", changed: false, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (!outcome.Ok)
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-OPTION", $"Refused: {outcome.Status}", connection.ConnectionId);
			await ReplyAsync(connection, replyBody, $"refused:{outcome.Status}", changed: false, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		// S2C 1450 / cat1（客户端只有 cat1 解析器 0x8bee90）：u8 | u8 N | N×(u32,u32)，与 C2S 同形回显。
		await ReplyAsync(connection, replyBody, "changed", changed: true, ct).ConfigureAwait(continueOnCapturedContext: false);
		await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	/// <summary>
	/// 1450 回包。DFO_REPLY_OPTION=0 默认不发；=1 只在变更成功时发；=2 连拒绝/解析失败也发。
	/// 载荷直接回显请求体（形状由 0x8bc260 发送端与 0x8bee90 解析端两头证实）：
	/// 任何一个字节对不上（长度 ≠ 2+8n）就整帧不发，绝不凑长度。
	/// </summary>
	private async Task ReplyAsync(GameConnectionState connection, byte[] request, string reason, bool changed, CancellationToken ct)
	{
		Cn115AvatarReplyKind kind = Cn115AvatarReplyKind.Option;
		if (!Cn115AvatarReplySender.Enabled(kind) || (!changed && !Cn115AvatarReplySender.Forced(kind)))
		{
			return;
		}
		if (!Cn115AvatarReplySender.TryReadOptionEcho(request, out byte echoKind, out Cn115OptionPair[] rows))
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"AVATAR-REPLY",
				$"REPLY-SHAPE-MISMATCH option sent=0 detail=request-not-echo-shape len={request.Length} hex={Convert.ToHexString(request.Length > 64 ? request[..64] : request)}",
				connection.ConnectionId);
			return;
		}
		byte[] payload = Cn115AvatarReplyShapes.OptionEcho(echoKind, rows);
		await Cn115AvatarReplySender.SendAsync(connection, kind, payload, $"{reason} kind={echoKind} rows={rows.Length}", log, ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
