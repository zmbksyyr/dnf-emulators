#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed partial class Cn115PartyCreateHandler
{
    public Cn115NativeFriends? NativeFriends { get; set; }

    public async Task InspectTownActorAsync(GameConnectionState viewer,ushort actor,byte view,CancellationToken ct)
    {
        log.Write(ProtocolLogLevel.Info,"NATIVE-INFO",$"C8 target={actor} view={view}",viewer.ConnectionId);
        if (TownPresence!=null) await TownPresence.SendInspectionAsync(viewer,actor,view,ct);
        if (viewer.Session.AccountId is long account && viewer.Session.SelectedCharacterId is long selfId
            && actor != selfId && NativeFriends?.Inventory is { } inv
            && characters.Find(account, actor) is { } companion
            && (TownPresence == null || TownPresence.VisibleAccount(viewer, actor) == null))
        {
            try
            {
                await viewer.Sink.SendAsync(inv.BuildAppearance(viewer, companion), "CN115 companion inspect N2 appearance", ct);
                await viewer.Sink.SendAsync(inv.BuildStats(viewer, companion), "CN115 companion inspect N2 stats", ct);
                if (view == 3 && viewer.Cn115KeyMaterial is { Length: 334 })
                {
                    await viewer.Sink.SendAsync(
                        inv.BuildInspectMode3(viewer, companion),
                        "CN115 companion inspect N2 mode=3",
                        ct);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
            {
                log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"C8 companion inspect skipped actor={actor}: {ex.Message}", viewer.ConnectionId);
            }
        }
    }
}

public sealed class Cn115NativeFriends(Cn115PartyCreateHandler social,ICharacterStore characters,SqliteConnectionFactory database,IProtocolLog log)
{
    private static readonly Encoding Cp936 = InitializeCp936();
    private static readonly byte[] CompanionInviteMemo = Cp936.GetBytes("假人陪玩·点邀请入队");
    private static readonly byte[] CompanionFullMemo = Cp936.GetBytes("队满3/3·点移出退队");
    private static readonly byte[] CompanionInPartyMemo = Cp936.GetBytes("★在队中·点请离退队");
    private static readonly byte[] CompanionInSpecialMemo = Cp936.GetBytes("★已随行·再点移除");

    private static Encoding InitializeCp936()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    }

    public Cn115AiCompanionService? AiCompanions { get; set; }
    public Cn115Inventory? Inventory { get; set; }

    public sealed class Request(ushort op,Cn115NativeFriends service) : IGameMessageHandler
    {
        public byte Category=>1;
        public ushort OpCode=>op;
        public Task HandleAsync(GameConnectionState c,ReadOnlyMemory<byte> frame,CancellationToken ct) =>
            service.HandleAsync(c,op,frame,ct);
    }

    private const ushort CompanionOnlineChannel = 1;

    private sealed record Row(CharacterRecord Player,bool Accepted,bool Outgoing,ushort OnlineChannel=0,byte[]? Memo=null,bool SameAccountCompanion=false,uint Fame=0);
    private List<Row> List(long actor,long account)
    {
        using var db=database.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT c.account_id,c.character_id,r.accepted,r.sender FROM cn110_character_pal_r31 r
            JOIN character c ON c.character_id=CASE WHEN r.lo=$id THEN r.hi ELSE r.lo END
            JOIN account a ON a.account_id=c.account_id
            WHERE (r.lo=$id OR r.hi=$id) AND a.disabled=0 AND c.account_id<>$a
            AND NOT EXISTS (SELECT 1 FROM cn110_pal_peer p WHERE p.state='blocked' AND
                ((p.owner=$a AND p.peer=c.account_id) OR (p.owner=c.account_id AND p.peer=$a)))
            ORDER BY c.character_id LIMIT 200
            """;
        cmd.Parameters.AddWithValue("$id",actor);
        cmd.Parameters.AddWithValue("$a",account);
        List<Row> result=new();
        using var r=cmd.ExecuteReader();
        while(r.Read())
            if (characters.Find(r.GetInt64(0),r.GetInt64(1)) is {} p && p.NameBytes.Length is >0 and <=16 && p.Id is >0 and <65535)
                result.Add(new(p,r.GetInt32(2)!=0,r.GetInt64(3)==actor));
        return result;
    }

    // Resolve an explicit CN name against accepted, enabled and mutually unblocked friends only.
    internal CharacterRecord? WhisperTarget(CharacterRecord sender, byte[] name)
    {
        if (name.Length is 0 or > 16 || name.AsSpan().IndexOf((byte)0) >= 0) return null;
        var matches = List(sender.Id, sender.AccountId)
            .Where(x => x.Accepted && x.Player.NameBytes.AsSpan().SequenceEqual(name)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Player : null;
    }

    private static byte[] Encode(Row[] rows,bool roster,byte server)
    {
        // N1364 (144fe5c50) / N1365 (144fe67a0). Strings carry CP936 byte counts.
        using var buf=new MemoryStream();
        using var w=new BinaryWriter(buf);
        void Name(byte[] b){w.Write(b.Length);w.Write(b);}
        w.Write((byte)rows.Length);
        foreach(var r in rows)
        {
            var p=r.Player;
            if (roster)
            {
                // Field 0 (u16 -> [rsi+0x00]) is passed as serverGroup to FindTownActorByUid (0x1440a7220)
                // on right-click in CommunityWindowVer3 (0x1442d0550). Passing 0 for same-account companions
                // hits the native wildcard (`test esi, esi; je match`) so right-click always resolves CUser*
                // from our pre-sent N2 appearance and sends C10(actorKey, mode=0x0f) for "邀请组队".
                w.Write(r.SameAccountCompanion ? (ushort)0 : (ushort)p.Id);w.Write(server);Name(p.NameBytes);
                w.Write(p.Level);w.Write(p.Job);w.Write(p.Growth);
                w.Write(r.OnlineChannel);Name(p.NameBytes);Name(r.Memo ?? []);
                w.Write(0);w.Write((byte)0);w.Write(server);w.Write((byte)0);
                w.Write(0);w.Write(r.Fame);w.Write((byte)0);w.Write(0);
            }
            else
            {
                w.Write((byte)(r.Outgoing?1:0));Name(p.NameBytes);Name([]);
                w.Write(0);w.Write(server);Name(p.NameBytes);w.Write((ushort)p.Level);
                w.Write(p.Job);w.Write(p.Growth);w.Write(0);w.Write((byte)0);
            }
        }
        return buf.ToArray();
    }

    public async Task SyncAsync(GameConnectionState c,CancellationToken ct,bool force=false,bool sendRepresentName=false)
    {
        var owner=c.Session.ReadIdentity();
        if(owner.Account is not long a || owner.Character is not long id || !c.Session.Owns(owner)) return;
        if (sendRepresentName && characters.Find(a, id) is { } selfChar && selfChar.NameBytes.Length is > 0 and <= 16)
        {
            await Cn115RaidRecruitment.Send(c, 0, 1363, Cn115QuestAdventure.BuildSettlementName1363(selfChar), ct);
            if (!c.Session.Owns(owner)) return;
        }
        var rows=List(id,a);

        // Include same-account characters (Lv.1-115) as online entries in N1364 (L key Social -> Friends)
        // so players can right-click any alt directly in-game and click "邀请组队" (like 110us).
        List<CharacterRecord>? sameAccountCompanions = null;
        if (AiCompanions != null)
        {
            var activeParty = social.Directory.Find(c);
            HashSet<long> activeIds = Cn115PartyDirectory.GetCompanionCharacterIds(activeParty).ToHashSet();
            foreach (CharacterRecord activeComp in AiCompanions.GetActiveCompanions(a, id))
            {
                activeIds.Add(activeComp.Id);
            }

            // Keep same-account AI companion OnlineChannel fixed (CompanionOnlineChannel = 1) rather than following c.Cn115ChannelNo.
            // DNF.exe N1364 (0x144fe5c50 -> AccountFriendManager::addAccountFriendList 0x14020c6c0) persists friends across channel
            // switches and prints "<name> name在X频道上线。" whenever a 1-entry N1364 changes channel_no. Right-click "邀请组队"
            // in CommunityWindowVer3 (0x1442d0550) resolves the pre-sent N2 CUser* by (serverGroup=0, charName) regardless of channel_no.
            ushort onlineChannel = CompanionOnlineChannel;
            sameAccountCompanions = characters.List(a)
                .Where(p => p.Id != id && p.Id is > 0 and < 65535 && p.NameBytes.Length is > 0 and <= 16)
                .OrderBy(p => p.Slot)
                .ToList();
            bool squadFull = activeIds.Count >= EliteCompanionWireCn115.MaxCompanions;
            bool inTownOrdinaryParty = activeParty != null && activeParty.Options.Mode == 0;
            foreach (CharacterRecord comp in sameAccountCompanions)
            {
                if (rows.Count >= 200) break;
                byte[] memo = activeIds.Contains(comp.Id)
                    ? (inTownOrdinaryParty ? CompanionInPartyMemo : CompanionInSpecialMemo)
                    : (squadFull ? CompanionFullMemo : CompanionInviteMemo);
                uint fame = Inventory?.Fame(comp) ?? 0u;
                rows.Add(new Row(comp, Accepted: true, Outgoing: false, OnlineChannel: onlineChannel, Memo: memo, SameAccountCompanion: true, Fame: fame));
            }
        }

        if(rows.Count==0 && !force) return;

        // Pre-register same-account companions via N2 appearance ONCE per session so CommunityWindowVer3
        // (0x1442d055d -> FindTownActorByUid 0x1440a7220) resolves them and opens the native menu with "邀请组队".
        if (sameAccountCompanions is { Count: > 0 } && Inventory != null && c.Cn115KeyMaterial is { Length: 334 })
        {
            foreach (CharacterRecord comp in sameAccountCompanions)
            {
                if (!c.Session.Owns(owner)) return;
                if (c.ProjectedSocialCompanionIds.Contains(comp.Id)) continue;
                try
                {
                    await c.Sink.SendAsync(Inventory.BuildAppearance(c, comp), "CN115 social companion N2", ct);
                    if (Inventory.CanBuildStats)
                    {
                        await c.Sink.SendAsync(Inventory.BuildStats(c, comp), "CN115 social companion stats N2", ct);
                    }
                    c.ProjectedSocialCompanionIds.Add(comp.Id);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
                {
                    log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"Skipped N2 social projection char={comp.Id}: {ex.Message}", c.ConnectionId);
                }
            }
        }

        foreach(bool roster in new[]{false,true})
        {
            var subset=rows.Where(x=>x.Accepted==roster).ToArray();
            if(!c.Session.Owns(owner)) return;
            ushort op=(ushort)(roster?1364:1365);
            await Cn115RaidRecruitment.Send(c,0,op,Encode(subset,roster,c.Cn115ServerNo),ct);
            log.Write(ProtocolLogLevel.Info,"NATIVE-FRIEND",$"N{op} actor={id} count={subset.Length}",c.ConnectionId);
        }
    }

    private async Task HandleAsync(GameConnectionState c,ushort op,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        var owner=c.Session.ReadIdentity();
        if (op == 1677)
        {
            if (owner.Character is not long refreshId || !owner.Account.HasValue || frame.Length != 13 ||
                !c.Session.Owns(owner) || !Cn110CharacterBulk.InTown(c))
            {
                return;
            }
            log.Write(ProtocolLogLevel.Debug, "NATIVE-FRIEND", $"C1677 refresh actor={refreshId}", c.ConnectionId);
            await SyncAsync(c, ct, force: true, sendRepresentName: true);
            return;
        }
        if (owner.Character is not long id || owner.Account is not long account || frame.Length<=13 || frame.Length>1037 ||
            c.Cn115KeyMaterial is not {Length:334} keys || social.TownPresence is not {} town ||
            social.Friends is not {} friends || !Cn110CharacterBulk.InTown(c)) return;
        byte[] body;
        try { body=Cn115PacketCipher.Transform(keys,op,frame.Span[13..],false); }
        catch(ArgumentException){return;}
        int offset=op==1434?1:0;
        byte[]? Field()
        {
            if (body.Length-offset<4) return null;
            int n=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset));
            offset+=4;
            if(n<0 || n>64 || n>body.Length-offset) return null;
            var value=body.AsSpan(offset,n).ToArray();offset+=n;return value;
        }
        var first=Field();
        if(first==null)return;
        CharacterRecord[] candidates;
        if(op==1431)
        {
            var second=Field();
            if(second==null || body.Length-offset<18)return;
            candidates=town.GetInteractablePeers(c).Select(x=>x.Session.ReadIdentity())
                .Where(x=>x.Account.HasValue && x.Character is >0 and <65535)
                .Select(x=>characters.Find(x.Account!.Value,x.Character!.Value)).OfType<CharacterRecord>()
                .Where(p=>p.NameBytes.SequenceEqual(first)||p.NameBytes.SequenceEqual(second)).ToArray();
        }
        else
            candidates=List(id,account).Where(r=>!r.Accepted && (op!=1432 || !r.Outgoing) &&
                r.Player.NameBytes.SequenceEqual(first)).Select(r=>r.Player).ToArray();
        log.Write(ProtocolLogLevel.Info,"NATIVE-FRIEND",$"C{op} actor={id} matches={candidates.Length}",c.ConnectionId);
        if(!c.Session.Owns(owner))return;
        if(candidates.Length!=1)
        {
            await Cn115RaidRecruitment.Send(c,1,op,[0,1],ct);
            return;
        }
        var target=candidates[0];
        if(op==1431 && town.VisibleAccount(c,(ushort)target.Id)!=target.AccountId)return;
        string verb=op switch{1431=>"invite",1432=>"accept",_=>"remove"};
        await friends.Execute(c,new Cn110FriendCommand(verb,target.Id),BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]),ct);
        if(!c.Session.Owns(owner))return;
        var after=List(id,account).SingleOrDefault(r=>r.Player.Id==target.Id);
        bool ok=op switch{1431=>after is {Accepted:false,Outgoing:true},1432=>after is {Accepted:true},_=>after==null};
        await Cn115RaidRecruitment.Send(c,1,op,ok?[1]:[0,1],ct);
        if(!ok)return;
        await SyncAsync(c,ct,true);
        if(town.FriendEndpoint(c.Cn115ServerNo,target.AccountId) is {} peer &&
            peer.Owner.Character==target.Id && peer.Connection.Session.Owns(peer.Owner))
            await SyncAsync(peer.Connection,ct,true);
    }
}
