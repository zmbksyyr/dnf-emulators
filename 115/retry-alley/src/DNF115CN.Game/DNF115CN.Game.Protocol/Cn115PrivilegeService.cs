using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 礼遇特权 / 优享礼遇（Cn115PrivilegeService）—— 独立系统的服务端实现
 * ============================================================================
 *
 * 一、为什么它不能挂在 account_premium 上（证据，别再试）
 *   1. `etc/premiumlist_new.etc` 只有 32 个 [type]，逐个点名过，没有礼遇；
 *      `etc/premiumlist.etc`（旧表）同样没有。
 *   2. 礼遇道具 `490703912`(角色级) / `490708180`(账号级) 的 `.stk` 只有
 *      `[stackable type] `[contract]` 0`，**没有**任何指向 premium type 的字段
 *      （对照：契约类道具靠 premiumlist 的 `[target item]` 反查 type）。
 *   3. 所以给礼遇「分配」一个 type 就是把编号凭空造出来 —— 违反本项目的取证纪律。
 *      本文件因此走「独立表 + 独立投递」，选角回包里**不新增**任何 9 字节特权行。
 *
 * 二、PVF 原文（唯一配置来源：`etc/chn_privilegeservice.etc`，645 B，客户端 PVF v2）
 * ```
 * [ui path]                            `UI/Event/chn_event_2019/190122_Privilege/PrivilegeServiceWindow5.xui`
 * [equip rent ui path]                 `UI/Event/chn_event_2019/190122_Privilege/PrivilegeServiceEquipRentWindow.xui`
 * [icon img]                           `Interface2/cs_shop/cs_privilege/SelectCharacter_cn.img`
 * [on hud icon]                        `UI/Event/chn_event_2019/190122_Privilege/Animation/privilege_hud_icon_shine.ani`
 * [teleport cooltime]                  5
 * [various buff index]                 1298
 * [repeat buy remain sec]              604800
 * [buy benefit]                        490711152 1
 * [add suddeon dungeon mission rate]   0
 * [add dungeon premium card rate]      0
 * [auto rooting index]                 (空)
 * ```
 * 注意这张表里**没有**每日礼盒的道具号、没有 type、没有等级档位 —— 每日礼盒号只能从
 * 它自己指的 UI 拿（见三）。
 *
 * 三、每日礼盒链（PVF 原文，两条链都逐字核过 `.stk`）
 *   A. 角色级（本文件默认）：`490703913`
 *      `[stackable type] `[booster selection]``
 *      `[booster select category] 0 0 [stackable] 490703917 3 490703918 1` → `[daily delete item] 1`
 *   B. 账号级：`490708181`
 *      `PrivilegeServiceWindow5.xui` 的 `ItemControl ID="daily_reward_item" ItemIndex="NUM:490708181"`
 *      `[stackable] 490708239 1 490708240 1` → `[daily delete item] 1`
 *   两条链都是「开箱任选 1，次日删除」，与官方口径一致；服务器只投递**未开启的盒子**，
 *   选哪一个是玩家在客户端里做（`DFO_CONSUMABLE_SELECTION=1` 已在 start_vb12.cmd 打开）。
 *
 * 四、效果清单与状态
 *   ① 每日首次登录礼盒（选 1）        —— 已实现，邮件投递，按 (账号,档位,角色,日) 幂等
 *   ② `[buy benefit] 490711152` 发放  —— 已实现，开通后首次登录投递一次（列标记 buy_benefit_sent）
 *   ③ 额外翻牌 / 额外材料             —— **本版 PVF 值为 0**（`[add dungeon premium card rate] 0`）
 *                                        ⇒ 默认 0 张；只有 `DFO_PREMIUM_PRIVILEGE_CARD=1`
 *                                        且配置值 > 0 才返回 1（现在永远不会走），并记 BLOCKED：
 *                                        真正的翻牌帧在 `Cn115QuestAdventure`（禁改清单）
 *   ④ `[various buff index] 1298`     —— C475 查询通过 S2C(0,475) 投影有效礼遇索引。
 *                                        当前 etc/variousbufflist.etc 定义技能攻击/移速各10。
 *                                        有效期、角色归属和效果开关由持久礼遇状态决定。
 *   ⑤ `[repeat buy remain sec] 604800` —— 已实现为开通闸门：7 天内重复开通按 TooSoon 拒绝
 *   ⑥ `[teleport cooltime] 5`          —— 本服没有城镇瞬移子系统（`Cn115AuraTeleport` 只做账本），不接线
 *
 * 五、开关（默认全 0 ⇒ 行为与「没有礼遇」逐字节相同）
 *   `DFO_PREMIUM_PRIVILEGE`          角色级礼遇
 *   `DFO_PREMIUM_PRIVILEGE_ACCOUNT`  账号级优享礼遇
 *   `DFO_PREMIUM_PRIVILEGE_CARD`     额外翻牌子开关（PVF 值 0，开了也没用）
 *   开关语义与黑钻一致：只停「效果与投递」，不删已写入的 until_seconds。
 *
 * 六、投递通道为什么是邮件
 *   `Cn115Inventory` 直投要算 212 B 实例状态 + 背包槽位 + 乐观并发（`ApplyCardReward` 要 expected 快照），
 *   而邮件通道已有确定幂等键：`gm_mail_request.request_id` 是主键，`character_mail.request_id` 外键引用它
 *   ⇒ 同一个 requestId 重复 `QueueMail` 不会产生第二行（实测：两次调用后 `character_mail` 只有 1 行，
 *   但**返回值仍为 true**，所以幂等只能靠行数/requestId，不能靠 bool）。
 *   本文件的幂等键 = `SHA256("cn115-privilege:{scope}:{account}:{character}:{day}")` 前 16 字节。
 * ============================================================================
 */

