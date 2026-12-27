using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed record Contact(int Id,string Name)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string Group {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string Note {get;init;}
}
public sealed record ContactBook
{
    public Contact[] Friends { get; init; }=[];
    public Contact[] Blocked { get; init; }=[];
    public bool Blocks(int id)=>Blocked.Any(x=>x.Id==id);
    public ContactBook Edit(int op, CharRow owner, CharRow target)
    {
        if(target==null||owner.AccountId==target.AccountId||target.Id<=0)return null;
        var entry=new Contact(target.Id,target.Name);
        return op switch
        {
            60 when Friends.Length<100&&!Blocks(target.Id)&&!Friends.Any(x=>x.Id==target.Id)
                =>this with {Friends=[..Friends,entry]},
            61 when Friends.Any(x=>x.Id==target.Id)
                =>this with {Friends=Friends.Where(x=>x.Id!=target.Id).ToArray()},
            118 when Blocked.Length<50&&!Blocks(target.Id)
                =>this with {Blocked=[..Blocked,entry],Friends=Friends.Where(x=>x.Id!=target.Id).ToArray()},
            119 when Blocks(target.Id)=>this with {Blocked=Blocked.Where(x=>x.Id!=target.Id).ToArray()},
            _=>null
        };
    }
    static Encoding Names=>Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    public static string ReadName(byte[] body)
    {
        if(body.Length<5||body.Length>36||BinaryPrimitives.ReadUInt32LittleEndian(body)!=body.Length-4)return null;
        try
        {
            string name=Names.GetString(body,4,body.Length-4);
            return name.Any(char.IsControl)||name.Trim()!=name?null:name;
        }
        catch(DecoderFallbackException){return null;}
    }
    // 100 client C136 好友申请: [U32 nameLen][GBK name][optional trailing byte].
    public static string ReadFriendAddName(byte[] body)
    {
        if(body.Length<5||body.Length>40)return null;
        uint len=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(len<1||len>32||body.Length!=4+len&&body.Length!=5+len)return null;
        try
        {
            string name=Names.GetString(body,4,(int)len);
            return name.Any(char.IsControl)||name.Trim()!=name?null:name;
        }
        catch(DecoderFallbackException){return null;}
    }
    // 100 client C290 添加角色好友: [U16 在线UID提示][U8 服务器][U32 nameLen][GBK name]。
    public static string ReadCharacterFriendAddName(byte[] body)
    {
        if(body.Length<8||body.Length>39)return null;
        uint len=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3));
        if(len<1||len>32||body.Length!=7+len)return null;
        try
        {
            string name=Names.GetString(body,7,(int)len);
            return name.Any(char.IsControl)||name.Trim()!=name?null:name;
        }
        catch(DecoderFallbackException){return null;}
    }
    public static byte[] NamesPacket(Contact[] contacts,bool ack)
    {
        var bytes=new List<byte>();
        if(ack)bytes.Add(1);
        Wire.PutU16(bytes,(ushort)contacts.Length);
        foreach(var e in contacts)
        {
            var name=Names.GetBytes(e.Name);
            Wire.PutU32(bytes,(uint)name.Length);
            bytes.AddRange(name);
        }
        return bytes.ToArray();
    }
}

public sealed partial class CharStore
{
    public ContactBook Contacts(CharRow row)
    {
        using var doc=JsonDocument.Parse(row.StateJson);
        if(!doc.RootElement.TryGetProperty("menu_contacts",out var data))return new();
        return data.Deserialize<ContactBook>()??new();
    }
    public CharRow EditContact(CharRow row,int op,CharRow target)
    {
        if(Contacts(row).Edit(op,row,target)==null)return null;
        return MutateState(row.AccountId,row.Id,state=>{
            var node=System.Text.Json.Nodes.JsonNode.Parse(state)!.AsObject();
            var next=Contacts(row with {StateJson=state}).Edit(op,row,target);
            if(next==null)return state;
            node["menu_contacts"]=JsonSerializer.SerializeToNode(next);
            return node.ToJsonString();
        });
    }
}

public sealed partial class GameServer
{
    bool BlockedPair(GameSession a,GameSession b)=>a.Selected==null||b.Selected==null||
        _store.Contacts(a.Selected).Blocks(b.Selected.Id)||_store.Contacts(b.Selected).Blocks(a.Selected.Id);

