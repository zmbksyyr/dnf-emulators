using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal sealed class NativeRoleFriends(NativePostgres database,NativeTownDirectory directory)
{
    internal NativeAdventureFriends Adventure {get;}=new(database,directory);
    internal NativeNamedChat NamedChat {get;}=new(database,directory);
    internal NativeGuildDirectory Guilds {get;}=new(database,directory);
    internal const ushort Add=290,Delete=291,List=273;
    internal const ushort RefreshAdventureFriends=1676;
    private const int MaxFriends=100;
    internal static readonly Encoding GameNames=CodePagesEncodingProvider.Instance.GetEncoding(936,
        EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)!;

    internal readonly record struct Owner(uint Mid,ushort Actor,ushort Slot,byte Group,string Name);
    internal sealed record FriendList(byte[] Wire,string[] Names);
    private readonly ConcurrentDictionary<Guid,(string[] Names,Action Refresh)> watching=[];

    internal void Watch(MirrorPeer peer,string[] names,Action refresh)=>watching[peer.Id]=(names,refresh);
    internal void Forget(MirrorPeer peer)
    {
        watching.TryRemove(peer.Id,out _);
        Adventure.Remove(peer);
    }

    internal void PresenceChanged(byte[]? identity)
    {
        if(identity is null||!TryName(identity,out string name))return;
        foreach(var observer in watching.Values.Where(observer=>observer.Names.Contains(name,StringComparer.Ordinal)))
            observer.Refresh();
    }

    internal static bool TryName(ReadOnlySpan<byte> raw,out string name)
    {
        name="";
        if(raw.Length is <1 or >30||raw.Contains((byte)0))return false;
        try{name=GameNames.GetString(raw);}
        catch(DecoderFallbackException){return false;}
        return !string.IsNullOrWhiteSpace(name)&&!name.Any(char.IsControl);
    }

    internal static string? ReadRequest(ushort opcode,ReadOnlySpan<byte> body,byte group)
    {
        if(opcode==Add)
        {
            if(body.Length<2)return null;
            body=body[2..]; // The sender-supplied actor is only a UI hint.
        }
        if(body.Length<6||body[0]!=0&&body[0]!=group)return null;
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
        if(length is <1 or >30||body.Length<5+length)return null;
        int end=5+(int)length;
        return body.Length-end<16&&body[end..].IndexOfAnyExcept((byte)0)<0&&TryName(body[5..end],out var name)?name:null;
    }

    internal async Task<bool> Change(Owner owner,string name,bool add,CancellationToken token)
    {
        string relation="dfo_social.united_friend_relations";
        string target=SqlText(name);
        string source=SqlText(owner.Name);
        string change=add?$"""
            INSERT INTO {relation}(owner_name,friend_name,created_at)
            SELECT {source},{target},now()::text
            WHERE {Owns(owner)} AND {MatchExists(name,owner.Actor)} AND
              (SELECT count(*) FROM {relation} f WHERE f.owner_name={source})<{MaxFriends}
            ON CONFLICT(owner_name,friend_name) DO NOTHING;
            """:$"""
            DELETE FROM {relation} f WHERE f.owner_name={source} AND f.friend_name={target}
              AND {Owns(owner)};
            """;
        string hasLink=$"EXISTS(SELECT FROM {relation} f WHERE f.owner_name={source} AND f.friend_name={target})";
        string result=await database.Execute($"""
            BEGIN READ WRITE;
            SELECT pg_advisory_xact_lock(419327, {owner.Actor});
            {change}
            SELECT {Owns(owner)} AND {(add?"":"NOT ")}{hasLink};
            COMMIT;
            """,token);
        return result.Trim()=="t";
    }

    internal async Task<FriendList> Read(Owner owner,CancellationToken token)
    {
        string source=SqlText(owner.Name);
        string rows=await database.Execute($"""
            SELECT COALESCE(json_agg(json_build_object('name',f.friend_name,'level',d.level,
                         'job',d.job,'grow',d.grow_type) ORDER BY f.friend_name),'[]'::json)
            FROM dfo_social.united_friend_relations f
            JOIN LATERAL (
                SELECT c.level,c.job,c.grow_type FROM dfo_identity.dfo_characters c
                WHERE c.delete_flag=0 AND {MatchesName("c","f.friend_name")}
                ORDER BY c.character_id LIMIT 1
            ) d ON true
            WHERE f.owner_name={source} AND {Owns(owner)};
            """,token);
        using var document=JsonDocument.Parse(rows);
        var friends=document.RootElement;
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write(0u);
        writer.Write(Math.Min(friends.GetArrayLength(),MaxFriends));
        var names=new List<string>();
        foreach(var row in friends.EnumerateArray().Take(MaxFriends))
        {
            string friend=row.GetProperty("name").GetString()!;
            names.Add(friend);
            byte[] name=GameNames.GetBytes(friend);
            var channel=directory.Locate(name);
            // N273 type 0 in 100 has a final u32 after the 95 friend row.
            writer.Write(channel?.Group??owner.Group);
            writer.Write((ushort)(channel?.Channel??0));
            writer.Write(name.Length);writer.Write(name);
            writer.Write(row.GetProperty("level").GetByte());
            writer.Write(row.GetProperty("job").GetUInt32());
            writer.Write(row.GetProperty("grow").GetByte());
            writer.Write(new byte[11]);
        }
        return new(buffer.ToArray(),names.ToArray());
    }

    internal static string SqlText(string name)=>$"convert_from(decode('{Convert.ToHexString(Encoding.UTF8.GetBytes(name))}','hex'),'UTF8')";
    private static string MatchesName(string alias,string name)=>
        $"({alias}.name=convert_to({name},'GBK') OR {alias}.name_bytes=convert_to({name},'GBK') OR {alias}.name=convert_to({name},'UTF8'))";
    internal static string Owns(Owner owner)=>$"""
        EXISTS(SELECT FROM dfo_identity.dfo_characters d JOIN dfo_identity.dfo_accounts a USING(account_id)
            WHERE a.m_id='{owner.Mid}' AND d.character_id={owner.Actor} AND d.slot_index={owner.Slot} AND d.delete_flag=0 AND
            {MatchesName("d",SqlText(owner.Name))})
        """;
    private static string MatchExists(string name,ushort actor)=>$"""
        (SELECT count(*)=1 FROM dfo_identity.dfo_characters d WHERE d.delete_flag=0 AND d.character_id<>{actor}
         AND {MatchesName("d",SqlText(name))})
        """;
}

