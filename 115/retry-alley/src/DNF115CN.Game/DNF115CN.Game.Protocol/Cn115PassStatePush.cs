using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 通行证（PassEventSystem，活动 2762/2763/2764/2765）三条 S2C 通知的客户端消费者体长与字段偏移。
/// </summary>
/// <remarks>
/// <para>每个数字都来自当前客户端 <c>DNF.exe</c> 的静态反汇编（RVA 见括号）；
/// 推送只使用当前客户端消费者读取的 18/236/21 字节：</para>
/// <list type="bullet">
/// <item><b>2996 state</b>：处理器 <c>0x6597f50</c>，<c>0x6597f74 call 0x75a4590</c>（ReadBytes）前
/// <c>0x6597f71 lea edx,[rax+0x12]</c> ⇒ 定长 <b>18 B</b>；随后 <c>0x6597f79 mov ecx,[rsp+0x20]</c>
/// 取事件号查对象，<c>0x6597f8f call 0x6597cc0</c> 落库。</item>
/// <item><b>2997 missions</b>：处理器 <c>0x6597e60</c>，<c>0x6597efa mov edx,0xec</c> ⇒ <b>236 B</b>；
/// 结构由 <c>0x6597e90..0x6597ee1</c> 的预清零循环给出：8×8B @+12、10×8B @+76、8×10B @+156。</item>
/// <item><b>2998 rewards</b>：处理器 <c>0x6597fa0</c>，<c>0x6597fcd</c> ReadBytes(0x14) + <c>0x6597fdc</c>
/// ReadBytes(1) ⇒ <b>21 B</b>（20 B 掩码 + 1 B 标志，标志进 <c>obj+0x17a</c>）。</item>
/// </list>
/// <para>对象布局由客户端构造器 <c>0x65973f0</c> 逐字段给出（<c>[0x40]</c>=事件号、<c>[0x77]</c>=state 标志、
/// <c>[0x79]</c>=missions 块、<c>[0x85]/[0xc5]/[0x115]</c>=三个行块、<c>[0x165]</c>=rewards 块、
/// <c>[0x169]/[0x171]</c>=免费/付费领取位、<c>[0x179]/[0x17a]</c>=rewards 标志），
/// 与 236 B 体的 <c>+12 / +76 / +156</c> 完全吻合。</para>
/// <para>行格式：daily/season = <c>u16 mission, u32 progress, u8 completed, u8 pad</c>；
/// repeat = <c>u16 mission, u64 progress</c>。任务 id / 目标 / 经验 / 类型全部取自
/// <c>chn_passEventFirst.ctp</c> 的 <c>[mission]</c> 段（证据见 <c>work/evidence/pass_ctp_layout.md</c>）。</para>
/// </remarks>
public static class PassStateFrame
{
	/// <summary>2996 体长（客户端 <c>ReadBytes(0x12)</c> @0x6597f74）。</summary>
	public const int StateBytes = 0x12;

	/// <summary>2997 体长（客户端 <c>ReadBytes(0xEC)</c> @0x6597f04）。</summary>
	public const int MissionsBytes = 0xEC;

	/// <summary>2998 体长（客户端 <c>ReadBytes(0x14)</c> @0x6597fcd + <c>ReadBytes(1)</c> @0x6597fdc）。</summary>
	public const int RewardsBytes = 0x15;

	/// <summary>每日任务行块起点（客户端预清零 @0x6597e90，rsp+0x2c 相对体首 +0x20）。</summary>
	public const int DailyOffset = 12;

	/// <summary>每日任务行块槽位（客户端 8×8B 预清零）。</summary>
	public const int DailySlots = 8;

	/// <summary>赛季任务行块起点（客户端 10×8B 预清零 @0x6597eb1）。</summary>
	public const int SeasonOffset = 76;

	/// <summary>赛季任务行块槽位（客户端 10×8B）。</summary>
	public const int SeasonSlots = 10;

	/// <summary>周常/循环任务行块起点（客户端 8×10B 预清零 @0x6597ed0）。</summary>
	public const int RepeatOffset = 156;

	/// <summary>周常任务行块槽位（客户端 8×10B）。</summary>
	public const int RepeatSlots = 8;

	/// <summary>8 字节行：<c>u16 mission, u32 progress, u8 completed, u8 pad</c>。</summary>
	public readonly record struct Row(ushort Mission, uint Progress, bool Completed);

	/// <summary>10 字节行：<c>u16 mission, u64 progress</c>（周常可重复计数）。</summary>
	public readonly record struct RepeatRow(ushort Mission, ulong Progress);

