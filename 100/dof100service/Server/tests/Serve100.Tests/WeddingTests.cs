using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class WeddingTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Two characters of one account get engaged, marry, use the room and divorce with the PVF tables",Marriage);
        yield return("Wedding trials and the couple dungeon load from the PVF",Resources);
    }
    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));

    private static Task Resources()
    {
        using var pvf=Pvf();
        var quests=new LocalQuestCatalog(pvf);
        var couple=new LocalDungeonCatalog(pvf).Couple;
        Check.Equal((LocalWeddingRules.Dungeon,10002609u,3u,2),(couple.Id,couple.EntryMaterialId,couple.EntryMaterialCount,couple.PartyLimit));
        Check.True(couple.Start.Monsters.Length>0);
        Console.WriteLine($"couple difficulty={couple.Difficulty} fatigue={couple.EntryFatigueCost} level={couple.MinimumLevel}");
        var flight=new LocalWeddingFlight(Guid.NewGuid());
        Check.Equal((ushort?)8000,flight.Summon(1,64766,54153,8));Check.Equal((ushort?)8000,flight.Summon(1,64766,54153,8));
        Check.Equal((ushort?)8008,flight.Summon(2,64764,54138,1));Check.True(flight.Summon(3,64764,54138,2) is null);
        Check.True(flight.Minion(8008)&&!flight.Minion(8009)&&!flight.Minion(402));
        quests.Prepare([LocalWeddingRules.FirstTrial,LocalWeddingRules.SecondTrial]);
        foreach(ushort id in new[]{LocalWeddingRules.FirstTrial,LocalWeddingRules.SecondTrial})
        {
            var trial=quests.Get(id)!;Check.True(trial.UnsupportedReason is null,trial.UnsupportedReason??"");
            if(id==LocalWeddingRules.SecondTrial){Check.Equal(10002610u,trial.Materials.Single().Template);continue;}
            var open=new LocalActiveQuest(trial.Hash,[(uint)trial.Data[2]],System.Collections.Immutable.ImmutableHashSet<string>.Empty);
            var hero=new LocalCharacter(1,0,"Hero",0,100,0,0,new(System.Collections.Immutable.ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,"");
            hero=hero with {Gameplay=new LocalGameplayProfile([],LocalProgressionState.Empty,LocalQuestState.Empty,true)};
            hero=hero with {Gameplay=hero.Gameplay with {Quests=hero.Gameplay.Quests with {Active=hero.Gameplay.Quests.Active.Add(id,open)}}};
            uint Left(LocalCharacter c)=>c.Gameplay.Quests.Active[id].Remaining.Single();
            var cleared=LocalQuestsRules.AdvanceDungeon(hero,null!,new("run:1",3,LocalQuestDungeonEventKind.DungeonCleared),quests);
            Check.Equal(open.Remaining.Single()-1,Left(cleared));
            Check.Equal(open.Remaining.Single(),Left(LocalQuestsRules.AdvanceDungeon(hero,null!,new("run:2",3541,LocalQuestDungeonEventKind.DungeonCleared),quests)));
        }
        return Task.CompletedTask;
    }

    private static async Task Marriage()
    {
        using var pvf=Pvf();
        var catalog=new LocalWeddingCatalog(pvf);
        var templates=new ActivityFixture.Templates(_=>false);
        var f=await ActivityFixture.New("wedding",(store,inner,clock)=>new LocalWeddingExecutor(store,catalog,templates.Get,(_,_)=>true,inner,clock));
        await using var _=f;
        byte other=(byte)(LocalWeddingRules.SameGroup(f.Account.Selected!.Job,0)?1:0);
        ushort first=f.Account.Selected.Id;string firstName=f.Account.Selected.Name;
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default)){list.Commit();await f.Seat(list.Proposed);}
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"Bride",
            new LocalCharacterTemplates(pvf).Get(other)!,1,default)){create.Commit();await f.Seat(create.Proposed);}
        ushort second=f.Account.Characters.Single(c=>c.Id!=first).Id;

        async Task Seat(ushort id,Func<LocalCharacter,LocalCharacter>? edit=null,long gold=0,params (uint Id,uint Count)[] items)
        {
            if(f.Account.Phase!=LocalEntryPhase.CharacterList)
                using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
                {list.Commit();await f.Seat(list.Proposed);}
            var hero=f.Account.Characters.Single(c=>c.Id==id);
            using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=hero},false,default))
            {select.Commit();await f.Reseed(select.Proposed);}
            hero=f.Account.Selected!;hero=edit?.Invoke(hero)??hero;
            var plan=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[..items.Select(i=>LocalGiftBoxRules.Grant(templates.Get(i.Id)!,i.Count,f.Time.Now))],new(Gold:gold),null,hero);
            using var save=await f.Store.PrepareTagItemAsync(f.Account,f.Assets,new(hero,plan,[]),default);
            save.Commit();await f.Reseed(save.ProposedAccount);
        }
        async Task<LocalWeddingOutcome> Do(LocalWeddingCommand command)=>(LocalWeddingOutcome)(await f.Session.SubmitAsync(command)).Outcome!;
        async Task<LocalWeddingOutcome> Good(LocalWeddingCommand command)
        {
            var done=await Do(command);Check.True(done.Ok,$"{command.Action}: {done.Message}");return done;
        }
        async Task Bad(LocalWeddingCommand command){var done=await Do(command);Check.True(!done.Ok,command.Action.ToString());}
        LocalCharacter Ready(LocalCharacter c)=>c with {Level=100,Gameplay=c.Gameplay with {Initialized=true,Progression=c.Gameplay.Progression with {Hp=1,Mp=1},Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.SetItem(LocalWeddingRules.FirstTrial,1).SetItem(LocalWeddingRules.SecondTrial,1)}}};
        LocalWeddingBook Book()=>LocalWeddingBook.Read(f.Document(LocalWeddingBook.Domain));
        uint Held(uint id)=>(uint)LocalItemRules.All(f.Assets).Where(i=>i.Template.TemplateId==id).Sum(i=>i.Count);
        ushort Slot(uint id)=>LocalItemRules.All(f.Assets).First(i=>i.Template.TemplateId==id).Slot;

        await Seat(first,c=>c with {Level=100});
        await Bad(new(LocalWeddingAction.Offer,"Bride"));
        await Seat(second,Ready);await Seat(first);
        await Good(new(LocalWeddingAction.Offer,"Bride"));
        await Bad(new(LocalWeddingAction.Accept,"Bride"));
        await Seat(second);await Good(new(LocalWeddingAction.Accept,firstName));
        await Bad(new(LocalWeddingAction.Request));
        await Seat(first,Ready,5_000_000);
        long before=f.Assets.Gold;
        await Good(new(LocalWeddingAction.Request,A:0,B:0));Check.Equal(before,f.Assets.Gold);
        await Bad(new(LocalWeddingAction.Vow));
        await Seat(second);await Good(new(LocalWeddingAction.Vow));
        await Seat(first);await Bad(new(LocalWeddingAction.Marry));
        f.Time.Now=f.Time.Now.AddMinutes(20);
        var married=await Good(new(LocalWeddingAction.Marry));
        Check.True(married.Mailed);Check.Equal(before-catalog.Ceremony(0)!.Gold,f.Assets.Gold);
        Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(second,Book().Gifts.Single().Character);
        await Bad(new(LocalWeddingAction.Marry));

        // 后台婚姻页读写同一份资料。
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False"))
        {
            db.Open();using var tx=db.BeginTransaction();
            using var find=db.CreateCommand();find.Transaction=tx;
            find.CommandText="SELECT c.account_id,c.id FROM s9a1_roster r JOIN character c ON c.id=r.native_id WHERE r.local_id="+first;
            using var row=find.ExecuteReader();Check.True(row.Read());long uid=row.GetInt64(0),cid=row.GetInt64(1);row.Close();
            var page=System.Text.Json.JsonSerializer.SerializeToElement(GmNativeCharacter.Handle(db,tx,uid,cid,"wedding",null));
            Check.Equal("已结婚",page.GetProperty("stateLabel").GetString());Check.Equal("Bride",page.GetProperty("partnerName").GetString());
        }

        // 心意点商店、保管箱和摆放。
        uint chair=0;ushort place=0;
        for(uint id=10002600;id<10003000&&chair==0;id++)
            if(catalog.Decoration(id)&&catalog.Price(1206,id) is not null)
                for(ushort p=0;p<LocalWeddingRules.Positions;p++)if(catalog.Fits(id,p)){chair=id;place=p;break;}
        Check.True(chair!=0);
        using(var write=await f.Store.PrepareTagItemAsync(f.Account,f.Assets,new(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new()),
            [new(true,LocalWeddingBook.Domain,f.Document(LocalWeddingBook.Domain),System.Text.Json.JsonSerializer.Serialize(
                Book().With(Book().Member(first) with {Points=900})))]),default)){write.Commit();await f.Reseed(write.ProposedAccount);}
        await Good(new(LocalWeddingAction.Buy,Item:chair,A:1206,Count:2));
        Check.Equal(900-2*catalog.Price(1206,chair)!.Value.Points,Book().Member(first).Points);
        await Good(new(LocalWeddingAction.Move,Item:chair,Slot:0,To:place,A:1,B:0));
        Check.Equal((chair,1u),(Book().Married(second)!.Placed.Single().Item,Book().Married(second)!.Cabinet.Single().Count));
        await Good(new(LocalWeddingAction.Move,Item:chair,Slot:place,To:0,A:0,B:1));
        Check.Equal(2u,Book().Married(first)!.Cabinet.Single().Count);
        await Bad(new(LocalWeddingAction.Discard,Item:chair,Slot:0,Count:3));
        await Good(new(LocalWeddingAction.Discard,Item:chair,Slot:0,Count:2));
        Check.True(Book().Married(first)!.Cabinet.IsEmpty);

        // 爱情树：每日浇水有上限，成熟后双方收礼。
        uint seed=0,can=0;
        for(uint id=10002000;id<10003500&&seed==0;id++)seed=catalog.Seed(id)!=0?id:0;
        Check.True(seed!=0);
        var kind=catalog.Tree(catalog.Seed(seed))!;can=kind.Water.MaxBy(w=>w.Value).Key;
        await Seat(first,null,0,(seed,1),(can,200));
        await Good(new(LocalWeddingAction.Plant,Item:seed,Slot:Slot(seed)));Check.Equal(0u,Held(seed));
        for(int i=0;i<kind.DailyWater&&Book().Married(first)!.Tree!.Growth<kind.Full;i++)await Good(new(LocalWeddingAction.Water,Item:can,Slot:Slot(can)));
        await Bad(new(LocalWeddingAction.Water,Item:can,Slot:Slot(can)));
        for(int day=0;day<kind.Days&&Book().Married(first)!.Tree!.Growth<kind.Full;day++)
        {
            f.Time.Now=f.Time.Now.AddDays(1);
            for(int i=0;i<kind.DailyWater&&Book().Married(first)!.Tree!.Growth<kind.Full;i++)await Good(new(LocalWeddingAction.Water,Item:can,Slot:Slot(can)));
        }
        Check.True((await Good(new(LocalWeddingAction.Harvest))).Prize is not null);
        Check.True(Book().Married(first)!.Tree is null);

        await Seat(second);
        Check.True((await Good(new(LocalWeddingAction.Refresh))).Mailed);
        Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.True(!(await Good(new(LocalWeddingAction.Refresh))).Mailed);
        await Bad(new(LocalWeddingAction.Separate,A:5));
        await Seat(first);await Good(new(LocalWeddingAction.Separate,A:6));
        Check.True(Book().Couples.IsEmpty);
        await Bad(new(LocalWeddingAction.Offer,"Bride"));
        f.Time.Now=f.Time.Now.AddDays(1).AddMinutes(1);
        await Good(new(LocalWeddingAction.Offer,"Bride"));await Good(new(LocalWeddingAction.Withdraw));

        // 聊天短句。
        Check.True(LocalWeddingModule.Words("大家好") is null);
        Check.Equal(new LocalWeddingCommand(LocalWeddingAction.Request,A:2,B:1),LocalWeddingModule.Words("豪华婚礼 10"));
        Check.True(LocalWeddingModule.Words("普通婚礼真好") is null);
        var routes=LocalWeddingModule.Routes([],catalog,()=>throw new InvalidOperationException()).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        f.Frames.Clear();
        var body=new byte[LocalWeddingPackets.Length(LocalWeddingPackets.Harvest)??0];
        Check.Equal("LocalWeddingRejected",(await routes[LocalWeddingPackets.Harvest].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,
            LocalWeddingPackets.Harvest,1,false,body,[]),f.Context,default)).Outcome);
        Check.Equal(LocalWeddingPackets.Harvest,f.Frames[0].Opcode);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False"))
        {
            db.Open();using var tx=db.BeginTransaction();
            GmNativeCharacter.Handle(db,tx,1,1,"wedding",System.Text.Json.JsonSerializer.SerializeToElement(new{lovePoints=123}));
            tx.Commit();
        }
        Check.Equal(123,Book().Member(first).Points);
    }
}
