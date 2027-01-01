using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public static class LocalFestivalModule
{
    public static byte[] Calendar(byte[] original)
    {
        static NativeEventListTemplate.Activity Row(LocalFestivalCalendar.Setting setting)
        {
            var (title,description)=setting.EventId switch
            {
                115=>("燃烧疲劳","开启后在适用地下城内双倍消耗疲劳，获得双倍打怪经验。"),
                320=>("利刃之影","每日领取五份利刃之影。"),
                2613=>("强者之路·胆魄","在强者之路频道参与挑战。"),
                2631=>("魂·异界－彼方次元","前往异界频道，收集遗物。"),
                2646=>("圣域降临","在圣域与巴恩会合。"),
                4180=>("精灵战歌","布置防线，抵御三十波来袭。"),
                4181=>("精灵宝戒","收集宝石，制作宝戒。"),
                4182=>("精灵传说·世界树","完成任务培育世界树。"),
                4188=>("精灵之森大冒险","前往精灵之森完成挑战。"),
                10003=>("精灵城镇","前往精灵之森。"),
                2370=>("赛丽亚的瑰丽花篮","每天通关两次推荐地下城，周末双倍签到，每八格可领取累计奖励。"),
                2637=>("萌萌熊猫对对胖","限时翻牌配对，通关五次推荐地下城可重置一次。"),
                389=>("与土罐携手·阿拉德流浪之旅","完成普通任务和挑战任务，领取旅程奖励。"),
                615=>("土罐的特别袖珍罐商店","开启袖珍罐，积攒能量领取奖励。"),
                2636=>("土罐的笔记本","用钥匙开启笔记本，兑换幸运奖励。"),
                228=>("网吧在线福利","在网吧累计在线时间，领取阶段奖励。"),
                387=>("悠然的冒险签到","每周累计在线90分钟签到，推荐地下城通关可增加时间。"),
                427=>("奇迹缝纫机","使用一台奇迹缝纫机和两个奇迹线团，随机获得装扮或礼盒。"),
                2528=>("公会庆典","前往公会大厅，找希曼·斯特拉参加公会庆典。"),
                2484=>("DNF优享礼遇特权","优享礼遇特权、每日奖励及装备租赁。"),
                2586=>("每日签到·再次相逢","每日签到，连续光顾可获回头客好礼。"),
                368=>("刃影之歌","登记刃影活动角色，完成修炼任务。"),
                851=>("刃影成长任务","完成成长任务并领取阶段奖励。"),
                2532=>("阿拉德谋略战第二季","组建怪物阵容，挑战剧情、试炼之塔与决斗场。"),
                601=>("像素勇士大创造","经营像素领地，完成活动任务并领取奖励。"),
                2557=>("飞空艇传说","驾驶飞空艇，探索航线与港口。"),
                2365=>("骑士大竞猜","参与骑士对战竞猜，在赛丽亚房间用活动材料兑换奖励。"),
                2403=>("黄金之沙 神秘之瞳","在推荐地下城收集黄金之沙，回到赛丽亚房间找探险迷妹祈愿。"),
                322=>("消暑果汁机","每在线30分钟可获水果礼盒，每日四档。在赛丽亚房间使用果汁机。"),
                313=>("累积在线得好礼","每日在线满30、60、90、120分钟可领取奖励。"),
                2208=>("累计签到","通关推荐地下城，完成签到并领取累计奖励。"),
                _=>("","")
            };
            bool scheduled=setting.Mode=="scheduled";
            return new(setting.EventId,setting.ShowInCalendar==false?null:setting.CustomTitle??title,description,
                setting.EventId==2532?"ui/event/monstermockbattle_cal.xui/0/0":"",
                scheduled?(uint)Math.Min(int.MaxValue,setting.StartUnix!.Value):1_577_808_000u,
                scheduled?(uint)Math.Min(int.MaxValue,setting.EndUnix!.Value):int.MaxValue);
        }
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var native=LocalFestivalCalendar.Native.ToDictionary(id=>id,id=>
        {
            var setting=LocalFestivalCalendar.Get(id);
            bool scheduled=setting.Mode=="scheduled";
            return new NativeEventListTemplate.CalendarEdit(id,LocalFestivalCalendar.Enabled(setting,now),
                setting.ShowInCalendar,setting.CustomTitle,GmNativeGlobal.ActivityName(id),
                scheduled?(uint)Math.Min(int.MaxValue,setting.StartUnix!.Value):null,
                scheduled?(uint)Math.Min(int.MaxValue,setting.EndUnix!.Value):null,
                id==143?$"{LocalFissureWatcherRules.MinimumLevel}级角色可领取奖励":null);
        });
        var updated=NativeEventListTemplate.UpdateCalendar(original,native,now);
        return NativeEventListTemplate.WithActivities(updated,LocalFestivalCalendar.Visible().Select(Row).ToArray());
    }

    internal static bool ShouldSend(ushort opcode)=>opcode switch
    {
        538=>LocalFestivalCalendar.Active(143),1616=>LocalFestivalCalendar.Active(374),
        1761=>LocalFestivalCalendar.Active(387),2047=>LocalFestivalCalendar.Active(2586),
        1981=>LocalFestivalCalendar.Active(4170),2091 or 2092=>LocalFestivalCalendar.Active(2602),
        2035=>LocalFestivalCalendar.Active(2585),_=>true
    };
    // 共用 C680 和 C681 按活动号分流。C1873 和 C1772 在活动关闭时仍须完成进城握手。
    internal static ushort Owner(ushort opcode)=>opcode switch
    {
        554=>115,614=>143,1759=>2531,1877=>2586,1917=>2615,1911=>2602,
        1632 or 1633 or 1769=>2484,1918=>4171,_=>0
    };
    private sealed class Gate(ushort id,IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>LocalFestivalCalendar.Active(id)?inner.HandleAsync(packet,context,token)
                :ValueTask.FromResult(new RouteResult("LocalFestivalClosed",$"event={id}"));
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:680 or 681})
            {
                var handler=new Handler(route.Value,BodyProbes.For(route.Key.Opcode));
                BodyProbes.Register(route.Key.Opcode,handler);
                yield return new(route.Key,handler);
            }
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                &&Owner(route.Key.Opcode) is >0 and var id)
                yield return new(route.Key,new Gate(id,route.Value));
            else yield return route;
        }
    }

    private sealed class Handler(IFrameHandler inner,IBodyProbe? previous):IFrameHandler,IBodyProbe
    {
        private static ushort Event(WirePacket packet)
        {
            if(packet.Body.Length<4)return 0;
            return (packet.Opcode,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body)) switch
            {
                (680,322)=>2347,(680,374)=>374,(680,387)=>387,(681,4170)=>4170,(681,4171)=>4171,
                (680,320)=>320,(681,2370)=>2370,(681,2637)=>2637,
                (680,851)=>851,(_,368)=>368,(680,313)=>313,(681,2208)=>2208,(_,601)=>601,(_,2557)=>2557,_=>0
            };
        }
        public bool Accepts(WirePacket packet)=>Event(packet) switch
        {
            313=>packet.Body.Length>=8&&BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(4)) switch
                {0=>packet.Body.Length==8,1 or 2=>packet.Body.Length==12,_=>false},
            374=>LocalProperDungeonModule.Accepts(packet),
            320 or 2370 or 2637=>LocalMayModule.Accepts(packet),
            2208=>packet.Body.Length==16,
            2347=>packet.Body.Length is 12 or 16,
            851=>packet.Body.Length==8,
            368=>packet.Body.Length>=8&&(packet.Opcode,BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(4))) switch
                {(681,1 or 3)=>packet.Body.Length==16,(681,2) or (680,2 or 3)=>packet.Body.Length==12,(680,1)=>packet.Body.Length==8,_=>false},
            601 or 2557=>LocalSideEventsModule.Accepts(packet),
            _=>previous?.Accepts(packet)??false
        };
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort id=Event(packet);
            if(id==0)return inner.HandleAsync(packet,context,token);
            if(!LocalFestivalCalendar.Active(id)||!Accepts(packet))
                return ValueTask.FromResult(new RouteResult("LocalFestivalRejected",$"event={id}"));
            if(id is 387 or 4170 or 4171)return inner.HandleAsync(packet,context,token);
            if(id==374)return LocalProperDungeonModule.HandleAsync(packet,context,token);
            if(id is 320 or 2370 or 2637)return LocalMayModule.HandleAsync(packet,context,token);
            if(id is 368 or 851)return LocalBladeFestivalModule.HandleAsync(packet,context,token);
            return id is 313 or 2208 or 2347?LocalFestivalAttendanceModule.HandleAsync(packet,context,token)
                :LocalSideEventsModule.HandleAsync(packet,context,token);
        }
    }
}
