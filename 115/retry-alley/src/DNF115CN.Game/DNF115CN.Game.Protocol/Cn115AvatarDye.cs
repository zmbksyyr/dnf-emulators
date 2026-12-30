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






























public sealed record AvatarDyeRule(byte DyeType, int FirstColor, int LastColor)
{
	public bool Covers(int color)
	{
		return color >= FirstColor && color <= LastColor;
	}

	/// <summary>从染色剂 .stk 记录里读 [dye type] / [dye info]。</summary>
	public static AvatarDyeRule Read(PvfContentRecord record)
	{
		if (!record.Sections.TryGetProperty("[dye type]", out JsonElement typeElement))
		{
			throw new InvalidDataException("Item is not a dye: [dye type] missing");
		}
		int dyeType = Scalars(typeElement).FirstOrDefault(-1);
		if (dyeType < 0 || dyeType > 255)
		{
			throw new InvalidDataException("Invalid [dye type]");
		}
		if (!record.Sections.TryGetProperty("[dye info]", out JsonElement infoElement))
		{
			throw new InvalidDataException("Dye item has no [dye info] colour range");
		}
		List<int> range = Scalars(infoElement);
		if (range.Count < 2)
		{
			throw new InvalidDataException("Invalid [dye info] colour range");
		}
		int first = range[0];
		int last = range[1];
		if (first < 0 || last < first || last > 0xFFFF)
		{
			throw new InvalidDataException("Invalid [dye info] bounds");
		}
		return new AvatarDyeRule((byte)dyeType, first, last);
	}

	internal static List<int> Scalars(JsonElement element)
	{
		List<int> values = new List<int>();
		switch (element.ValueKind)
		{
		case JsonValueKind.Number:
			if (!element.TryGetInt32(out int single))
			{
				throw new InvalidDataException("Non-integer dye scalar");
			}
			values.Add(single);
			break;
		case JsonValueKind.Array:
		{
			foreach (JsonElement row in element.EnumerateArray())
			{
				if (row.ValueKind == JsonValueKind.Number && row.TryGetInt32(out int flat))
				{
					values.Add(flat);
					continue;
				}
				if (row.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement cell in row.EnumerateArray())
					{
						if (cell.ValueKind == JsonValueKind.Number && cell.TryGetInt32(out int nested))
						{
							values.Add(nested);
							continue;
						}
						throw new InvalidDataException("Non-numeric dye cell");
					}
					continue;
				}
				throw new InvalidDataException("Unsupported dye section shape");
			}
			break;
		}
		default:
			throw new InvalidDataException("Unsupported dye section kind");
		}
		return values;
	}
}

/// <summary>212 字节时装 state 的染色索引位置。布局未取证前 Offset 为负，任何写入都拒绝。</summary>
public sealed record AvatarDyeLayout(int Offset, int StateLength)
{
	public const int AvatarStateLength = 212;

	/// <summary>
	/// [SERVER_POLICY] The pinned state is 212 bytes, but native color semantics are not proven.
	/// Use byte 211 as the local dye index. CN115_DYE_STATE_OFFSET may override it.
	/// An invalid override leaves dye writes disabled through <see cref="Unknown"/>.
	/// </summary>
	public static readonly AvatarDyeLayout Unknown = new AvatarDyeLayout(-1, AvatarStateLength);

	/// <summary>SERVER_POLICY override for the confirmed 212-byte state layout.</summary>
	public static AvatarDyeLayout FromServerPolicy()
	{
		string? raw = Environment.GetEnvironmentVariable("CN115_DYE_STATE_OFFSET");
		if (string.IsNullOrWhiteSpace(raw))
			return new AvatarDyeLayout(AvatarStateLength - 1, AvatarStateLength);
		if (!int.TryParse(raw, out int offset) || offset < 0 || offset >= AvatarStateLength)
			return Unknown;
		return new AvatarDyeLayout(offset, AvatarStateLength);
	}

	public bool Usable => Offset >= 0 && Offset < StateLength;

	public string Describe()
	{
		return Usable ? $"offset={Offset}/{StateLength}" : $"unknown/undetermined (state={StateLength}B)";
	}

	public byte[] WithColor(byte[] state, byte color)
	{
		if (!Usable)
		{
			throw new NotSupportedException("Avatar dye state offset is not established yet; refusing to write");
		}
		if (state.Length != StateLength)
		{
			throw new InvalidDataException("Avatar state is not the 212-byte form");
		}
		byte[] next = state.ToArray();
		next[Offset] = color;
		return next;
	}
}

public enum AvatarDyeStatus
{
	Applied = 1,
	NotOwned = 2,
	NotDyeable = 3,
	ColorOutOfRange = 4,
	LayoutUnknown = 5,
	InventoryChanged = 6,
	StackEmpty = 7,
	AlreadyApplied = 8,
	UnsupportedDye = 9
}