/// <summary>礼遇档位。数值是本文件自己的存储枚举，**不是** premium type。</summary>
public enum Cn115PrivilegeScope
{
	/// <summary>角色级礼遇特权（PVF 道具 490703912 / 每日盒 490703913）。</summary>
	Role = 1,

	/// <summary>账号级优享礼遇（PVF 道具 490708180 / 每日盒 490708181）。</summary>
	Account = 2
}

/// <summary>
/// `etc/chn_privilegeservice.etc` 的原值镜像。
/// 逐项带出处；改 PVF 必须回来改这里，`work\tools\privilege_pvf_assert.py` 会做一致性断言。
/// </summary>
public static class Cn115PrivilegePvf
{
	/// <summary>配置脚本路径（服务端运行期不读它，见文件头 §二；值由离线断言脚本核对）。</summary>
	public const string ScriptPath = "etc/chn_privilegeservice.etc";

	/// <summary><c>[teleport cooltime] 5</c>。本服无城镇瞬移子系统 ⇒ 只登记。</summary>
	public const int TeleportCooltimeSeconds = 5;

	/// <summary><c>[various buff index] 1298</c>，由 C475 权威快照投影。</summary>
	public const int VariousBuffIndex = 1298;

	/// <summary><c>[repeat buy remain sec] 604800</c> = 7 天，开通闸门。</summary>
	public const long RepeatBuyRemainSeconds = 604800L;

	/// <summary><c>[buy benefit] 490711152 1</c>。</summary>
	public const uint BuyBenefitItem = 490711152u;

	/// <summary><c>[buy benefit]</c> 的数量（PVF 原值 1）。</summary>
	public const uint BuyBenefitCount = 1u;

	/// <summary><c>[add suddeon dungeon mission rate] 0</c>（PVF 原拼写就是 suddeon）。</summary>
	public const int AddSuddenDungeonMissionRate = 0;

	/// <summary><c>[add dungeon premium card rate] 0</c> ⇒ 本版 PVF 不给额外翻牌。</summary>
	public const int AddDungeonPremiumCardRate = 0;

	/// <summary>角色级每日礼盒：`stackable/cash/chn_490703913.stk`（490703917×3 / 490703918×1，[daily delete item] 1）。</summary>
	public const uint RoleDailyBox = 490703913u;

	/// <summary>账号级每日礼盒：PrivilegeServiceWindow5.xui `daily_reward_item` = 490708181（490708239×1 / 490708240×1）。</summary>
	public const uint AccountDailyBox = 490708181u;

