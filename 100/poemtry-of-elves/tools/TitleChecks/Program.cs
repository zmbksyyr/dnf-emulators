using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FreshRoot;

static void Check(bool ok,string label)
{
    if(!ok) throw new Exception(label);
}
var temp=Directory.CreateTempSubdirectory("titles-");
try
{
    var cfg=new AppConfig();
    cfg.Database.Port=0;
    var log=new FileLog(temp.FullName);
    const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
    var type=typeof(CharStore).Assembly.GetType("FreshRoot.TitleAchievements")!;
    var history=(Dictionary<uint,uint>)type.GetField("Prior",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
    Check(history.Count==68,"history count");
    var ids=history.Keys.Concat(new uint[]{6586,6761,6762,6567,3291}).ToArray();
    CharRow Example(uint[] done,int level=100) => new(1,"test",0,"sample",level,0,
        JsonSerializer.Serialize(new { completed_quests=done, accepted_quests=ids, grow_type=17,
            inventory=new int[][] { [65,490706836,2],[121,3243,200] } }));
    var empty=Example([]);
    var row=Example(history.Values.Distinct().ToArray());
    Check(!QuestCatalog.Available(empty).Intersect(history.Keys).Any(),"no invented history");
    Check(!QuestCatalog.Available(Example([4303],9)).Contains(6501u),"minimum level");
    Check(!QuestCatalog.Available(row).Intersect(new uint[]{6511,6514,6538}).Any(),"removed slots");
    var path=Directory.CreateDirectory(Path.Combine(temp.FullName,"state")).FullName;
    File.WriteAllText(Path.Combine(path,"store.json"),JsonSerializer.Serialize(new{Characters=new[]{row}}));
    var store=new CharStore(cfg,log,temp.FullName);
    var server=new GameServer(cfg,store,log);
    var session=new GameSession{Account="test",Authed=true,Selected=row,Phase="Town"};
    session.AcceptedQuests.AddRange(ids);
    var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!;
    online[1]=session;
    using var stream=new MemoryStream();
    async Task Dispatch(ushort op,ushort id)
    {
        byte[] b=[(byte)op,0,(byte)id,(byte)(id>>8),255,255];
        await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(server,[stream,session,"local",op,b])!;
    }
    await Dispatch(33,6501);
    await Dispatch(34,6501);
    await Dispatch(34,6501);
    row=store.FindCharacter(1)!;
    Check(CharStore.GetTitleBook(row).Count==1 && CharStore.TitleBookHas(row,26596),"one title after replay");
    CharRow? Finish(uint id) => (CharRow?)typeof(CharStore).GetMethod("FinishTitleAchievement",flags)!.Invoke(store,[row,id]);
    foreach(uint id in history.Keys.Where(x=>x!=6501))
    {
        row=Finish(id) ?? throw new Exception($"missing history {id}");
        Check(CharStore.GetCompletedQuests(row).Contains(id),"completed");
    }
    Check(CharStore.GetTitleBook(row).Count==68,"all 68");
    Check(Finish(6567)==null && Finish(6762)==null,"missing gear and second awakening");
    row=Finish(6761) ?? throw new Exception("first awakening");
    row=Finish(6586) ?? throw new Exception("materials");
    Check(CharStore.GetInventory(row).Any(i=>i.ItemId==3243 && i.Count==200),"materials are proof");
    Console.WriteLine("PASS history, title book, replay, equipment, awakening and materials");
    for(int i=0;i<2;i++)
    {
        var plan=GiftCatalog.Build(row,[65,0,1,0,0,0],0,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Check(plan.Rewards.Count(x=>x.Kind=="premium")==4,"four contracts");
        var previous=store.PremiumExpirations("test");
        row=store.CommitGift(row,plan) ?? throw new Exception("open box");
        var next=store.PremiumExpirations("test");
        foreach(var reward in plan.Rewards)
        {
            var rule=PremiumContracts.Rules[reward.Item];
            Check(next[rule.Type]>0 && (i==0 || next[rule.Type]==previous[rule.Type]+rule.Seconds),"renewal");
        }
    }
    Check(!CharStore.GetInventory(row).Any(x=>x.ItemId==490706836),"both boxes consumed");
    Console.WriteLine("PASS contract box and renewal");
    Check(PremiumContracts.TryResolveContractItem(2681932,out byte key,out long lifetime)
        && key==PremiumContracts.ServiceKey(PremiumContracts.QuestHelperSlot)
        && lifetime==604800,"task helper service");
    Check(store.GrantQuestCollections(row,46,0,600,draw:()=>99).Updates.Count==0,"base 70% can miss");
    var assisted=store.GrantQuestCollections(row,46,0,600,draw:()=>99,helperActive:true);
    Check(assisted.Row!=null && assisted.Updates.Count==3,"helper guarantees three 70% quest drops");
    Check(store.GrantQuestCollections(assisted.Row!,46,0,600,draw:()=>99,helperActive:true).Updates.Count==0,
        "helper obeys per-item limit");
    Console.WriteLine("PASS quest helper service, drop bonus and cap");
}
finally { temp.Delete(true); }
