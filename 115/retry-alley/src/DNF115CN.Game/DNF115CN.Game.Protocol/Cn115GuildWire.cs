using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 公会（G1）的线格式：opcode 与 body 编解码。
///
/// 取证来源：56.2.17 无壳客户端 <c>DNF.exe</c>（sha256 36ba391e…）的静态逆向，
/// 完整证据（RVA / 字符串地址 / 派发表条目 / 逐步验证命令）见
/// <c>work/rebuild/guild/docs/guild_wire.md</c>，此处只放**协议数字**与布局，
/// 不放任何逆向地址常量。
///
/// 已定案（A 级：客户端 RTTI 类型 → 虚表 → Do_call → 调用图 → 发包点，四段闭环）：
/// <list type="bullet">
/// <item>C732 公会设置：u32 掩码 + str32 宣传 + u8 网页开关 + u32 倾向 + u8 入会类型。</item>
/// <item>公会信息请求：op <see cref="SnapshotOpCode"/>，已证 name + u32 zero 与
/// name + u32 zero + u32 cachedGuildId 两种 sender；不能据此调用申请入会业务。</item>
/// <item>公会大厅 NPC 动作（升级 / 契约）：op <see cref="HallOpCode"/>，body 57 字节定长，
/// 第 1..4 字节为动作码（1=升级，2=契约，6=个人训练 ID 列表），第 5..8 字节为 NPC 编号，
/// 其余为扩展区（动作 3 和 6 时承载 48 字节明细）。</item>
/// </list>
///
/// 未定案（B 级：只证到"客户端在这个窗口会发这个号 + body 形状"，语义未定）：
/// <see cref="CandidateOps"/> 里的号一律**不注册处理器**，收到即记一条警告，
/// 由 <c>DFO_GUILD_OPS</c> 或后续抓包再定（fail-closed）。
/// </summary>
public static class Cn115GuildWire
{
	/// <summary>C2S 帧头长度：cat(1) + op(2) + len(4) + crc(4) + sequence(2)。</summary>
	public const int HeaderLength = 13;
	public const ushort SettingsOpCode = 732;
	public const ushort NoticeOpCode = 154;
	public const ushort NoticeUpdateOpCode = 141;