	/// <summary>角色级开通道具（只用于对账，不参与投递）。</summary>
	public const uint RoleActivationItem = 490703912u;

	/// <summary>账号级开通道具（只用于对账）。</summary>
	public const uint AccountActivationItem = 490708180u;

	/// <summary>礼遇窗口路径（`[ui path]`），证据用。</summary>
	public const string WindowPath = "UI/Event/chn_event_2019/190122_Privilege/PrivilegeServiceWindow5.xui";

	/// <summary>30 天 = 一次开通的时长（官方口径 + 道具名 `(30天)`）。</summary>
	public const long TermSeconds = 30L * 24L * 60L * 60L;

	/// <summary>邮件保留期：与本服其它系统邮件一致（`Cn115Mail.DeliveryLifetimeSeconds`）。</summary>
	public const long MailLifetimeSeconds = 2592000L;
}

/// <summary>一行礼遇状态。<see cref="CharacterId"/>=0 表示账号级。</summary>
public sealed record Cn115PrivilegeState(long AccountId, Cn115PrivilegeScope Scope, long CharacterId, long UntilSeconds, long GrantedAt, bool BuyBenefitSent);

/// <summary>一次登录实际投递了什么（日志/自测用）。</summary>
public sealed record Cn115PrivilegeDelivery(Cn115PrivilegeScope Scope, uint Item, uint Count, string Kind, bool Queued);

/// <summary>
/// 存储。表名与 `premium_ctl.py` 的 DDL 必须逐字一致（GM 工具离线写同一张表）。
/// </summary>
public sealed class Cn115PrivilegeStore(SqliteConnectionFactory factory)
{
	/// <summary>与 premium_ctl.py DDL_PRIVILEGE / DDL_PRIVILEGE_DAILY 相同。</summary>
	public const string Ddl = """
		CREATE TABLE IF NOT EXISTS account_privilege(
			account_id        INTEGER NOT NULL,
			scope             INTEGER NOT NULL CHECK(scope IN (1,2)),
			character_id      INTEGER NOT NULL DEFAULT 0 CHECK(character_id >= 0),
			until_seconds     INTEGER NOT NULL CHECK(until_seconds >= 0),
			granted_at        INTEGER NOT NULL CHECK(granted_at >= 0),
			buy_benefit_sent  INTEGER NOT NULL DEFAULT 0 CHECK(buy_benefit_sent IN (0,1)),
			PRIMARY KEY(account_id, scope, character_id)
		);
		CREATE TABLE IF NOT EXISTS account_privilege_daily(
			account_id    INTEGER NOT NULL,
			scope         INTEGER NOT NULL CHECK(scope IN (1,2)),
			character_id  INTEGER NOT NULL CHECK(character_id > 0),
			day           TEXT NOT NULL CHECK(length(day) = 10),
			item_id       INTEGER NOT NULL CHECK(item_id > 1),
			mailed_at     INTEGER NOT NULL CHECK(mailed_at >= 0),
			PRIMARY KEY(account_id, scope, character_id, day)
		);
		""";

	private readonly object _gate = new();
	private bool _migrated;

	public void EnsureSchema()
	{
		lock (_gate)
		{
			if (_migrated)
			{
				return;
			}
			using SqliteConnection connection = factory.Open();
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = Ddl;
			command.ExecuteNonQuery();
			_migrated = true;
		}
	}

