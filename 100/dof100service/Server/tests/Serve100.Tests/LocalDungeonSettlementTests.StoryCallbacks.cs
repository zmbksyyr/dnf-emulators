using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StoryTownMaterialNpcs()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var towns=new LocalTownRoutes(pvf);
        var f=await StoryActor(40,1,100,3156,3616,3697,3710,3762);
        var actor=f.Account.Selected!;
        // 以 QST 的会面目标核对本机城镇表，涵盖普通、子任务、分支和跨阶段 NPC。
        foreach(var (id,town,area) in new (ushort,ushort,ushort)[]{
            (3173,40,3),(3193,40,2),(3269,40,1),(3345,40,1),(3451,46,2),(3509,39,2),
            (3515,40,1),(3541,6,0),(3610,42,2),(3620,11,0),(3622,11,0),(3652,38,0),
            (3663,40,2),(3674,11,0),(3680,40,1),(3681,11,1),(3684,39,0),(3730,14,1),
            (3763,14,0),(3764,14,0),(4852,22,1),(4853,22,3),(4854,22,4),(5943,54,1)})
        {
            var q=quests.Get(id)!;
            Check.True(LocalQuestsRules.TownMaterialNpc(q) is {} npc
                &&towns.HasQuestNpc(actor with {Town=town,Area=area},npc)
                &&!towns.HasQuestNpc(actor with {Town=38,Area=1},npc),$"Town NPC for quest {id}");
        }
        foreach(ushort id in new ushort[]{3634,3688,6420})
            Check.True(LocalQuestsRules.TownMaterialNpc(quests.Get(id)!) is null);

        var items=new LocalPvfItemTemplates(pvf);items.Prepare([3150,3020,3033,3034,3035,3036]);
        foreach(var (id,town,area,x,y) in new (ushort,ushort,ushort,ushort,ushort)[]{
            (3680,40,1,1557,149),(3763,14,0,1185,155)})
        {
            var q=quests.Get(id)!;
            var parent=LocalQuestsRules.Accept(actor,f.Assets,quests.Get(q.Parent)!,quests);
            var active=LocalQuestsRules.Accept(parent,f.Assets,q,quests) with {Town=town,Area=area,X=x,Y=y};
            var grants=q.Materials.Select(row=>LocalGiftBoxRules.Grant(items.Get(row.Template)!,row.Count,DateTimeOffset.UtcNow)).ToArray();
            var shortBag=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grants[..^1]);
            Check.True(LocalQuestsModule.NearbyHandIn(active,shortBag,quests,towns) is null);
            var bag=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grants);
            Check.True(LocalQuestsModule.NearbyHandIn(active with {X=50},bag,quests,towns) is null);
            var away=active with {Town=38,Area=1};
            foreach(byte trigger in new byte[]{0,0x10,0x20})
            {
                var echo=LocalQuestsRules.Trigger(away,bag,q,trigger,0,quests,hasExplicitTrigger:trigger!=0,towns:towns);
                Check.True(!echo.Gameplay.Quests.Active[id].NpcMet);
                Check.Equal(512u,LocalQuestsRules.Remaining(echo,bag,q,quests));
            }
            var meeting=LocalQuestsModule.NearbyHandIn(active,bag,quests,towns);
            Check.True(meeting is {Trigger:0x10,HasExplicitTrigger:true}&&meeting.Id==id,$"Missing nearby callback for {id}");
            var met=LocalQuestsRules.Trigger(active,bag,q,meeting!.Trigger,0,quests,hasExplicitTrigger:true,towns:towns);
            Check.Equal(0u,LocalQuestsRules.Remaining(met,bag,q,quests));
            Check.True(LocalQuestsModule.NearbyHandIn(met,bag,quests,towns) is null);
            Check.True(!met.Gameplay.Quests.Cleared.ContainsKey(id)&&!met.Gameplay.Quests.Cleared.ContainsKey(q.Parent));
            Check.Equal(q.Materials.Length,LocalQuestsRules.Materials(bag,q).Length);
        }
    }

    private static async Task EarlyStoryMaterials()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var towns=new LocalTownRoutes(pvf);
        var items=new LocalPvfItemTemplates(pvf);
        items.Prepare([10164787,10164789,10165043,10165054,10164786,10164765,10165046,10164754,10164764,3037,10164820]);
        foreach(var (id,town,area,source,token,count) in new (ushort,ushort,ushort,ushort,uint,uint)[]{
            (3173,40,0,3169,10164787,1),(3182,40,2,3178,10165043,1),(3193,40,2,3182,10165054,1),
            (3610,42,2,3226,10164786,1),(3269,40,1,3268,10164765,1),(5149,41,0,3270,10165046,3),
            (3345,40,1,3344,10164754,1),(3426,40,1,3346,10164764,1)})
        {
            var q=quests.Get(id)!;
            var root=q.Parent==0?q:quests.Get(q.Parent)!;
            var flags=root.Required.SelectMany(r=>r).Concat(q.Required.SelectMany(r=>r))
                .Concat(root.Children.TakeWhile(child=>child!=id)).Append(source).ToHashSet();
            if(id==3173)flags.UnionWith([3170,3171,3172]);
            if(id==3182)flags.Add(3181);
            var f=await StoryActor(town,area,q.MinimumLevel,flags.ToArray());
            var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
                items.Get,new FoundationExecutor(),towns);
            async Task<LocalGameplayOutcome> Send(SessionCommand cmd,LocalGameplayStatus expected)
            {
                var o=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(cmd,f.Context,default)).Outcome!;
                Check.True(o.Result==expected,$"{id} {cmd}: {o.Status} {o.Reason}");
                return o;
            }
            var accepted=await Send(new LocalQuestAcceptCommand(root.Id),LocalGameplayStatus.Accepted);
            Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(id),$"{id} not attached");
            Check.True(accepted.QuestItemsChanged,$"{id} missing quest item update");
            Check.True(!(await Send(new LocalQuestAcceptCommand(root.Id),LocalGameplayStatus.Accepted)).QuestItemsChanged);
            Check.Equal(count,f.Assets.Items.Single(i=>i.Template.TemplateId==token).Count);
            if(id==3173)Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10164789).Count);
            if(id==3182)
            {
                Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==3037));
                await Send(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Rejected);
                continue;
            }
            if(q.Kind==LocalQuestKind.SeekAndMeetNpc)
            {
                var room=f.Account.Selected! with {Town=38,Area=1};
                var echo=LocalQuestsRules.Trigger(room,f.Assets,q,0x10,0,quests,hasExplicitTrigger:true,towns:towns);
                Check.True(!echo.Gameplay.Quests.Active[id].NpcMet);
                Check.Equal(512u,LocalQuestsRules.Remaining(echo,f.Assets,q,quests));
                var met=await Send(new LocalQuestTriggerCommand(id,0x10,0){HasExplicitTrigger=true},LocalGameplayStatus.Progressed);
                Check.True(met.Remaining==0,$"{id} NPC {q.Data[^1]} was not found at {town}/{area}");
            }
            await Send(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==token));
        }
    }

    private static async Task StoryNpcCallbacks()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        _=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).Routes([]).ToArray();
        var probe=BodyProbes.For(33)!;
        LocalQuestTriggerDto ReadCallback(byte[] body)
        {
            // Exercise the same shortest-accepted-length search as the native transport.
            var frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,33,1,body);
            var packet=NativeGameCodec.LengthCandidates(frame)
                .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer))
                .First(probe.Accepts);
            return LocalQuestsPackets.ReadTrigger(packet.Body);
        }

        var handIns=quests.All.Where(q=>q is {Kind:LocalQuestKind.SeekAndMeetNpc,UnsupportedReason:null}).ToArray();
        Check.True(handIns.Length>=27,$"Only {handIns.Length} PVF NPC hand-ins were tested");
        foreach(var quest in handIns)
        {
            ushort id=quest.Id;
            foreach(byte trigger in new byte[]{0x10,0x20})
            {
                var dto=ReadCallback([33,0,(byte)id,(byte)(id>>8),trigger,0,0,0]);
                Check.True(dto.Id==id&&dto.HasExplicitTrigger&&dto.Trigger==trigger&&dto.Increment==0,
                    $"Quest {id} trigger {trigger:X2} parsed as {dto}");
            }
            var plain=ReadCallback([33,0,(byte)id,(byte)(id>>8),0,0]);
            Check.True(plain.Id==id&&plain is {HasExplicitTrigger:false,Trigger:0,Increment:0});
        }
        foreach(var (id,trigger) in new (ushort,byte)[]{(3157,0x10),(3157,0x40),(2672,0x20),(2674,0x40),
            (6170,0x10),(12122,0x10),(12122,0x20)})
        {
            var dto=ReadCallback([33,0,(byte)id,(byte)(id>>8),trigger,0,0,0]);
            Check.True(dto.Id==id&&dto.HasExplicitTrigger&&dto.Trigger==trigger&&dto.Increment==0,$"{id} {dto}");
        }
        Check.Equal(LocalQuestKind.Cinematic,quests.Get(3158)!.Kind);
        foreach(byte increment in new byte[]{0,0x10,0x20})
        {
            var movie=ReadCallback([33,0,0x56,0x0c,increment,0,0,0]);
            Check.True(movie is {Id:3158,HasExplicitTrigger:false,Trigger:0}&&movie.Increment==increment);
        }

        // 莎兰的建议，西海岸魔法公会。只完成 3192，不从 3182 补领结晶。
        Check.True(quests.Get(3193) is {Kind:LocalQuestKind.SeekAndMeetNpc,Data:[10165054,1,12]});
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([10165054]);
        var towns=new LocalTownRoutes(pvf);
        var callback=ReadCallback(Convert.FromHexString("2100790C10000000"));
        Check.True(callback is {Id:3193,HasExplicitTrigger:true,Trigger:0x10,Increment:0});
        var meet=new LocalQuestTriggerCommand(callback.Id,callback.Trigger,callback.Increment){HasExplicitTrigger=callback.HasExplicitTrigger};
        foreach(bool hasCrystal in new[]{false,true})
        {
            var f=await StoryActor(40,2,95,3192);
            if(hasCrystal)
            {
                var bag=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(items.Get(10165054)!,1,DateTimeOffset.UtcNow));
                using var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,bag,default);
                save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;
            }
            var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor(),towns);
            async Task<LocalGameplayOutcome> Quest(SessionCommand command,LocalGameplayStatus expected)
            {
                var outcome=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
                Check.True(outcome.Result==expected,$"{command} expected {expected}, got {outcome.Result} {outcome.Reason}");
                return outcome;
            }
            var accepted=await Quest(new LocalQuestAcceptCommand(3193),LocalGameplayStatus.Accepted);
            Check.Equal(hasCrystal?512u:513u,accepted.Remaining);
            var complete=new LocalQuestCompleteCommand(3193);
            await Quest(complete,LocalGameplayStatus.Rejected);
            if(!hasCrystal)
            {
                await Quest(meet,LocalGameplayStatus.Rejected);
                Check.True(!f.Account.Selected!.Gameplay.Quests.Active[3193].NpcMet);
                Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==10165054));
                continue;
            }
            await Quest(meet with {Increment=1},LocalGameplayStatus.Rejected);
            Check.Equal(0u,(await Quest(meet,LocalGameplayStatus.Progressed)).Remaining);
            Check.True(f.Account.Selected!.Gameplay.Quests.Active[3193].NpcMet);
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10165054).Count);
            await Quest(complete,LocalGameplayStatus.Completed);
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(3193));
            Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==10165054));
            var revision=f.Assets.Revision;
            var gold=f.Assets.Gold;
            await Quest(complete,LocalGameplayStatus.Completed);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);
            Check.Equal(revision,saved.Revision);
            Check.Equal(gold,saved.Gold);
            Check.True(!saved.Items.Any(i=>i.Template.TemplateId==10165054));
        }
    }
}
