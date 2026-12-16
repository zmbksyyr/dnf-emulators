using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 客户端"看过了"的界面状态，照 115（character_story_digest / character_ui_guide）单独存放，不进角色存档：
/// 1/1438 看完剧情回顾 → 记当前等级，登录/进城推 0/1370 = U32 等级；
/// 1/495 关掉界面引导 → 记引导号，推 0/426 = 个数 + 引导号 + 5 字节尾，补齐到 8。
/// 不记的话 1370 一直是模板里的 0 级，满级角色每次进城都重播；引导也每次重弹。
/// </summary>
public static class NativeClientViewFlags
{
    private sealed class Entry {public uint StoryLevel {get;set;} public List<byte> Guides {get;set;}=new();}
    private static readonly object Sync=new();
    private static Dictionary<string,Entry>? _entries;
    public static string Path {get;set;}="";

    private static string Key(LocalAccountSnapshot account)=>account.Account+"/"+account.Selected!.Id;
    private static Dictionary<string,Entry> Load()
    {
        if(_entries is not null)return _entries;
        try{_entries=Path.Length>0&&File.Exists(Path)?JsonSerializer.Deserialize<Dictionary<string,Entry>>(File.ReadAllText(Path)):null;}
        catch(JsonException){_entries=null;}
        return _entries??=new();
    }
    private static void Save()
    {
        if(Path.Length==0||_entries is null)return;
        string temp=Path+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(_entries));
        File.Move(temp,Path,true);
    }
    private static Entry? Get(LocalAccountSnapshot? account)
        =>account?.Selected is null?null:Load().GetValueOrDefault(Key(account));
    private static void Update(LocalAccountSnapshot account,Action<Entry> change)
    {
        lock(Sync)
        {
            var entries=Load();
            if(!entries.TryGetValue(Key(account),out var entry))entries[Key(account)]=entry=new();
            change(entry);Save();
        }
    }

    public static byte[] StoryDigest(byte[] template,LocalAccountSnapshot? account)
    {
        uint level;lock(Sync)level=Get(account)?.StoryLevel??0;
        if(level==0||template.Length<4)return template;
        var body=(byte[])template.Clone();BinaryPrimitives.WriteUInt32LittleEndian(body,level);return body;
    }
    public static byte[] UiGuides(byte[] template,LocalAccountSnapshot? account)
    {
        List<byte> saved;lock(Sync)saved=[..Get(account)?.Guides??[]];
        if(saved.Count==0||template.Length<1||template.Length<1+template[0]+5)return template;
        var guides=template.AsSpan(1,template[0]).ToArray().Concat(saved).Where(g=>g<=127).Distinct().Order().ToArray();
        var trailer=template.AsSpan(1+template[0],5);
        var body=new byte[(1+guides.Length+5+7)/8*8];
        body[0]=(byte)guides.Length;guides.CopyTo(body,1);trailer.CopyTo(body.AsSpan(1+guides.Length));
        return body;
    }

    public sealed class StoryDigestAccepted : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} selected)return ValueTask.FromResult(new RouteResult("NativeStoryDigestIgnored","no selected character"));
            Update(account,e=>e.StoryLevel=Math.Max(e.StoryLevel,selected.Level));
            return ValueTask.FromResult(new RouteResult("NativeStoryDigestSaved",$"level={selected.Level}"));
        }
    }
    public sealed class UiGuideCompleted : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is null||packet.Body.Length<1||packet.Body[0]>127)
                return ValueTask.FromResult(new RouteResult("NativeUiGuideIgnored","no selected character or invalid guide"));
            byte guide=packet.Body[0];
            Update(account,e=>{if(!e.Guides.Contains(guide))e.Guides.Add(guide);});
            return ValueTask.FromResult(new RouteResult("NativeUiGuideSaved",$"guide={guide}"));
        }
    }
}