public sealed record AvatarDyeOutcome(AvatarDyeStatus Status, byte[]? NewAvatarState = null, byte[]? NewDyeItemState = null)
{
	public bool Ok => Status == AvatarDyeStatus.Applied;
}

/// <summary>染色落库：时装 state 与染色剂数量必须在同一事务里改（否则会白烧道具或染了不收钱）。</summary>
public sealed class Cn115AvatarDyeStore(SqliteConnectionFactory factory)
{
	public bool Commit(long accountId, long characterId, long avatarInstance, byte[] expectedAvatarState, byte[] nextAvatarState, long dyeInstance, byte[] expectedDyeState, byte[]? nextDyeState, (short Avatar, short Dye)? expectedSlots = null)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		using (SqliteCommand avatar = connection.CreateCommand())
		{
			avatar.Transaction = transaction;
			avatar.CommandText = "UPDATE character_item SET state=$next WHERE instance_id=$instance AND character_id=$character AND space=1 AND state=$expected";
			avatar.Parameters.AddWithValue("$next", nextAvatarState);
			avatar.Parameters.AddWithValue("$instance", avatarInstance);
			avatar.Parameters.AddWithValue("$character", characterId);
			avatar.Parameters.AddWithValue("$expected", expectedAvatarState);
			if (expectedSlots is { } slots)
			{
				avatar.CommandText += " AND slot=$slot AND EXISTS (SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
				avatar.Parameters.AddWithValue("$slot", slots.Avatar);
				avatar.Parameters.AddWithValue("$account", accountId);
			}
			if (avatar.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return false;
			}
		}
		using (SqliteCommand dye = connection.CreateCommand())
		{
			dye.Transaction = transaction;
			if (nextDyeState is null)
			{
				dye.CommandText = "DELETE FROM character_item WHERE instance_id=$instance AND character_id=$character AND space=0 AND state=$expected";
			}
			else
			{
				dye.CommandText = "UPDATE character_item SET state=$next WHERE instance_id=$instance AND character_id=$character AND space=0 AND state=$expected";
				dye.Parameters.AddWithValue("$next", nextDyeState);
			}
			dye.Parameters.AddWithValue("$instance", dyeInstance);
			dye.Parameters.AddWithValue("$character", characterId);
			dye.Parameters.AddWithValue("$expected", expectedDyeState);
			if (expectedSlots is { } slots)
			{
				dye.CommandText += " AND slot=$slot";
				dye.Parameters.AddWithValue("$slot", slots.Dye);
			}
			if (dye.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return false;
			}
		}
		transaction.Commit();
		return true;
	}
}

public sealed class Cn115AvatarDye(Cn115AvatarDyeStore store, PvfContentStore equipment, PvfContentStore stackables, IProtocolLog log)
{
	public AvatarDyeLayout Layout { get; init; } = AvatarDyeLayout.FromServerPolicy();

	/// <summary>
	/// 降级标志：state 偏移没定死时为 true ⇒ 整条染色业务只读（不写 state、不扣染料），
	/// 回包也只能是「形状正确的空列表」（见 Cn115AvatarDyeHandler.ReplyAsync）。
	/// </summary>
	public bool Degraded => !Layout.Usable;

	// 56.2.17.0 C490 uses the same two inventory managers as the C451 ticket and avatar.
	// Resolve only the selected character's current slots. Never interpret a lookup as an instance ID.
	internal AvatarDyeOutcome DyeAtSlots(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items,
		ushort dyeSlot, ushort avatarSlot, out int color)
	{
		color = -1;
		if (dyeSlot > short.MaxValue || avatarSlot > short.MaxValue)
			return new AvatarDyeOutcome(AvatarDyeStatus.NotOwned);
		var material = items.SingleOrDefault(i => i.Address.Space == 0 && i.Address.Slot == dyeSlot);
		var target = items.SingleOrDefault(i => i.Address.Space == 1 && i.Address.Slot == avatarSlot);
		if (material == null || target == null)
			return new AvatarDyeOutcome(AvatarDyeStatus.NotOwned);
		var record = stackables.FindStackable(material.Item);
		if (record == null || !record.Sections.TryGetProperty("[dye type]", out var type) ||
			!record.Sections.TryGetProperty("[dye info]", out var info) ||
			AvatarDyeRule.Scalars(type) is not [1] || AvatarDyeRule.Scalars(info) is not [var index, 1000] ||
			index is < 0 or > 47)
			return new AvatarDyeOutcome(AvatarDyeStatus.UnsupportedDye);
		// [SERVER_POLICY] 224 pinned dye scripts: the first component is the shade (0 = wash).
		// 1000 is shared by all entries. It is not a selectable shade or an upper color bound.
		color = index;
		return Dye(character, items, target.Instance, material.Instance, color);
	}

