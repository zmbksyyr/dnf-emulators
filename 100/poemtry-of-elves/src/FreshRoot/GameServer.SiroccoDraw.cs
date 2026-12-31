using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed class SiroccoDraw
{
    internal readonly record struct DeliveryStep(DateTimeOffset Due,ushort Op,byte[] Body,string Label,int Action=0);
    internal readonly string Key;

    internal readonly byte[] Result;
    internal readonly byte Stage;
    internal readonly bool Deferred;
    internal bool FiendWarTeam;
    internal readonly bool SplitChannels;
    internal readonly bool OzmaNextPhase;
    internal bool TeamPresentation,TeamSirocco,PreyTeam;
    internal readonly Dictionary<int,GameSession> Members=new();
    internal readonly Dictionary<int,CharRow> Rows=new();
    internal readonly Dictionary<int,(uint Item,uint Count)[]> Items=new();
    internal readonly Dictionary<int,(uint Item,uint Count)[]> PartyItems=new();
    internal readonly Dictionary<int,(uint Item,uint Count)[]> SquadItems=new();
    internal readonly Dictionary<int,Queue<DeliveryStep>> Pending=new();
    internal readonly HashSet<int> Started=new();
    internal readonly HashSet<int> Granted=new();
    internal readonly HashSet<int> Completed=new();
    internal readonly HashSet<int> Refreshed=new();
    internal bool Done;
    internal SiroccoDraw(string key,DateTimeOffset now,byte[] result,byte stage,bool deferred,bool splitChannels,bool ozmaNextPhase=false){
        Key=key; Result=result; Stage=stage; Deferred=deferred; SplitChannels=splitChannels; OzmaNextPhase=ozmaNextPhase;
    }
    internal void Add(GameSession p){
        Members[p.Selected.Id]=p; Rows[p.Selected.Id]=p.Selected;
        TeamPresentation |= Deferred && p.Ozma is {Link.Team:true} && p.SpecialRunKind==8;
        if(Deferred && p.Sirocco is {Link.Team:true} && p.SpecialRunKind==10)
            TeamPresentation=TeamSirocco=true;
        if(Deferred && p.SpecialRunKind==9 && p.Prey is {Link.Team:true,GuideMode:false})
            TeamPresentation=PreyTeam=true;
        FiendWarTeam |= Deferred && p.SpecialRunKind==12 && p.CosmoFiend is {Link.Team:true};
        p.RaidDraw=this;
    }
    internal bool Has(GameSession p)=>p.Selected!=null && p.RaidDraw==this &&
        Members.GetValueOrDefault(p.Selected.Id)==p && p.Selected.AccountId==p.Account;
    internal IEnumerable<GameSession> Live=>Members.Values.Where(p=>Has(p) && p.Stream!=null);
    internal bool HasAnyItems=>Items.Values.Any(x=>x.Length>0);
    internal bool HasChannel(int channel){
        var source=channel==0?PartyItems:channel==1?SquadItems:Items;
        return Members.Keys.Any(id=>source.TryGetValue(id,out var items) && items.Length>0);
    }

    // RAID_REWARD_LIST. Split modes use channel 0=party_card(kind 0) and
    // 1=squad_item(kind 3). Team Ozma and Sirocco use party kind 1 and zero row flags.
    internal byte[] Cards(byte type,int channel){
        var source=channel==0?PartyItems:channel==1?SquadItems:Items;
        var order=Members.Keys.OrderBy(x=>x).ToArray();
        bool includeEmpty=channel==2 && !SplitChannels;
        var rows=order.Where(id=>source.TryGetValue(id,out var items) && (includeEmpty || items.Length>0)).ToArray();
        var w=new List<byte>{type,checked((byte)rows.Length)};
        foreach(var id in rows){
            var row=Rows[id];
            var items=source.TryGetValue(id,out var found)?found:[];
            Wire.PutU16(w,(ushort)id);
            w.Add((TeamPresentation || FiendWarTeam)?(byte)0:checked((byte)Array.IndexOf(order,id)));
            AntonPackets.PutStr(w,row.Name,30);
            w.Add((TeamPresentation || FiendWarTeam)?(byte)0:(byte)row.Job);
            w.Add(checked((byte)items.Length));
            foreach(var (item,count) in items){
                w.Add(0);Wire.PutU32(w,item);Wire.PutU16(w,checked((ushort)count));
                w.Add(0);Wire.PutU32(w,0);Wire.PutU32(w,0);
            }
        }
        return w.ToArray();
    }
}

