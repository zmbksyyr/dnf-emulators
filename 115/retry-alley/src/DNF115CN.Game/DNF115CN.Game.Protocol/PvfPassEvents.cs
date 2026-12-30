using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

/// <summary>PassEventSystem 族（国服常驻）的全部通行证定义。</summary>
/// <remarks>
/// <para><b>PVF 取证</b>（<c>list/event.lst</c> 实测 229 条 id→路径，四条都在里面）：</para>
/// <list type="bullet">
/// <item>2762 → <c>live/event/chn/routine_event/passeventsystem/chn_passeventsystem.ctp</c>（<c>[pass]</c> 标题字典）</item>
/// <item>2763 → <c>…/chn_passeventfirst.ctp</c>（第 1 期）</item>
/// <item>2764 → <c>…/chn_passeventsecond.ctp</c>（第 2 期）</item>
/// <item>2765 → <c>…/chn_passeventthird.ctp</c>（第 3 期）</item>
/// </list>
/// <para>四份都是 compiled-table（DataType 4）：<c>PvfContentSource.Read</c> 会以
/// <c>PvfFormatException("Unsupported PVF script type 4")</c> 拒绝，活动目录因此把它们标成
/// <c>form=unsupported</c>；而 <c>form=absent</c> 才代表文件不存在。运行中的
/// <c>GET /gm/activities</c> 给 2762–2765 的都是 <c>unsupported</c> ⇒ <b>文件存在</b>，
/// 只是要用 <c>ReadRaw + PvfCtpTable</c> 读（与 2763 完全同一条路径）。</para>
/// </remarks>
public sealed record PvfPassEvents(PvfPassEvent[] Passes)
{
	/// <summary>标题字典（<c>[pass]</c> 段，id → 名称）。</summary>
	public const int System = 2762;

	/// <summary>第 1 期（<c>chn_passEventFirst.ctp</c>）。</summary>
	public const int First = 2763;

	/// <summary>第 2 期（<c>chn_passEventSecond.ctp</c>）。</summary>
	public const int Second = 2764;

	/// <summary>第 3 期（<c>chn_passEventThird.ctp</c>）。</summary>
	public const int Third = 2765;

	/// <summary>兼容旧名：历史代码把 2763 叫 <c>Desert</c>（漫沙神祇）。</summary>
	public const int Desert = 2763;

	/// <summary>要解析的期数，按时间顺序。</summary>
	public static readonly int[] Seasons = { First, Second, Third };

	public PvfPassEvent? Find(int eventId)
	{
		return Passes.FirstOrDefault((PvfPassEvent p) => p.Event == eventId);
	}

	/// <summary>只选择已启用且有效期覆盖当前时点的期，保持面板、进度与领奖窗口一致。</summary>
	public PvfPassEvent? Season(DateTimeOffset now, Func<int, bool> enabled)
	{
		PvfPassEvent[] pool = Passes.Where((PvfPassEvent p) => enabled(p.Event)).ToArray();
		if (pool.Length == 0)
		{
			return null;
		}
		PvfPassEvent[] covering = pool.Where((PvfPassEvent p) => p.DayIndex(now) >= 0).OrderBy((PvfPassEvent p) => p.SeasonStart).ToArray();
		if (covering.Length != 0)
		{
			return covering[^1];
		}
		return null;
	}
}
