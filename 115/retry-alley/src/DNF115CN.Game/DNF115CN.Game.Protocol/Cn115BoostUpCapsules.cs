using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BoostUpCapsules(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<PvfBoostUpCapsuleRewards?> rewards, IProtocolLog log)
{
	private sealed class State
	{
		public int Claimed { get; set; }
	}

	public const int Event = 662;

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	/// <summary>
	/// 期窗口拒绝/无段只记一次（按 verdict + id + 窗口去重），与 <see cref="Cn115SpecEvents"/> 同口径：
	/// 面板每次登录都读 Flags()，领取入口每次点击都判定，不去重会把日志刷爆。
	/// </summary>
	private readonly ActivityPeriodLogGate periodLog = new ActivityPeriodLogGate();

	public TimeProvider Clock { get; init; } = TimeProvider.System;
    public Func<DateTimeOffset,bool>? EnabledAt { get; init; }

	public bool Available => (object)rewards() != null;

	/// <summary>
	/// 662 的 [event period] 判定（PVF `live/event/chn/2026/0910_boostup/boostup.evt` 顶部
	/// `2026-08-11 06:00:00` → `2026-11-12 06:00:01`）。
	///
	/// 语义完全复用 <see cref="Cn115ActivityPeriod"/>（有 From 未到 = NotYet、到 Until 即关 = Expired、
	/// 两段都缺 = NoPeriod 放行），只把 unix 秒还原成 PVF 用的本地墙钟再比。
	/// 纯函数：不读存档、不发包、不抛异常，便于离线断言。
	/// </summary>
	public static ActivityPeriodVerdict PeriodVerdict(PvfBoostUpCapsuleRewards script, long unixSeconds)
	{
		TimeSpan offset = TimeSpan.FromMinutes(Cn115ServerClock.UtcOffsetMinutes);
		DateTime wallClock = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset).DateTime;
		return Cn115ActivityPeriod.Check(script.From, script.Until, wallClock);
	}

	private (ActivityEventRecord? Record, State State) Load(long account, PvfBoostUpCapsuleRewards script)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, 662);
		return (Record: activityEventRecord, State: (activityEventRecord?.Edition == script.Edition) ? (JsonSerializer.Deserialize<State>(activityEventRecord.State, Json) ?? new State()) : new State());
	}

	public byte Flags(long account)
	{
		PvfBoostUpCapsuleRewards pvfBoostUpCapsuleRewards = rewards();
		if ((object)pvfBoostUpCapsuleRewards == null)
		{
			return 0;
		}
		return (byte)(Load(account, pvfBoostUpCapsuleRewards).State.Claimed & ((1 << pvfBoostUpCapsuleRewards.Rewards.Length) - 1));
	}

	/// <summary>
	/// 662 领取入口（C2S 2300 唯一落地点）。
	///
	/// 过期/未开始 ⇒ 结构化拒绝（返回 Conflict，调用方回 granted=false 帧），状态与存档一律不动，
	/// 日志一行 `ACTIVITY-EXPIRED id=662 until=…`（去重）+ 一行 refused=period。
	/// 读不到窗口（PVF 没写 [event period]，From/Until 都是 null）⇒ 放行，只记一行
	/// `ACTIVITY-NO-PERIOD id=662`，保证“没闸”这件事在日志里可见。
	/// </summary>
	public ActivityClaimStatus Claim(CharacterRecord character, uint index)
	{
		PvfBoostUpCapsuleRewards pvfBoostUpCapsuleRewards = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
		var instant = Clock.GetUtcNow();
        if (EnabledAt?.Invoke(instant)==false) return ActivityClaimStatus.Conflict;
        long now = instant.ToUnixTimeSeconds();
		ActivityPeriodVerdict verdict = PeriodVerdict(pvfBoostUpCapsuleRewards, now);
		Note(verdict, pvfBoostUpCapsuleRewards);
		if (verdict == ActivityPeriodVerdict.Expired || verdict == ActivityPeriodVerdict.NotYet)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{662} capsule claim index={index} account={character.AccountId} refused=period {verdict}", null);
			return ActivityClaimStatus.Conflict;
		}
		(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, pvfBoostUpCapsuleRewards);
		ActivityEventRecord item = tuple.Record;
		State item2 = tuple.State;
		string text = $"capsule:{index}";
		ActivityClaimStatus activityClaimStatus = ActivityClaimStatus.Conflict;
		if (index < pvfBoostUpCapsuleRewards.Rewards.Length && (item2.Claimed & (1 << (int)index)) == 0)
		{
			ActivityRewardItem activityRewardItem = pvfBoostUpCapsuleRewards.Rewards[index];
			IReadOnlyList<MailAttachment> readOnlyList = plan(activityRewardItem.Item, activityRewardItem.Count);
			if (readOnlyList != null && readOnlyList.Count > 0)
			{
				item2.Claimed |= 1 << (int)index;
				ActivityRewardMail mail = new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"capsule|{character.AccountId}|{662}|{pvfBoostUpCapsuleRewards.Edition}|{text}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(pvfBoostUpCapsuleRewards.MailTitle, 662), readOnlyList, checked(now + 2592000));
				activityClaimStatus = store.Claim(character.AccountId, character.Id, 662, pvfBoostUpCapsuleRewards.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
				{
					Event = 662,
					Edition = pvfBoostUpCapsuleRewards.Edition,
					key = text,
					reward = activityRewardItem
				}))), mail, now);
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{662} capsule claim index={index} account={character.AccountId} result={activityClaimStatus}");
		return activityClaimStatus;
	}

	/// <summary>去重后写一行 ACTIVITY-EXPIRED / ACTIVITY-NOT-STARTED / ACTIVITY-NO-PERIOD。</summary>
	private void Note(ActivityPeriodVerdict verdict, PvfBoostUpCapsuleRewards script)
	{
		string line = periodLog.Observe(verdict, 662, script.From, script.Until);
		if (line != null)
		{
			log.Write((verdict == ActivityPeriodVerdict.Open) ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "ACTIVITY", line);
		}
	}
}
