using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class RedMineCn115
{
	public const int ChannelType = 106; // 0x6a
	public const byte PartyMode = 33; // 0x21
	public const byte PartyRoute = 77; // 0x4d
	public const ulong ContentId = 29uL; // 0x1d

	// S2C NOTI (Category 0) verified against DNF(1).exe 0x140a75eaa..0x140a75f67 & Tag Tournament stack
	public const ushort PresetNoti = 2702; // 0xa8e (4B: u32 presetIndex)
	public const ushort UserDataNoti = 2703; // 0xa8f (194B / 0xc2: 3*60B tier+team + 14B compose tail)
	public const ushort UiRefreshNoti = UserDataNoti;
	public const ushort RoomInfoNoti = 2704; // 0xa90 (12B: i32 state, i32 diff, i32 stage)
	public const ushort StateNoti = RoomInfoNoti;
	public const ushort SetTeamInfoNoti = 2705; // 0xa91 (64B / 0x40: u32 diff + 12B meta + 4*12B MemberRef)
	public const ushort SubUiRefreshNoti = SetTeamInfoNoti;
	public const ushort PlayInfoNoti = 2706; // 0xa92 (26B / 0x1a: clear state + stage/total ms)
	public const ushort ResultNoti = PlayInfoNoti;
	public const ushort OneDgnClearNoti = 2707; // 0xa93 (0B -> triggers client C2321)
	public const ushort ClearPingNoti = OneDgnClearNoti;
	public const ushort FixRewardInfoNoti = 2708; // 0xa94 (532B / 0x214: 8*u32 fixed + 100*(u32 itemId, u8 grade))
	public const ushort RosterNoti = FixRewardInfoNoti;
	public const ushort TagSkillSyncNoti = 2709; // 0xa95 (1B count + count*0xA0B equip + 70/80 skill evolution sync)
	public const ushort BestClearTimeInfoNoti = 2710; // 0xa96 (241B / 0xf1: 3*80B best times+team + 1B flag)
	public const ushort ProgressNoti = BestClearTimeInfoNoti;
	public const ushort TagActiveIndexNoti = 1664; // 0x680 (4B: u32 active relay member index)

	// C2S & Reply (Category 1) verified against DNF(1).exe 0x140a75f82..0x140a76090 (56.2.17)
	public const ushort CreateOp = 2317; // 0x90d (0B) BLEEDING_MINE_CREATE
	public const ushort EnterWaitingOp = CreateOp;
	public const ushort SetTeamOp = 2318; // 0x90e (53B) BLEEDING_MINE_SET_TEAM
	public const ushort SaveFormationOp = SetTeamOp;
	public const ushort StartOp = 2319; // 0x90f (53B) BLEEDING_MINE_START
	public const ushort StartTierOp = StartOp;
	public const ushort GiveUpOp = 2320; // 0x910 (5B: u8 0, u32 diff) BLEEDING_MINE_GIVE_UP
	public const ushort OneDgnClearOp = 2321; // 0x911 (9B: u8 0, u32 diff, u32 elapsedMs) BLEEDING_MINE_ONE_DGN_CLEAR
	public const ushort ReportStageTimeOp = OneDgnClearOp;
	public const ushort TotalEndOp = 2322; // 0x912 (6B: u8 0, u32 diff, u8 flag) BLEEDING_MINE_TOTAL_END
	public const ushort SelectRewardOp = 2323; // 0x913 (37B: u8 0, u32 count, i32[8] pouchIndices) BLEEDING_MINE_SELECT_REWARD
	public const ushort OpenRewardBoxOp = 2324; // 0x914 (0B) BLEEDING_MINE_OPEN_REWARD_BOX
	public const ushort OpenBoardOp = OpenRewardBoxOp;
	public const ushort ResetTeamOp = 2325; // 0x915 (5B: u8 0, u32 diff) BLEEDING_MINE_RESET_TEAM
	public const ushort ClearFormationOp = ResetTeamOp;
	public const ushort ComposeRewardOp = 2326; // 0x916 (9B: u8 0, i32 idx1, i32 idx2) BLEEDING_MINE_COMPOSE_REWARD
	public const ushort DgnRetryOp = 2327; // 0x917 (9B: u8 0, u32 diff, u32 stageIdx) BLEEDING_MINE_DGN_RETRY
	public const ushort EnterStageOp = DgnRetryOp;
	public const ushort RevivalOp = 2328; // 0x918 (0B) BLEEDING_MINE_REVIVAL
	public const ushort FortuneTriggerOp = 2329; // 0x919 (4B: u32 eventId) ACHIEVEMENT_CLIENT_CHECK

	// Shared Tag Tournament relay engine opcodes reused by Bleeding Mine
	public const ushort TagUpdateOp = 1452; // 0x5ac (2*N B: [u8 serverId, u8 charSlot]*N)
	public const ushort TagEnterableOp = 1453; // 0x5ad (1B: u8 mode)
	public const ushort TagInOp = 1460; // 0x5b4 (1B: u8 nextTeamMemberIdx 0..3)
	public const ushort TagDieOp = 1461; // 0x5b5 (1B: u8 activeTeamMemberIdx 0..3)

	public static readonly ushort[] AllOps =
	[
		CreateOp, SetTeamOp, StartOp, GiveUpOp, OneDgnClearOp,
		TotalEndOp, SelectRewardOp, OpenRewardBoxOp, ResetTeamOp, ComposeRewardOp,
		DgnRetryOp, RevivalOp, FortuneTriggerOp,
		TagUpdateOp, TagEnterableOp, TagInOp, TagDieOp
	];

	/// <summary>
	/// Official 12-byte MemberRef verified against DNF(1).exe (0x140aa48e0, 0x140a7b7f0, 0x147060140):
	/// +0x00 u8 serverId (0=empty), +0x01..0x03 pad, +0x04 u32 reserved, +0x08 i32 charSlot (0-based, -1=empty).
	/// </summary>
	public readonly record struct MemberRef(byte ServerId, uint Reserved, int CharSlot)
	{
		public static readonly MemberRef Empty = new(0, 0u, -1);

		public bool IsEmpty => ServerId == 0 && Reserved == 0u && CharSlot < 0;

		public bool UsesSlotRef => ServerId > 0 && CharSlot >= 0;

		public bool UsesLegacyCharId => ServerId == 0 && Reserved > 0u;
	}

	public sealed record FormationRequest(uint Difficulty, MemberRef[] Slots);

	public sealed record OneDgnClearRequest(uint Difficulty, uint ElapsedMs);

	public sealed record TotalEndRequest(uint Difficulty, byte Flag);

	public sealed record SelectRewardRequest(uint Count, int[] PouchIndices);

	public sealed record ComposeRewardRequest(int FirstIndex, int SecondIndex);

	public sealed record EnterStageRequest(uint Difficulty, uint Stage);

	public sealed record TagEntry(byte ServerId, byte CharSlot);

	public sealed record TierUserData(int Tier, int ClearedOrStarted, byte State, MemberRef[] Members);

	public readonly record struct RewardPouch(uint ItemId, byte GradeOrState);

	public sealed record TierBestTime(int Difficulty, int[] StageBestTimeMs, uint ClearedStages, uint TotalBestTimeMs, byte State, MemberRef[] Members);

	public sealed record TagMemberSync(
		byte ServerId,
		uint CharacterId,
		int CharSlot,
		byte Level,
		byte Job,
		byte Growth,
		byte Awakening,
		uint Fame,
		bool SkillEvolution70,
		bool SkillEvolution80,
		uint[] EquippedItemIds,
		byte[] SkillEvolutionPayload);

	public static void WriteMemberRef(Span<byte> dest, MemberRef member)
	{
		dest.Slice(0, 12).Clear();
		dest[0] = member.ServerId;
		BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(4), member.Reserved);
		BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(8), member.CharSlot);
	}

	public static MemberRef ReadMemberRef(ReadOnlySpan<byte> src)
	{
		byte serverId = src[0];
		uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(4));
		int charSlot = BinaryPrimitives.ReadInt32LittleEndian(src.Slice(8));
		if (serverId == 0 && reserved == 0u && charSlot == 0)
		{
			return MemberRef.Empty;
		}
		return new MemberRef(serverId, reserved, charSlot);
	}

	public static byte[] EncodePreset(uint presetIndex)
	{
		byte[] buf = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(buf, presetIndex);
		return buf;
	}

	public static byte[] EncodeUserData(IReadOnlyList<TierUserData> tiers, uint composeRemain, uint composeMax, uint presetOrMeta = 0u, byte flag = 0, byte boxFlag = 0)
	{
		// Verified against DNF(1).exe N2703 (0xa8f, BLEEDING_MINE_USER_DATA): 194B (0xC2) = 3 * 60B + 14B tail.
		byte[] buf = new byte[194];
		for (int t = 0; t < 3; t++)
		{
			int baseOff = t * 60;
			TierUserData? td = t < tiers.Count ? tiers[t] : null;
			BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(baseOff + 0), td?.Tier ?? t);
			BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(baseOff + 4), td?.ClearedOrStarted ?? 0);
			buf[baseOff + 8] = td?.State ?? 0;
			for (int m = 0; m < 4; m++)
			{
				MemberRef mr = td != null && m < td.Members.Length ? td.Members[m] : MemberRef.Empty;
				WriteMemberRef(buf.AsSpan(baseOff + 12 + m * 12, 12), mr);
			}
		}
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0xB4), presetOrMeta);
		buf[0xB8] = flag;
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0xB9), composeRemain);
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0xBD), composeMax);
		buf[0xC1] = boxFlag;
		return buf;
	}

	public static byte[] EncodeState(int state, int difficulty, int stage)
	{
		// Verified against DNF(1).exe sub_140a74f90 (N2704 / 0xa90): 12B [i32 state (0/1/2), i32 diff, i32 stage].
		byte[] buf = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0), state);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), difficulty);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), stage);
		return buf;
	}

	public static byte[] EncodeSetTeamInfo(uint difficulty, IReadOnlyList<MemberRef> members, ulong meta0 = 0uL, byte metaFlag = 0)
	{
		// Verified against DNF(1).exe N2705 (0xa91, BLEEDING_MINE_SET_TEAM_INFO): 64B (0x40).
		byte[] buf = new byte[64];
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), difficulty);
		BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(4), meta0);
		buf[12] = metaFlag;
		for (int m = 0; m < 4; m++)
		{
			MemberRef mr = m < members.Count ? members[m] : MemberRef.Empty;
			WriteMemberRef(buf.AsSpan(16 + m * 12, 12), mr);
		}
		return buf;
	}

	public static byte[] EncodePlayInfo(bool cleared, uint clearedStages, uint stageIdx, uint difficulty, bool allClear, int remainFlag, int stageClearTimeMs, uint totalClearTimeMs)
	{
		// Verified against DNF(1).exe sub_140a74a60 (N2706 / 0xa92, BLEEDING_MINE_PLAY_INFO): 26B (0x1a).
		byte[] buf = new byte[26];
		buf[0] = cleared ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1), clearedStages);
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(5), stageIdx);
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(9), difficulty);
		buf[13] = allClear ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(14), remainFlag);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(18), Math.Max(0, stageClearTimeMs));
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(22), totalClearTimeMs);
		return buf;
	}

	public static byte[] EncodeOneDgnClear() => Array.Empty<byte>();

	public static byte[] EncodeFixRewardInfo(IReadOnlyList<uint> fixedRewardItemIds, IReadOnlyList<RewardPouch> pouches)
	{
		// Verified against DNF(1).exe sub_140a74890 (N2708 / 0xa94, BLEEDING_MINE_FIX_REWARD_INFO): 532B (0x214).
		byte[] buf = new byte[532];
		for (int i = 0; i < 8 && i < fixedRewardItemIds.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(i * 4), fixedRewardItemIds[i]);
		}
		for (int i = 0; i < 100 && i < pouches.Count; i++)
		{
			int off = 32 + i * 5;
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off), pouches[i].ItemId);
			buf[off + 4] = pouches[i].GradeOrState;
		}
		return buf;
	}

	public static byte[] EncodeBestClearTimeInfo(IReadOnlyList<TierBestTime> tiers, byte flag = 0)
	{
		// Verified against DNF(1).exe sub_140a74640 + sub_140a720a0 (N2710 / 0xa96, BLEEDING_MINE_BEST_CLEAR_TIME_INFO): 241B (0xf1).
		byte[] buf = new byte[241];
		for (int t = 0; t < 3; t++)
		{
			int baseOff = t * 80;
			TierBestTime? tb = t < tiers.Count ? tiers[t] : null;
			BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(baseOff + 0x00), tb?.Difficulty ?? t);
			for (int s = 0; s < 4; s++)
			{
				int ms = tb != null && s < tb.StageBestTimeMs.Length ? tb.StageBestTimeMs[s] : 0;
				BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(baseOff + 0x04 + s * 4), Math.Max(0, ms));
			}
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(baseOff + 0x14), tb?.ClearedStages ?? 0u);
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(baseOff + 0x18), tb?.TotalBestTimeMs ?? 0u);
			buf[baseOff + 0x1C] = tb?.State ?? 0;
			for (int m = 0; m < 4; m++)
			{
				MemberRef mr = tb != null && m < tb.Members.Length ? tb.Members[m] : MemberRef.Empty;
				WriteMemberRef(buf.AsSpan(baseOff + 0x20 + m * 12, 12), mr);
			}
		}
		buf[240] = flag;
		return buf;
	}

	public static byte[] EncodeTagSkillSync(IReadOnlyList<TagMemberSync> members)
	{
		// Verified against DNF(1).exe FUN_14705cd4d (N2709): 1B count + count * 0xA0 (160B) equip + 70/80 VP skill evolution sync.
		int count = Math.Min(4, members.Count);
		byte[] buf = new byte[1 + count * 160];
		buf[0] = (byte)count;
		for (int i = 0; i < count; i++)
		{
			TagMemberSync m = members[i];
			int off = 1 + i * 160;
			buf[off + 0] = m.ServerId;
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 4), m.CharacterId);
			BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off + 8), m.CharSlot);
			buf[off + 12] = m.Level;
			buf[off + 13] = m.Job;
			buf[off + 14] = m.Growth;
			buf[off + 15] = m.Awakening;
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 16), m.Fame);
			uint vpMask = (m.SkillEvolution70 ? 1u : 0u) | (m.SkillEvolution80 ? 2u : 0u);
			BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 20), vpMask);
			for (int e = 0; e < 16 && e < m.EquippedItemIds.Length; e++)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 24 + e * 4), m.EquippedItemIds[e]);
			}
			if (m.SkillEvolutionPayload.Length > 0)
			{
				int copyLen = Math.Min(72, m.SkillEvolutionPayload.Length);
				m.SkillEvolutionPayload.AsSpan(0, copyLen).CopyTo(buf.AsSpan(off + 88, copyLen));
			}
		}
		return buf;
	}

	public static byte[] EncodeTagActiveIndex(uint activeMemberIndex)
	{
		byte[] buf = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(buf, activeMemberIndex);
		return buf;
	}

	public static byte[] EncodeFormationRequest(uint difficulty, IReadOnlyList<MemberRef> slots)
	{
		byte[] buf = new byte[53];
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1), difficulty);
		for (int i = 0; i < 4; i++)
		{
			WriteMemberRef(buf.AsSpan(5 + i * 12, 12), i < slots.Count ? slots[i] : MemberRef.Empty);
		}
		return buf;
	}

	public static FormationRequest ParseFormation(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_140aa48e0 (C2318) & sub_140a7b7f0 (C2319): 53B [u8 pad, u32 diff, 4 * 12B MemberRef].
		if (body.Length < 5)
		{
			throw new InvalidDataException("Red Mine formation request too short");
		}
		uint diff = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		List<MemberRef> slots = new(4);
		for (int i = 0; i < 4 && 5 + (i + 1) * 12 <= body.Length; i++)
		{
			MemberRef mr = ReadMemberRef(body.Slice(5 + i * 12, 12));
			if (!mr.IsEmpty)
			{
				slots.Add(mr);
			}
		}
		return new FormationRequest(diff, slots.ToArray());
	}

	public static uint ParseTierOnly(ReadOnlySpan<byte> body)
	{
		if (body.Length < 5)
		{
			throw new InvalidDataException("Red Mine tier request requires 5 bytes");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
	}

	public static OneDgnClearRequest ParseOneDgnClear(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe 0x140a749e0 (C2321): 9B [u8 pad, u32 diff, u32 elapsedMs].
		if (body.Length < 9)
		{
			throw new InvalidDataException("Red Mine one-dgn-clear requires 9 bytes");
		}
		return new OneDgnClearRequest(
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)));
	}

	public static TotalEndRequest ParseTotalEnd(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe 0x140a83a20 (C2322): 6B [u8 pad, u32 diff, u8 flag].
		if (body.Length < 6)
		{
			throw new InvalidDataException("Red Mine total-end requires 6 bytes");
		}
		return new TotalEndRequest(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), body[5]);
	}

	public static SelectRewardRequest ParseSelectReward(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe 0x140aa1cb0 (C2323): 37B (0x25) [u8 pad, u32 count, i32[8] pouchIndices].
		if (body.Length < 37)
		{
			throw new InvalidDataException("Red Mine select-reward requires 37 bytes");
		}
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		int[] indices = new int[8];
		for (int i = 0; i < 8; i++)
		{
			indices[i] = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5 + i * 4));
		}
		return new SelectRewardRequest(count, indices);
	}

	public static ComposeRewardRequest ParseComposeReward(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe 0x140aa5d60 (C2326): 9B [u8 pad, i32 idx1, i32 idx2].
		if (body.Length < 9)
		{
			throw new InvalidDataException("Red Mine compose-reward requires 9 bytes");
		}
		return new ComposeRewardRequest(
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)));
	}

	public static EnterStageRequest ParseEnterStage(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_140a83960 (C2327 / 0x917): 9B [u8 pad, u32 diff, u32 stage].
		if (body.Length < 9)
		{
			throw new InvalidDataException("Red Mine enter stage requires 9 bytes");
		}
		return new EnterStageRequest(
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)));
	}

	public static TagEntry[] ParseTagUpdate(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe 0x147067380 (C1452): 2*N bytes [u8 serverId, u8 charSlot]*N.
		List<TagEntry> list = new();
		for (int i = 0; i + 1 < body.Length && list.Count < 4; i += 2)
		{
			if (body[i] == 0 && body[i + 1] == 0)
			{
				break;
			}
			list.Add(new TagEntry(body[i], body[i + 1]));
		}
		return list.ToArray();
	}

	public static byte ParseTagMemberIndex(ReadOnlySpan<byte> body)
	{
		if (body.Length < 1)
		{
			throw new InvalidDataException("Tag member index requires at least 1 byte");
		}
		return body[0];
	}
}
