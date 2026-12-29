using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Capsule2567Service
{
	private sealed class State
	{
		public int Draws { get; set; }

		public HashSet<uint> Owned { get; set; } = new HashSet<uint>();

		public HashSet<string> Claimed { get; set; } = new HashSet<string>();
	}

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<CharacterRecord, IReadOnlyList<InventoryItemRecord>> inventory;

	private readonly Func<uint, PvfStackableInventoryRules.Rule?> stackableRule;

	private readonly bool neverExpire;

	private readonly IProtocolLog log;

	private readonly TimeProvider clock;

	private readonly Func<int, int> nextRoll;

	public Func<bool>? Enabled { get; init; }

	public Cn115Capsule2567Service(
		SqliteActivityEventStore store,
		Func<uint, uint, IReadOnlyList<MailAttachment>?> plan,
		Func<CharacterRecord, IReadOnlyList<InventoryItemRecord>> inventory,
		Func<uint, PvfStackableInventoryRules.Rule?> stackableRule,
		bool neverExpire,
		IProtocolLog log,
		TimeProvider? clock = null,
		Func<int, int>? nextRoll = null)
	{
		this.store = store;
		this.plan = plan;
		this.inventory = inventory;
		this.stackableRule = stackableRule;
		this.neverExpire = neverExpire;
		this.log = log;
		this.clock = clock ?? TimeProvider.System;
		this.nextRoll = nextRoll ?? Random.Shared.Next;
	}

#nullable enable
    // [SERVER_POLICY] This is a read-only local panel. Existing activity reward
    // requests remain the only way to draw and settle the three collection tiers.
    public Func<long,long,DateTimeOffset?>? WeekFixture { get; init; }
    private DateTimeOffset PoolTime(CharacterRecord actor) => WeekFixture?.Invoke(actor.AccountId,actor.Id) ?? clock.GetUtcNow();
    internal string SnowSummary(CharacterRecord actor,PvfCapsule2567Script script,IEnumerable<InventoryItemRecord> pets)
    {
        if(Enabled?.Invoke()!=true)return "活动未开启";
        if(script.Event!=2567)return "活动目录无效";
        var pool=new Cn115SnowMagePool(script,PoolTime(actor));
        var held=store.Find(actor.AccountId,2567);
        var state=held?.Edition==script.Edition?JsonSerializer.Deserialize<State>(held.State,Json):new State();
        if(state is null || state.Claimed is null)return "进度无效";
        var actual=pets.Where(x=>((x.Address.Space==7 && x.Address.Slot is >=0 and <320) || (x.Address.Space==3 && x.Address.Slot==26)) &&
            x.State.Length==212 && BinaryPrimitives.ReadUInt32LittleEndian(x.State.AsSpan(2))==x.Item).Select(x=>x.Item).ToHashSet();
        var rows=new List<string>();
        foreach(int tier in new[]{1,2,3})
        {
            var all=script.Creatures.Where(x=>x.Tier==tier).ToArray();int count=all.Count(x=>actual.Contains(x.Item));
            string status=state.Claimed.Contains("collection:"+tier)?"已领":count==all.Length?"可领":"未齐";
            rows.Add($"{tier}阶{count}/{all.Length}{status}");
        }
        return $"第{pool.Week}周 累计{state.Draws}次 "+string.Join(" ",rows);
    }
#nullable restore

	public Cn115SeasonActivities.ClaimOutcome Draw(CharacterRecord character, PvfCapsule2567Script? script, long? connectionId = null, Action? ensureCurrent = null)
	{
		if (Enabled?.Invoke() == false) return Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "inactive");
		if (script == null || script.Event != PvfSeasonActivityScripts.Capsule2567Event)
		{
			return Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no 2567 script");
		}
		if (script.Box.Length == 0)
		{
			return Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "empty crate table");
		}

		try
		{
			InventoryConsumption? consumption = FindTicket(character, script.Ticket, out string ticketError);
			if (consumption == null)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2567 draw refused: {ticketError} (ticket={script.Ticket})", connectionId);
				return Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, ticketError);
			}

			ActivityEventRecord? stored = store.Find(character.AccountId, PvfSeasonActivityScripts.Capsule2567Event);
			State state = stored?.Edition == script.Edition
				? JsonSerializer.Deserialize<State>(stored.State, Json) ?? new State()
				: new State();

			var pool = new Cn115SnowMagePool(script, PoolTime(character));
			const int totalWeight = Cn115SnowMagePool.Width;
			int roll = nextRoll(totalWeight);
			var picked = pool.Pick(roll);
			// [SERVER_POLICY] Duplicates retain the box and add the tier credit. Currency never counts as a box.
			bool duplicate = picked.Tier != 0 && !state.Owned.Add(picked.Item);
			state.Draws = checked(state.Draws + 1);
			uint coins = duplicate ? picked.DuplicateCoins : 0;
			var rewards = new List<ActivityRewardItem> { new ActivityRewardItem(picked.Item, picked.Count) };
			if (coins > 0) rewards.Add(new ActivityRewardItem(script.Coin, coins));
			string key = "draw:" + state.Draws.ToString(CultureInfo.InvariantCulture);
			long now = clock.GetUtcNow().ToUnixTimeSeconds();
			ActivityRewardMail? mail = Mail(character.AccountId, script, key, rewards, now);
			if (mail == null)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2567 draw refused: reward plan failed for {key}", connectionId);
				return Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "undeliverable");
			}

			ActivityClaimStatus status = store.ClaimWithInventoryConsumption(
				character.AccountId,
				character.Id,
				PvfSeasonActivityScripts.Capsule2567Event,
				script.Edition,
				stored?.Revision ?? 0,
				JsonSerializer.Serialize(state, Json),
				key,
				Fingerprint(PvfSeasonActivityScripts.Capsule2567Event, script.Edition, key, rewards),
				mail,
				now,
				script.Ticket,
				consumption, ensureCurrent);

			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2567 draw #{state.Draws} week={pool.Week} item={picked.Item} quantity={picked.Count} tier={picked.Tier} duplicate={duplicate} coins={coins} result={status} ({Cn115SeasonActivities.Describe(status)})", connectionId);
			if (status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
			{
				return new Cn115SeasonActivities.ClaimOutcome(status, status == ActivityClaimStatus.Applied ? rewards.Count : 0, key);
			}
			return Cn115SeasonActivities.ClaimOutcome.Failed(status, key);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2567 draw failed with {ex.GetType().Name}: {ex.Message}", connectionId);
			return Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "draw failed");
		}
	}

	internal InventoryConsumption? FindTicket(CharacterRecord character, uint ticket, out string reason)
	{
		PvfStackableInventoryRules.Rule? rule = stackableRule(ticket);
		if (rule == null || rule.Item != ticket)
		{
			reason = "ticket item has no matching PVF stackable rule";
			return null;
		}

		DateTimeOffset now = clock.GetUtcNow();
		foreach (InventoryItemRecord item in inventory(character)
			.Where(item => item.Item == ticket)
			.Where(item => Cn115MaterialInventory.CanConsume(item, rule))
			.OrderBy(item => item.Address.Space)
			.ThenBy(item => item.Address.Slot))
		{
			if (item.Instance <= 0 || item.State.Length != 212 || item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || item.AvatarSuffix != 0 || (item.Fusion != null && item.Fusion.Length != 0))
			{
				continue;
			}
			if (BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != ticket)
			{
				continue;
			}
			uint count = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
			if (count == 0 || count > int.MaxValue || Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, now, neverExpire))
			{
				continue;
			}

			byte[]? remaining = null;
			if (count > 1)
			{
				remaining = item.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
			}
			reason = "";
			return new InventoryConsumption(item, remaining);
		}

		reason = "no eligible ticket stack";
		return null;
	}

	private ActivityRewardMail? Mail(long account, PvfCapsule2567Script script, string key, IReadOnlyList<ActivityRewardItem> rewards, long now)
	{
		List<MailAttachment> attachments = new List<MailAttachment>();
		foreach (ActivityRewardItem item in rewards)
		{
			IReadOnlyList<MailAttachment>? planned;
			try
			{
				planned = plan(item.Item, item.Count);
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
			{
				planned = null;
			}
			if (planned == null || planned.Count == 0)
			{
				return null;
			}
			attachments.AddRange(planned);
		}

		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"season|{account}|{PvfSeasonActivityScripts.Capsule2567Event}|{script.Edition}|{key}")).AsSpan(0, 16));
		long expiresAt = checked(now + MailLifetimeSeconds);
		return new ActivityRewardMail(request, Cn115ActivityEvents.Sender(script.MailTitleKey, PvfSeasonActivityScripts.Capsule2567Event), attachments, expiresAt);
	}

	private static string Fingerprint(int eventId, string edition, string key, IReadOnlyList<ActivityRewardItem> rewards)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { eventId, edition, key, items = rewards })));
	}
}