	/// <summary>2996：<c>u32 event, u8 flag(=1), u8 tier, u32 level, u64 exp</c>（18 B）。</summary>
	public static byte[] State(uint eventId, byte tier, uint level, ulong exp)
	{
		byte[] array = new byte[StateBytes];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		// body[4] 由客户端原样搬到 obj+0x77（0x6597cc4/0x6597cc8）。
		array[4] = 1;
		// tier 走 byte[5]：客户端 0x6597ccb 读它就是 tier，且 cmp al,2 溢出即丢弃整块。
		array[5] = tier;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), level);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(10), exp);
		return array;
	}

	/// <summary>2997：事件号 + 本周经验/上限 + 三段任务行（236 B）。</summary>
	public static byte[] Missions(uint eventId, uint weekExp, uint weekCap, IReadOnlyList<Row> daily, IReadOnlyList<Row> season, IReadOnlyList<RepeatRow> repeat)
	{
		if (daily.Count > DailySlots || season.Count > SeasonSlots || repeat.Count > RepeatSlots)
		{
			throw new ArgumentException("Pass mission rows exceed the client slots (8 daily / 10 season / 8 repeat)");
		}
		byte[] array = new byte[MissionsBytes];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), weekExp);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), weekCap);
		WriteRows(array, DailyOffset, DailySlots, daily);
		WriteRows(array, SeasonOffset, SeasonSlots, season);
		for (int i = 0; i < repeat.Count; i++)
		{
			Span<byte> span = array.AsSpan(RepeatOffset + i * 10);
			BinaryPrimitives.WriteUInt16LittleEndian(span, repeat[i].Mission);
			BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(2), repeat[i].Progress);
		}
		return array;
		static void WriteRows(byte[] buffer, int offset, int slots, IReadOnlyList<Row> rows)
		{
			for (int i = 0; i < rows.Count; i++)
			{
				Span<byte> span = buffer.AsSpan(offset + i * 8);
				BinaryPrimitives.WriteUInt16LittleEndian(span, rows[i].Mission);
				BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(2), rows[i].Progress);
				if (rows[i].Completed)
				{
					// 客户端 8 字节行里的两个尾字节一起置 1。
					span[6] = 1;
					span[7] = 1;
				}
			}
		}
	}

	/// <summary>2998：<c>u32 event, u64 free, u64 paid, u8 flag</c>（21 B）。</summary>
	public static byte[] Rewards(uint eventId, ulong free, ulong paid)
	{
		byte[] array = new byte[RewardsBytes];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(4), free);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(12), paid);
		// body[20] 由客户端 ReadBytes(1) 读到 obj+0x17a（0x6597ff5/0x6597ffd）；
		// 语义未证，按当前客户端观察保留为 0（见 docs/pass-state-gaps.md）。
		array[20] = 0;
		return array;
	}
}

/// <summary>
/// 通行证推送开关与 <c>PASS-STATE-RAW</c> 对拍日志。
/// </summary>
/// <remarks>
/// <para><c>DFO_PASS_PUSH</c>：</para>
/// <list type="bullet">
/// <item><c>0</c>（显式诊断模式）—— 不发 2996/2997/2998，只打 <c>PASS-STATE-RAW</c>（每份内容一条，去重），
/// 供与客户端面板/抓包逐字节对拍；</item>
/// <item><c>1</c>（默认）—— 按固定客户端消费者体长推送（18/236/21 B，<see cref="PassStateFrame"/>）；</item>
/// <item>其它值 —— 关闭推送，仅保留原始帧诊断。</item>
/// </list>
/// <para>客户端打开面板不请求状态，必须由登录/进度 producer 主动推送。未设置环境变量
/// 不应静默切断这条投影链。显式 0 仍可单独诊断客户端脚本装载问题；
/// 默认发送不代表已经验证真实客户端渲染，<c>0x6597940</c> 的脚本装载仍需运行时验收。</para>
/// </remarks>
public static class PassStatePush
{
	public const string SwitchName = "DFO_PASS_PUSH";

	private static readonly ConcurrentDictionary<string, bool> Reported = new ConcurrentDictionary<string, bool>();

	private static readonly ConcurrentDictionary<int, bool> SuppressionWarned = new ConcurrentDictionary<int, bool>();

	private static int _mode = ReadMode();

	/// <summary>当前模式：0 只记日志 / 1 推当前客户端测得帧体；其它值均关闭推送。</summary>
	public static int Mode => Volatile.Read(ref _mode);

