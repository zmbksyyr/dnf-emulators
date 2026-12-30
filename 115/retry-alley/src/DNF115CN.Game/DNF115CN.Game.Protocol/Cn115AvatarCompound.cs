#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AvatarCompound(SqliteInventoryStore store, SqliteAvatarCompoundStore progress,
    Cn115Inventory inventory, Cn115ShopInventory delivery, PvfAvatarCompoundCatalog catalog,
    Func<int,int>? draw = null)
{
    public sealed record Source(ushort Slot,uint Item);
    public sealed record Request(ushort CubeSlot,Source Left,Source Right,uint Mode,ushort Option,byte Special,byte Hint);

    // 56.2.17.0 sub_144349610: nine writes, 22 logical bytes. Only accept zero alignment.
    public static Request ParseRequest(ReadOnlySpan<byte> data)
    {
        if (data.Length is not (22 or 24 or 32) || data[22..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("C99 length/padding");
        var a=new Source(BinaryPrimitives.ReadUInt16LittleEndian(data[2..]),BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
        var b=new Source(BinaryPrimitives.ReadUInt16LittleEndian(data[8..]),BinaryPrimitives.ReadUInt32LittleEndian(data[10..]));
        uint mode=BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        ushort option=BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
        if(a.Slot>short.MaxValue || b.Slot>short.MaxValue || a.Slot==b.Slot || a.Item is 0 or >int.MaxValue || b.Item is 0 or >int.MaxValue
            || option>byte.MaxValue || data[20]!=(mode==1 ? 1 : 0)) throw new InvalidDataException("C99 selector");
        return new Request(BinaryPrimitives.ReadUInt16LittleEndian(data),a,b,mode,option,data[20],data[21]);
    }
    private int Draw(int cap)
    {
        int choice=draw==null ? RandomNumberGenerator.GetInt32(cap) : draw(cap);
        if(choice<0 || choice>=cap) throw new InvalidDataException("C99 draw out of range");
        return choice;
    }
    private uint Pick(PvfAvatarCompoundCatalog.Candidate[] choices)
    {
        int roll=Draw(choices.Sum(x=>x.Weight));
        foreach(var candidate in choices)
        {
            if (roll<candidate.Weight) return candidate.Item;
            roll-=candidate.Weight;
        }
        throw new InvalidDataException("No compound result");
    }
    public InventoryUseResult Execute(CharacterRecord role,string key,byte[] identity) => Execute(role,key,identity,null);

    // Revalidate the selected character at the last reversible point. A cancelled
    // command must not spend either source, advance pity, or leave a receipt.
    public InventoryUseResult Execute(CharacterRecord role,string key,byte[] identity,Action? ensureCurrent)
    {
        ensureCurrent?.Invoke();
        var request=ParseRequest(identity);
        long owner=role.AccountId, character=role.Id;
        var cached=store.FindUse(owner,character,key,identity);
        if(cached!=null) return cached;
        if (!role.TutorialCompleted) throw new InvalidDataException("Complete the introduction first");
        var job=inventory.JobToken(role) ?? throw new InvalidDataException("Missing compound profession");
        var before=store.List(owner,character);
        var links=store.AppearanceLinks(owner,character);
        (InventoryItemRecord Row,string Type,int Grade) Require(Source src)
        {
            var row=before.SingleOrDefault(x=>x.Address==new ItemAddress(1,checked((short)src.Slot)));
            if(row==null || row.Item!=src.Item || row.State.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2))!=src.Item
                || row.Sockets.Length!=0 || row.Auxiliary.Length!=0 || row.Fusion is { Length: >0 } || links.ContainsKey(row.Instance)
                || links.Values.Contains(row.Instance) || inventory.Shape(row.Item)!=TownEquipmentCn115.Shape.Avatar)
                throw new InvalidDataException("Expected an unlinked plain avatar in this character's bag");
            var range=delivery.Destination(row.Item);
            var source=inventory.Equipment(row.Item) ?? throw new InvalidDataException("Missing source PVF");
            var rule=inventory.Rule(row.Item) ?? throw new InvalidDataException("Invalid avatar");
            if(range.Space!=1 || src.Slot<range.First || src.Slot>range.Last
                || (!inventory.ItemsNeverExpire && BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(56)) is not (0 or uint.MaxValue))
                || !PvfEquipmentRules.MeetsBaseRequirements(rule,role.Level,job,rule.Type)
                || source.Sections.TryGetProperty("[impossible disjoint]",out _) || source.Sections.TryGetProperty("[impossible compound]",out _)
                || PvfUpgradeTicket.Values(source,"[impossible contents]").Any(v => v.ValueKind==JsonValueKind.String && v.GetString() is "disjoint" or "[disjoint]" or "compound" or "[compound]"))
                throw new InvalidDataException("Ineligible source for this job/part");
            return (row,rule.Type,PvfAvatarRecastCatalog.Number(source,"[grade]"));
        }
        var left=Require(request.Left); var right=Require(request.Right);
        if(left.Row.Instance==right.Row.Instance || left.Type!=right.Type || left.Grade!=right.Grade)
            throw new InvalidDataException("Require two separate avatars of the same part and grade");
        // [SERVER_POLICY] The two avatars are the entire single-player cost. Cube and mode are UI hints only;
        // they cannot select an output, increase the rate or bypass material checks. PVF rates are per 10,000.
        var pool=catalog.Resolve(job,left.Type,role.Level,left.Grade,(byte)request.Option,left.Row.Item,right.Row.Item);
        var counter=progress.Read(owner,character,left.Type);
        long accrued=(long)counter.Points+pool.Plus;
        bool rare=accrued>=pool.Goal || pool.Normal.Length==0 || Draw(10000)<pool.Rate;
        int next=rare?0:checked((int)accrued);
        uint output=Pick(rare?pool.Rare:pool.Normal);
        var retained=before.Where(x=>x.Instance!=left.Row.Instance && x.Instance!=right.Row.Instance).ToArray();
        var plan=delivery.Plan(retained,new[]{(output,1u)},new Dictionary<uint,byte>{{output,(byte)request.Option}})
            ?? throw new InvalidDataException("No avatar capacity");
        if(plan.NewItems.Length!=1 || plan.Updates.Length!=0 || plan.NewItems[0].Address.Space!=1 || plan.NewItems[0].Item!=output)
            throw new InvalidDataException("Unexpected compound delivery");
        return store.DisjointOnce(owner,character,key,identity,new[]{left.Row,right.Row},plan.NewItems,plan.Updates,
            checked((uint)store.Gold(owner,character)),new byte[]{1},requireUnreferencedSources:true,
            responseForRewards: granted=>Success(request,granted.Single()),
            commitDomain:(conn,tx)=>SqliteAvatarCompoundStore.Advance(conn,tx,owner,character,left.Type,counter,next),
            beforeCommit:ensureCurrent)
            ?? throw new InvalidDataException("Inventory or progress changed during compound");
    }
    // 1/99 reads count, then u8/u16/u32 entries and exactly two u16/u32/u32/u16 results.
    // [SERVER_POLICY] Two unit debits; one grant, unused second result zeroed. Refresh authoritative bags too.
    private static byte[] Success(Request request,InventoryItemRecord grant)
    {
        byte[] body=new byte[40]; body[0]=1; body[1]=2;
        int pos=2;
        foreach(var entry in new[]{request.Left,request.Right})
        {
            body[pos]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos+1),entry.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos+3),1);
            pos+=7;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos),checked((ushort)grant.Address.Slot));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos+2),grant.Item);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(pos+6),checked((uint)grant.Instance));
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(pos+10),request.Option);
        return body;
    }
}

