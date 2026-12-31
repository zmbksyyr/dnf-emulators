using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StoryTownNpcVisibility()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(pvf);
        bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);quests.Prepare();}
        finally{ResourcePins.Strict=strict;}
        var towns=new LocalTownRoutes(pvf);
        var push=NativeFinishedTemplates.AfterTownLoading.Single(p=>p.Opcode==342);
        var owner=Guid.NewGuid();
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            Check.True(quests.All.Where(q=>q.IllustratedMeeting).Select(q=>q.Id).SequenceEqual(new ushort[]{8717}),
                "Unexpected illustrated hand-ins: "+string.Join(',',quests.All.Where(q=>q.IllustratedMeeting).Select(q=>q.Id)));
            Check.True(quests.Get(12169)?.ConversationScene is null);
            var letter=await StoryActor(38,1,100);
            var executor=new LocalQuestsExecutor(letter.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
                _=>null,new FoundationExecutor(),towns);
            async Task<LocalGameplayOutcome> Send(SessionCommand command)
                =>(LocalGameplayOutcome)letter.Apply(await executor.ExecuteAsync(command,letter.Context,default)).Outcome!;
            var acceptedLetter=await Send(new LocalQuestAcceptCommand(8717));
            Check.True(acceptedLetter.Result==LocalGameplayStatus.Accepted,acceptedLetter.Reason??"Letter acceptance");
            var read=await Send(new LocalQuestTriggerCommand(8717,0,0));
            Check.True(read is {Result:LocalGameplayStatus.Progressed,QuestReply:LocalQuestReply.AckOnly,Remaining:0}
                &&letter.Account.Selected!.Gameplay.Quests.Active[8717].NpcMet,read.Reason??"Letter interrupted by quest projection");
            foreach(ushort id in new ushort[]{3867,3868,3869,3871,3872,3924})
            {
                var q=quests.Get(id)!;
                Check.True(q is {UnsupportedReason:null,ConversationScene:{Town:22,Area:3,HiddenBy:12154,VisibleByDefault:true}},
                    $"{id} missing faction NPC scene: {q?.UnsupportedReason}");
                var hero=TownRouteCatalogTests.Character(100,[12154]) with {Town=22,Area=3,X=1369,Y=223};
                var state=hero.Gameplay.Quests;
                var active=new LocalActiveQuest(q!.Hash,[1],[]);
                hero=hero with {Gameplay=hero.Gameplay with {Initialized=true,Quests=state with {Active=state.Active.Add(id,active)}}};
                var assets=new LocalAssetsSnapshot(owner,1,hero.Id,hero.Revision,[]);
                var away=hero with {Area=2};
                var packets=LocalQuestsModule.ScenePackets(away,hero,assets,null,quests);
                Check.True(packets is [{Opcode:561},{Opcode:561},{Opcode:21},{Opcode:342}]);
                Check.Bytes(LocalQuestsPackets.Active([]),packets[0].Body);
                Check.Bytes(LocalQuestsPackets.Active([new(id,1)]),packets[1].Body);
                Check.Bytes(LocalQuestsPackets.ClearedNative(LocalRaid.EntryFlags(hero,forQuestBook:true).Remove(12154),12423),packets[3].Body);
                Check.True(hero.Gameplay.Quests.Cleared[12154]!=0&&LocalQuestConversationScene.HiddenFlag(away,quests) is null);
                var stale=hero with {Gameplay=hero.Gameplay with {Quests=state with
                    {Active=state.Active.Add(id,active with {ObjectiveHash=new string('0',64)})}}};
                Check.True(LocalQuestsModule.ScenePackets(away,stale,assets,null,quests).Length==0);
            }
            foreach(ushort id in new ushort[]{12360,12366,12371})
            {
                var quest=quests.Get(id)!;
                Check.True(quest is {Kind:LocalQuestKind.MeetNpc,Data:[100000601],UnsupportedReason:null});
                Check.True(quest.ConversationScene is {Town:92,Area:0,HiddenBy:12422} scene
                    &&scene.ShowsOnAccept==(id==12366),$"{id} missing Chantri visibility rules");
                // 12360 的后继 12361 已经交过。暗殿骑士的两步走另一条线，12366 在接取时就显示欧贝斯。
                ushort[] cleared=id switch
                {
                    12360=>[12353,12354,12359,12361,12422],
                    12366=>[12363,12365,12422],
                    _=>[12363,12366,12370,12422]
                };
                var hero=TownRouteCatalogTests.Character(100,cleared) with {Town=92,Area=0,X=1482,Y=166};
                hero=hero with {Gameplay=hero.Gameplay with {Initialized=true}};
                if(id==12360)hero=hero with {Gameplay=hero.Gameplay with {Quests=hero.Gameplay.Quests with
                    {Cleared=hero.Gameplay.Quests.Cleared.SetItem(12422,1)}}};
                else hero=hero with {Job=11,Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {GrowType=2}}};
                var assets=new LocalAssetsSnapshot(owner,1,hero.Id,hero.Revision,[]);
                void CheckFlags(LocalCharacter actor,bool masked,bool refresh=false)
                {
                    var saved=actor.Gameplay.Quests.Cleared;
                    var flags=LocalRaid.EntryFlags(actor,forQuestBook:true);
                    var expected=LocalQuestsPackets.ClearedNative(masked?flags.Remove(12422):flags,12423);
                    var projected=LocalQuestsModule.NativeCleared(actor,channel:null,quests:quests);
                    Check.Bytes(expected,projected);
                    var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
                    Check.Bytes(expected,NativeFinishedModule.PushBody(push,account,quests:quests));
                    if(refresh)Check.Bytes(expected,LocalQuestsModule.ProjectionPackets(actor,assets,quests).Single(p=>p.Opcode==342).Body);
                    Check.True(saved==actor.Gameplay.Quests.Cleared&&saved[12422]==hero.Gameplay.Quests.Cleared[12422]
                        &&LocalRaid.EntryFlags(actor)[12422]==saved[12422]
                        &&LocalRaid.Eligible(LocalChannelKind.Ozma,actor),$"{id} visibility changed raid access or saved flags");
                }
                LocalCharacter Meet(LocalCharacter actor)=>LocalQuestsRules.Trigger(actor,assets,quest,0,0,quests,towns:towns);
                CheckFlags(hero,false);
                var accepted=LocalQuestsRules.Accept(hero,assets,quest,quests,towns);
                CheckFlags(accepted,true,true);
                var lobby=accepted with {Town=93,Area=0};
                var entering=LocalQuestsModule.ScenePackets(lobby,accepted,assets,null,quests);
                Check.True(entering is [{Opcode:561},{Opcode:561},{Opcode:21},{Opcode:342}]);
                Check.Bytes(LocalQuestsModule.NativeCleared(accepted,quests:quests),entering[3].Body);
                Check.Bytes(LocalQuestsModule.NativeCleared(lobby,quests:quests),
                    LocalQuestsModule.ScenePackets(accepted,lobby,assets,null,quests).Single().Body);
                Check.True(LocalQuestsModule.ScenePackets(accepted,accepted,assets,null,quests).Length==0);
                Check.True(LocalQuestsModule.ScenePackets(null,lobby,assets,null,quests).Length==0);
                Check.True(LocalQuestsModule.ScenePackets(lobby,accepted,assets,new(LocalChannelKind.Ozma),quests).Length==0);
                CheckFlags(lobby,false);
                Check.True(Meet(lobby)==lobby);
                var active=accepted.Gameplay.Quests.Active[id];
                Check.True(active is {Remaining:[1],NpcMet:false});
                var state=accepted.Gameplay.Quests;
                var stale=accepted with {Gameplay=accepted.Gameplay with {Quests=state with
                    {Active=state.Active.SetItem(id,active with {ObjectiveHash=new string('0',64)})}}};
                CheckFlags(stale,false);
                foreach(var away in new[]{accepted with {Area=1},accepted with {Town=80,Area=0}})
                {
                    CheckFlags(away,false);
                    Check.True(Meet(away)==away&&LocalQuestsRules.Remaining(away,assets,quest,quests)==1,$"{id} progressed outside Chantri");
                    CheckFlags(away with {Town=92,Area=0},true);
                }
                if(id==12360)
                {
                    // 两份独立的 [clear] [show] 来源。没有显示来源时不能单凭任务编号抹掉隐藏条件。
                    LocalCharacter Without(params ushort[] ids)=>accepted with {Gameplay=accepted.Gameplay with
                        {Quests=accepted.Gameplay.Quests with {Cleared=accepted.Gameplay.Quests.Cleared.RemoveRange(ids)}}};
                    CheckFlags(Without(12354),true);
                    CheckFlags(Without(12361),true);
                    CheckFlags(Without(12354,12361),false);
                }
                CheckFlags(LocalQuestsRules.Abandon(accepted,id,quests),false,true);
                var met=Meet(accepted);
                Check.True(met.Gameplay.Quests.Active[id] is {Remaining:[0],NpcMet:true}&&Meet(met)==met);
                var left=met with {Area=1};
                Check.True(Meet(left)==left);
                CheckFlags(left,false);
                CheckFlags(met,true,true);
                var completed=LocalQuestsRules.MarkCompleted(met,quest);
                Check.True(!completed.Gameplay.Quests.Active.ContainsKey(id)&&completed.Gameplay.Quests.Cleared[id]==1);
                CheckFlags(completed,false,true);
            }
        }
        finally{NativeGameCodec.Enabled=native;}
    }
}