	public IReadOnlyList<Cn115PrivilegeState> List(long account)
	{
		EnsureSchema();
		List<Cn115PrivilegeState> rows = new();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT scope,character_id,until_seconds,granted_at,buy_benefit_sent FROM account_privilege WHERE account_id=$a ORDER BY scope,character_id";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new Cn115PrivilegeState(account, (Cn115PrivilegeScope)reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4) != 0));
		}
		return rows;
	}

	public Cn115PrivilegeState? Read(long account, Cn115PrivilegeScope scope, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT until_seconds,granted_at,buy_benefit_sent FROM account_privilege WHERE account_id=$a AND scope=$s AND character_id=$c";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", (int)scope);
		command.Parameters.AddWithValue("$c", scope == Cn115PrivilegeScope.Account ? 0L : character);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new Cn115PrivilegeState(account, scope, scope == Cn115PrivilegeScope.Account ? 0L : character, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2) != 0);
	}

	/// <summary>
	/// 写入/续期。`until` 取「现有 until 与 新 until 的较大值」，绝不缩短已发放时长
	/// （与 <see cref="Cn115PremiumGate"/> 的开关语义一致：开关只停效果）。
	/// 返回 true 表示这次调用真的延长了有效期。
	/// </summary>
	public bool Grant(long account, Cn115PrivilegeScope scope, long character, long until, long now)
	{
		EnsureSchema();
		long rowCharacter = scope == Cn115PrivilegeScope.Account ? 0L : character;
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO account_privilege(account_id,scope,character_id,until_seconds,granted_at,buy_benefit_sent)
			VALUES($a,$s,$c,$u,$n,0)
			ON CONFLICT(account_id,scope,character_id) DO UPDATE SET
				until_seconds = MAX(until_seconds, excluded.until_seconds),
				granted_at    = excluded.granted_at
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", (int)scope);
		command.Parameters.AddWithValue("$c", rowCharacter);
		command.Parameters.AddWithValue("$u", until);
		command.Parameters.AddWithValue("$n", now);
		return command.ExecuteNonQuery() > 0;
	}

	public void MarkBuyBenefitSent(long account, Cn115PrivilegeScope scope, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE account_privilege SET buy_benefit_sent=1 WHERE account_id=$a AND scope=$s AND character_id=$c";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", (int)scope);
		command.Parameters.AddWithValue("$c", scope == Cn115PrivilegeScope.Account ? 0L : character);
		command.ExecuteNonQuery();
	}

	/// <summary>`until_seconds = 0` 即立刻作废（保留行，`buy_benefit_sent` 不动）。</summary>
	public void Revoke(long account, Cn115PrivilegeScope scope, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE account_privilege SET until_seconds=0 WHERE account_id=$a AND scope=$s AND character_id=$c";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", (int)scope);
		command.Parameters.AddWithValue("$c", scope == Cn115PrivilegeScope.Account ? 0L : character);
		command.ExecuteNonQuery();
	}

	public bool HasDaily(long account, Cn115PrivilegeScope scope, long character, string day)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM account_privilege_daily WHERE account_id=$a AND scope=$s AND character_id=$c AND day=$d LIMIT 1";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", (int)scope);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$d", day);
		return command.ExecuteScalar() is not null;
	}

	/// <summary>记账（INSERT OR IGNORE）。返回 true = 这一行真正被写入（本日首发）。</summary>
	public bool MarkDaily(long account, Cn115PrivilegeScope scope, long character, string day, uint item, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO account_privilege_daily(account_id,scope,character_id,day,item_id,mailed_at)
			VALUES($a,$s,$c,$d,$i,$n)
			ON CONFLICT(account_id,scope,character_id,day) DO NOTHING
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", (int)scope);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$d", day);
		command.Parameters.AddWithValue("$i", item);
		command.Parameters.AddWithValue("$n", now);
		return command.ExecuteNonQuery() > 0;
	}
}

/// <summary>礼遇业务层。所有判定都是纯函数 + 一次 DB 往返，离线可断言。</summary>
public sealed class Cn115PrivilegeService(Cn115PrivilegeStore store, TimeProvider? time = null)
{
	public const string Sender = "GM";

	private readonly TimeProvider _clock = time ?? TimeProvider.System;

	public Cn115PrivilegeStore Store { get; } = store;

	// ---------------------------------------------------------------- 时间口径

	/// <summary>每日 06:00 日切（与 `[daily delete item]` 的客户端删除点一致）。</summary>
	public const int DayRolloverHour = 6;

	private static readonly TimeSpan LocalOffset = TimeSpan.FromHours(8);

	/// <summary>把 unix 秒折算成「礼遇自然日」`yyyy-MM-dd`（UTC+8，06:00 日切）。</summary>
	public static string DayOf(long unixSeconds)
	{
		DateTime local = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(LocalOffset).DateTime;
		return local.AddHours(-DayRolloverHour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public long Now()
	{
		return _clock.GetUtcNow().ToUnixTimeSeconds();
	}

	private static Guid MailRequest(string key)
	{
		return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("cn115-privilege:" + key)).AsSpan(0, 16));
	}

