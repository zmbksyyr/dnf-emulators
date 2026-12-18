using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed class NativeNamedChat(NativePostgres database,NativeTownDirectory directory)
{
    internal const ushort Notification=65;
    internal const byte RoleWhisper=1,OneToOne=38,AdventureWhisper=68,Unavailable=0x15;
    internal sealed record Request(byte Mode,byte Group,byte[] Text,byte[] Target,string TargetName);
    internal sealed record Recipient(NativeTownDirectory.Entry? Entry,byte[] SenderAdventure);

    internal static bool IsNamed(byte mode)=>mode is RoleWhisper or OneToOne or 42 or 43 or AdventureWhisper or 70;

    // 4070ed0 writes text and recipient as separate length-prefixed strings.
    internal static Request? Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<17||!IsNamed(body[0]))return null;
        byte mode=body[0] switch{42=>OneToOne,70=>AdventureWhisper,_=>body[0]};
        var tail=body[7..];
        if(!ReadString(ref tail,255,out var text)||!ReadString(ref tail,30,out var target)||
           !NativeRoleFriends.TryName(target,out string name)||tail.Length is <1 or >16||
           tail[1..].IndexOfAnyExcept((byte)0)>=0||text.Contains((byte)0))return null;
        try{_=NativeRoleFriends.GameNames.GetCharCount(text);}
        catch(DecoderFallbackException){return null;}
        return new(mode,tail[0],text.ToArray(),target.ToArray(),name);
    }

    private static bool ReadString(ref ReadOnlySpan<byte> body,int maximum,out ReadOnlySpan<byte> value)
    {
        value=default;
        if(body.Length<4)return false;
        int length=BinaryPrimitives.ReadInt32LittleEndian(body);
        if(length<1||length>maximum||length>body.Length-4)return false;
        value=body.Slice(4,length);
        body=body[(4+length)..];
        return true;
    }

    internal async Task<Recipient> Resolve(NativeTownDirectory.Entry source,Request request,CancellationToken token)
    {
        if(request.Group!=0&&request.Group!=source.Group)return new(null,[]);
        bool adventure=request.Mode==AdventureWhisper;
        var target=adventure?null:directory.Find(source.Group,request.Target);
        if(!adventure&&target is null)return new(null,[]);
        string targetMid=adventure?$"""
            (SELECT CASE WHEN count(*)=1 THEN min(a.m_id) END
             FROM dfo_identity.dfo_accounts a JOIN dfo_activity.dfo_adventure_accounts d USING(account_id)
             WHERE d.group_name={NativeRoleFriends.SqlText(request.TargetName)})
            """:"NULL";
        string json=await database.Execute($"""
            SELECT json_build_object('source',(
                SELECT d.group_name FROM dfo_identity.dfo_accounts a
                JOIN dfo_activity.dfo_adventure_accounts d USING(account_id) WHERE a.m_id='{source.Mid}' LIMIT 1
            ),'target',{targetMid});
            """,token);
        using var result=JsonDocument.Parse(json);
        if(adventure&&uint.TryParse(result.RootElement.GetProperty("target").GetString(),out uint mid))
            target=directory.Find(mid);
        if(target is null||target.Peer==source.Peer||target.Group!=source.Group)return new(null,[]);
        var name=result.RootElement.GetProperty("source").GetString();
        return new(target,EncodeAdventureName(name));
    }

    private static byte[] EncodeAdventureName(string? name)
    {
        if(string.IsNullOrEmpty(name))return [];
        // This string is read into a native 17-character display field.
        try{
            var encoding=NativeRoleFriends.GameNames;
            Span<byte> buffer=stackalloc byte[16];
            encoding.GetEncoder().Convert(name,buffer,true,out _,out int bytes,out _);
            return buffer[..bytes].ToArray();
        }catch(EncoderFallbackException){return [];}
    }

    // 3404140 reads the origin, text, adventure name and, in mode 38 only, the conversation peer.
    internal static byte[] Notice(byte mode,byte status,byte group,byte[] origin,byte[] text,byte[] adventureName,byte[]? conversationPeer=null)
    {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write(mode);
        writer.Write(status);
        Write(origin);
        writer.Write(group);
        Write(text);
        Write(adventureName);
        if(mode==OneToOne)Write(conversationPeer??origin);
        return stream.ToArray();

        void Write(byte[] value){writer.Write(value.Length);writer.Write(value);}
    }

    internal static byte[] WhisperEcho(NativeTownDirectory.Entry sender,Request request)
    {
        // N65 renders a received private message. Its stock client UI
        // suppresses a character whisper naming the current actor as sender.
        // Use the normal local chat renderer for the sender's private copy.
        var codec=NativeRoleFriends.GameNames;
        byte[] prefix=codec.GetBytes($"悄悄话给 {request.TargetName}：");
        var visible=new byte[255];
        prefix.CopyTo(visible,0);
        codec.GetEncoder().Convert(codec.GetString(request.Text),visible.AsSpan(prefix.Length),true,out _,out int count,out _);
        int length=prefix.Length+count;
        var body=new byte[12+length+sender.Name.Length];
        body[0]=3;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),sender.Actor);
        body[3]=sender.Group;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),length);
        visible.AsSpan(0,length).CopyTo(body.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8+length),sender.Name.Length);
        sender.Name.CopyTo(body,12+length);
        return body;
    }
}