internal sealed partial class TownMirror
{
    private readonly HashSet<Guid> friendRequests=[];

    private readonly Dictionary<(Guid Id,ulong Generation),Queue<(ushort Opcode,NativeAdventureFriends.Command? Request)>> adventureRequests=[];

    private void RegisterAdventureFriends(NativeAdventureFriends friends,MirrorPeer peer,NativeRoleFriends.Owner owner)
    {
        ulong generation=peer.SelectionGeneration;
        friends.Register(peer,owner.Mid,()=>_=Refresh());
        friends.Notify(owner.Mid);
        async Task Refresh()
        {
            await gate.WaitAsync();
            try
            {
                if(Current(peer)&&peer.SelectionGeneration==generation)
                    ScheduleAdventureFriends(friends,peer,owner,0,null);
            }
            finally{gate.Release();}
        }
    }

    private async Task<bool> AdventureFriendCommand(NativeAdventureFriends friends,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode is not (>=NativeAdventureFriends.Request and <=NativeAdventureFriends.Edit) &&
           opcode!=NativeRoleFriends.RefreshAdventureFriends)return false;
        bool refresh=opcode==NativeRoleFriends.RefreshAdventureFriends;
        NativeAdventureFriends.Command? command=null;
        if(!TryFriendOwner(peer,out var owner)||refresh&&body.Length!=0||
           !refresh&&!NativeAdventureFriends.TryRead(opcode,body,out command)||
           !ScheduleAdventureFriends(friends,peer,owner,refresh?(ushort)0:opcode,command))
        {
            if(!refresh&&peer.Reply is {} reply)await reply(opcode,[0,3,0]);
        }
        return true;
    }

    private bool ScheduleAdventureFriends(NativeAdventureFriends friends,MirrorPeer peer,NativeRoleFriends.Owner owner,
        ushort opcode,NativeAdventureFriends.Command? command)
    {
        var key=(peer.Id,peer.SelectionGeneration);
        if(adventureRequests.TryGetValue(key,out var pending))
        {
            if(opcode==0&&pending.Any(entry=>entry.Opcode==0))return true;
            if(pending.Count>=8)return false;
            pending.Enqueue((opcode,command));
            return true;
        }
        adventureRequests.Add(key,pending=new());
        QueueAdventureFriends(friends,peer,owner,opcode,command,pending);
        return true;
    }

    private void QueueAdventureFriends(NativeAdventureFriends friends,MirrorPeer peer,NativeRoleFriends.Owner owner,
        ushort opcode,NativeAdventureFriends.Command? command,Queue<(ushort Opcode,NativeAdventureFriends.Command? Request)> pending)
    {
        ulong generation=peer.SelectionGeneration;
        var login=peer.SharedDungeonLogin!;
        _=Publish();
        async Task Publish()
        {
            uint? affected=null;
            (ushort Opcode,byte[] Body)[]? notices=null;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if(await login.CheckCurrent(deadline.Token))
                {
                    if(command is not null)affected=await friends.Change(owner,opcode,command,deadline.Token);
                    notices=await friends.Read(owner,deadline.Token);
                }
            }
            catch(Exception error)when(error is IOException or InvalidDataException or JsonException or FormatException or
                OperationCanceledException or System.Text.EncoderFallbackException or InvalidOperationException)
            {diagnostic(new{kind="adventure-friends-store-error",id=peer.Id,actor=owner.Actor,opcode,error=error.GetType().Name});}
            await gate.WaitAsync();
            try
            {
                if(!Current(peer)||peer.SelectionGeneration!=generation)return;
                if(command is not null&&peer.Reply is {} reply)
                    await reply(opcode,affected is not null?NativeAdventureFriends.Reply(opcode,command):[0,3,0]);
                if(notices is not null)await Send(peer,notices);
                diagnostic(new{kind="adventure-friends-result",id=peer.Id,actor=owner.Actor,opcode,changed=affected is not null,refreshed=notices is not null});
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
            {diagnostic(new{kind="adventure-friends-delivery-error",id=peer.Id,actor=owner.Actor,opcode,error=error.GetType().Name});}
            finally
            {
                if(Current(peer)&&peer.SelectionGeneration==generation&&pending.TryDequeue(out var next))
                    QueueAdventureFriends(friends,peer,owner,next.Opcode,next.Request,pending);
                else adventureRequests.Remove((peer.Id,generation));
                gate.Release();
                if(affected is {} mid)friends.Notify(mid);
            }
        }
    }

    private bool TryFriendOwner(MirrorPeer peer,out NativeRoleFriends.Owner owner)
    {
        owner=default;
        if(!Current(peer)||peer.SharedDungeonLogin is not {Established:true} login||peer.NativeRoutingKey!=login.Mid||
           peer.SelectionSlot is not {} slot||peer.Profile is not {} profile||
           !NativeRoleFriends.TryName(profile.AsSpan(151,checked((int)U32(profile,147))),out string name))return false;
        owner=new(login.Mid,peer.Actor,slot,profile[3],name);
        return true;
    }

    private async Task<bool> RoleFriendCommand(NativeRoleFriends friends,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode is not (NativeRoleFriends.Add or NativeRoleFriends.Delete)||peer.Reply is not {} reply)return false;
        if(!TryFriendOwner(peer,out var owner)||NativeRoleFriends.ReadRequest(opcode,body,owner.Group) is not {} name||
           StringComparer.Ordinal.Equals(owner.Name,name)||!friendRequests.Add(peer.Id))
        {
            await reply(opcode,[0,21,0]);return true;
        }
        peer.RoleFriendsRevision++;
        QueueRoleFriendList(friends,peer,owner,opcode,name);
        return true;
    }

    private void QueueRoleFriendList(NativeRoleFriends friends,MirrorPeer peer,NativeRoleFriends.Owner owner,
        ushort opcode=0,string? name=null)
    {
        ulong generation=peer.SelectionGeneration;
        ulong revision=peer.RoleFriendsRevision;
        var login=peer.SharedDungeonLogin!;
        _=Publish();
        async Task Publish()
        {
            bool success=false;
            NativeRoleFriends.FriendList? list=null;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(7));
                if(await login.CheckCurrent(deadline.Token))
                {
                    success=name is null||await friends.Change(owner,name,opcode==NativeRoleFriends.Add,deadline.Token);
                    if(success)list=await friends.Read(owner,deadline.Token);
                }
            }
            catch(Exception error)when(error is IOException or InvalidDataException or FormatException or OperationCanceledException or EncoderFallbackException or JsonException)
            {diagnostic(new{kind="role-friends-read-failed",id=peer.Id,actor=owner.Actor,opcode,error=error.GetType().Name});}
            await gate.WaitAsync();
            try
            {
                if(!Current(peer)||peer.SelectionGeneration!=generation||peer.RoleFriendsRevision!=revision||peer.Actor!=owner.Actor)return;
                if(opcode!=0&&peer.Reply is {} reply)await reply(opcode,success?[1]:[0,21,0]);
                if(list is not null)
                {
                    friends.Watch(peer,list.Names,()=>_=Refresh());
                    await Send(peer,[(NativeRoleFriends.List,list.Wire)]);
                }
                diagnostic(new{kind="role-friends-result",id=peer.Id,actor=owner.Actor,opcode,success,list=list is not null});
            }
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {diagnostic(new{kind="role-friends-delivery-failed",id=peer.Id,actor=owner.Actor,opcode,error=error.GetType().Name});}
            finally
            {
                if(opcode!=0)friendRequests.Remove(peer.Id);
                gate.Release();
            }
        }

        async Task Refresh()
        {
            await gate.WaitAsync();
            try
            {
                if(Current(peer)&&peer.SelectionGeneration==generation&&!friendRequests.Contains(peer.Id))
                    QueueRoleFriendList(friends,peer,owner);
            }
            finally{gate.Release();}
        }
    }
}
