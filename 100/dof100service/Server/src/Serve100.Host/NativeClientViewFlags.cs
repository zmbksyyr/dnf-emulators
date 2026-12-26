using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

/// <summary>
/// 客户端"看过了"的界面状态，照 115（character_story_digest / character_ui_guide）单独存放，不进角色存档：
/// 1/1438 看完剧情回顾 → 记当前等级，登录/进城推 0/1370 = U32 等级；
/// 1/495 关掉界面引导 → 记引导号，推 0/426 = 个数 + 引导号 + 5 字节尾，补齐到 8。
/// 1/1758 类型 8 → 账号的支援引导已读标记，推 0/1810。
/// 屏蔽剧情摘要只影响选角时下发的 1370，关闭后仍用角色真实的已读等级。
/// </summary>
public static class NativeClientViewFlags
{
    private sealed class Entry
    {
        public uint StoryLevel {get;set;}
        public List<byte> Guides {get;set;}=new();
        public ulong SupportFlags {get;set;}
    }
    private static readonly object Sync=new();
    private static Dictionary<string,Entry>? _entries;
    private static bool _invalidFile;
    private static string _path="";
    public static string Path
    {
        get=>_path;
        set{lock(Sync){if(_path!=value){_path=value;_entries=null;}}}
    }

    private static string Key(LocalAccountSnapshot account)=>account.Account+"/"+account.Selected!.Id;
    private static Dictionary<string,Entry> Load()
    {
        if(_entries is not null)return _entries;
        _invalidFile=false;
        if(Path.Length>0&&File.Exists(Path))
        {
            try{_entries=JsonSerializer.Deserialize<Dictionary<string,Entry>>(File.ReadAllText(Path));}
            catch(JsonException){_entries=null;}
            _invalidFile=_entries is null;
        }
        return _entries??=new();
    }
    private static void Save()
    {
        if(Path.Length==0||_entries is null||_invalidFile)return;
        string temp=Path+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(_entries));
        File.Move(temp,Path,true);
    }
    private static Entry? Get(LocalAccountSnapshot? account)
        =>account?.Selected is null?null:Load().GetValueOrDefault(Key(account));
    // Keep the previous flags in memory if replacing the persisted file fails.
    private static bool Update(string key,Action<Entry> change)
    {
        lock(Sync)
        {
            if(Path.Length==0)return false;
            var entries=Load();
            if(_invalidFile)return false;
            var old=entries.GetValueOrDefault(key);
            var entry=old is null?new Entry():new Entry
                {StoryLevel=old.StoryLevel,Guides=[..old.Guides],SupportFlags=old.SupportFlags};
            change(entry);
            if(old is not null&&entry.StoryLevel==old.StoryLevel&&entry.SupportFlags==old.SupportFlags
                &&entry.Guides.SequenceEqual(old.Guides))return true;
            entries[key]=entry;
            try{Save();return true;}
            catch
            {
                if(old is null)entries.Remove(key);else entries[key]=old;
                throw;
            }
        }
    }
    private static async ValueTask<bool> CurrentOwner(GameSession session,LocalAccountSnapshot account,CancellationToken token)
    {
        if(!LocalEntryRules.Owns(account,session.Id))return false;
        var effect=await session.SubmitAsync(new LocalHeartbeatCommand(),token);
        if(effect.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.LeaseLost})
            throw new ProtocolException("Guide owner is retired");
        return effect.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat}
            &&session.Snapshot.Get<LocalAccountSnapshot>()==account;
    }
    private static async ValueTask<bool> UpdateCharacter(GameSession session,LocalAccountSnapshot account,
        Action<Entry> change,CancellationToken token)
    {
        if(!await CurrentOwner(session,account,token))return false;
        try{return Update(Key(account),change);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}
    }

    // 控制台取消屏蔽时才创建这个文件，每次选角读取，无需重启服务。
    public static string ShowStoryDigestFile {get;set;}="";
    public static byte[] StoryDigest(byte[] template,LocalAccountSnapshot? account)
    {
        if(account?.Selected is not {} selected||template.Length<4)return template;
        uint level=selected.Level;
        if(File.Exists(ShowStoryDigestFile))
        {
            lock(Sync)level=Get(account)?.StoryLevel??0;
            if(level==0)return template;
        }
        var body=(byte[])template.Clone();BinaryPrimitives.WriteUInt32LittleEndian(body,level);return body;
    }
    // Support guides are account-wide. The other keys end in a numeric character id.
    private static string SupportKey(LocalAccountSnapshot account)=>account.Account+"/support";
    public static byte[] SupportGuides(byte[] template,LocalAccountSnapshot? account)
    {
        ulong flags;
        lock(Sync)flags=account is null?0:Load().GetValueOrDefault(SupportKey(account))?.SupportFlags??0;
        return LocalSupportGuidePackets.State(template,flags);
    }
    private static bool MarkSupportGuide(LocalAccountSnapshot account,int index)=>
        Update(SupportKey(account),entry=>entry.SupportFlags|=1UL<<index);
    public sealed class SupportGuideCompleted:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var account=session.Snapshot.Get<LocalAccountSnapshot>();
            (int action,int index) request;
            try{request=LocalSupportGuidePackets.Read(packet.Body);}
            catch(ProtocolException){return await Reject("Malformed support request");}
            if(request is (LocalSupportGuidePackets.TutorialAction,0))return await LocalSupportGiftModule.CompleteTutorial(packet,context,token);
            if(request is (1,0))return await LocalSupportGiftModule.Claim(packet,context,token);
            // Other claim operations must never report success without a committed reward.
            if(request.action!=8 || (uint)request.index>=LocalSupportGuidePackets.FlagCount)
                return await Reject("Unsupported support action or guide index");
            if(account is not {Selected:not null,Phase:LocalEntryPhase.TownReady} || !LocalEntryRules.Owns(account,session.Id))
                return await Reject("Support guide requires a selected town character");
            if(!await CurrentOwner(session,account,token))return await Reject("Support owner changed");
            bool saved;
            try{saved=MarkSupportGuide(account,request.index);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {return await Reject("Support guide save failed");}
            if(!saved)return await Reject("Support guide storage unavailable");
            var template=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==LocalSupportGuidePackets.Notice);
            var body=SupportGuides(template.Body,account);
            await Send(1,packet.Opcode,LocalSupportGuidePackets.Reply(true));
            await Send(0,template.Opcode,body);
            return new("NativeSupportGuideSaved",$"index={request.index}");

            ValueTask Send(byte cls,ushort op,byte[] bytes)=>context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,cls,op,packet.Sequence,bytes),token);
            async ValueTask<RouteResult> Reject(string reason)
            {
                await Send(1,packet.Opcode,LocalSupportGuidePackets.Reply(false));
                return new("NativeSupportRejected",reason);
            }
        }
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
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} selected)return new("NativeStoryDigestIgnored","no selected character");
            if(!await UpdateCharacter(context.Session,account,e=>e.StoryLevel=Math.Max(e.StoryLevel,selected.Level),token))
                return new("NativeStoryDigestIgnored","owner changed or storage unavailable");
            return new("NativeStoryDigestSaved",$"level={selected.Level}");
        }
    }
    public sealed class UiGuideCompleted : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is null||packet.Body.Length<1||packet.Body[0]>127)
                return new("NativeUiGuideIgnored","no selected character or invalid guide");
            byte guide=packet.Body[0];
            if(!await UpdateCharacter(context.Session,account,e=>{if(!e.Guides.Contains(guide))e.Guides.Add(guide);},token))
                return new("NativeUiGuideIgnored","owner changed or storage unavailable");
            return new("NativeUiGuideSaved",$"guide={guide}");
        }
    }
}