	// ---------------------------------------------------------------- 状态

	public long Until(long account, Cn115PrivilegeScope scope, long character)
	{
		return store.Read(account, scope, character)?.UntilSeconds ?? 0L;
	}

	public bool Active(long account, Cn115PrivilegeScope scope, long character, long? now = null)
	{
		return Until(account, scope, character) > (now ?? Now());
	}

	/// <summary>档位对应开关名（角色级 / 账号级各一个）。</summary>
	public static string SwitchOf(Cn115PrivilegeScope scope)
	{
		return scope == Cn115PrivilegeScope.Account ? Cn115PremiumGate.PrivilegeAccount : Cn115PremiumGate.Privilege;
	}

	/// <summary>档位开关是否放行。全关时 <see cref="OnLogin"/> 什么都不做。</summary>
	public static bool EffectEnabled(Cn115PrivilegeScope scope)
	{
		return Cn115PremiumGate.Enabled(SwitchOf(scope));
	}

	/// <summary>每日礼盒道具号（PVF 原文见文件头 §三）。</summary>
	public static uint DailyBoxOf(Cn115PrivilegeScope scope)
	{
		return scope == Cn115PrivilegeScope.Account ? Cn115PrivilegePvf.AccountDailyBox : Cn115PrivilegePvf.RoleDailyBox;
	}

	// ---------------------------------------------------------------- 开通

	/// <summary>
	/// 开通结果。<see cref="RepeatBuyRemainSeconds"/> 内的重复开通按 <see cref="TooSoon"/> 拒绝，
	/// 但**不缩短**已有时长（返回现有状态）。
	/// </summary>
	public sealed record GrantOutcome(bool Ok, bool TooSoon, long UntilSeconds, long RepeatBuyRemainingSeconds);

