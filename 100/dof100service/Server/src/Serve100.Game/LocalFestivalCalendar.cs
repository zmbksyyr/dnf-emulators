using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// 2565 随谋略战开关。果汁机保留台湾配置号 2347，本机入口与请求都用 322。
public static class LocalFestivalCalendar
{
    public sealed record Setting(ushort EventId,string Mode,long? StartUnix=null,long? EndUnix=null,
        bool? ShowInCalendar=null,string? CustomTitle=null);
    private sealed record Document(Setting[]? ActivityOverrides,Setting[]? Overrides);
    private static volatile ImmutableDictionary<ushort,Setting> overrides=ImmutableDictionary<ushort,Setting>.Empty;
    // 旧活动由本版的 N108 模板提供，替换时保留各行原有的图片、文本和附加参数。
    public static readonly ImmutableArray<ushort> Native=[143,374,2520,2531,2554,2583,2585,2602,2615,4170,4171];
    public static readonly ImmutableArray<ushort> Events=[115,228,313,387,601,2107,2208,2347,2365,2403,2484,2532,2557,2586];

    public static void Load(string? json)
    {
        var doc=json==null?null:JsonSerializer.Deserialize<Document>(json);
        LocalPcRoomRules.Load(json);
        overrides=(doc?.ActivityOverrides??doc?.Overrides??[]).Where(x=>Events.Contains(x.EventId)||Native.Contains(x.EventId)).ToImmutableDictionary(x=>x.EventId);
    }
    public static bool Enabled(Setting row,long now)=>row.Mode switch
    {
        "default"=>true,"on"=>true,"scheduled"=>row.StartUnix<=now&&now<row.EndUnix,"off"=>false,
        _=>throw new InvalidDataException("Invalid festival schedule")
    };
    public static Setting Get(ushort id)=>overrides.GetValueOrDefault(id)??new(id,"default");
    public static bool Active(ushort id)=>Active(id,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public static bool Active(ushort id,long now)
    {
        if(id==2565)id=2532;
        if(id is 368 or 851)id=2107;
        if(id==2483)id=2484;
        if(id==322)id=2347;
        return (Events.Contains(id)||Native.Contains(id))&&(!overrides.TryGetValue(id,out var row)||Enabled(row,now));
    }
    public static IEnumerable<Setting> Visible()
    {
        var settings=overrides;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(ushort id in Events)
        {
            var row=settings.GetValueOrDefault(id)??new(id,"default");
            if(!Enabled(row,now))continue;
            if(id==2107)
            {
                yield return row with {EventId=368};
                yield return row with {EventId=851,CustomTitle=null};
                continue;
            }
            if(id==2347)
            {
                yield return row with {EventId=322};
                continue;
            }
            if(id==2484)yield return new(2483,"on",ShowInCalendar:false);
            yield return id is 115 or 228 or 2484&&row.ShowInCalendar==null?row with {ShowInCalendar=false}:row;
            if(id==2532)yield return new(2565,"on",ShowInCalendar:false);
        }
    }
}
