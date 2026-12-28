using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
namespace FreshRoot;

// Owns the activity configuration. All GM mutations persist before publishing the new snapshot.
public sealed class ActivityControl
{
    public sealed record Entry(ushort Id, string Name, bool Enabled, DateTimeOffset? StartUtc = null, DateTimeOffset? EndUtc = null);
    public sealed record Snapshot(long Revision, bool MasterEnabled, Entry[] Events)
    {
        // 无限疲劳活动：开启后所有副本入场/每房/特殊入场不扣除疲劳（仍保留疲劳门槛检查）。
        public bool UnlimitedFatigue { get; init; }
        // 无限入场次数活动：开启后限次副本不消耗入场/奖励次数，次数上限检查全部放行。
        public bool UnlimitedEntries { get; init; }
    }
    private readonly object _gate = new();
    private readonly string _path;
    private Snapshot _state;
    // 由 GameServer 挂接，让存储层同步无限疲劳开关状态。
    public Action<bool>? OnUnlimitedFatigueChanged { get; set; }
    public Action<bool>? OnUnlimitedEntriesChanged { get; set; }
    public ActivityControl(string stateDir)
    {
        _path = Path.Combine(stateDir, "activities.json");
        // 刃影之歌 2107：PVF songofbladespeceventscript.evt 的 [control panel]
        // 原文 `event_2107_song_of_blade` 给出的编号候选，命名规律未逐一核对完、
        // 未实测证实（protocol/FINDINGS.md §1）。默认关，用户审核后才开。
        // 注意：activities.json 一旦已存在，本默认表不生效——部署时必须走 GM
        // events-update 把 2107 写进线上 activities.json（或停服改文件），
        // 并同时打开 MasterEnabled，单改这里客户端看不到入口。
        // 368 保留原设置；刃影配置2107在下发时联动选角368和任务851。
        _state = File.Exists(_path)
            ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_path)) ?? throw new InvalidDataException("活动设置为空")
            : new Snapshot(0, false, new[]{new Entry(266,"积分商城",true),new Entry(609,"成长支援司令部·装备装置",true),new Entry(368,"升级加速作战",true),new Entry(389,"与土罐携手·阿拉德流浪之旅",false),new Entry(427,"奇迹缝纫机",false),new Entry(601,"像素勇士大创造",false),new Entry(615,"土罐的特别袖珍罐商店",false),new Entry(851,"升级加速作战·任务奖励",true),new Entry(2107,"刃影之歌",false),new Entry(2208,"累计签到",false),new Entry(2347,"在线福利",false),new Entry(2365,"骑士大竞猜",false),new Entry(2370,"赛丽亚的花篮",false),new Entry(2483,"DNF优享礼遇特权·主入口",true),new Entry(2484,"DNF优享礼遇特权",true),new Entry(2520,"阿拉德探险记",false),new Entry(2535,"云上长安战未央",true),new Entry(2552,"冥域时空",true),new Entry(2557,"飞空艇传说",false),new Entry(2615,"每周任务",false),new Entry(2636,"土罐的笔记本",false),new Entry(4171,"命运抉择Ⅱ：混沌的余响",false),new Entry(4180,"精灵战歌",false),new Entry(4181,"精灵宝戒",false),new Entry(4182,"精灵传说·世界树",false),new Entry(4188,"精灵之森大冒险",false)}.ToArray());
        Validate(_state.Events);
        if(_state.Revision<0) throw new InvalidDataException("活动版本号无效");
    }
    private static void Validate(Entry[] entries)
    {
        if(entries==null || entries.Length>256 || entries.Any(e=>e==null || e.Id==0 || string.IsNullOrWhiteSpace(e.Name) || e.Name.Length>80)
            || entries.Select(e=>e.Id).Distinct().Count()!=entries.Length)
            throw new InvalidDataException("活动编号必须在1~65535之间且不能重复，名称1~80字，最多256项");
        if(entries.Any(e=>e.StartUtc.HasValue && e.EndUtc.HasValue && e.StartUtc.Value>=e.EndUtc.Value))
            throw new InvalidDataException("活动开始时间必须早于结束时间");
    }
    // These panels refresh on the town clock. Use one instant and one GM
    // revision for the entire decision, including master switch transitions.
    internal (bool Weekly,bool Flower,bool Pass,long End) PanelWindows(DateTimeOffset now)
    {
        lock(_gate)
        {
            if(!_state.MasterEnabled)return default;
            bool weekly=false,flower=false,pass=false;
            long end=0;
            foreach(var entry in _state.Events)
            {
                if(entry.Id is not (2208 or 2370 or 2520) || !entry.Enabled || entry.StartUtc>now || entry.EndUtc<=now)continue;
                if(entry.Id==2208)weekly=true;
                else if(entry.Id==2370)flower=true;
                else {pass=true;end=entry.EndUtc?.ToUnixTimeSeconds()??int.MaxValue;}
            }
            return (weekly,flower,pass,end);
        }
    }

    public bool Active(ushort id)
    {
        lock(_gate)
        {
            var now=DateTimeOffset.UtcNow;
            return _state.MasterEnabled && _state.Events.Any(e=>e.Id==id && e.Enabled &&
                (!e.StartUtc.HasValue || now>=e.StartUtc) && (!e.EndUtc.HasValue || now<e.EndUtc));
        }
    }
    public Snapshot Read() { lock(_gate) return _state with {Events=_state.Events.ToArray()}; }
    public Snapshot Update(long revision, bool masterEnabled, IReadOnlyList<Entry> changes, bool? unlimitedFatigue = null, bool? unlimitedEntries = null)
    {
        lock(_gate)
        {
            if(revision!=_state.Revision) throw new InvalidDataException("活动设置已被其他操作修改，请刷新后重试");
            var changed=changes.ToArray();Validate(changed);
            var map=_state.Events.ToDictionary(e=>e.Id);
            foreach(var entry in changed) map[entry.Id]=entry with {Name=entry.Name.Trim()};
            var next=new Snapshot(checked(_state.Revision+1),masterEnabled,map.Values.OrderBy(e=>e.Id).ToArray())
            {
                UnlimitedFatigue = unlimitedFatigue ?? _state.UnlimitedFatigue,
                UnlimitedEntries = unlimitedEntries ?? _state.UnlimitedEntries
            };
            Validate(next.Events);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllText(temp,JsonSerializer.Serialize(next,new JsonSerializerOptions{WriteIndented=true}));File.Move(temp,_path,true);}
            finally {if(File.Exists(temp)) File.Delete(temp);}
            _state=next;
            OnUnlimitedFatigueChanged?.Invoke(next.UnlimitedFatigue);
            OnUnlimitedEntriesChanged?.Invoke(next.UnlimitedEntries);

            return Read();
        }
    }
    // Always-on raid channel open event IDs checked by DNF_unpacked.exe
    // (0x03604D30, 0x022F04D0, 0x022F65F0 -> EventMgr::IsActive / 0x033B4870):
    //   414  (0x19E) = 普雷·伊希斯 (ch_type=50)
    //   462  (0x1CE) = 希洛克攻坚战 (ch_type=67)
    //   482  (0x1E2) = 混沌之奥兹玛 (ch_type=76)
    //   2449 (0x991) = 超时空漩涡   (ch_type=45)
    private static readonly ushort[] PermanentRaidEventIds = new ushort[] { 414, 462, 482, 2449, 2519 };

    // V34 ui/event/informationbuttoninfo.evn uses native event IDs, not GM keys.
    private static IEnumerable<ushort> ClientEvents(ushort id) => id switch
    {
        2107 => [368, 851],
        426 => [426,157], // secret shop + native busking
        // Some V34 tooltips are stale. Match the popup and its event script.
        Festival.Road => [2598],    // epic road support window, dungeons 400002062/63
        Festival.Other => [2500, 2631],   // 魂·异界冲锋
        Festival.Tiger => [2622],   // 虎虎新春集图章
        Festival.Explore => [2585], // 机智的畅玩探索
        Festival.Mining => [4170],  // AioliteMining
        Festival.Strong => [374],   // proper mission, weekly reward 490023680
        Festival.Watch => [143],    // 裂缝注视者快车道
        Festival.Blade => [2603],   // just login event, separate from 2107
        _ when Festival.Owns(id) => [],
        _ => [id]
    };

    // Same N108 row layout as the existing four-event packet; one extras tail after all rows.
    public byte[] VisibilityPacket(CharRow? character = null, bool bladeTownGuide = false, bool showLevelup = true)
    {
        var snapshot=Read();var now=DateTimeOffset.UtcNow;
        var activeEvents=snapshot.MasterEnabled?snapshot.Events.Where(e=>e.Enabled && (e.StartUtc==null || now>=e.StartUtc.Value) && (e.EndUtc==null || now<e.EndUtc.Value)).Select(e=>e.Id):Array.Empty<ushort>();
        // V34 shop tab 4 is filtered at 0294B9BE when N108 event 266 is absent.
        // Native SongOfBlade HUD (A1D8BD) and info2085 (58F8F3) use event851.
        // 2107 is the PVF control-panel name, retained as the GM/storage key.
        // N1588 (12ACBC0) resolves 368 before updating the character selection UI.
        activeEvents=activeEvents.SelectMany(ClientEvents);
        // NPC 400001412 requires 368. Participation is sent separately in 1589.
        // 2535 是云上长安频道开关，与升级活动的角色绑定无关，沿用其自身活动设置。
        if (character != null && !showLevelup)
            activeEvents=activeEvents.Where(id=>id is not (851 or 485));
        // V34 14E0910 / 14E0D30: only the Blade 11/5 route to town 132 needs this native panel.
        if(bladeTownGuide && character is {Job:11,Level:>=17 and <=100} && (CharStore.GetGrowType(character)&15)==5
           && snapshot.MasterEnabled && activeEvents.Contains((ushort)851) && activeEvents.Contains((ushort)368))
            activeEvents=activeEvents.Append((ushort)485);
        // Do not initialize the login reward popup before selecting an eligible character.
        // The separate growth event (368/851) must remain available at character creation.
        if (!GameServer.BladeLoginEligible(character)) activeEvents=activeEvents.Where(id=>id!=2603);
        var active=activeEvents.Concat(PermanentRaidEventIds).Append(WorldTreeStory.PortalEvent).Distinct().OrderBy(id=>id).ToArray();
        var bytes=new List<byte>();Wire.PutU16(bytes,(ushort)active.Length);
        foreach(var id in active) {Wire.PutU16(bytes,id);bytes.Add(1);Wire.PutU32(bytes,0);Wire.PutU32(bytes,0);Wire.PutU32(bytes,0);}
        // Current client33B7750 reads U8 extras, then U16 id and twelve I32s.
        // Event2520 routes the first absolute Unix timestamp to DE3900.
        // An unset end stays unlimited in storage; 2038 is only the signed-I32 display horizon.
        var passes=active.Where(x=>x is 2520 or 802 or 2370 or 2519).ToArray();
        bytes.Add((byte)passes.Length);
        foreach(var passId in passes) {
            Wire.PutU16(bytes,passId);
            if(passId==2519)
            {
                foreach(uint value in new uint[]{23,32,0,0,0,100,90,0,0,0,0,0}) Wire.PutU32(bytes,value);
                continue;
            }
            if(passId==2370)
            {
                Wire.PutU32(bytes,2);
                var date=DateTime.UnixEpoch.AddDays(AdventureLedger.Day(now));
                for(int shown=0;shown<10;date=date.AddDays(1))
                {
                    if(!FlowerBasket.DoubleDay(date))continue;
                    Wire.PutU32(bytes,(uint)(date.Month*100+date.Day));
                    shown++;
                }
                Wire.PutU32(bytes,0);
                continue;
            }
            var pass=snapshot.Events.Single(e=>e.Id==passId);
            // V34 event 802 reads start then end. The 2520 battle pass reads end first.
            if(passId==802)
                Wire.PutU32(bytes,(uint)Math.Clamp(pass.StartUtc?.ToUnixTimeSeconds()??0,0L,int.MaxValue));
            Wire.PutU32(bytes,(uint)Math.Clamp(pass.EndUtc?.ToUnixTimeSeconds()??int.MaxValue,0L,int.MaxValue));
            bytes.AddRange(new byte[passId==802?40:44]);
        }
        return bytes.ToArray();
    }
}