public sealed class Cn115AvatarCompoundHandler(ICharacterStore characters,Cn115Inventory inventory,Cn115AvatarCompound service,IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode=99;
    public ushort OpCode => RequestOpCode;
    public byte Category => 1;
    private readonly string instance=Guid.NewGuid().ToString("N");
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        long revision=connection.Session.SelectionRevision;
        if(connection.Session.State!=SessionState.CharacterSelected || frame.Length<13 || connection.Cn115KeyMaterial is not {Length:334} keys
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long id
            || characters.Find(account,id) is not { } role) return;
        var selection=Cn115TitleSync.CaptureSelection(connection);
        bool Selected()=>!ct.IsCancellationRequested && connection.Session.State==SessionState.CharacterSelected
            && connection.Session.SelectionRevision==revision && ReferenceEquals(keys,connection.Cn115KeyMaterial)
            && Cn115TitleSync.IsCurrentSelection(connection,account,id,selection);
        bool InTown()=>connection.QuestTownId.HasValue && !connection.QuestDungeonMenu && connection.QuestAdventure==null
            && (!connection.SceneEntrySent || connection.TutorialReturnSent);
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if(!Selected() || !InTown())throw new OperationCanceledException("Compound selection or scene changed");
        }
        if(!Selected())return;
        bool startedInTown=InTown();
        bool CanWrite()=>Selected() && (!startedInTown || InTown());
        byte[] reply;
        try
        {
            if(!startedInTown)
                throw new InvalidDataException("Compound requires town");
            if(frame.Length is not (37 or 45)) throw new InvalidDataException("Unexpected compound packet size");
            var body=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],encrypt:false);
            ushort seq=BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key=$"avatar-compound:{instance}:{connection.ConnectionId}:{seq}";
            var result=service.Execute(role,key,body,Check);
            reply=result.Response;
            log.Write(ProtocolLogLevel.Info,"AVATAR-COMPOUND",$"[SERVER_POLICY] character={role.Id} replay={result.Replayed}",connection.ConnectionId);
        }
        catch(OperationCanceledException) when(!Selected() || !InTown()) { return; }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"AVATAR-COMPOUND","Not applied: "+ex.Message,connection.ConnectionId);
            reply=new byte[8]; BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1),127);
        }
        if(!CanWrite())return;
        var output=GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,reply,encrypt:true));
        const string description="CN115 avatar compound result";
        if(connection.Sink is IGuardedPacketSink guarded)
        {
            if(!await guarded.SendGuardedAsync(output,description,CanWrite,ct).ConfigureAwait(false))return;
        }
        else
        {
            if(!CanWrite())return;
            await connection.Sink.SendAsync(output,description,ct).ConfigureAwait(false);
        }
        if(CanWrite())await inventory.SendBagsAsync(connection,role,ct,CanWrite).ConfigureAwait(false);
    }
}