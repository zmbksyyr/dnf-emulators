using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// 狄瑞吉（raid 14）地图报文。行宽与字段全部来自 1.1.0 实测抓包（npcap 回环 + 工程内解密）：
///   2786 节点表：count:i32 + count×14B + 尾部 i32。实测 80 节点正好 1128 字节，每行
///        (node:i32, pad:i16=0, state:i32=2, owner:i32=-1)，尾部 0。
///   2787 对象表：count:i32 + count×64B + 尾部 i32。实测空表 8 字节（count=0、尾 0），
///        非空时 7 行 456 字节。
/// </summary>
public static class DiregieWorldCn115
{
	/// <summary>节点行：地图上的一个 [LOCATION INFO] 节点。</summary>
	public sealed record LocationRow(uint Node, ushort Pad, int State, int Owner);

	/// <summary>对象行：节点上的一个可交互对象（建筑/怪物/装置），64 字节定长。</summary>
	public sealed record ObjectRow(uint Instance, uint Operation, uint Index, uint Node, byte[] Body);

	public const ushort Locations = 2786;

	public const ushort Objects = 2787;

	public const ushort ObjectHp = 2789;

	public const ushort Buff = 2790;

	/// <summary>官方协议 2791：DELEZIE_RAID_USE_NOBLE_SACRIFICE_IN_DUNGEON（崇高牺牲副本内通知）。</summary>
	public const ushort NobleSacrificeInDungeon = 2791;

	/// <summary>测到的 570（1.1.0 开局连发 12B + 332B）：符号表，符号值驱动地图 UI 的可用状态。</summary>
	public const ushort Symbols = 570;

	/// <summary>测到的 2291（16B）：开局紧跟 574 之后的阶段标记（值 7）。</summary>
	public const ushort PhaseFlag = 2291;

	/// <summary>测到的 583（16B）：阶段/计时器（kind, 0, 截止时间戳, 2）。</summary>
	public const ushort PhaseTimer = 583;

	/// <summary>测到的 2783（16B）：阶段倒计时（kind, 剩余秒, 截止时间戳, 0）。</summary>
	public const ushort PhaseMarker = 2783;

	/// <summary>测到的 2792（24 字节）：16 个 FF + 4 字节 0，开局紧跟节点表发出。</summary>
	public const ushort Marker = 2792;

	/// <summary>测到的 2781（32B）：路径/起终点 [1, 起点, 终点, 0,0,0,0,0]。</summary>
	public const ushort Route = 2781;

	/// <summary>测到的 2782（8B）：[1, 时间戳]。与 2781 成对发出。</summary>
	public const ushort RouteClock = 2782;

	/// <summary>测到的 2793（8 字节）：充能状态与上限 4000000。</summary>
	public const ushort Limit = 2793;

	/// <summary>官方协议 2794（9 字节）：狄瑞吉感染值通知 [stage:u8, value:i32, max:i32]。</summary>
	public const ushort Infection = 2794;

	/// <summary>
	/// 2788：对象 HP 表（4 字节 count + count×93 字节记录 + 8 字节尾部零，整包按 16 字节对齐）。
	/// 1.1.0 阶段 1 是 id 1..4 共 384B；阶段 2 开局是实例 10..14（106/108/110/105/101）共 480B，
	/// 生成新 Boss 时补发单条 112B。每条记录：+0 instance、+4 maxHp、+28 hp 值、+84 固定 0xFF。
	/// </summary>
	public const ushort Gates = 2788;

	public const int LocationWidth = 14;

	public const int ObjectWidth = 64;

	/// <summary>抓包里 80 个节点全都发的状态值。</summary>
	public const int DefaultState = 2;

	/// <summary>抓包里 80 个节点全都发的归属值（-1 = 无归属）。</summary>
	public const int NoOwner = -1;

	/// <summary>DNF(1).exe sub_1483946a0 验证的对象 AI 状态常量（64B 对象行体偏移 +8）。</summary>
	public const int AiMovingIsland = 0;

	public const int AiMovingLink = 1;