	/// <summary>时装是否可染：.equ 的 [enable dye] 段存在且非 0。</summary>
	public static bool IsDyeable(PvfContentRecord avatar)
	{
		if (!avatar.Sections.TryGetProperty("[enable dye]", out JsonElement value))
		{
			return false;
		}
		return value.ValueKind switch
		{
			JsonValueKind.Number => value.TryGetInt32(out int scalar) && scalar != 0,
			JsonValueKind.Array => value.EnumerateArray().Any((JsonElement row) => (row.ValueKind == JsonValueKind.Number && row.TryGetInt32(out int v) && v != 0) || (row.ValueKind == JsonValueKind.Array && row.EnumerateArray().Any((JsonElement cell) => cell.ValueKind == JsonValueKind.Number && cell.TryGetInt32(out int w) && w != 0))),
			_ => false
		};
	}

	/// <summary>
	/// 主流程：校验归属 → 读染色剂规则 → 校验时装可染 → 校验色号 → 写 state → 扣道具（同事务）。
	/// </summary>
	public AvatarDyeOutcome Dye(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, long avatarInstance, long dyeInstance, int color)
	{
		InventoryItemRecord? avatar = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == avatarInstance && i.Address.Space == 1);
		if (avatar is null)
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.NotOwned);
		}
		InventoryItemRecord? dyeItem = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == dyeInstance && i.Address.Space == 0);
		if (dyeItem is null)
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.NotOwned);
		}
		if (avatar.State.Length != AvatarDyeLayout.AvatarStateLength || dyeItem.State.Length != AvatarDyeLayout.AvatarStateLength)
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.LayoutUnknown);
		}
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(dyeItem.State.AsSpan(6));
		if (count == 0)
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.StackEmpty);
		}
		PvfContentRecord avatarPvf = equipment.FindEquipment(avatar.Item) ?? throw new InvalidDataException("Missing avatar PVF");
		PvfContentRecord dyePvf = stackables.FindStackable(dyeItem.Item) ?? throw new InvalidDataException("Missing dye PVF");
		AvatarDyeRule rule = AvatarDyeRule.Read(dyePvf);
		if (!IsDyeable(avatarPvf))
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.NotDyeable);
		}
		if (color > byte.MaxValue || !rule.Covers(color))
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.ColorOutOfRange);
		}
		if (!Layout.Usable)
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.LayoutUnknown);
		}
		// Re-applying a color (including washing a clean avatar) never consumes a second unit.
		if (avatar.State[Layout.Offset] == color)
			return new AvatarDyeOutcome(AvatarDyeStatus.AlreadyApplied);
		byte[] nextAvatar = Layout.WithColor(avatar.State, (byte)color);
		byte[] nextDye = dyeItem.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(nextDye.AsSpan(6), count - 1);
		bool committed = store.Commit(character.AccountId, character.Id, avatarInstance, avatar.State, nextAvatar, dyeInstance, dyeItem.State, (count - 1 == 0) ? null : nextDye, (avatar.Address.Slot, dyeItem.Address.Slot));
		if (!committed)
		{
			return new AvatarDyeOutcome(AvatarDyeStatus.InventoryChanged);
		}
		log.Write(ProtocolLogLevel.Info, "AVATAR-DYE", $"instance={avatarInstance} item={avatar.Item} color={color} dyeType={rule.DyeType}", 0L);
		return new AvatarDyeOutcome(AvatarDyeStatus.Applied, nextAvatar, (count - 1 == 0) ? null : nextDye);
	}
}

/// <summary>封包适配。opcode 与载荷布局均待逆。</summary>
public sealed class Cn115AvatarDyeHandler(Cn115AvatarDye service, Cn115Inventory inventory, ICharacterStore characters, IProtocolLog log)
{
	
	// 取证 2026-10-27（rebuild\guild\evidence\opcode_attribution.json，置信度 A）：
	//   0x0DFBC07 ChangeAvatarColorWindow@AvatarVariation::selectDye body u16 u16
	public const ushort RequestOpCode = 490;

	/// <summary>
	/// IDA-confirmed 490/C2S wire shape: exactly two little-endian u16 values.
	/// Inventory lookup results: material bag then avatar bag. Neither field transmits a color.
	/// </summary>
	public readonly record struct AvatarDyeWireRequest(ushort First, ushort Second);