public sealed partial class GameServer
{
    internal Task SendDrawAsync(GameSession s,ushort code,byte[] data,string label)=>
        SendToSessionAsync(s,0,code,data,$"sirocco-{label}{code} viewer={s.Selected.Id}");

    private async Task HandleSiroccoDrawAsync(GameSession s,ushort op,byte[] body,DateTimeOffset now){
        bool valid=op==651 ? body.Length==1 : body.Length==2;
        if(!valid){
            await SendToSessionAsync(s,1,op,Packets.Fail(20),"sirocco-invalid-draw");
            return;
        }
        await SendToSessionAsync(s,1,op,Packets.Ack(),"sirocco-draw-ack");
        if(op==651){
            _log.Write($"DIAG sirocco-skip char={s.Selected.Id} stage={body[0]}");
            // C651 action 0 asks to close the full-screen ending movie:
            // N586 is an empty notice (110CN SkipEndingMovieNoticeOpcode).
            if(body[0]==0)await SendDrawAsync(s,586,Array.Empty<byte>(),"skip-movie");
        }else _log.Write($"DIAG sirocco-card-select char={s.Selected.Id} kind={body[0]} card={body[1]}");
    }

    private async Task GrantRaidDrawAsync(SiroccoDraw draw,GameSession p,DateTimeOffset now){
        if(!draw.Has(p) || !draw.Items.ContainsKey(p.Selected.Id) || !draw.Granted.Add(p.Selected.Id))return;
        var before=CharStore.GetInventory(p.Selected);
        var row=_store.RecoverRaidCards(p.Selected,draw.Key);
        bool receipt=System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)?["dungeon_reward_receipts"]?[draw.Key]!=null;
        ApplyTicketRow(p,row);
        if(!receipt){
            _log.Write($"DIAG raid-draw-pending char={p.Selected.Id} key={draw.Key}");
            return;
        }
        bool accountMaterialChanged=false;
        foreach(var i in CharStore.GetInventory(row).Except(before))
        {
            if(CharStore.IsPvfAccountMaterial(i.ItemId)){accountMaterialChanged=true;continue;}
            await SendDrawAsync(p,14,Packets.UpdateItem14(i.Slot,i.ItemId,i.Count,
                CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"draw-item");
        }
        await SendDrawAsync(p,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"draw-gold");
        if(accountMaterialChanged && p.Stream!=null)await SyncAccountMaterialsAsync(p.Stream,p);
        _log.Write($"DIAG raid-draw-grant char={p.Selected.Id} key={draw.Key} items=[{string.Join(",",draw.Items[p.Selected.Id].Select(x=>$"{x.Item}x{x.Count}"))}]");
    }

    // Non-town settlement modes (Sirocco squad, Ozma squad, Prey,
    // Fiend War): N588 followed directly by the actual N587 reward lists.
    private async Task DeliverImmediateRaidDrawAsync(SiroccoDraw draw,DateTimeOffset now){
        foreach(var p in draw.Live.ToArray()){
            try{
                await GrantRaidDrawAsync(draw,p,now);
                await SendDrawAsync(p,588,draw.Result,"stage-result");
                if(draw.SplitChannels){
                    if(draw.HasChannel(0))await SendDrawAsync(p,587,draw.Cards(0,0),"reward-party");
                    if(draw.HasChannel(1))await SendDrawAsync(p,587,draw.Cards(3,1),"reward-squad");
                }else if(draw.HasAnyItems){
                    await SendDrawAsync(p,587,draw.Cards(draw.Stage,2),"reward-list");
                }
                draw.Completed.Add(p.Selected.Id);
                if(p.RaidDraw==draw)p.RaidDraw=null;
                _log.Write($"DIAG raid-draw-delivered char={p.Selected.Id} key={draw.Key} stage={draw.Stage} split={draw.SplitChannels}");
            }catch(Exception e) when(e is IOException or ObjectDisposedException or SocketException){
                _log.Write($"DIAG raid-draw-disconnected char={p.Selected.Id} key={draw.Key}");
            }
        }
        if(draw.Members.Keys.All(id=>!draw.Started.Contains(id) || draw.Completed.Contains(id)))draw.Done=true;
    }

    // In team Ozma and Sirocco wait for the town actor before loading auction data and
    // the result. Guide modes keep their existing movie and card sequence.
    private async Task BeginDeferredRaidDrawAsync(GameSession p,DateTimeOffset now){
        // Town readiness runs outside DispatchAsync. Serialize it with auto cards,
        // the other returning clients and the auction clock.
        bool owns=!_testCommandContext.Value;
        if(owns){await _testCommandGate.WaitAsync();_testCommandContext.Value=true;}
        try{await BeginDeferredRaidDrawLockedAsync(p,now);}
        finally{if(owns){_testCommandContext.Value=false;_testCommandGate.Release();}}
    }