	/// <summary>是否真的把三条通知发出去。</summary>
	public static bool Enabled => Mode >= 1;

	/// <summary>旧体长模式已停用。</summary>
	public static bool LegacyBodies => false;

	/// <summary>重新读环境变量（自测/热转用）。</summary>
	public static void Refresh()
	{
		Volatile.Write(ref _mode, ReadMode());
	}

	private static int ReadMode()
	{
		string? text = Environment.GetEnvironmentVariable(SwitchName);
		if (string.IsNullOrWhiteSpace(text))
		{
			return 1;
		}
		switch (text.Trim().ToLowerInvariant())
		{
		case "1":
		case "true":
		case "on":
		case "yes":
		case "enable":
			return 1;
		case "2":
		case "legacy":
			return 0;
		default:
			return 0;
		}
	}

	/// <summary>启动横幅/预检用的一行。</summary>
	public static string Describe()
	{
		return Mode switch
		{
			1 => SwitchName + "=1 (push 2996/2997/2998 with the client-measured 18/236/21 B bodies)",
			_ => SwitchName + "=0 (log PASS-STATE-RAW only, nothing is sent)",
		};
	}

	/// <summary>
	/// 每个「不同的推送内容」只记一条 <c>PASS-STATE-RAW</c>。行里同时给出客户端
	/// <c>object+0x79</c> 三段行块的内容和两个领取掩码，可直接与面板/抓包逐字段对。
	/// </summary>
	public static void Report(PvfPassEvent pass, int day, int week, byte tier, int level, long levelExp, long totalExp, uint weekExp, uint weekCap, IReadOnlyList<PassStateFrame.Row> daily, IReadOnlyList<PassStateFrame.Row> season, IReadOnlyList<PassStateFrame.RepeatRow> repeat, ulong free, ulong paid, IProtocolLog log, long? connectionId)
	{
		StringBuilder text = new StringBuilder(320);
		text.Append("event").Append(pass.Event).Append(" edition=").Append(pass.Edition)
			.Append(" day=").Append(day).Append(" week=").Append(week)
			.Append(" tier=").Append(tier).Append(" level=").Append(level)
			.Append(" exp=").Append(levelExp).Append('/').Append(totalExp)
			.Append(" weekExp=").Append(weekExp).Append('/').Append(weekCap)
			.Append(" state=").Append(PassStateFrame.StateBytes).Append('B')
			.Append(" missions=").Append(PassStateFrame.MissionsBytes).Append('B')
			.Append(" rewards=").Append(PassStateFrame.RewardsBytes).Append('B')
			.Append(" daily=").Append(Rows(daily))
			.Append(" season=").Append(Rows(season))
			.Append(" repeat=").Append(Repeat(repeat))
			.Append(" free=0x").Append(free.ToString("X16", CultureInfo.InvariantCulture))
			.Append(" paid=0x").Append(paid.ToString("X16", CultureInfo.InvariantCulture));
		string key = text.ToString();
		if (!Reported.TryAdd(key, true))
		{
			return;
		}
		log.Write(ProtocolLogLevel.Info, "PASS-STATE-RAW", key + " push=" + Mode.ToString(CultureInfo.InvariantCulture), connectionId);
		if (Mode == 0 && SuppressionWarned.TryAdd(1, true))
		{
			log.Write(ProtocolLogLevel.Warn, "PASS-PUSH", "DFO_PASS_PUSH=0: 2996/2997/2998 are NOT sent (PASS-STATE-RAW only). Set DFO_PASS_PUSH=1 to push the current-client body sizes. See work/docs/pass-state-gaps.md §2", connectionId);
		}
		static string Rows(IReadOnlyList<PassStateFrame.Row> rows)
		{
			if (rows.Count == 0)
			{
				return "-";
			}
			return string.Join(",", rows.Select((PassStateFrame.Row r) => r.Mission.ToString(CultureInfo.InvariantCulture) + ":" + r.Progress.ToString(CultureInfo.InvariantCulture) + (r.Completed ? "!" : "")));
		}
		static string Repeat(IReadOnlyList<PassStateFrame.RepeatRow> rows)
		{
			if (rows.Count == 0)
			{
				return "-";
			}
			return string.Join(",", rows.Select((PassStateFrame.RepeatRow r) => r.Mission.ToString(CultureInfo.InvariantCulture) + ":" + r.Progress.ToString(CultureInfo.InvariantCulture)));
		}
	}
}
