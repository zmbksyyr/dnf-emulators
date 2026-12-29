using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// The durable document belongs to the account. Guests, shown gear, the last trade
// view and replay identifiers belong to one connection and are published on commit.
public sealed partial class LocalSideEvents
{
    public static IEnumerable<uint> RewardTemplates=>SideEventCatalog.SideQuests.Select(q=>q.Item)
        .Concat(SideEventCatalog.Houses.Select(h=>(long)h.Item)).Where(id=>id>0).Distinct().Select(id=>checked((uint)id));
    private static readonly JsonSerializerOptions Options=new(){IgnoreReadOnlyProperties=true};
    private static Festival Load(string? raw)
    {
        if(raw==null)return new();
        try{return JsonSerializer.Deserialize<Festival>(raw,Options)??throw new InvalidDataException("Empty side event document");}
        catch(JsonException e){throw new InvalidDataException("Invalid side event document",e);}
    }
    private static int FestivalDay(DateTimeOffset now)=>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6)).DayNumber;
    public static string RecommendedClear(string? raw,int count,DateTimeOffset now)
    {
        var state=Load(raw);
        return JsonSerializer.Serialize(state with
            {Ship=state.Ship.Add(2557,FestivalDay(now),"clear proper dungeon",0,count)},Options);
    }

    public sealed class View(ushort actor,long epoch,long selection=0):IModuleState
    {
        internal ushort Character=>actor;
        internal long Epoch=>epoch;
        internal long Selection=>selection;
        internal bool PendingPixel,PendingAir,HandshakeSeen;
        internal DateTimeOffset NextBatch;
        public bool Pending(ushort id,long ownerEpoch,long generation,bool handshake)=>Character==id&&Epoch==ownerEpoch
            &&Selection==generation&&(!handshake||!HandshakeSeen)&&
            (PendingPixel&&LocalFestivalCalendar.Active(601)||PendingAir&&LocalFestivalCalendar.Active(2557));
        internal long? PixelBeforeLogin;
        internal long PixelWake,Dock;
        internal int PixelDay,FlightDay;
        internal byte[]? SkyView;
        internal (int Item,int Count)[]? PixelDisplayedGear;
        internal PixelMarket03 Market=new();
        internal ImmutableDictionary<(ushort Op,ushort Seq),(long Frame,byte[] Body)> Seen=ImmutableDictionary<(ushort,ushort),(long,byte[])>.Empty;
        internal ImmutableQueue<(ushort Op,ushort Seq,long Frame)> Queue=ImmutableQueue<(ushort,ushort,long)>.Empty;
        public bool Due(ushort id,long ownerEpoch,DateTimeOffset now,long generation=0)
        {
            var seconds=now.ToUnixTimeSeconds();
            int day=FestivalDay(now);
            return Character==id&&Epoch==ownerEpoch&&Selection==generation&&(
                LocalFestivalCalendar.Active(601)&&(day>PixelDay||(PendingPixel?now>=NextBatch:
                    PixelWake>0&&seconds>=PixelWake||Market.NextVisitor>0&&seconds>=Market.NextVisitor))
                ||LocalFestivalCalendar.Active(2557)&&(day>FlightDay||(PendingAir?now>=NextBatch:Dock>0&&seconds>=Dock)));
        }
        internal View Clone()
        {
            var copy=(View)MemberwiseClone();
            copy.Market=new(){NextNumber=Market.NextNumber,NextVisitor=Market.NextVisitor,Maximum=Market.Maximum};
            foreach(var entry in Market.Guests)copy.Market.Guests.Add(entry.Key,entry.Value);
            return copy;
        }

        internal bool Replay(LocalSideEventsCommand request,long frame)
        {
            while(!Queue.IsEmpty&&frame-Queue.Peek().Frame>ushort.MaxValue)
            {
                var expired=Queue.Peek();
                Queue=Queue.Dequeue();
                var key=(expired.Op,expired.Seq);
                if(Seen.TryGetValue(key,out var old)&&old.Frame==expired.Frame)Seen=Seen.Remove(key);
            }
            return Seen.TryGetValue((request.Opcode,request.Sequence),out var prior)&&prior.Body.AsSpan().SequenceEqual(request.Body);
        }
        internal void Record(LocalSideEventsCommand request,long frame)
        {
            Seen=Seen.SetItem((request.Opcode,request.Sequence),(frame,request.Body.ToArray()));
            Queue=Queue.Enqueue((request.Opcode,request.Sequence,frame));
        }
    }

    private sealed record Letter(string Sender,string Title,string Text,long Item,int Count);
    private sealed record Change(Festival Next,Letter[] Letters);
    private readonly DateTimeOffset _now;
    private readonly int _actor;
    private readonly View _view;
    private readonly List<LocalSideNotification> _updates=[];
    private readonly List<string> _messages=[];
    private Festival _state;
    private Letter? _mail;
    private bool _dirty;
    internal LocalSideEvents(LocalAccountSnapshot account,View? previous,string? raw,DateTimeOffset now,long selection)
    {
        _state=Load(raw);
        _actor=account.Selected!.Id;
        if(previous!=null&&previous.Character==_actor&&previous.Epoch==account.Epoch)
            // 重选同一角色需要新窗口，但仍在同一个连接中，不能重放旧操作或扣两次补给。
            _view=previous.Selection==selection?previous.Clone():
                new(account.Selected.Id,account.Epoch,selection){Seen=previous.Seen,Queue=previous.Queue};
        else _view=new(account.Selected.Id,account.Epoch,selection);
        _now=now;
    }

    private void Emit(ushort op,byte[] data)=>_updates.Add(new(op,data));
    private bool Edit(Func<Festival,int,Change?> plan)
    {
        var change=plan(_state,FestivalDay(_now));
        if(change==null)return false;
        _state=change.Next;
        _dirty=true;
        _mail=change.Letters.SingleOrDefault();
        return true;
    }

    private void AdvanceFlight(int day)
    {
        var before=_state.Air2557;
        var fleet=before.At(day,_now.ToUnixTimeSeconds());
        var log=_state.Ship.Add(2557,day,"login",0,1);
        if(before!=fleet)fleet=fleet with {Version=checked(before.Version+1)};
        if(before==fleet&&log==_state.Ship)return;
        _state=_state with {Air2557=fleet,Ship=log};
        _dirty=true;
    }

    private void PublishSky(int day,bool full)
    {
        var fleet=_state.Air2557;
        _view.FlightDay=day;
        _view.Dock=fleet.Destination>0?fleet.ArriveAt:0;
        SendSkyChanges03(_view,SkyPacket03(fleet,_state.Ship,Market(day)),full||_view.PendingAir);
        _view.PendingAir=false;
    }

    private bool Pixel(int[] fields,ref byte[] body)
    {
        var town=CurrentPixelTrips03(_state.Town601,_view);
        var rev=town.Version;
        switch(fields)
        {
            case [14,1]:return EnterPixelTown(rev);
            case [1,int build,int bx,int by]:return BuildPixelHouse(rev,build,bx,by,0,PixelLand03);
            case [2,int move,int mx,int my]:return MovePixel03(rev,move,mx,my);
            case [3,int placed,int tool,int rx,int ry]:return RemoveDecoration03(rev,placed,tool,rx,ry);
            case [4,int id,int level] when level>0:
                var existing=town.Homes.FirstOrDefault(h=>h.Id==id);
                return existing!=null&&BuildPixelHouse(rev,id,existing.X,existing.Y,level,PixelLand03);
            case [11,int product,int quantity]:return MakePixelProducts(rev,product,quantity);
            case [8,int visitor,int store]:
                var price=SellPixelProduct03(rev,_view.Market,visitor,store);
                if(price==null)return false;
                body=[..body,..BitConverter.GetBytes(price.Value)];
                return true;
            case [5 or 9 or 16,int who,int arg,int quantity]:return ChangePixelHero03(rev,fields[0],who,arg,quantity);
            case [10,int resting,29000 or 29001]:
                return town.Unlocked(resting)&&town.Roster.TryGetValue(resting,out var patient)&&
                    patient.RestRoom==fields[2]&&patient.Route==0&&town.Level(fields[2])>0;
            case [12,int hurt,int life,_,_,_]:return ChangePixelHero03(rev,12,hurt,life);
            case [15,int house,int kind,int times]:return DrawPixelJar03(rev,house,kind,times);
            case [17,int reset]:return ChangePixelHero03(rev,17,reset);
            case [18,int grade]:return DeletePixelGear03(rev,grade,_view);
            case [13,int actor,int zone]:return AssignPixel03(rev,actor,zone);
            case [7,int monster,int fighter]:return FinishPixelFight03(rev,monster,fighter);
            case [6,int down]:return DownPixel03(rev,down);
            default:return false;
        }
    }

    internal LocalSideEventsOutcome Run(LocalSideEventsCommand request,long frame)
    {
        var day=FestivalDay(_now);
        var now=_now.ToUnixTimeSeconds();
        var op=request.Opcode;
        var payload=request.Body;
        bool ok=true;
        if(op==507)
        {
            if(_view.Replay(request,frame))throw LocalUseItemRules.Refuse("这份补给已使用。");
            Supply(request.Supply,day);
            _view.Record(request,frame);
        }
        else if(op==120&&request.DeferViews)
        {
            // 2557 的登录是进城事实。即使立刻入图也先建好账号文档，保留首次推荐图计数。
            // 601 的登录由实际进入像素小镇触发。只排待发标记，不能提前冻结全表或交易基线。
            _view.PendingPixel=request.Pixel;
            _view.PendingAir=request.Air;
            _view.HandshakeSeen=false;
            _view.NextBatch=_view.Selection>1?_now:_now.AddSeconds(3);
            if(request.Pixel){_view.PixelDay=day;_view.PixelDisplayedGear=null;}
            if(request.Air){AdvanceFlight(day);_view.FlightDay=day;_view.SkyView=null;}
        }
        else if(op is 120 or 1715 or 46 or 1873 or 35)
        {
            // C1873 返回之后先发一张，再由心跳发另一张。短登录可能跳过 C1873。
            if(op==1873){_view.NextBatch=_now;_view.HandshakeSeen=true;}
            bool batch=(op is 1873 or 35 or 1715)&&_now>=_view.NextBatch;
            bool pixel=batch&&request.Pixel&&_view.PendingPixel;
            bool air=batch&&!pixel&&request.Air&&_view.PendingAir;
            if(request.Pixel&&(op==120||pixel||_view.PixelDay!=day||!_view.PendingPixel&&_view.PixelWake>0&&now>=_view.PixelWake))
                PublishPixel03();
            if(request.Pixel&&op==1715&&!_view.PendingPixel)TickPixelMarket03(_view,now);
            if(request.Air&&(op is 120 or 46||air||_view.FlightDay!=day||!_view.PendingAir&&_view.Dock>0&&now>=_view.Dock))
            {
                AdvanceFlight(day);
                PublishSky(day,op==120);
            }
        }
        else
        {
            var id=BitConverter.ToInt32(payload);
            int[] args=new int[payload.Length/4-1];
            Buffer.BlockCopy(payload,4,args,0,payload.Length-4);
            bool replay=_view.Replay(request,frame);
            if(id==601)
            {
                ok=!replay&&_view.PixelDay==day&&(op==681?Pixel(args,ref payload):args switch
                {
                    [1,int boss]=>ClaimPixelBoss03(_state.Town601.Version,boss),
                    [2 or 3,int slot]=>ClaimSideMission(601,day,args[0]==2,slot),
                    _=>false
                });
                if(ok&&op==681&&_view.Market.NextVisitor==0)_view.Market.NextVisitor=now+10;
                if(_view.PendingPixel||op==680||args[0]==18||ok&&args[0] is not (10 or 12)||_view.PixelDay!=day)PublishPixel03();
            }
            else if(id==2557)
            {
                AdvanceFlight(day);
                var reply=new AirReply03(args[0]);
                ok=!replay&&_view.FlightDay==day&&(op==681?AirAction03(_state.Air2557,day,Market(day),args,reply)
                    :args is [int mission]&&SideEventCatalog.SideQuests.SingleOrDefault(q=>q.Event==2557&&q.Id==mission) is {City:0} rule
                        &&ClaimSideMission(2557,day,rule.Daily,mission));
                if(op==681)payload=reply.Payload(ok);
                if(op==681&&reply.Action is 5 or 6 or 7)_messages.Add("飞空艇 · "+(ok?reply.Trade:reply.Unavailable));
                PublishSky(day,!ok);
            }
            else throw new InvalidDataException("Unknown side activity");
            if(ok)_view.Record(request,frame);
        }
        return new(ok,_view,[.._updates],payload,[.._messages]);
    }

    internal string? ChangedState=>_dirty?JsonSerializer.Serialize(_state,Options):null;
    internal bool HasReward=>_mail!=null;

    internal (LocalCharacter Character,LocalAssetsSnapshot Assets) Deliver(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        ILocalItemTemplates items,LocalSideEventsCommand request)
    {
        var letter=_mail!;
        var actor=account.Selected!;
        var id=BitConverter.ToInt32(request.Body);
        var stamp=id==601?_state.Pixel.Revision:_state.Ship.Revision;
        string key=$"event:{id}:{stamp}:{Convert.ToHexString(request.Body)}";
        var template=items.Get(checked((uint)letter.Item))??throw new InvalidDataException("Side activity reward unavailable: "+letter.Item);
        var grant=LocalGiftBoxRules.Grant(template,checked((uint)letter.Count),_now);
        var delivery=LocalMailboxRules.DeliverSideEvent(actor.Id,actor.Gameplay.Mailbox,key,
            new(letter.Sender,letter.Title,letter.Text,0,[grant]),_now);
        if(!delivery.Created||assets.Receipts.ContainsKey(key))throw new InvalidDataException("Duplicate side activity mail");
        var next=actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}};
        return (next,LocalAssetsRules.PlanChange(account,assets,[],[],new(),new(key,$"{letter.Item}:{letter.Count}","mailed"),next));
    }
}

public static partial class LocalMailboxRules
{
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverSideEvent(ushort actor,LocalMailboxState mailbox,
        string key,LocalSystemMailDraft draft,DateTimeOffset now)
        =>DeliverCore(actor,mailbox,key,draft,checked((uint)now.ToUnixTimeSeconds()),false,true);
}