    private async Task BeginDeferredRaidDrawLockedAsync(GameSession p,DateTimeOffset now){
        var draw=p.RaidDraw;
        if(draw is {TeamPresentation:true} && p.TownAvatarRefreshPending)return;
        if(draw==null || !draw.Deferred || draw.Done || !draw.Has(p))return;
        bool worldReady=draw.FiendWarTeam && p.Phase=="Dungeon" && p.SettlementPublished &&
            p.CosmoFiend is {Finished:true,Failed:false} && CosmoFiendWarRun.Worlds.Contains(p.DungeonId);
        if(!worldReady && (p.Phase!="Town" || draw.FiendWarTeam && p.TownAvatarRefreshPending))return;
        int id=p.Selected.Id;
        if(!draw.Started.Add(id))return;
        try{
            await GrantRaidDrawAsync(draw,p,now);
            if(draw.FiendWarTeam){
                // The one Fiend War phase is numbered 0 on the wire. Keep the
                // original award receipt and present its two channels only once.
                // The world instance only loaded this squad. N587 looks up
                // other characters by id; N2 summary supplies names and jobs
                // without spawning combat actors or altering party membership.
                foreach(var peer in draw.Live.Where(m=>m.PartyId!=p.PartyId))
                    await SendDrawAsync(p,2,UserInfo637For(peer,2,peer:true),"fiendwar-member");
                // Reset the separate V34 field clock before showing the timed result.
                await SendDrawAsync(p,1511,[1,0,0],"fiendwar-clock-reset");
                await SendDrawAsync(p,574,[4,0],"fiendwar-cleared");
                var resultBody=(byte[])draw.Result.Clone();
                resultBody[1]=0;
                await SendDrawAsync(p,588,resultBody,"fiendwar-result");
                var cards=new Queue<SiroccoDraw.DeliveryStep>();
                // Measured against V34 with identical recorded lists. Coalescing
                // N587 with N588 stalls at zero. Only stage the presentation;
                // victory, the weekly credit and the items have already committed.
                var shown=DateTimeOffset.UtcNow;
                if(draw.HasChannel(0))cards.Enqueue(new(shown.AddSeconds(3),587,draw.Cards(1,0),"reward-party"));
                if(draw.HasChannel(1))cards.Enqueue(new(shown.AddMilliseconds(4200),587,draw.Cards(3,1),"reward-squad"));
                draw.Pending[id]=cards;
                _log.Write($"DIAG fiendwar-draw-start char={id} members={draw.Members.Count} lists={cards.Count} elapsed={System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(resultBody.AsSpan(2))}");
                return;
            }
            if(draw.TeamPresentation){
                if(draw.PreyTeam)
                    foreach(var peer in draw.Live.Where(m=>m.PartyId!=p.PartyId))
                        await SendDrawAsync(p,2,UserInfo637For(peer,2,peer:true),"prey-member");
                if(draw.Stage==2 && !draw.PreyTeam){
                    var sale=_sales.FirstOrDefault(v=>v.TeamPresentation && v.Includes(p));
                    if(sale!=null)await ShowSaleAsync(sale,p);
                }
                byte phase=checked((byte)(draw.Stage-1));
                await SendDrawAsync(p,574,[4,phase],"team-cleared");
                byte[] result=(byte[])draw.Result.Clone();
                result[1]=phase;
                await SendDrawAsync(p,588,result,"stage-result");
                var pending=new Queue<SiroccoDraw.DeliveryStep>();
                // Allow the native clear animation to load. Only client C651 requests a movie skip.
                var cardsAt=draw.PreyTeam?DateTimeOffset.UtcNow.AddSeconds(3):draw.TeamSirocco?now.AddSeconds(3):now;
                if(draw.HasChannel(0))pending.Enqueue(new(cardsAt,587,draw.Cards(1,0),"reward-party"));
                if(draw.HasChannel(1))pending.Enqueue(new(draw.PreyTeam?cardsAt.AddMilliseconds(1200):cardsAt,587,draw.Cards(3,1),"reward-squad"));
                draw.Pending[id]=pending;
                _log.Write($"DIAG team-card-start char={id} stage={draw.Stage} entries={draw.Members.Count}");
                return;
            }
            if(draw.OzmaNextPhase)await SendDrawAsync(p,574,[2,1],"stage-next-phase");
            await SendDrawAsync(p,588,draw.Result,"stage-result");
            await SendDrawAsync(p,574,[3,0],"stage-state3");
            var steps=new Queue<SiroccoDraw.DeliveryStep>();
            steps.Enqueue(new(now.AddMilliseconds(1200),574,[4,0],"stage-state4"));
            if(draw.SplitChannels){
                bool firstList=true;
                if(draw.HasChannel(0)){steps.Enqueue(new(now.AddMilliseconds(2900),587,draw.Cards(0,0),"reward-party"));firstList=false;}
                if(draw.HasChannel(1))steps.Enqueue(new(now.AddMilliseconds(firstList?2900:4100),587,draw.Cards(3,1),"reward-squad"));
            }else if(draw.HasAnyItems){
                steps.Enqueue(new(now.AddMilliseconds(2900),587,draw.Cards(draw.Stage,2),"reward-list"));
            }
            draw.Pending[id]=steps;
            _log.Write($"DIAG raid-draw-deferred-start char={id} key={draw.Key} stage={draw.Stage}");
        }catch(Exception e) when(e is IOException or ObjectDisposedException or SocketException){
            _log.Write($"DIAG raid-draw-disconnected char={p.Selected?.Id} key={draw.Key}");
        }
    }