	/// <summary>Native edit_notice sends str32. N141's 0x100-byte buffer accepts
	/// at most 255 raw bytes. Empty N141 does not clear the native manager, so an
	/// empty update stays gated instead of reporting a false successful clear.</summary>
	public readonly record struct NoticeRequest(byte[] Text)
	{
		public const int MaxTextBytes = 255;
		public const int CipherBlockSize = 8; // C154 % 14 == 0, existing XTEA-BE.
		public const int MaxEncryptedLength = 264;

		public bool Validate(out string error)
		{
			if (Text is null || Text.Length == 0 || Text.Length > MaxTextBytes)
			{ error = "C154 nonempty notice must fit native 255-byte buffer"; return false; }
			try
			{
				System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
				var cp = System.Text.Encoding.GetEncoding(936,
					System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
				string value = cp.GetString(Text);
				if (string.IsNullOrWhiteSpace(value) || !cp.GetBytes(value).AsSpan().SequenceEqual(Text))
				{ error = "C154 blank text or CP936 round-trip mismatch"; return false; }
				foreach (char c in value)
					if (char.IsControl(c) && c != '\r' && c != '\n')
					{ error = "C154 unsupported control character"; return false; }
			}
			catch (ArgumentException)
			{ error = "C154 malformed CP936"; return false; }
			error = string.Empty; return true;
		}

		public static bool TryParse(ReadOnlySpan<byte> body, out NoticeRequest request,
			out ushort nativeError, out string error)
		{
			request = default; nativeError = 108;
			if (body.Length < 4) { error = "C154 str32 length missing"; return false; }
			uint length = BinaryPrimitives.ReadUInt32LittleEndian(body);
			if (length == 0 || length > MaxTextBytes) { error = "C154 native notice length outside 1..255"; return false; }
			int logical = 4 + (int)length, padded = (logical + 7) / 8 * 8;
			if ((body.Length != logical && body.Length != padded)
				|| body.Slice(logical).IndexOfAnyExcept((byte)0) >= 0)
			{ error = "C154 length mismatch or nonzero padding"; return false; }
			var parsed = new NoticeRequest(body.Slice(4, (int)length).ToArray());
			if (!parsed.Validate(out error)) return false;
			request = parsed; return true;
		}

		public byte[] Encode()
		{
			byte[] body = new byte[4 + Text.Length];
			BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)Text.Length);
			Text.CopyTo(body, 4); return body;
		}
	}

	public static byte[] EncodeNoticeUpdate(byte[] text)
	{
		var request = new NoticeRequest(text);
		if (!request.Validate(out string error)) throw new ArgumentException(error, nameof(text));
		return request.Encode();
	}

	/// <summary>Native C732: u32 mask, str32 promotion, u8 web, u32 inclination, u8 join.
	/// The 4096-byte intake limit is a server resource bound, not a claimed native UI limit.
	/// Fields not selected by the mask are transported but never replace stored authority.</summary>
	public readonly record struct SettingsRequest(uint ChangeMask, byte[] PromotionText,
		byte WebPromotion, uint InclinationMask, byte JoinType)
	{
		public const uint JoinChanged = 1u << 1;
		public const uint PromotionChanged = 1u << 5;
		public const uint InclinationChanged = 1u << 17;
		public const uint KnownMask = JoinChanged | PromotionChanged | InclinationChanged;
		public const int MaxPromotionBytes = 4096;
		public const int CipherBlockSize = 16; // 732 % 14 == 4, existing AES-128 dispatch.
		public const int MaxEncryptedLength = (14 + MaxPromotionBytes + 15) / 16 * 16;

		public bool Validate(out ushort nativeError, out string error)
		{
			nativeError = 8;
			if ((ChangeMask & ~KnownMask) != 0 || PromotionText is null || PromotionText.Length > MaxPromotionBytes)
			{ error = "C732 unknown change bits or oversized promotion"; return false; }
			if ((ChangeMask & JoinChanged) != 0 && JoinType > 1)
			{ error = "C732 selected join type must be 0 or 1"; return false; }
			if ((ChangeMask & PromotionChanged) != 0 && WebPromotion > 1)
			{ error = "C732 selected web promotion must be 0 or 1"; return false; }
			if ((ChangeMask & InclinationChanged) != 0
				&& ((InclinationMask & ~0x7fu) != 0 || BitOperations.PopCount(InclinationMask) > 3))
			{ error = "C732 selected inclination requires at most three of seven known tags"; return false; }
			// Empty text is an explicit clear. Nonempty text must round-trip CP936;
			// never replace malformed bytes or allow an embedded native C-string terminator.
			if (PromotionText.Length > 0 && !Cn115GuildText.TryDecode(PromotionText, MaxPromotionBytes, out _, out error))
			{ nativeError = 108; return false; }
			error = string.Empty;
			return true;
		}

		public static bool TryParse(ReadOnlySpan<byte> body, out SettingsRequest request,
			out ushort nativeError, out string error)
		{
			request = default;
			nativeError = 8;
			if (body.Length < 14) { error = "C732 fixed fields truncated"; return false; }
			uint length = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
			if (length > MaxPromotionBytes) { error = "C732 promotion length exceeds server intake bound"; return false; }
			int logicalLength = 14 + (int)length;
			int paddedLength = (logicalLength + CipherBlockSize - 1) / CipherBlockSize * CipherBlockSize;
			if ((body.Length != logicalLength && body.Length != paddedLength)
				|| body.Slice(logicalLength).IndexOfAnyExcept((byte)0) >= 0)
			{ error = "C732 length mismatch or nonzero cipher padding"; return false; }
			int tail = 8 + (int)length;
			var parsed = new SettingsRequest(BinaryPrimitives.ReadUInt32LittleEndian(body),
				body.Slice(8, (int)length).ToArray(), body[tail],
				BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(tail + 1, 4)), body[tail + 5]);
			if (!parsed.Validate(out nativeError, out error)) return false;
			request = parsed;
			return true;
		}

		public byte[] Encode()
		{
			byte[] body = new byte[14 + PromotionText.Length];
			BinaryPrimitives.WriteUInt32LittleEndian(body, ChangeMask);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)PromotionText.Length);
			PromotionText.CopyTo(body, 8);
			int tail = 8 + PromotionText.Length;
			body[tail] = WebPromotion;
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(tail + 1), InclinationMask);
			body[tail + 5] = JoinType;
			return body;
		}
	}

	/// <summary>公会信息 C737。具体 sender 语义与成功 snapshot 必须独立取证。</summary>
	public const ushort SnapshotOpCode = 737;

	/// <summary>PVF rules use tier 1..5; native C737 uses signed image-array indices 0..4.</summary>
	public static bool TryNativeGradeFromTier(int tier, out sbyte nativeGrade)
	{
		nativeGrade = -1;
		if (tier is < 1 or > 5) return false;
		nativeGrade = checked((sbyte)(tier - 1));
		return true;
	}

	/// <summary>兼容旧调用方的数字别名；不表示该请求是申请入会。</summary>
	public const ushort ApplyOpCode = SnapshotOpCode;

	/// <summary>公会大厅 NPC 动作（C2S）：升级 / 契约共用一条。body 定长 57 字节。</summary>
	public const ushort HallOpCode = 1763;

	/// <summary>Category-zero native single NPC state notification (four u32 fields).</summary>
	public const ushort HallNpcStateOpCode = 1810;
	public const ushort TrainingStateOpCode = 1814;

	/// <summary>Current (1,1960) reader's single leading u32 server-second.</summary>
	public const ushort ClockSyncOpCode = 1960;

	/// <summary>大厅 body 定长。</summary>
	public const int HallBodyLength = 57;

	// C1763 selects cipher slot 13 (8-byte blocks). Decryption preserves padding.
	public const int HallEncryptedBodyLength = 64;

	/// <summary>大厅 body 里动作码的偏移与含义。</summary>
	public const int HallActionOffset = 1;

	/// <summary>大厅 body 里 NPC 编号的偏移。</summary>
	public const int HallNpcOffset = 5;

	/// <summary>大厅扩展区起点（动作 3 和 6 承载 48 字节明细）。</summary>
	public const int HallExtraOffset = 9;

	/// <summary>大厅扩展区长度。</summary>
	public const int HallExtraLength = 48;

	/// <summary>B 级候选号（窗口已定位、语义未定）。仅用于日志归因，不参与分派。</summary>
	public static readonly IReadOnlyList<ushort> CandidateOps = new ushort[]
	{
		736, 738, 739, 740, 741, 745, 753, 754, 779, 826,
	};

	/// <summary>客户端 guild 窗口发过的全部号（用于识别"这是公会流量"）。</summary>
	public static bool IsGuildTraffic(ushort opCode) => opCode == NoticeOpCode || opCode == SettingsOpCode || opCode == ApplyOpCode || opCode == HallOpCode;

	public static bool IsCandidate(ushort opCode)
	{
		for (int i = 0; i < CandidateOps.Count; i++)
		{
			if (CandidateOps[i] == opCode)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// C737 旧单 trailer 结构的兼容编解码器，不表示申请入会语义。
	/// <code>
	/// off 0..3   : u32 名字字节长度 len（1..14，与 guild.name_bytes 的 CHECK 一致）
	/// off 4..    : len 字节 公会名（ANSI/CP936 原字节，客户端用 strlen 计长）
	/// off 4+len  : u32 附加字段（该路径恒写 0）
	/// </code>
	/// 仅接受 zero trailer 与 zero padding；含非零 cachedGuildId 的新 sender 不能在此被吞为 padding。
	/// </summary>
	public readonly record struct ApplyRequest(byte[] NameBytes, uint Trailer)
	{
		public const int MaxNameBytes = 14;

		public static bool TryParse(ReadOnlySpan<byte> body, out ApplyRequest request, out string error)
		{
			request = default;
			if (body.Length < 4)
			{
				error = $"apply body too short: {body.Length} < 4";
				return false;
			}
			uint len = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4));
			if (len == 0u || len > MaxNameBytes)
			{
				error = $"apply name length {len} not in 1..{MaxNameBytes}";
				return false;
			}
			int logicalLength = 8 + (int)len;
			int paddedLength = (logicalLength + 15) / 16 * 16;
			if (body.Length != logicalLength && body.Length != paddedLength)
			{
				error = $"apply body must be {logicalLength}B or {paddedLength}B with cipher padding, got {body.Length}";
				return false;
			}
			uint trailer = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4 + (int)len, 4));
			if (trailer != 0u)
			{
				error = "C737 legacy reserved field must be zero";
				return false;
			}
			for (int i = logicalLength; i < body.Length; i++)
			{
				if (body[i] != 0)
				{
					error = "C737 legacy padding must be zero; a cached guild id is not padding";
					return false;
				}
			}
			request = new ApplyRequest(body.Slice(4, (int)len).ToArray(), trailer);
			error = string.Empty;
			return true;
		}

		public byte[] Encode()
		{
			byte[] body = new byte[4 + NameBytes.Length + 4];
			BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)NameBytes.Length);
			NameBytes.CopyTo(body, 4);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4 + NameBytes.Length, 4), Trailer);
			return body;
		}
	}

	public enum SnapshotRequestVariant { NameOnly, CachedGuild, AmbiguousZeroCachedGuild }

	/// <summary>C737 sender contract: ANSI name + reserved zero + optional cached guild id.
	/// Zero-filled cipher padding can make the two zero-id layouts indistinguishable;
	/// preserve that ambiguity rather than inventing a mutation or guild identity.</summary>
	public readonly record struct SnapshotRequest(byte[] NameBytes, uint? CachedGuildId, SnapshotRequestVariant Variant)
	{
		public static bool TryParse(ReadOnlySpan<byte> body, out SnapshotRequest request, out string error)
		{
			request = default;
			if (body.Length < 4) { error = "C737 name length missing"; return false; }
			uint length = BinaryPrimitives.ReadUInt32LittleEndian(body);
			if (length == 0 || length > ApplyRequest.MaxNameBytes)
			{ error = "C737 name length outside 1..14"; return false; }
			int legacyLength = 8 + (int)length;
			int cachedLength = legacyLength + 4;
			if (body.Length < legacyLength || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4 + (int)length, 4)) != 0)
			{ error = "C737 missing or nonzero reserved field"; return false; }
			bool legacy = IsZeroPaddedLayout(body, legacyLength);
			bool cached = IsZeroPaddedLayout(body, cachedLength);
			if (!legacy && !cached) { error = "C737 invalid body length or nonzero cipher padding"; return false; }
			uint? guildId = cached ? BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(legacyLength, 4)) : null;
			var variant = legacy && cached ? SnapshotRequestVariant.AmbiguousZeroCachedGuild
				: cached ? SnapshotRequestVariant.CachedGuild : SnapshotRequestVariant.NameOnly;
			request = new SnapshotRequest(body.Slice(4, (int)length).ToArray(), guildId, variant);
			error = string.Empty;
			return true;
		}

		private static bool IsZeroPaddedLayout(ReadOnlySpan<byte> body, int logicalLength)
		{
			if (body.Length != logicalLength && body.Length != (logicalLength + 15) / 16 * 16) return false;
			for (int i = logicalLength; i < body.Length; i++) if (body[i] != 0) return false;
			return true;
		}
	}

	/// <summary>
	/// 大厅动作请求（op 1763）。body 布局（客户端逐字段写入顺序取证）：
	/// <code>
	/// off 0     : 1B  保留（客户端在此路径未写值 —— 服务端必须忽略，不参与判定）
	/// off 1..4  : u32 动作码 1=升级 2=契约 6=个人训练 ID 列表
	/// off 5..8  : u32 NPC 编号，动作 3 和 6 固定为 0，其余为非零 NPC
	/// off 9..40 : 动作 3 仅首个训练 ID；动作 6 的连续训练 ID 列表前 32B
	/// off 41..56: 动作 6 的连续训练 ID 列表末 16B，零补齐
	/// </code>
	/// </summary>
	public readonly record struct HallRequest(byte Reserved, uint Action, uint NpcId, byte[] Extra)
	{
		public const uint ActionUpgrade = 1u;

		public const uint ActionContract = 2u;

		public const uint ActionLearnTraining = 3u;

		public const uint ActionTraining = 6u;

		public const uint ActionBatch = ActionTraining;

		public static bool TryParse(ReadOnlySpan<byte> body, out HallRequest request, out string error)
		{
			request = default;
			if (body.Length != HallBodyLength && body.Length != HallEncryptedBodyLength)
			{
				error = $"hall body must be {HallBodyLength}B or {HallEncryptedBodyLength}B with cipher padding, got {body.Length}";
				return false;
			}
			uint action = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(HallActionOffset, 4));
			if (action != ActionUpgrade && action != ActionContract && action != ActionLearnTraining && action != ActionBatch)
			{
				error = $"hall action not in {{1,2,3,6}}: {action}";
				return false;
			}
			uint npcId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(HallNpcOffset, 4));
			if (action is ActionLearnTraining or ActionTraining ? npcId != 0u : npcId == 0u)
			{
				error = "hall NPC must be zero for training and nonzero for NPC actions";
				return false;
			}
			byte[] extra = body.Slice(HallExtraOffset, HallExtraLength).ToArray();
			request = new HallRequest(body[0], action, npcId, extra);
			error = string.Empty;
			return true;
		}

		public byte[] Encode()
		{
			byte[] body = new byte[HallBodyLength];
			body[0] = Reserved;
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(HallActionOffset, 4), Action);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(HallNpcOffset, 4), NpcId);
			if (Extra is { Length: HallExtraLength })
			{
				Extra.CopyTo(body, HallExtraOffset);
			}
			return body;
		}
	}

	/// <summary>The native category-1 dispatcher first consumes success:u8=1.
	/// C1960 then reads serverSecond:u32LE and stores the client's time baseline.
	/// Send before N1810 so persisted Unix-second ends share the same origin.</summary>
	public static byte[] EncodeClockSync(long unixSeconds)
	{
		if (unixSeconds < 0 || unixSeconds > uint.MaxValue)
			throw new ArgumentOutOfRangeException(nameof(unixSeconds));
		byte[] body = new byte[5];
		body[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), (uint)unixSeconds);
		return body;
	}

	/// <summary>Native N1810 state, not a C1763 ACK. End fields are Unix seconds,
	/// preceded by native C1960 to establish the same server-second origin.</summary>
	public static byte[] EncodeNpcState(Cn115GuildStore.NpcRow npc)
	{
		if (npc.NpcId <= 0 || npc.NpcId > uint.MaxValue || npc.Level <= 0
			|| npc.UpgradeEnd < 0 || npc.UpgradeEnd > uint.MaxValue
			|| npc.ContractEnd < 0 || npc.ContractEnd > uint.MaxValue)
			throw new ArgumentOutOfRangeException(nameof(npc));
		byte[] body = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)npc.NpcId);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), (uint)npc.Level);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), (uint)npc.UpgradeEnd);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), (uint)npc.ContractEnd);
		return body;
	}

	/// <summary>Native category-one failure. nativeError is not a GuildStatus value.</summary>
	public static byte[] EncodeFailure(ushort nativeError)
	{
		byte[] body = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), nativeError);
		return body;
	}

	/// <summary>Native C1763 success envelope and two-u32 consumer pair; no business mapping implied.</summary>
	public static byte[] EncodeHallReply(uint nativeKind, uint nativeCode)
	{
		byte[] body = new byte[9];
		body[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), nativeKind);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5, 4), nativeCode);
		return body;
	}
}