    async Task HandleContactAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s))return;
        var row=s.Selected;
        var name=op switch
        {
            290=>ContactBook.ReadCharacterFriendAddName(body),
            136=>ContactBook.ReadFriendAddName(body),
            _=>ContactBook.ReadName(body)
        };
        CharRow target=null;
        if(name==null && op is 118 or 119 && body.Length>=9)
        {
            int offset=0;
            if(NativeSocialText.Read(body,ref offset,30,out string contact) && offset<body.Length)
            {
                offset++;
                if(NativeSocialText.Read(body,ref offset,16,out string group) && offset==body.Length &&
                    !string.IsNullOrWhiteSpace(group))
                {
                    var matches=_store.ListAllCharacters().Where(p=>(contact.Length==0 || p.Name==contact) &&
                        (op==118 || _store.Contacts(row).Blocks(p.Id)) &&
                        _store.GetAdventureGroup(p.AccountId)==group).Take(2).ToArray();
                    if(matches.Length==1)name=matches[0].Name;
                }
            }
        }
        if(name!=null)
        {
            if(op is 61 or 119)
            {
                var book=_store.Contacts(row);
                var existing=(op==61?book.Friends:book.Blocked).FirstOrDefault(x=>x.Name==name);
                if(existing!=null)target=new CharRow(existing.Id,"",0,name,0,0,"{}");
            }
            else target=_store.ListAllCharacters().FirstOrDefault(x=>x.Name==name);
        }
        else if(body.Length==2&&_online.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(body),out var peer)
            &&CurrentPlayer(peer)&&SharesTown(s,peer))target=peer.Selected;
        if(target!=null&&(op is 60 or 136 or 290)&&_store.Contacts(target).Blocks(row.Id))target=null;
        var editOp=op is 136 or 290?60:op;
        if(target!=null&&op is 136 or 290&&_store.Contacts(row).Friends.Any(x=>x.Id==target.Id))
        {
            _log.Write($"contacts char={row.Id} op={op} length={body.Length} updated=already");
            await SendAsync(stream,s,1,op,Packets.Ack(),"contact-edit");
            var existingRows=new List<FriendListRow>();
            var existingTargets=new List<CharRow>();
            CollectFriendList(row,true,existingRows,existingTargets);
            await SendAsync(stream,s,0,FriendPackets.FriendListNoticeOpcode,FriendPackets.FriendList(true,existingRows),"friend-list273");
            return;
        }
        var saved=target!=null&&CurrentPlayer(s)&&s.Selected.Id==row.Id?_store.EditContact(row,editOp,target):null;
        if(saved!=null)ApplyTicketRow(s,saved);
        _log.Write($"contacts char={row.Id} op={op} length={body.Length} updated={saved!=null}");
        await SendAsync(stream,s,1,op,saved!=null?Packets.Ack():Packets.Fail(20),"contact-edit");
        if(saved!=null&&op is 118 or 119)
            await SendAsync(stream,s,1,120,ContactBook.NamesPacket(_store.Contacts(saved).Blocked,true),"contact-blacklist");
        if(saved!=null&&op is 136 or 290)
        {
            var online=IsFriendCharacterOnline(target.Id);
            var addedRow=new FriendListRow(1,online?(ushort)target.Id:(ushort)0,target.Name,
                (byte)Math.Clamp(target.Level,0,255),(uint)Math.Max(0,target.Job),
                CharStore.GetGrowType(target),(byte)(online?1:0));
            await SendAsync(stream,s,0,FriendPackets.FriendListNoticeOpcode,FriendPackets.FriendList(false,[addedRow]),"friend-list273-add");
        }
    }

    // The same visibility and leader checks used by the invitation flow apply to browsing.
    public static bool CanListParty(GameSession viewer,GameSession leader,int count,int capacity)
        =>SharesTown(viewer,leader)&&viewer.Account!=leader.Account&&viewer.PartyId==0&&
        leader.PartyId is >0 and <65535 && leader.PartyId!=leader.SpecialRunPartyId&&
        count>0&&count<capacity&&capacity<=4;

    async Task ListTownPartiesAsync(Stream stream,GameSession viewer)
    {
        if(!CurrentPlayer(viewer)||viewer.Phase!="Town")return;
        var packets=new List<byte[]>();
        await _partyGate.WaitAsync();
        try
        {
            var visible=new HashSet<uint>();
            if(viewer.PartyId==0&&!BladeSongRestricted(viewer))
            foreach(var peer in _online.Values)
            {
                if(!CurrentPlayer(peer)||peer.PartyId==0||!SharesTown(viewer,peer)||SpecialPartyKind(peer)!=0)continue;
                var members=_parties.Members(peer.PartyId);
                if(!CanListParty(viewer,peer,members.Count,_parties.Capacity(peer.PartyId))||
                    members[0].Item2!=peer.Selected.Id||BlockedPair(viewer,peer)||BladeSongRestricted(peer))continue;
                if(!members.All(m=>_online.TryGetValue((int)m.Item2,out var other)&&CurrentPlayer(other)&&
                    other.PartyId==peer.PartyId&&SharesTown(viewer,other)&&!BlockedPair(viewer,other)))continue;
                if(visible.Add(peer.PartyId))packets.Add(NativePartyInfo(peer,listing:true));
            }
            foreach(var old in viewer.ListedTownParties.Except(visible))
                if(old!=viewer.PartyId)packets.Insert(0,NativePartyRemoval(viewer,old));
            viewer.ListedTownParties=visible;
        }
        finally{_partyGate.Release();}
        foreach(var packet in packets)await SendAsync(stream,viewer,0,9,packet,"town-recruitment9");
    }
}