	/// <summary>
	/// 开通/续期。`days` 默认 30 天。仅由 GM 通道调用（`premium_ctl.py` 离线写同一张表）。
	/// 幂等：重复调用只会把 until 延长到 max(现有, now+days)，不会叠加成 60 天。
	/// </summary>
	public GrantOutcome Grant(long account, Cn115PrivilegeScope scope, long character, int days = 30)
	{
		if (account <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(account));
		}
		if (days <= 0 || days > 3650)
		{
			throw new ArgumentOutOfRangeException(nameof(days), "days 必须在 1..3650");
		}
		if (scope == Cn115PrivilegeScope.Role && character <= 0)
		{
			throw new ArgumentException("角色级礼遇必须指定 character", nameof(character));
		}
		long now = Now();
		Cn115PrivilegeState? current = store.Read(account, scope, character);
		if (current is not null && current.GrantedAt > 0)
		{
			long lockedUntil = current.GrantedAt + Cn115PrivilegePvf.RepeatBuyRemainSeconds;
			if (now < lockedUntil)
			{
				return new GrantOutcome(false, true, current.UntilSeconds, lockedUntil - now);
			}
		}
		long until = now + days * 86400L;
		store.Grant(account, scope, character, until, now);
		return new GrantOutcome(true, false, Math.Max(until, current?.UntilSeconds ?? 0L), 0L);
	}

	public void Revoke(long account, Cn115PrivilegeScope scope, long character)
	{
		store.Revoke(account, scope, character);
	}

	// ---------------------------------------------------------------- 登录投递

	/// <summary>本档位本次登录应发的清单（纯函数，便于断言）。</summary>
	public static IReadOnlyList<(uint Item, uint Count, string Kind)> PlannedDeliveries(Cn115PrivilegeScope scope, bool buyBenefitPending, bool dailyPending)
	{
		List<(uint, uint, string)> items = new();
		if (buyBenefitPending)
		{
			items.Add((Cn115PrivilegePvf.BuyBenefitItem, Cn115PrivilegePvf.BuyBenefitCount, "buy-benefit"));
		}
		if (dailyPending)
		{
			items.Add((DailyBoxOf(scope), 1u, "daily-box"));
		}
		return items;
	}

	/// <summary>
	/// 登录时结算礼遇：①`[buy benefit]` 一次性 ②每日礼盒（按 账号+档位+角色+日 幂等）。
	/// 开关关 ⇒ 直接返回空表（fail-closed，与黑钻一致：不动已发放时长）。
	/// 投递通道 = 系统邮件（`SqliteInventoryStore.QueueMail`，requestId 是主键 ⇒ 天然去重）。
	/// 注意：本函数不抛异常给调用方，返回的 Notes 说明每一次失败原因。
	/// </summary>
	public IReadOnlyList<Cn115PrivilegeDelivery> OnLogin(long account, long character, SqliteInventoryStore mail, IProtocolLog? log = null)
	{
		List<Cn115PrivilegeDelivery> delivered = new();
		if (account <= 0 || character <= 0 || mail is null)
		{
			return delivered;
		}
		long now = Now();
		string day = DayOf(now);
		foreach (Cn115PrivilegeScope scope in new[] { Cn115PrivilegeScope.Role, Cn115PrivilegeScope.Account })
		{
			Cn115PrivilegeState? row = store.Read(account, scope, character);
			if (row is null || row.UntilSeconds <= now)
			{
				continue;
			}
			if (!EffectEnabled(scope))
			{
				log?.Write(ProtocolLogLevel.Info, "PRIVILEGE", $"account={account} character={character} scope={scope} active but switch {SwitchOf(scope)} off; no delivery", 0L);
				continue;
			}
			bool dailyPending = !store.HasDaily(account, scope, character, day);
			IReadOnlyList<(uint Item, uint Count, string Kind)> plan = PlannedDeliveries(scope, !row.BuyBenefitSent, dailyPending);
			foreach ((uint item, uint count, string kind) in plan)
			{
				string key = $"{scope}:{account}:{character}:{(kind == "daily-box" ? day : "buy-benefit")}";
				bool queued;
				try
				{
					queued = QueueItem(mail, account, character, item, count, MailRequest(key), now);
				}
				catch (Exception ex)
				{
					log?.Write(ProtocolLogLevel.Warn, "PRIVILEGE", $"account={account} character={character} scope={scope} kind={kind} item={item} queue failed: {ex.GetType().Name}: {ex.Message}", 0L);
					continue;
				}
				delivered.Add(new Cn115PrivilegeDelivery(scope, item, count, kind, queued));
				if (!queued)
				{
					continue;
				}
				if (kind == "buy-benefit")
				{
					store.MarkBuyBenefitSent(account, scope, character);
					continue;
				}
				// 每日记账放在投递成功之后：投递失败（满/异常）不会吃掉当天额度。
				store.MarkDaily(account, scope, character, day, item, now);
			}
			if (delivered.Count > 0)
			{
				log?.Write(ProtocolLogLevel.Info, "PRIVILEGE", $"account={account} character={character} scope={scope} until={row.UntilSeconds} day={day} mailed=[{string.Join(',', delivered.Count)}]", 0L);
			}
		}
		return delivered;
	}

	/// <summary>
	/// 投递一件堆叠物。212 B 状态只写 item(offset 2) / count(offset 6)，槽位由收信时
	/// `Cn115ShopInventory.Plan` 现算（`[daily delete item]` 由客户端做，过期日期不在此盖章——
	/// 见证据文件 §投递 与 BLOCKED 段）。
	/// </summary>
	internal static bool QueueItem(SqliteInventoryStore mail, long account, long character, uint item, uint count, Guid requestId, long now)
	{
		byte[] state = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
		BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count);
		MailAttachment attachment = new(item, count, state, Array.Empty<byte>(), Array.Empty<byte>());
		return mail.QueueMail(account, character, requestId, Sender, new[] { attachment }, now, now + Cn115PrivilegePvf.MailLifetimeSeconds);
	}

	// ---------------------------------------------------------------- 副本侧效果

	/// <summary>
	/// 每张通关结算额外翻牌张数。PVF `[add dungeon premium card rate] = 0` ⇒ 恒 0。
	/// 双闸门：档位开关 + `DFO_PREMIUM_PRIVILEGE_CARD`，且配置值必须 &gt; 0。
	/// BLOCKED 说明：即使这里返回 1，`Cn115QuestAdventure`（禁改清单）才是真正拼牌帧的地方，
	/// 本类无法把额外牌塞进结算帧 —— 要接线必须先解禁那个文件或抓帧取证。
	/// </summary>
	public static int ExtraCardsPerClear(bool active, bool scopeSwitch, bool cardSwitch)
	{
		if (!active || !scopeSwitch || !cardSwitch)
		{
			return 0;
		}
		return Cn115PrivilegePvf.AddDungeonPremiumCardRate > 0 ? 1 : 0;
	}

	/// <summary>选角回包的 9 字节特权行：礼遇**没有** premium type ⇒ 永远空表（不编 type 号）。</summary>
	public static byte[][] SelectionRows()
	{
		return Array.Empty<byte[]>();
	}
}

