using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobTests
{
    private sealed class ExtractionRandom(bool first):Random
    {
        public override int Next(int minValue,int maxValue)=>first?minValue:maxValue-1;
    }
    private sealed class RareEquipment(ILocalExpertJobCatalog inner):ILocalExpertJobCatalog
    {
        public LocalExpertJobTable Table(byte job)=>inner.Table(job);
        public LocalExpertFormula? Formula(uint recipe)=>inner.Formula(recipe);
        public LocalExpertTool? Tool(uint id)=>inner.Tool(id);
        public LocalExpertEquipment Equipment(uint template)=>new(2,80,50000){Grade=100};
        public int? CardRarity(uint id)=>inner.CardRarity(id);
    }

    private static async Task Extraction()
    {
        foreach(byte job in new byte[]{1,2,4})
        {
            var parsed=LocalExpertJobPackets.ReadExtract([job,3,0,0,9,0]);
            Check.True(parsed==(job,3,9)&&LocalExpertJobPackets.ReadExtract([job,65,0,0,64,0,0,0,0,0,0,0,0,0,0,0])==(job,65,64));
        }
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadExtract([3,65,0,0,9,0]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadExtract([1,65,0,7,9,0]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadExtract([1,9,0,0,9,0]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadExtract([1,65,0,0,9,0,1]));
        Check.Throws<ProtocolException>(()=>LocalExpertJobPackets.ReadExtract([1,65,0,0,9,0,0,0,0,0,0,0,0,0,0,1]));
        using var resources=Pvf();
        var items=new LocalPvfItemTemplates(resources);
        var catalog=items.ExpertJobs;
        var craft=new LocalEquipmentCraftCatalog(resources);
        var quests=new LocalQuestCatalog(resources);
        LocalItemTemplate Template(uint id){items.PrepareGm(id);return items.GetGm(id)??throw new InvalidOperationException("Missing template "+id);}
        var handler=LocalExpertJobModule.Routes([],catalog,quests).Single(x=>x.Key.Opcode==408).Value;
        Check.Equal(500,catalog.Table(1).BaseConstant);
        const uint sword=401040091;
        foreach(var (job,toolId,product) in new (byte,uint,uint)[]{(1,2600482,3227),(2,2600463,2610024),(4,2600474,2610042)})
        {
            var table=catalog.Table(job);
            Check.True(table.Extraction.Count==36&&table.ToolExperience.Keys.Select(x=>catalog.Tool(x)!.Rank)
                .Order().SequenceEqual(new[]{1,3,5,7,9,11}));
            await using var f=await ActivityFixture.New("extract"+job,(store,inner,clock)=>
                new LocalExpertJobExecutor(store,catalog,craft,Template,(_,_)=>{},inner,new ExtractionRandom(false)));
            LocalAssetGrant Make(uint id,uint n)=>LocalGiftBoxRules.Grant(Template(id),n,DateTimeOffset.UtcNow,1000);
            var initial=LocalAssetMutations.PlanGrant(f.Account,f.Assets,Make(toolId,1),Make(sword,1),Make(product,5));
            var me=f.Account.Selected! with {Level=100};
            me=me with {Gameplay=me.Gameplay with {ExpertJob=LocalExpertJobState.Empty with {Job=job,Grade=job==1?1:0,Endurance=job==1?300:0}}};
            using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,me,initial,default))
            {seed.Commit();await f.Reseed(seed.ProposedAccount);}
            var tool=f.Assets.Items.Single(x=>x.Template.TemplateId==toolId);
            var source=LocalItemRules.All(f.Assets).Single(x=>x.Location==0&&x.Template.TemplateId==sword&&x.Attributes.QualitySeed==1000);
            var stack=f.Assets.Items.Single(x=>x.Template.TemplateId==product);
            var before=f.Assets;
            var command=new LocalExpertCommand(LocalExpertAction.Extract){Slot=tool.Slot,Slots=[source.Slot],ExtractionJob=job};
            var planner=new LocalExpertJobPlanner(catalog,craft,Template,(_,_)=>{});
            var locked=before with {Items=before.Items.Replace(tool,tool with {Attributes=tool.Attributes with {Locked=true}})};
            Check.Throws<LocalExpertException>(()=>planner.Plan(f.Account,me,locked,command));
            Check.Throws<LocalExpertException>(()=>planner.Plan(f.Account,me,before,command with {Slots=[source.Slot,source.Slot]}));
            if(job==1)
            {
                // 注入稀有装备的售价、品级与等级，使用当前 PVF 原表验证分母以及两个互斥奖励组。
                foreach(bool big in new[]{true,false})
                {
                    var rules=new LocalExpertJobPlanner(new RareEquipment(catalog),craft,Template,(_,_)=>{},new ExtractionRandom(big));
                    var gains=rules.Plan(f.Account,me,before,command).Result.Rewards;
                    Check.True(gains.Length==2&&gains.Single(x=>x.Template==3227).Granted==3);
                    Check.True(gains.Single(x=>x.Template==(big?2610039u:3166u)).Granted==(big?2u:10u));
                }
            }
            async Task<RouteResult> Send(byte requested,ushort seq)
            {
                f.Frames.Clear();
                var body=new PacketWriter().U8(requested).U16(tool.Slot).U8(0).U16(source.Slot).Bytes();
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,408,seq,body),
                    TransportKind.Game,PacketDirection.ClientToServer);
                return await handler.HandleAsync(packet,f.Context,default);
            }
            Check.Equal("LocalExpertJobRejected",(await Send(job==1?(byte)2:(byte)1,9)).Outcome);
            if(job==1)
            {
                void Sql(string sql)
                {
                    using var db=new SqliteConnection($"Data Source={f.Path};Pooling=False");db.Open();
                    using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
                }
                Sql("CREATE TRIGGER reject_extract BEFORE UPDATE ON native_character_doc BEGIN SELECT RAISE(ABORT,'rollback'); END");
                await Send(job,10);Check.True(f.Frames[0].Body[0]==0);
                Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
                Sql("DROP TRIGGER reject_extract");
            }
            var result=await Send(job,10);
            Check.True(result.Outcome=="LocalExpertJobApplied",result.Outcome+" "+result.Detail);
            Check.True(f.Frames.Select(x=>x.Opcode).Take(4).SequenceEqual(new ushort[]{408,13,205,2}));
            uint received=job==4?2u:1u;
            Check.Bytes(new PacketWriter().U8(1).U8(0).U16(source.Slot).U8(1).U16(stack.Slot)
                .U32(product).U32(received).Bytes(),f.Frames[0].Body);
            Check.True(LocalItemRules.Same(tool,f.Assets.Items.Single(x=>x.InstanceId==tool.InstanceId))
                &&f.Assets.Items.Single(x=>x.InstanceId==stack.InstanceId).Count==5+received
                &&LocalItemRules.All(f.Assets).All(x=>x.InstanceId!=source.InstanceId));
            Check.Equal(1,LocalExpertJobRules.State(f.Account.Selected!.Gameplay).Experience);
            Check.Equal("LocalExpertJobReplay",(await Send(job,10)).Outcome);
            Check.True(f.Frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{408,13}));
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        }
    }
}