    private async Task AdvanceRaidDrawAsync(SiroccoDraw draw,DateTimeOffset now){
        if(draw.Done)return;
        foreach(var p in draw.Live.ToArray()){
            int id=p.Selected.Id;
            if(!draw.Pending.TryGetValue(id,out var steps))continue;
            try{
                DateTimeOffset? lastDue=null;
                while(true){
                    while(steps.Count>0 && steps.Peek().Due<=now){
                        var step=steps.Dequeue();
                        lastDue=step.Due;
                        if(step.Action==1)await RefreshRaidStateAfterDrawAsync(p,now);
                        else await SendDrawAsync(p,step.Op,step.Body,step.Label);
                    }
                    if(steps.Count>0)break;
                    if(draw.Refreshed.Add(id) && NeedsPostDrawRefresh(p)){
                        // N588 会清理客户端的当前副本入口；翻牌列表展示完后补发一次
                        // 574/583/584 + 570/572，恢复下一阶段的攻坚地图入口。
                        steps.Enqueue(new((lastDue ?? now).AddMilliseconds(draw.TeamPresentation?8000:1000),0,Array.Empty<byte>(),"post-draw-refresh",1));
                        _log.Write($"DIAG raid-draw-refresh-scheduled char={id} key={draw.Key}");
                        if(steps.Peek().Due>now)break;
                        continue;
                    }
                    draw.Pending.Remove(id);
                    draw.Completed.Add(id);
                    if(p.RaidDraw==draw)p.RaidDraw=null;
                    _log.Write($"DIAG raid-draw-complete char={id} key={draw.Key} stage={draw.Stage}");
                    break;
                }
            }catch(Exception e) when(e is IOException or ObjectDisposedException or SocketException){
                draw.Pending.Remove(id);
                if(p.RaidDraw==draw)p.RaidDraw=null;
                _log.Write($"DIAG raid-draw-disconnected char={id} key={draw.Key}");
            }
        }
        if(draw.Pending.Count==0 && draw.Members.Values.All(p=>p.Stream==null || p.RaidDraw!=draw || draw.Completed.Contains(p.Selected.Id)))draw.Done=true;
    }

    private static bool NeedsPostDrawRefresh(GameSession p)=>ModernRun(p) switch{
        SiroccoRun r=>!r.Finished&&!r.Failed,
        OzmaRun r=>!r.Finished&&!r.Failed,
        _=>false
    };

    private async Task RefreshRaidStateAfterDrawAsync(GameSession p,DateTimeOffset now){
        var run=ModernRun(p);
        if(run==null || p.Stream==null || p.Phase!="Town")return;
        await SendRaidClockAsync(p,now,force:true,refreshMaps:true);
        _log.Write($"DIAG raid-draw-refresh char={p.Selected?.Id} key={p.RaidDraw?.Key} stage={p.RaidDraw?.Stage} finished={(run is SiroccoRun si?si.Finished:run is OzmaRun oz&&oz.Finished)}");
    }

    private async Task FlushOldRaidDrawsAsync(IEnumerable<GameSession> members,DateTimeOffset now){
        foreach(var draw in members.Select(p=>p.RaidDraw).Where(d=>d!=null && !d.Done).Distinct().ToArray()){
            foreach(var p in draw!.Members.Values.Where(p=>draw.Has(p)).ToArray()){
                await GrantRaidDrawAsync(draw,p,now);
                if(p.RaidDraw==draw)p.RaidDraw=null;
            }
            draw.Done=true;
        }
    }
}