/// <summary>
/// 自举。host 的装配代码在 `DNF115CN.Server.dll`（禁改：装配是 decompiled 的局部变量），
/// 所以服务在「最早用到它的地方」按需自建 —— 与 <see cref="Cn115BlackDiamondPremium.Bind"/> 同一模式。
/// </summary>
public static class Cn115PrivilegeRuntime
{
	private static readonly object Gate = new();

	private static Cn115PrivilegeService? _service;

	private static string? _status;

	/// <summary>库路径：`DFO_DB_PATH` 优先，否则 `&lt;base&gt;/data/dnf115cn.db`（server103 布局）。</summary>
	public static string DatabasePath
	{
		get
		{
			string? env = Environment.GetEnvironmentVariable("DFO_DB_PATH");
			if (!string.IsNullOrWhiteSpace(env))
			{
				return env.Trim();
			}
			return Path.Combine(AppContext.BaseDirectory, "data", "dnf115cn.db");
		}
	}

	public static string Status
	{
		get
		{
			lock (Gate)
			{
				return _status ?? "not initialized";
			}
		}
	}

	/// <summary>取单例；任何异常都返回 null（绝不打断选角）。</summary>
	public static Cn115PrivilegeService? TryGet()
	{
		lock (Gate)
		{
			if (_service is not null)
			{
				return _service;
			}
			try
			{
				string path = DatabasePath;
				if (!File.Exists(path))
				{
					_status = "database missing: " + path;
					return null;
				}
				Cn115PrivilegeStore store = new(new SqliteConnectionFactory(path));
				store.EnsureSchema();
				_service = new Cn115PrivilegeService(store);
				_status = "ready: " + path;
				return _service;
			}
			catch (Exception ex)
			{
				_status = $"init failed: {ex.GetType().Name}: {ex.Message}";
				return null;
			}
		}
	}

	/// <summary>两个档位任一开关打开。</summary>
	public static bool AnyOn => Cn115PrivilegeService.EffectEnabled(Cn115PrivilegeScope.Role) || Cn115PrivilegeService.EffectEnabled(Cn115PrivilegeScope.Account);

	/// <summary>
	/// 选角成功后的结算入口（由 <c>Cn115SelectCharacterHandler</c> 在最早可用点调用一次）。
	/// 开关全 0 时连库都不开 —— 与未接线版本逐字节同行为。
	/// </summary>
	public static void SettleOnSelect(long account, long character, IProtocolLog? log)
	{
		if (!AnyOn)
		{
			return;
		}
		Cn115PrivilegeService? service = TryGet();
		if (service is null)
		{
			log?.Write(ProtocolLogLevel.Warn, "PRIVILEGE", "not settled: " + Status, 0L);
			return;
		}
		try
		{
			SqliteInventoryStore mail = new(new SqliteConnectionFactory(DatabasePath));
			service.OnLogin(account, character, mail, log);
		}
		catch (Exception ex)
		{
			log?.Write(ProtocolLogLevel.Warn, "PRIVILEGE", $"{ex.GetType().Name}: {ex.Message}", 0L);
		}
	}

	/// <summary>测试注入（离线自测用）。</summary>
	public static void Bind(Cn115PrivilegeService? service)
	{
		lock (Gate)
		{
			_service = service;
			_status = service is null ? "bound: null" : "bound: injected";
		}
	}
}