#nullable enable
// [SERVER_POLICY] Summer Explorer 807 uses a distinct account bag. C1963 (1,0) without
// an open explorer remains a read-only synchronization barrier, never a reset or debit.
public sealed class Cn115Explorer807
{
    private const string Path="live/else/chn/2026/0806_summer_blossom/explorer/explorerscript.etc";
    private const string Edition="cn115-explorer-807-v1";
    private const uint Key=490720009;
    private const int Event=807;
    private readonly SqliteActivityEventStore store;
    private readonly SqliteCharacterStore characters;
    private readonly Cn115Capsule2567Service materials;
    private readonly Func<uint,uint,IReadOnlyList<MailAttachment>?> plan;
    private readonly Lazy<uint[]> pool;
    public Cn115Explorer807(SqliteConnectionFactory database,PvfGameContent game,Cn115Capsule2567Service materials,
        Func<uint,uint,IReadOnlyList<MailAttachment>?> plan)
    {
        store=new(database);characters=new(database);this.materials=materials;this.plan=plan;
        pool=new Lazy<uint[]>(()=>Read(game));
    }
    private static uint[] Read(PvfGameContent game)
    {
        if(game.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline)throw new InvalidDataException("Wrong Explorer catalog");
        var t=game.Source.Read(Path).ToArray();
        uint[] Group(string name)
        {
            int a=Array.FindIndex(t,k=>k.Text=="["+name+"]"),b=Array.FindIndex(t,k=>k.Text=="[/"+name+"]");
            if(a<0 || b<=a+1 || a!=Array.FindLastIndex(t,k=>k.Text=="["+name+"]") || b!=Array.FindLastIndex(t,k=>k.Text=="[/"+name+"]"))
                throw new InvalidDataException("Bad Explorer section");
            return t[(a+1)..b].Select(k=>k.IsInteger?checked((uint)k.Bits):throw new InvalidDataException("Non-numeric reward")).ToArray();
        }
        var entries=Group("reward item list").Chunk(3).ToArray();
        if(entries.Length!=100 || entries.Any(r=>r.Length!=3 || r[0]==0 || r[1]!=1 || r[2]!=10000) || entries.Select(x=>x[0]).Distinct().Count()!=22 ||
            !Group("need material").SequenceEqual(new uint[]{Key,1}) || !Group("progress reward").SequenceEqual(new uint[]{25,490720063,1,50,490720064,1,75,490720065,1,100,490720066,1}) ||
            !Group("jackpot reward index").SequenceEqual(new uint[]{490720043,490720044,490720045}))throw new InvalidDataException("Explorer reward table changed");
        return entries.Select(v=>v[0]).ToArray();
    }
    private sealed record Bag(int Round,int[] Taken,int Claimed);
    // The 56.2.17.0 Explorer reads 80 bytes (2158). Its progress gauge reads
    // the number already opened at +16, not the remaining reward pool size.
    // Do not serialize an unknown edition or overwrite a saved claim bitmap.
    internal static byte[]? Progress807(SqliteActivityEventStore data, long owner)
    {
        var record = data.Find(owner, Event);
        var body = new byte[80];
        if (record == null) return body;
        if (record.Edition != Edition) return null;
        Bag? state;
        try { state = JsonSerializer.Deserialize<Bag>(record.State); }
        catch (JsonException) { return null; }
        if (state is not { Round: >0, Taken: not null } || state.Taken.Length > 100 || state.Taken.Any(x => x is <0 or >=100)
            || state.Taken.Distinct().Count()!=state.Taken.Length || state.Claimed != 0) return null;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), state.Taken.Length);
        return body;
    }

    public static bool Reserved(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","回忆",..];
    public (string Text,bool Refresh) Command(long owner,long role,string text,Action current)
    {
        const string prefix="[畅玩回忆] ";
        (string,bool) Result(string value,bool changed=false)=>(prefix+value,changed);
        if(!Reserved(text) || owner<=0 || role<=0)return Result("请求无效");
        current();var hero=characters.Find(owner,role);if(hero==null)return Result("角色不可用");
        var held=store.Find(owner,Event);if(held!=null && held.Edition!=Edition)return Result("版本不一致");
        Bag state;
        try {state=held==null?new Bag(1,[],0):JsonSerializer.Deserialize<Bag>(held.State)??throw new InvalidDataException("Missing Explorer bag");}
        catch(JsonException){return Result("礼盒数据无效");}
        if(state.Round<1 || state.Taken==null || state.Taken.Length>100 || state.Taken.Any(i=>i is <0 or >=100) || state.Taken.Distinct().Count()!=state.Taken.Length ||
            state.Claimed<0 || state.Claimed>=(1<<(state.Taken.Length/25)))return Result("礼盒数据无效");
        var commands=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);int opened=state.Taken.Length;
        var rewards=pool.Value;int round=state.Round;
        if(commands is [_,_,"查看"])return Result($"第{round}轮 进度{opened}/100 已领标志{state.Claimed} 余量{100-opened}");
        if(commands.Length<5 || !int.TryParse(commands[3],NumberStyles.None,CultureInfo.InvariantCulture,out int requested) || requested!=round ||
           !int.TryParse(commands[4],NumberStyles.None,CultureInfo.InvariantCulture,out int position))return Result("请重新查看礼盒轮次和进度");
        string key;string response;uint item=0;InventoryConsumption? debit=null;Bag next;
        if(commands is [_,_,"开启",_,_])
        {
            if(position!=opened+1 || opened==100)return Result("开启序号无效");
            debit=materials.FindTicket(hero,Key,out _);if(debit==null)return Result("钥匙不足");
            var free=Enumerable.Range(0,100).Except(state.Taken).ToArray();int chosen=free[RandomNumberGenerator.GetInt32(free.Length)];
            item=rewards[chosen];next=state with {Taken=[..state.Taken,chosen]};key=$"open:{round}:{position}";
            response=$"第{round}轮 开启{position} 奖励{item}×1";
        }
        else if(commands is [_,_,"领取",_,_])
        {
            if(position is not (25 or 50 or 75 or 100) || opened<position)return Result("未达档位");
            int idx=position/25-1,mask=1<<idx;if((state.Claimed&mask)!=0)return Result("档位已领取");
            item=490720063u+(uint)idx;next=state with {Claimed=state.Claimed|mask};key=$"tier:{round}:{position}";
            response=$"第{round}轮 领取{position} 奖励{item}×1";
        }
        else if(commands is [_,_,"更换",_,_,"更换礼盒"])
        {
            if(opened==0 || opened!=position)return Result("更换进度无效");
            if(state.Claimed!=(1<<(opened/25))-1)return Result("请先领取达标奖励");
            next=new Bag(checked(round+1),[],0);key=$"reset:{round}";response=$"已更换 第{next.Round}轮 进度0/100";
        }
        else return Result("操作无效，更换须输入更换礼盒");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();ActivityRewardMail? mail=null;
        if(item!=0)
        {
            var gift=plan(item,1);if(gift is not {Count:>0})return Result("奖励不可投递");
            var request=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{Edition}|{owner}|{key}")).AsSpan(0,16));
            mail=new ActivityRewardMail(request,"夏末回忆",gift,checked(now+2592000),"夏末绽放的回忆礼盒");
        }
        current();string json=JsonSerializer.Serialize(next);long revision=held?.Revision??0;
        string fingerprint=$"{Edition}|{owner}|{role}|{key}|{item}|{opened}";
        var result=debit==null?store.Claim(owner,role,Event,Edition,revision,json,key,fingerprint,mail,now,current):
            store.ClaimWithInventoryConsumption(owner,role,Event,Edition,revision,json,key,fingerprint,mail,now,Key,debit,current);
        return result==ActivityClaimStatus.Applied?Result(response,true):Result("状态变化或操作重复，请重新查看");
    }
}

public sealed class Cn115SnowMagePanel(SqliteConnectionFactory database,Cn115ActivityEvents events)
{
    private readonly SqliteCharacterStore actors=new(database);
    private readonly SqliteInventoryStore items=new(database);
    public static bool Reserved(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","雪人","查看"];
    public string Describe(long owner,long id,Action current)
    {
        current();const string prefix="[畅玩雪人] ";
        if(actors.Find(owner,id) is not {} hero || events.Capsule2567 is not {} machine || events.Season.Scripts().Capsule2567 is not {} script)
            return prefix+"活动数据不可用";
        string summary=machine.SnowSummary(hero,script,actors.List(owner).SelectMany(c=>items.List(owner,c.Id)));
        current();return prefix+summary;
    }
}
