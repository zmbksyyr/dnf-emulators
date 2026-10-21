using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalSkillMasterTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("SkillMaster27 native +5 rank gate guild exclusion and two-page exact expiration refunds",Rules);
        yield return("SkillMaster27 atomic purchase rollback renewal cold restore and expiry proof",Storage);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 SkillMaster105771 source duration effect and refund explanation",Actual);}
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>id switch
        {
            10=>new(id,true,20,2,[10],[],[],[],[],[10,20,30,40],[],0,new string('A',64)),
            20=>new(id,true,1,0,[1],[],[],[],[],[9],[new(10,3)],0,new string('B',64)),
            30=>new(id,true,30,0,[1],[],[],[],[],[99],[],1,new string('C',64)),
            40=>new LocalSkillDefinition(id,true,25,0,[1],[],[],[],[],[1],[],0,new string('D',64)){GuildSkill=true},
            50=>new LocalSkillDefinition(id,true,25,0,[1],[],[],[],[],[0],[],0,new string('E',64),false){TpCosts=[3]},
            _=>null
        };
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    private sealed class Items:ILocalItemTemplates { public LocalItemTemplate? Get(uint id)=>null; }
    private sealed class Shop:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>id==LocalPremiumRules.SkillMasterCommodity
            ?new(id,LocalPremiumRules.SkillMasterTemplateId,1,0){Gold=LocalPremiumRules.SkillMasterGold,
                Premium=new(27,LocalPremiumRules.Duration,LocalPremiumRules.SkillMasterSourceHash)}:throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private static LocalGameplayProfile Profile()=>new([new(10,4,0),new(20,1,1),new(30,1,2),new(50,1,3)],
        new(0,11,5,0,156,156,0,100,80),LocalQuestState.Empty,true)
        {SkillStyles=new(0,new([new(10,3,8)],7,2)),DuelSkills=new([new(10,4,9)],17,4)};
    private static Task Rules()
    {
        var skills=new Skills();var profile=Profile();
        var c=new LocalCharacter(1,0,"master",0,22,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        var a=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c){Premium=new(0,Now.ToUnixTimeSeconds()+1)};
        Check.Equal(4,skills.Get(0,10)!.Cap(22,0,true));Check.Equal(2,skills.Get(0,10)!.Cap(22,0));
        Check.Equal(0,skills.Get(0,40)!.Cap(22,0,true));
        var blank=profile with {Skills=[],SkillStyles=null,Progression=profile.Progression with {Sp=500,Tp=10}};
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,22,blank,new(255,0,[new(10,4,false)]),skills));
        var learned=LocalSkillsRules.Train(0,22,blank,new(255,0,[new(10,4,false)]),skills,true);
        Check.Equal((ushort)400,learned.Sp);Check.Equal((byte)4,learned.Skills.Single().Level);
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,22,blank,new(255,0,[new(40,1,false)]),skills,true));
        Check.True(ReferenceEquals(profile,LocalSkillMasterRules.Expire(a,profile,skills,Now)));
        Check.True(ReferenceEquals(profile,LocalSkillMasterRules.Expire(a with {Premium=LocalAccountPremium.Empty},profile,skills,Now)));
        a=a with {Premium=new(123,Now.ToUnixTimeSeconds())};
        var result=LocalSkillMasterRules.Expire(a,profile,skills,Now);
        Check.Equal((ushort)90,result.Progression.Sp);Check.Equal((ushort)8,result.Progression.Tp);
        Check.Equal((byte)2,result.Skills.Single(s=>s.Id==10).Level);Check.True(result.Skills.All(s=>s.Id!=20&&s.Id!=50));
        Check.Equal((byte)1,result.Skills.Single(s=>s.Id==30).Level);
        Check.Equal((ushort)37,result.SkillStyles!.Other.Sp);Check.Equal((byte)2,result.SkillStyles.Other.Skills.Single().Level);
        Check.Equal(profile.DuelSkills,result.DuelSkills);Check.True(ReferenceEquals(result,LocalSkillMasterRules.Expire(a,result,skills,Now)));
        // Reject malformed persisted page identities and page-local command locks.
        foreach(var invalid in new LocalSkillStyleState[] {
            profile.SkillStyles! with {Active=2},profile.SkillStyles! with {Other=null!},
            profile.SkillStyles! with {Other=profile.SkillStyles!.Other with {CommandLocks=[]}}})
            Check.Throws<InvalidDataException>(()=>LocalSkillMasterRules.Expire(a,profile with {SkillStyles=invalid},skills,Now));
        Check.Equal((byte)0,result.SkillStyles!.Active);
        Check.True(result.SkillStyles.Other.CommandLocks is null);
        LocalSkillMasterRules.ValidatePlan(a,c with {Gameplay=result},new(Now),skills);
        Check.Throws<InvalidDataException>(()=>LocalSkillMasterRules.ValidatePlan(a,c with {Gameplay=result,Level=23},new(Now),skills));
        Check.Bytes(Convert.FromHexString("02001B803A090000000000"),LocalPremiumPackets.Status(27,604800));
        var view=new LocalCharacterView(1,"master",0,22,0,1,new byte[92],true);
        byte[] select=LocalEntryPackets.Select(view,conquerorRemaining:1,skillMasterRemaining:604800);
        Check.Equal((byte)2,select[17]);Check.Bytes(Convert.FromHexString("1601000000000000001B803A090000000000"),select.AsSpan(18,18).ToArray());
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("skillmaster27");var shop=new Shop();var skills=new Skills();
        using(var fund=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:20_000_000-f.Assets.Gold)),default))
        {fund.Commit();f.Account=fund.ProposedAccount;f.Assets=fund.ProposedAssets;}
        var request=new LocalPremiumPurchase([new(LocalPremiumRules.SkillMasterCommodity,0,255,255)],Now);
        var next=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);string initial=f.Facts();
        using(var rollback=await f.Store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default)){}
        Check.Equal(initial,f.Facts());
        using(var paid=await f.Store.PreparePremiumAsync(f.Account,f.Assets,next,request,shop,default))
        {paid.Commit();f.Account=paid.ProposedAccount;f.Assets=paid.ProposedAssets;}
        Check.Equal(16_000_000L,f.Assets.Gold);Check.Equal(Now.ToUnixTimeSeconds()+604800,f.Account.Premium.SkillMasterExpiresAt);
        Check.Equal(0L,f.Account.Premium.ConquerorExpiresAt);await f.Reconnect(Guid.NewGuid());
        Check.Equal(Now.ToUnixTimeSeconds()+604800,f.Account.Premium.SkillMasterExpiresAt);
        var renewal=LocalPremiumRules.Plan(f.Account,f.Assets,request,shop);
        Check.Equal(Now.ToUnixTimeSeconds()+1209600,renewal.Premium.SkillMasterExpiresAt);
        // Explicit isolated legacy fixture, not a player database or acquisition bypass.
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.File,Pooling=false}.ToString()))
        {
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile";
            cmd.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(Profile()));cmd.ExecuteNonQuery();
        }
        await f.Reconnect(Guid.NewGuid());var expiry=new LocalSkillMasterExpiry(Now.AddSeconds(604800));
        var refunded=f.Account.Selected! with {Gameplay=LocalSkillMasterRules.Expire(f.Account,f.Account.Selected.Gameplay,skills,expiry.CheckedAt)};
        string pending=f.Facts();
        using(var rollback=await f.Store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,refunded,expiry,skills,default)){}
        Check.Equal(pending,f.Facts());
        try{using var bad=await f.Store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,refunded with {Level=23},expiry,skills,default);throw new Exception("Forged refund accepted");}
        catch(InvalidDataException){}
        using(var write=await f.Store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,refunded,expiry,skills,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((ushort)90,f.Account.Selected!.Gameplay.Progression.Sp);
        string done=f.Facts();var revision=f.Account.Selected.Revision;
        using(var replay=await f.Store.PrepareSkillMasterExpiryAsync(f.Account,f.Assets,f.Account.Selected,expiry,skills,default))
        {replay.Commit();Check.Equal(revision,replay.ProposedAccount.Selected!.Revision);}
        Check.Equal(done,f.Facts());await f.Reconnect(Guid.NewGuid());Check.Equal((ushort)37,f.Account.Selected!.Gameplay.SkillStyles!.Other.Sp);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var c=new LocalCharacter(1,0,"master",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var offer=catalog.ResolveCash(c,105771);LocalPremiumRules.RequireOffer(offer);
        Check.Equal(27,offer.Premium!.Type);Check.Equal(604800u,offer.Premium.Seconds);Check.Equal(4_000_000u,offer.Gold);
        Check.True(!catalog.TemplateIds.Contains(490706834));
        string text=resources.ReadCommerceText("stackable/cash/chn_490706834.stk");
        Check.True(text.Contains("返还成SP",StringComparison.Ordinal)&&text.Contains("重新登录",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}