	public const int AiMovingSynthesize = 2;

	public const int AiConsuming = 3;

	public const int AiDealConsuming = 4;

	public const int AiBetweenDealConsuming = 5;

	public const int AiAfterDealConsuming = 6;

	public const int AiClash = 7;

	public const int AiIdle = 8;

	/// <summary>困难模式 N2789 官方 Buff 类型常量（DNF(1).exe 0x1445d5d50 / delezieraid.hard.ctp）。</summary>
	public const int BuffHardBloomingHope = 32;

	public const int BuffHardBoundHope = 33;

	public const int BuffHeroesClearBuffObject = 34;

	/// <summary>2789 Buff 行（36B/条：+0 BuffType:i32, +4 StackCount:i32, +8 EndTimeSec:i32, +12..+35 最多 12 个目标成员 Key:u16）。</summary>
	public sealed record BuffRow(int BuffType, int StackCount = 1, int EndTimeSec = -1, ushort[]? TargetMemberKeys = null);

	public static byte[] EncodeLocations(IReadOnlyList<LocationRow> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		byte[] array = new byte[8 + rows.Count * LocationWidth];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		int num = 4;
		foreach (LocationRow row in rows)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), row.Node);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 4), row.Pad);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 6), row.State);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 10), row.Owner);
			num += LocationWidth;
		}
		return array;
	}

	public static byte[] EncodeObjects(IReadOnlyList<ObjectRow> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		byte[] array = new byte[8 + rows.Count * ObjectWidth];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		int num = 4;
		foreach (ObjectRow row in rows)
		{
			if (row.Body == null || row.Body.Length != ObjectWidth - 16)
			{
				throw new ArgumentException("Invalid Delezie object body", nameof(rows));
			}
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), row.Instance);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 4), row.Operation);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 8), row.Index);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 12), row.Node);
			row.Body.CopyTo(array, num + 16);
			num += ObjectWidth;
		}
		return array;
	}

	/// <summary>
	/// 以本表 [LOCATION INFO] 的节点索引构造初始节点行：状态 2、无归属。
	/// 1.1.0 开局的 1128 字节报文就是这 80 行原样。
	/// </summary>
	public static LocationRow[] InitialRows(IEnumerable<int> nodeIndexes)
	{
		ArgumentNullException.ThrowIfNull(nodeIndexes);
		LocationRow[] array = (from n in nodeIndexes.Distinct().OrderBy(n => n)
			where n >= 0
			select new LocationRow(checked((uint)n), 0, DefaultState, NoOwner)).ToArray();
		if (array.Length == 0)
		{
			throw new InvalidDataException("Delezie location table is empty");
		}
		return array;
	}

	/// <summary>
	/// 开局对象表：1.1.0 在同一次开局里紧跟节点表发来的 7 行（456 字节）原样数据。
	/// 行内数值属于客户端资源侧定义，服务端内容表里没有，因此按实测报文照抄；
	/// 两边用同一份 CTP、同一版客户端，这 7 个对象（节点 77/15/61/58/30/97/93）就是地图上可进入的入口。
	/// </summary>
	private static readonly int[][] OpeningObjectValues =
	{
		new int[16] { 1, 0, 1, 77, 0, -1, 8, -1, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 2, 0, 2, 58, 0, 109, 0, 32, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 3, 0, 8, 61, 0, 113, 0, 37, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 4, 0, 5, 15, 0, 111, 0, 99, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 5, 0, 4, 93, 0, 12, 8, -1, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 6, 0, 9, 97, 0, 14, 8, -1, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 7, 0, 6, 30, 0, 13, 8, -1, -1, 0, -1, -1, -1, -1, -1, -1 }
	};

	public static ObjectRow[] OpeningObjects()
	{
		ObjectRow[] array = new ObjectRow[OpeningObjectValues.Length];
		for (int i = 0; i < OpeningObjectValues.Length; i++)
		{
			int[] values = OpeningObjectValues[i];
			byte[] body = new byte[ObjectWidth - 16];
			for (int j = 0; j < body.Length / 4; j++)
			{
				BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(j * 4), values[j + 4]);
			}
			array[i] = new ObjectRow(checked((uint)values[0]), checked((uint)values[1]), checked((uint)values[2]), checked((uint)values[3]), body);
		}
		return array;
	}

	/// <summary>
	/// 节点归属更新（2786 增量）：开局把 7 个入口节点的归属置成上面 7 个对象实例，
	/// 实测报文长 104 字节 = count(7) + 7×14B + 尾部 2 字节 0。
	/// </summary>
	public static LocationRow[] OpeningOwners()
	{
		return new LocationRow[7]
		{
			new LocationRow(15u, 0, DefaultState, 4),
			new LocationRow(30u, 0, DefaultState, 7),
			new LocationRow(58u, 0, DefaultState, 2),
			new LocationRow(61u, 0, DefaultState, 3),
			new LocationRow(77u, 0, DefaultState, 1),
			new LocationRow(93u, 0, DefaultState, 5),
			new LocationRow(97u, 0, DefaultState, 6)
		};
	}

	/// <summary>增量节点包：尾部只有 2 字节 0（与实测 104/48 字节报文一致）。</summary>
	public static byte[] EncodeLocationUpdate(IReadOnlyList<LocationRow> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		byte[] array = new byte[6 + rows.Count * LocationWidth];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		int num = 4;
		foreach (LocationRow row in rows)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), row.Node);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 4), row.Pad);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 6), row.State);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 10), row.Owner);
			num += LocationWidth;
		}
		return array;
	}

	/// <summary>
	/// 第二组对象行（实测 136 字节 / 2 行）：对象 2 从节点 15 移到 32，另建对象 8 落在节点 2——
	/// 这是 1.1.0 开局随后的“队伍棋子”生成，客户端有它才允许在地图上前进。
	/// </summary>
	private static readonly int[][] SquadObjectValues =
	{
		new int[16] { 2, 0, 5, 32, 0, 111, 8, -1, -1, 0, -1, -1, -1, -1, -1, -1 },
		new int[16] { 8, 0, 52, 2, 0, 36, 8, -1, -1, 0, -1, -1, -1, -1, -1, -1 }
	};

	public static ObjectRow[] SquadObjects() => BuildRows(SquadObjectValues);

	/// <summary>对象行 2 的配套节点更新（实测 48 字节）：节点 2 归对象 8，节点 15 清空，节点 32 归对象 2。</summary>
	public static LocationRow[] SquadOwners()
	{
		return new LocationRow[3]
		{
			new LocationRow(2u, 0, DefaultState, 8),
			new LocationRow(15u, 0, DefaultState, -1),
			new LocationRow(32u, 0, DefaultState, 2)
		};
	}

	private static ObjectRow[] BuildRows(int[][] values)
	{
		ObjectRow[] array = new ObjectRow[values.Length];
		for (int i = 0; i < values.Length; i++)
		{
			int[] row = values[i];
			byte[] body = new byte[ObjectWidth - 16];
			for (int j = 0; j < body.Length / 4; j++)
			{
				BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(j * 4), row[j + 4]);
			}
			array[i] = new ObjectRow(checked((uint)row[0]), checked((uint)row[1]), checked((uint)row[2]), checked((uint)row[3]), body);
		}
		return array;
	}

	/// <summary>2792：实测 24 字节，5×i32 + 尾 0。抓包：击杀 [0,deadIndex,-1,-1,-1,0]；融合 [1,result,malice(s),-1,0]；重置 [-1×5,0]。</summary>
	public static byte[] EncodeMarker(int a0, int a1, int a2, int a3, int a4)
	{
		byte[] array = new byte[24];
		BinaryPrimitives.WriteInt32LittleEndian(array, a0);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), a1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), a2);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), a3);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(16), a4);
		return array;
	}

	/// <summary>2792 重置：实测 20×FF + 4×0。</summary>
	public static byte[] EncodeMarker() => EncodeMarker(-1, -1, -1, -1, -1);

	/// <summary>2784（32B）：[node=77, secondsRemaining, deadlineUnix, 0, resultIndex, 3, 0, 0]；取消为 seconds/deadline=-1。</summary>
	public static byte[] EncodeSynthesisTimer(int node, int secondsRemaining, long deadlineUnix, int resultIndex)
	{
		byte[] array = new byte[32];
		BinaryPrimitives.WriteInt32LittleEndian(array, node);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), secondsRemaining);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), checked((int)deadlineUnix));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), 0);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(16), resultIndex);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(20), 3);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(24), 0);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(28), 0);
		return array;
	}

	/// <summary>2784 取消：实测 [77,-1,-1,0,result,3,0,0]。</summary>
	public static byte[] EncodeSynthesisTimerCancel(int node, int resultIndex)
	{
		return EncodeSynthesisTimer(node, -1, -1L, resultIndex);
	}

	/// <summary>2793：实测 8 字节，开局 (1, 4000000)，局内动态同步 (chargeValue, chargeMax)。</summary>
	public static byte[] EncodeLimit() => EncodeLimit(1, 4000000);

	public static byte[] EncodeLimit(int current, int max)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, current);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), max);
		return array;
	}

	/// <summary>2793（8 字节）：DNF(1).exe 0x1445d6320 实机布局 [memberKey:u32, parryingGauge:i32(0..4000000)]。</summary>
	public static byte[] EncodeParrying(uint memberKey, int parryingGauge)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(0, 4), memberKey);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4, 4), Math.Clamp(parryingGauge, 0, 4000000));
		return array;
	}

	/// <summary>2790（16 字节）：DNF(1).exe 0x1445d5e40 实机布局 [objectInstanceId:i32, dungeonIndex:i32, memberKey:i32, 0:i32]。</summary>
	public static byte[] EncodeClearDungeon(int objectInstanceId, int dungeonIndex, int memberKey)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(0, 4), objectInstanceId);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4, 4), dungeonIndex);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8, 4), memberKey);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12, 4), 0);
		return array;
	}

	/// <summary>2794（9 字节）：感染值通知 [stage:u8, value:i32, max:i32]。</summary>
	public static byte[] EncodeInfection(int value, byte stage = 0, int max = 100000)
	{
		byte[] array = new byte[9];
		array[0] = stage;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1, 4), Math.Clamp(value, 0, max));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5, 4), max);
		return array;
	}

	/// <summary>2794（9 字节）：DNF(1).exe 0x1445d5cd0 实机布局 [memberKey:i32, infectionValue:i32, flag:u8]。</summary>
	public static byte[] EncodeInfectionMember(int memberKey, int infectionValue, byte flag = 0)
	{
		byte[] array = new byte[9];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(0, 4), memberKey);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4, 4), infectionValue);
		array[8] = flag;
		return array;
	}

	/// <summary>2788：实测 384 字节，4 条 93 字节记录（id 1..4，值 10000，记录内第 84 字节 FF），尾 8 字节 0。</summary>
	public static byte[] EncodeGates()
	{
		byte[] array = new byte[8 + 4 * 93];
		BinaryPrimitives.WriteInt32LittleEndian(array, 4);
		for (int i = 0; i < 4; i++)
		{
			int at = 4 + i * 93;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(at), i + 1);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(at + 4), 10000);
			array[at + 84] = byte.MaxValue;
		}
		return array;
	}

	/// <summary>2788 对象血量记录（93B/条：+0 instance，+4 maxHp:i64，+12 cureHp:i64，+20..+44 四队伤害:i64，+52..+76 四队已提交伤害:i64，+84 hpLock:sbyte）。</summary>
	public sealed record ObjectHpRow(
		int Instance,
		long MaxHp = 10000,
		long Party0Damage = 0,
		long Party1Damage = 0,
		long Party2Damage = 0,
		long Party3Damage = 0,
		sbyte HpLockIndex = -1,
		long CureHp = 0,
		long Party0Committed = 0,
		long Party1Committed = 0,
		long Party2Committed = 0,
		long Party3Committed = 0);

	/// <summary>2788：对象 HP 表（阶段 2 开局 5 条、新生成 Boss 单条；布局与抓包一致，整包 16 字节对齐）。</summary>
	public static byte[] EncodeObjectHp(IReadOnlyList<int> instances, int maxHp = 10000, int hpValue = 0)
	{
		ArgumentNullException.ThrowIfNull(instances);
		ObjectHpRow[] rows = new ObjectHpRow[instances.Count];
		for (int i = 0; i < instances.Count; i++)
		{
			rows[i] = new ObjectHpRow(instances[i], maxHp, 0, hpValue, 0, 0, -1);
		}
		return EncodeObjectHp(rows);
	}

	/// <summary>2788：按完整队伍伤害槽编码对象 HP 表（与 DNF(1).exe sub_1445d4440 / sub_1445d61f0 / sub_145e1f9a0 对齐）。</summary>
	public static byte[] EncodeObjectHp(IReadOnlyList<ObjectHpRow> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		int raw = 8 + rows.Count * 93;
		byte[] array = new byte[(raw + 15) & -16];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		for (int i = 0; i < rows.Count; i++)
		{
			ObjectHpRow row = rows[i];
			int at = 4 + i * 93;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(at), row.Instance);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 4), row.MaxHp);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 12), row.CureHp);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 20), row.Party0Damage);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 28), row.Party1Damage);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 36), row.Party2Damage);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 44), row.Party3Damage);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 52), row.Party0Committed);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 60), row.Party1Committed);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 68), row.Party2Committed);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(at + 76), row.Party3Committed);
			array[at + 84] = unchecked((byte)row.HpLockIndex);
		}
		return array;
	}

	/// <summary>2791：副本内「崇高牺牲」触发通知（16 字节对齐）。</summary>
	public static byte[] EncodeNobleSacrificeInDungeon(uint actorId, byte party)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(0), actorId);
		array[4] = party;
		return array;
	}

	/// <summary>2791（16 字节）：DNF(1).exe 0x1445d6440 实机布局，首 4B 为 sacrificeNpcIndex:i32（1..10 成功，-1 失败）。</summary>
	public static byte[] EncodeNobleSacrificeResult(int sacrificeNpcIndex)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(0, 4), sacrificeNpcIndex);
		return array;
	}

	/// <summary>2789：DNF(1).exe 0x1445d5d50 实机 Buff 表（4B count + count×36B + 4B 尾 0）。</summary>
	public static byte[] EncodeBuffs(IReadOnlyList<BuffRow> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		byte[] array = new byte[8 + rows.Count * 36];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		for (int i = 0; i < rows.Count; i++)
		{
			BuffRow row = rows[i];
			int at = 4 + i * 36;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(at, 4), row.BuffType);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(at + 4, 4), row.StackCount);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(at + 8, 4), row.EndTimeSec);
			if (row.TargetMemberKeys != null)
			{
				int count = Math.Min(12, row.TargetMemberKeys.Length);
				for (int j = 0; j < count; j++)
				{
					BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(at + 12 + j * 2, 2), row.TargetMemberKeys[j]);
				}
			}
		}
		return array;
	}

	/// <summary>2789：实测 512 字节，14 条 36 字节记录（id 固定），尾 4 字节 0。</summary>
	public static byte[] EncodeGateStatus()
	{
		int[] ids = new int[14] { 9, 11, 13, 16, 17, 18, 19, 20, 21, 22, 23, 26, 27, 28 };
		byte[] array = new byte[8 + ids.Length * 36];
		BinaryPrimitives.WriteInt32LittleEndian(array, ids.Length);
		for (int i = 0; i < ids.Length; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4 + i * 36), ids[i]);
		}
		return array;
	}

	/// <summary>
	/// 570：u8 数量 + 数量×(u32 符号, i32 值) + 3 字节 0。实测 12B（1 条 0/0）与 332B（41 条）两种。
	/// </summary>
	public static byte[] EncodeSymbols(IReadOnlyList<KeyValuePair<uint, int>> rows)
	{
		ArgumentNullException.ThrowIfNull(rows);
		byte[] array = new byte[4 + rows.Count * 8];
		array[0] = checked((byte)rows.Count);
		int num = 1;
		foreach (KeyValuePair<uint, int> row in rows)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), row.Key);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 4), row.Value);
			num += 8;
		}
		return array;
	}

	/// <summary>570 空表（实测 12 字节：01 + 8 字节 0 + 3 字节 0）。</summary>
	public static byte[] EncodeSymbolClear()
	{
		return EncodeSymbols(new KeyValuePair<uint, int>[1]
		{
			new KeyValuePair<uint, int>(0u, 0)
		});
	}

	/// <summary>1.1.0 开局 332 字节符号表原样（41 条，值来自实测报文）。</summary>
	private static readonly KeyValuePair<uint, int>[] OpeningSymbolValues = new KeyValuePair<uint, int>[41]
	{
		new KeyValuePair<uint, int>(101u, 1),
		new KeyValuePair<uint, int>(102u, 1),
		new KeyValuePair<uint, int>(103u, 0),
		new KeyValuePair<uint, int>(104u, 0),
		new KeyValuePair<uint, int>(105u, 1),
		new KeyValuePair<uint, int>(106u, 0),
		new KeyValuePair<uint, int>(107u, 0),
		new KeyValuePair<uint, int>(108u, 10000),
		new KeyValuePair<uint, int>(111u, 0),
		new KeyValuePair<uint, int>(112u, 100000),
		new KeyValuePair<uint, int>(121u, 10000),
		new KeyValuePair<uint, int>(122u, 0),
		new KeyValuePair<uint, int>(123u, 10000),
		new KeyValuePair<uint, int>(124u, 0),
		new KeyValuePair<uint, int>(125u, 10000),
		new KeyValuePair<uint, int>(126u, 0),
		new KeyValuePair<uint, int>(127u, 10000),
		new KeyValuePair<uint, int>(128u, 0),
		new KeyValuePair<uint, int>(131u, 1),
		new KeyValuePair<uint, int>(132u, 1),
		new KeyValuePair<uint, int>(133u, 1),
		new KeyValuePair<uint, int>(134u, 1),
		new KeyValuePair<uint, int>(135u, 1),
		new KeyValuePair<uint, int>(136u, 1),
		new KeyValuePair<uint, int>(137u, 1),
		new KeyValuePair<uint, int>(138u, 1),
		new KeyValuePair<uint, int>(139u, 1),
		new KeyValuePair<uint, int>(140u, 1),
		new KeyValuePair<uint, int>(151u, 0),
		new KeyValuePair<uint, int>(152u, 0),
		new KeyValuePair<uint, int>(153u, 0),
		new KeyValuePair<uint, int>(154u, 0),
		new KeyValuePair<uint, int>(155u, 0),
		new KeyValuePair<uint, int>(156u, 0),
		new KeyValuePair<uint, int>(157u, 500),
		new KeyValuePair<uint, int>(500u, 1),
		new KeyValuePair<uint, int>(501u, 0),
		new KeyValuePair<uint, int>(502u, 1),
		new KeyValuePair<uint, int>(503u, 1),
		new KeyValuePair<uint, int>(504u, 0),
		new KeyValuePair<uint, int>(507u, 0)
	};

	public static byte[] EncodeOpeningSymbols() => EncodeSymbols(OpeningSymbolValues);

	/// <summary>2291（16B）：实测 07 00 00 00 + 12 字节 0。</summary>
	public static byte[] EncodePhaseFlag()
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array, 7);
		return array;
	}

	/// <summary>583（16B）：实测 (id, 0, 截止时间戳, 秒数)，如 (2,0,now,2)、(3,0,now+8,10)、(1002,0,now+90,90)、(2,0,0,0)。</summary>
	public static byte[] EncodeTimer(int id, int seconds, long deadlineUnix) => EncodeTimer(id, 0, seconds, deadlineUnix);

	/// <summary>583（16B）：[main, sub, 截止时间戳, 秒数]；delezieraid.timer.ctp 的每个 [TIMER] 对应唯一 main + 若干 sub。</summary>
	public static byte[] EncodeTimer(int main, int sub, int seconds, long deadlineUnix)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array, main);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), sub);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), checked((int)deadlineUnix));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), seconds);
		return array;
	}

	/// <summary>583 清表（16B）：[main, sub, 0, 0]。</summary>
	public static byte[] EncodeTimerReset(int main, int sub) => EncodeTimer(main, sub, 0, 0);

	public static byte[] EncodeTimer(long deadlineUnix) => EncodeTimer(2, 2, deadlineUnix);

	/// <summary>2783（16B）：实测三条 (2,30,基准+26)、(3,60,基准+56)、(4,90,基准+86)，即 3 个阶段的倒计时窗口。</summary>
	public static byte[] EncodePhaseMarker(int kind, int seconds, long deadlineUnix)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array, kind);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), seconds);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), checked((int)deadlineUnix));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), 0);
		return array;
	}

	/// <summary>1.1.0 抓包 2783 停表（16B）：[实例, FFFFFFFF, FFFFFFFF, 0]，如实例 2 = 02 000000 FFFFFFFF FFFFFFFF 00000000。</summary>
	public static byte[] EncodePhaseMarkerStop(int instance)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array, instance);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), -1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), -1);
		return array;
	}

	/// <summary>
	/// 按 1.1.0 抓包对象行体（48B = 12×i32：0, 立绘, AI 状态, AI 目标, -1, 0, -1×3, 感染槽 0..2）构造新对象行。
	/// 抓包看到的 AI 状态：8=空闲（目标 -1）；0=向岛屿移动（目标=下一节点）；body[1]（行偏移 +0x11）为 dontenter/eating 标志；
	/// body[36..47]（行偏移 +52/+56/+60，sub_144623590 a1[13..15]）为困难二阶段感染槽位。
	/// </summary>
	public static ObjectRow BuildObject(uint instance, uint operation, uint index, uint node, int face, int aiKind, int aiTarget, byte flag1 = 0, int infection0 = -1, int infection1 = -1, int infection2 = -1)
	{
		byte[] body = new byte[ObjectWidth - 16];
		int[] values = new int[12]
		{
			0, face, aiKind, aiTarget, -1, 0, -1, -1, -1, infection0, infection1, infection2
		};
		for (int i = 0; i < values.Length; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(i * 4), values[i]);
		}
		body[1] = flag1;
		return new ObjectRow(instance, operation, index, node, body);
	}

	/// <summary>移动后的对象行（1.1.0 抓包：AI 状态 0→8、AI 目标节点→-1，其余同原行）。</summary>
	public static ObjectRow MoveObject(ObjectRow row, uint node)
	{
		byte[] body = (byte[])row.Body.Clone();
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), 8);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), -1);
		return new ObjectRow(row.Instance, 0u, row.Index, node, body);
	}

	/// <summary>撤下对象行（1.1.0 抓包击杀：operation=1、index=-1、node=-1、立绘 -1）。</summary>
	public static ObjectRow RemoveObject(ObjectRow row)
	{
		byte[] body = (byte[])row.Body.Clone();
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), -1);
		return new ObjectRow(row.Instance, 1u, uint.MaxValue, uint.MaxValue, body);
	}

	/// <summary>2781（32B）：实测 [1, 起点, 终点, 0, 0, 0, 0, 0]，开局为 [1, 0, 97]。</summary>
	public static byte[] EncodeRoute(int from, int to)
	{
		byte[] array = new byte[32];
		BinaryPrimitives.WriteInt32LittleEndian(array, 1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), from);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), to);
		return array;
	}

	/// <summary>2782（8B）：实测 [1, 时间戳]。</summary>
	public static byte[] EncodeRouteClock(long unix)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, 1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), checked((int)unix));
		return array;
	}
}
