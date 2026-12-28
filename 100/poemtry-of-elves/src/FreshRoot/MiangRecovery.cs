using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    internal const string CompassClaimKey="miang_open_return";
    internal sealed record CompassClaim(Guid Token,int Owner,string Account,int Original,byte[] Stats);
    internal static MiangCatalog.CompassDef ReturnType(MiangCatalog.CompassDef ticket)
    {
        if(ticket==null || ticket.Damaged || (ticket.Special && !ticket.Party))return null;
        var target=MiangCatalog.Current.FindCompass(ticket.DamagedItemId);
        if(target==null || target.Party || target.Floor!=ticket.Floor ||
           target.Special!=ticket.Special || target.Damaged==ticket.Special || target.ItemId==ticket.ItemId)return null;
        return target;
    }
    internal static CompassClaim PendingCompass(CharRow row)
    {
        if(!row.StateJson.Contains(CompassClaimKey,StringComparison.Ordinal))return null;
        var value=JsonNode.Parse(row.StateJson)?[CompassClaimKey]?.Deserialize<CompassClaim>();
        return value?.Owner==row.Id && value.Account==row.AccountId && value.Token!=Guid.Empty &&
            value.Stats?.Length==12 ? value:null;
    }
    internal CharRow WriteCompassClaim(CharRow row,Guid key,bool finish,int counter=-1)
    {
        var claim=PendingCompass(row);
        if(claim==null || claim.Token!=key)return null;
        var root=JsonNode.Parse(row.StateJson).AsObject();
        if(finish)root.Remove(CompassClaimKey);
        else
        {
            if(counter is not (8 or 9) || claim.Stats[counter]==0)return row;
            claim.Stats[counter]--;
            root[CompassClaimKey]=JsonSerializer.SerializeToNode(claim);
        }
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,byte> _liveCompassClaims=new();
    // Called only after validating the room actor and rejecting repeated deaths.
    // Persist the last boss-room kill before publishing loot or settlement.
    private bool RecordCompassKill(GameSession s,ushort actor)
    {
        var run=s.MiangRun;
        if(s.Selected==null || s.Selected.Id!=run.Navigator || run.ReturnKey==Guid.Empty ||
            CharStore.ReturnType(run.Compass)==null || run.Cleared || run.Participants?.Finished==true)return true;
        var row=s.Selected.Id==run.OwnerCharId ? s.Selected : _store.FindCharacter(run.OwnerCharId);
        if(row==null || row.AccountId!=run.OwnerAccount)return false;
        s.KilledByMap.TryGetValue(s.MapId,out var dead);
        bool finish=run.IsBoss(s.Room) && RoomMonstersFor(s).All(m=>m.Item1==actor || dead?.Contains(m.Item1)==true);
        string role=run.MonsterRoles.GetValueOrDefault((uint)s.Room)?.GetValueOrDefault(actor);
        if(!finish && role is not ("common" or "follower"))return true;
        var saved=_store.WriteCompassClaim(row,run.ReturnKey,finish,role=="common"?8:9);
        if(saved==null)return false;
        var owner=s.Selected.Id==row.Id?s:_online.GetValueOrDefault(row.Id);
        if(owner?.Selected==row && owner.Account==row.AccountId)ApplyTicketRow(owner,saved);
        if(finish)
        {
            run.Cleared=true;
            if(run.Participants!=null)run.Participants.Finished=true;
            _liveCompassClaims.TryRemove(run.ReturnKey,out _);
        }
        return true;
    }

    // The ticket debit and return claim share a character transaction. A durable
    // mailbox receipt bridges the two stores if the process stops between writes.
    private async Task RecoverCompassAsync(GameSession s,Guid requested,MiangRunState previous=null)
    {
        if(s.Selected is not {} row || row.AccountId!=s.Account || s.MiangRun!=null ||
            !row.StateJson.Contains(CharStore.CompassClaimKey,StringComparison.Ordinal))return;
        try
        {
            var claim=CharStore.PendingCompass(row);
            if(claim==null || _liveCompassClaims.ContainsKey(claim.Token) || (requested!=Guid.Empty && requested!=claim.Token) ||
                CharStore.ReturnType(MiangCatalog.Current.FindCompass(claim.Original)) is not {} target)return;
            var st=await EnsureAuctionStateAsync();
            await _auctionLock.WaitAsync();
            try
            {
                if(s.Selected!=row || s.MiangRun!=null || _store.FindCharacter(row.Id)!=row ||
                    (_online.TryGetValue(row.Id,out var active) && active!=s))return;
                string receipt=claim.Token.ToString("N");
                if(!st.Mails.Any(m=>m.MiangReceipt==receipt && m.ToCharId==row.Id && m.ToAccount==row.AccountId))
                {
                    var raw=MiangCatalog.Current.CreateCompassRaw(target.ItemId);
                    claim.Stats.CopyTo(raw,128);
                    var title=target.Special?"组队试炼转单人司南":"损坏的司南补偿";
                    var mail=new AuctionMail { Id=st.NextId++,ToCharId=row.Id,ToAccount=row.AccountId,
                        Sender="未央幻境", Title=title,Body=$"未央幻境 {target.Floor} 阶未通关，请查收对应司南。",
                        CreatedAt=AuctionNow(),ExpiresAt=AuctionNow()+AuctionMailExpireDays*86400L,
                        MiangReceipt=receipt,Items=[new AuctionMailItem{ItemId=target.ItemId,Count=1,RawItem=raw}] };
                    st.Mails.Add(mail);
                    try{SaveMailboxState(st,strict:true);}
                    catch{st.Mails.Remove(mail);throw;}
                }
                if(previous!=null)previous.DamagedMailSent=true;
                if(_store.WriteCompassClaim(row,claim.Token,true) is {} updated)ApplyTicketRow(s,updated);
            }
            finally{_auctionLock.Release();}
        }
        catch(Exception e){_log.Write($"miang return retained char={row.Id} error={e.GetType().Name}");}
    }
}