	private static bool TryResolveServerPolicy(AvatarDyeWireRequest wire, out long avatarInstance, out long dyeInstance, out int color)
	{
		avatarInstance = dyeInstance = 0;
		color = 0;
		string? raw = Environment.GetEnvironmentVariable("CN115_DYE_WIRE_MAP");
		if (string.IsNullOrWhiteSpace(raw)) return false;
		try
		{
			using JsonDocument doc = JsonDocument.Parse(raw);
			string key = $"{wire.First}:{wire.Second}";
			if (!doc.RootElement.TryGetProperty(key, out JsonElement entry) || entry.ValueKind != JsonValueKind.Object) return false;
			return entry.TryGetProperty("avatarInstance", out JsonElement avatar) && avatar.TryGetInt64(out avatarInstance) && avatarInstance > 0
				&& entry.TryGetProperty("dyeInstance", out JsonElement dye) && dye.TryGetInt64(out dyeInstance) && dyeInstance > 0
				&& entry.TryGetProperty("color", out JsonElement dyeColor) && dyeColor.TryGetInt32(out color) && color >= 0 && color <= 0xFFFF;
		}
		catch (JsonException)
		{
			return false;
		}
	}

	public static AvatarDyeWireRequest ParseRequest(ReadOnlySpan<byte> body)
	{
		// The current sender writes two u16 fields (4 meaningful bytes), while the
		// CN115 block cipher path expands the decrypted buffer to 8 bytes. Accept
		// only the exact 4-byte form or its verified zero-padded 8-byte form.
		if (body.Length == 8 && body[4] == 0 && body[5] == 0 && body[6] == 0 && body[7] == 0)
		{
			body = body[..4];
		}
		if (body.Length != 4)
		{
			throw new InvalidDataException($"Avatar dye request must contain two u16 plus optional zero cipher padding, got {body.Length} bytes");
		}
		return new AvatarDyeWireRequest(
			BinaryPrimitives.ReadUInt16LittleEndian(body),
			BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)));
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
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
		try
		{
			AvatarDyeWireRequest wire = ParseRequest(body);
			if (Cn115AvatarReplySender.Probe(Cn115AvatarReplyKind.Dye))
			{
				await ReplyAsync(connection, "probe-no-write", ct).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			AvatarDyeOutcome outcome;
			int color;
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CN115_DYE_WIRE_MAP")))
			{
				outcome = service.DyeAtSlots(character, inventory.Items(character), wire.First, wire.Second, out color);
			}
			else
			{
				// An explicit operator mapping is exclusive. Never fall through on a missing pair.
				if (!TryResolveServerPolicy(wire, out long avatarInstance, out long dyeInstance, out color))
				{
					log.Write(ProtocolLogLevel.Warn, "AVATAR-DYE", $"SERVER_POLICY mapping missing first={wire.First} second={wire.Second}; write=0", connection.ConnectionId);
					if (Cn115AvatarReplySender.Forced(Cn115AvatarReplyKind.Dye))
						await ReplyAsync(connection, "policy-map-missing", ct).ConfigureAwait(continueOnCapturedContext: false);
					return;
				}
				outcome = service.Dye(character, inventory.Items(character), avatarInstance, dyeInstance, color);
			}
			log.Write(
				ProtocolLogLevel.Info,
				"AVATAR-DYE",
				$"SERVER_POLICY write={(outcome.Ok ? 1 : 0)} status={outcome.Status} layout={service.Layout.Describe()} first={wire.First} second={wire.Second} color={color} body=4B",
				connection.ConnectionId);
			if (outcome.Ok)
			{
				await ReplyAsync(connection, "applied", ct).ConfigureAwait(continueOnCapturedContext: false);
				await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else if (Cn115AvatarReplySender.Forced(Cn115AvatarReplyKind.Dye))
			{
				await ReplyAsync(connection, $"refused:{outcome.Status}", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-DYE", "Wire shape rejected: " + ex.Message, connection.ConnectionId);
			await ReplyAsync(connection, "request-shape-rejected", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	/// <summary>
	/// 染色回包（490 / cat0）。DFO_REPLY_DYE=0（默认）什么都不发；=1 只在业务成功时发；
	/// =2 形状探针：业务侧已降级（不写、不扣），这里发的是**形状正确的空列表**
	/// （<c>u8 0 | u32 0 | u8 N=0</c> = 6 B 载荷）。
	/// <para>为什么不发「每件时装一行」：行内 u8/u32/u8 的语义没有证据，任何非空列表都是拿未证实的值
	/// 去覆盖客户端显示（可能反而把已有染色清掉）。空列表只验证一件事：这一帧不崩、窗口按 N=0 收尾
	/// （客户端 0x341fa79 `cmp byte[rsp+0x40],r15b / jbe 收尾`）。</para>
	/// </summary>
	private async Task ReplyAsync(GameConnectionState connection, string reason, CancellationToken ct)
	{
		Cn115AvatarReplyKind kind = Cn115AvatarReplyKind.Dye;
		if (!Cn115AvatarReplySender.Enabled(kind))
		{
			return;
		}
		byte[] payload = Cn115AvatarReplyShapes.DyeList(0, 0u, Array.Empty<Cn115DyeRow>());
		await Cn115AvatarReplySender.SendAsync(connection, kind, payload, $"{reason} rows=0", log, ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
