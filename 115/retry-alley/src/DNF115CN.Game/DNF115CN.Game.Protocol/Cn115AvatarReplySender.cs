using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 四个「已接线但回包未知」功能的 S2C 发送端（带独立开关 + 形状断言）
 * ============================================================================
 * 开关（Dye/Preset/Option 默认 1；Rename 默认 0；启动期每个开关打一行 AVATAR-REPLY switch …）：
 *   DFO_REPLY_DYE    = 0 关 / 1 业务成功才发 / 2 形状探针（不写业务、不看业务结果，只发形状正确的空列表）
 *   DFO_REPLY_PRESET = 0 关 / 1 「应用预设」形态才发 / 2 形状探针（任何合法的 3 B 请求都回 6 B）
 *   DFO_REPLY_OPTION = 0 关 / 1 变更成功才发 / 2 形状探针（请求体是 2+8n 就原样回显）
 *   DFO_REPLY_RENAME = 0 关 / 1 改名成功才发 / 2 形状探针（只回包，**不改名**）
 *   DFO_REPLY_PRESET_APPLY = 1 时 1586 回包第 6 字节写 0（客户端会去「应用」预设）；
 *                            默认 0，写 1 = 只刷新不应用（客户端 0x8b1f5a 的跳过支）。
 *
 * 安全阀（铁律的执行点）：
 *   ① 载荷先过 <see cref="Cn115AvatarReplyShapes.Validate"/>，不过 → 打 REPLY-SHAPE-MISMATCH 不发；
 *   ② 组帧后再过 <see cref="Cn115AvatarReplyFrame.TryVerify"/>（自校验折叠/哨兵），不过 → 不发；
 *   ③ 任何异常只落日志，绝不让派发器隔离层去兜（回包失败不该影响业务结果）。
 * ============================================================================
 */
public static class Cn115AvatarReplySender
{
	private const string Tag = "AVATAR-REPLY";

	public const string DyeVariable = "DFO_REPLY_DYE";

	public const string PresetVariable = "DFO_REPLY_PRESET";

	public const string OptionVariable = "DFO_REPLY_OPTION";

	public const string RenameVariable = "DFO_REPLY_RENAME";

	public const string PresetApplyVariable = "DFO_REPLY_PRESET_APPLY";

	/// <summary>0 = 关；1 = 业务成功时发；2 = 业务拒绝也发。Dye/Preset/Option 默认启用；纯形状探针由各处理器单独门控。</summary>
	public static int Mode(Cn115AvatarReplyKind kind)
	{
		string? raw = Environment.GetEnvironmentVariable(Variable(kind));
		if (string.IsNullOrWhiteSpace(raw))
		{
			// 成功回包默认开；Option/Dye 业务仍先过 PVF、归属和原子持久化校验。
			return kind is Cn115AvatarReplyKind.Dye or Cn115AvatarReplyKind.Preset or Cn115AvatarReplyKind.Option ? 1 : 0;
		}
		return int.TryParse(raw.Trim(), out int value) && value is >= 0 and <= 2 ? value : 0;
	}

	public static bool Enabled(Cn115AvatarReplyKind kind)
	{
		return Mode(kind) >= 1;
	}

	public static bool Forced(Cn115AvatarReplyKind kind)
	{
		return Mode(kind) >= 2;
	}

	/// <summary>
	/// =2 档在业务失败时也允许发结构正确的拒绝回包；只读的形状测试由对应处理器专门隔离，
	/// 防止把真实正负业务验收误走成不写库探针。
	/// </summary>
	public static bool Probe(Cn115AvatarReplyKind kind)
	{
		return Mode(kind) >= 2;
	}

	/// <summary>档位的中文释义，日志/文档共用一份，避免两处说法漂移。</summary>
	public static string ModeText(int mode)
	{
		return mode switch
		{
			0 => "0=不发(默认)",
			1 => "1=业务成功才发",
			_ => "2=形状探针(不写业务、不看业务结果)"
		};
	}

	public static string Describe(Cn115AvatarReplyKind kind)
	{
		int mode = Mode(kind);
		return $"{Variable(kind)}={mode} ({ModeText(mode)})";
	}

	/// <summary>
	/// 启动期打一行/开关的当前状态（由 Cn115CharacterFamilyRegistration.Attach 调用，
	/// 因此不需要改 host）。没开的开关也要打：运维排查「为什么没有回包」第一件事看这四行。
	/// </summary>
	public static void LogStartupStatus(IProtocolLog log)
	{
		if (log is null)
		{
			return;
		}
		foreach (Cn115AvatarReplyKind kind in new[] { Cn115AvatarReplyKind.Dye, Cn115AvatarReplyKind.Preset, Cn115AvatarReplyKind.Option, Cn115AvatarReplyKind.Rename })
		{
			log.Write(ProtocolLogLevel.Info, Tag, $"switch {kind.ToString().ToLowerInvariant()} {Describe(kind)}", null);
		}
		log.Write(ProtocolLogLevel.Info, Tag, $"switch preset_apply {PresetApplyVariable}={(PresetApply() ? 1 : 0)} (默认 1=回包第 6 字节写 0，让客户端去「应用」；显式 0=写 1，跳过应用只刷新)", null);
	}

	public static string Variable(Cn115AvatarReplyKind kind)
	{
		return kind switch
		{
			Cn115AvatarReplyKind.Dye => DyeVariable,
			Cn115AvatarReplyKind.Preset => PresetVariable,
			Cn115AvatarReplyKind.Option => OptionVariable,
			Cn115AvatarReplyKind.Rename => RenameVariable,
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		};
	}