internal sealed partial class TownMirror
{
    private void QueueNamedChat(NativeNamedChat chat,NativeTownDirectory directory,MirrorPeer peer,byte[] body)
    {
        if(!Current(peer)||directory.Selected(peer) is not {} source||
           NativeNamedChat.Read(body) is not {} request)return;
        long now=Stopwatch.GetTimestamp();
        if(peer.LastChat!=0&&Stopwatch.GetElapsedTime(peer.LastChat,now)<TimeSpan.FromMilliseconds(250))return;
        peer.LastChat=now;
        _=Deliver();

        async Task Deliver()
        {
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var recipient=await chat.Resolve(source,request,deadline.Token);
                if(!directory.IsCurrent(source))return;
                bool delivered=recipient.Entry is {} target&&await target.Mirror.DeliverNamedChat(target,
                    NativeNamedChat.Notice(request.Mode,0,source.Group,source.Name,request.Text,recipient.SenderAdventure));
                if(delivered&&recipient.Entry is {} counterpart)
                {
                    if(request.Mode is NativeNamedChat.RoleWhisper or 43)
                        await DeliverNamedChat(source,NativeNamedChat.WhisperEcho(source,request),12);
                    else
                        await DeliverNamedChat(source,NativeNamedChat.Notice(request.Mode,0,source.Group,source.Name,
                            request.Text,recipient.SenderAdventure,counterpart.Name));
                }
                else await DeliverNamedChat(source,
                    NativeNamedChat.Notice(request.Mode is 43?NativeNamedChat.RoleWhisper:request.Mode,
                        NativeNamedChat.Unavailable,source.Group,request.Target,[],[]));
                diagnostic(new{kind="town-named-chat",actor=source.Actor,mode=request.Mode,delivered});
            }
            catch(Exception error)when(error is IOException or InvalidDataException or OperationCanceledException or
                JsonException or InvalidOperationException or ObjectDisposedException)
            {diagnostic(new{kind="town-named-chat-failed",actor=source.Actor,mode=request.Mode,error=error.GetType().Name});}
        }
    }

    private async Task<bool> DeliverNamedChat(NativeTownDirectory.Entry target,byte[] notice,ushort opcode=NativeNamedChat.Notification)
    {
        await gate.WaitAsync();
        try
        {
            var peer=target.Peer;
            if(!Current(peer)||peer.Actor!=target.Actor||peer.SelectionGeneration!=target.Generation||
               peer.SocialLogin is not {Established:true} login||login.Mid!=target.Mid)return false;
            return await Send(peer,[(opcode,notice)]);
        }
        finally{gate.Release();}
    }
}