	/// <summary>1586 回包是否让客户端「应用」预设（默认启用；显式 0/false 才只刷新）。</summary>
	public static bool PresetApply()
	{
		string? raw = Environment.GetEnvironmentVariable(PresetApplyVariable);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return true;
		}
		return raw.Trim() is not ("0" or "false" or "off" or "no");
	}

	/// <summary>
	/// 发一帧。返回 true = 真的写出去了；false = 关了 / 形状不符 / 没有会话密钥 / 发送异常。
	/// </summary>
	public static async Task<bool> SendAsync(
		GameConnectionState connection,
		Cn115AvatarReplyKind kind,
		byte[] payload,
		string reason,
		IProtocolLog log,
		CancellationToken ct)
	{
		string name = kind.ToString().ToLowerInvariant();
		if (!Enabled(kind))
		{
			log?.Write(ProtocolLogLevel.Debug, Tag, $"{name} sent=0 reason={Variable(kind)}=0 ({reason})", connection.ConnectionId);
			return false;
		}
		string? shapeError = Cn115AvatarReplyShapes.Validate(kind, payload);
		if (shapeError is not null)
		{
			// 形状不符一律不发：这一行就是「为什么没刷新」的可查证据。
			log?.Write(ProtocolLogLevel.Warn, Tag, $"REPLY-SHAPE-MISMATCH {name} sent=0 detail={shapeError} reason={reason}", connection.ConnectionId);
			return false;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			log?.Write(ProtocolLogLevel.Warn, Tag, $"{name} sent=0 reason=no-cn115-key-material", connection.ConnectionId);
			return false;
		}
		byte category = Cn115AvatarReplyShapes.Category(kind);
		ushort opcode = Cn115AvatarReplyShapes.OpCode(kind);
		byte[] body;
		try
		{
			body = Cn115AvatarReplyFrame.Wrap(payload);
		}
		catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
		{
			log?.Write(ProtocolLogLevel.Warn, Tag, $"REPLY-SHAPE-MISMATCH {name} sent=0 detail=body-wrap:{ex.Message}", connection.ConnectionId);
			return false;
		}
		if (!Cn115AvatarReplyFrame.TryVerify(body, out int businessLength, out string? verifyError))
		{
			log?.Write(ProtocolLogLevel.Warn, Tag, $"REPLY-SHAPE-MISMATCH {name} sent=0 detail=selfverify:{verifyError}", connection.ConnectionId);
			return false;
		}
		try
		{
			byte[] sealedPacket = GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(keys, opcode, body, encrypt: true));
			await connection.Sink.SendAsync(sealedPacket, $"CN115 avatar reply {name} cat={category} op={opcode}", ct).ConfigureAwait(continueOnCapturedContext: false);
			log?.Write(
				ProtocolLogLevel.Info,
				Tag,
				$"{name} sent=1 cat={category} op={opcode} mode={Mode(kind)} business={businessLength}B payload={payload.Length}B body={Convert.ToHexString(body)} reason={reason}",
				connection.ConnectionId);
			return true;
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, Tag, $"{name} sent=0 error={ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return false;
		}
	}

	/// <summary>
	/// 从 C2S 1450 体里取出「回显形状」。实现在 <see cref="Cn115AvatarReplyShapes.TryReadOptionEcho"/>
	/// （纯字节层，可离线自测）；这里只保留调用点上的名字，避免 Handler 依赖两个类。
	/// </summary>
	public static bool TryReadOptionEcho(ReadOnlySpan<byte> request, out byte kind, out Cn115OptionPair[] rows)
	{
		return Cn115AvatarReplyShapes.TryReadOptionEcho(request, out kind, out rows);
	}

	/// <summary>从 C2S 1586 体里取形状（实现在 <see cref="Cn115AvatarReplyShapes.TryReadPresetRequest"/>，接受 IDA 已确认的 3B 与 6B 两种定长体）。</summary>
	public static bool TryReadPresetRequest(ReadOnlySpan<byte> request, out Cn115PresetRequest parsed, out string? error)
	{
		return Cn115AvatarReplyShapes.TryReadPresetRequest(request, out parsed, out error);
	}

	/// <summary>
	/// 染色列表行：当前角色时装栏（space=1）里每一件 shape=Avatar 的装备一行。
	/// 形状（u16,u8,u32,u8）已证实；**值语义未证实**（见 reply_shapes.md §2.1 的“语义”列）。
	/// <para>⚠ 现在**没有任何调用点**：染色业务已降级为「不写 + 只发形状正确的空列表」
	/// （见 evidence/fix_preset_dye.md §3），空列表才是当前唯一敢发的 490 载荷。
	/// 等行内 u8/u32/u8 的语义有证据（或 212 B state 的染色字节被定位）之后再接线，
	/// 否则一发就是「用未证实的值去覆盖客户端显示」。</para>
	/// </summary>
	public static IReadOnlyList<Cn115DyeRow> DyeRows(Cn115Inventory inventory, CharacterRecord character, long appliedInstance, uint appliedColor)
	{
		List<Cn115DyeRow> rows = new List<Cn115DyeRow>();
		foreach (InventoryItemRecord item in inventory.Items(character))
		{
			if (item.Address.Space != 1)
			{
				continue;
			}
			if (inventory.Shape(item.Item) != TownEquipmentCn115.Shape.Avatar)
			{
				continue;
			}
			if (item.Item > ushort.MaxValue)
			{
				continue;
			}
			uint color = item.Instance == appliedInstance ? appliedColor : 0u;
			rows.Add(new Cn115DyeRow((ushort)item.Item, 0, color, 1));
			if (rows.Count >= Cn115AvatarReplyShapes.MaxDyeRows)
			{
				break;
			}
		}
		return rows;
	}
}
