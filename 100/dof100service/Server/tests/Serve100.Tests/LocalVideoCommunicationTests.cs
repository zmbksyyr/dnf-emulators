using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalVideoCommunicationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Video communication whitelist binds quest connection target NPC and resource shape",SyntheticWhitelist);
        yield return("Video communication actual PVF keeps only the two mainline remote-meet calls",ActualResources);
    }

    // 合成资源：epic 主线 MeetNpc，单行目标 NPC + 单个前置任务（资源形状与真实
    // 3734/3741 一致，便于逐项做负例）。
    private static LocalQuestDefinition Call(ushort id,int npc,ushort previous)=>LocalQuestCatalog.Parse(id,$"""
        [grade]
        `[epic]`
        [job]
        `[all]`
        [level]
        44 255
        [type]
        `[meet npc]`
        [sub type]
        -1
        [int data]
        {npc}
        [/int data]
        [pre required quest]
        {previous}
        [/pre required quest]
        """);

    private static Task SyntheticWhitelist()
    {
        var call=Call(3734,2000,3733);
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(call));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(Call(3741,2001,3740)));
        // 目标 NPC 与任务连接（前置）必须成对精确匹配：串号、换前置、换任务号都拒绝。
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2001,3733)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3741,2000,3740)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3734,2000,3740)));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(Call(3735,2000,3733)));
        // 即使任务号/NPC 对得上，资源形状不符也不认（避免未来同形状任务被通信器代完成）。
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Grade="side"}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Parent=1}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Subtype=0}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Kind=LocalQuestKind.SeekAndMeetNpc}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Data=ImmutableArray.Create(2000,2001)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Materials=ImmutableArray.Create(new LocalQuestItemRequirement(3033,1))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Rewards=ImmutableArray.Create(new LocalQuestItemRequirement(3033,1))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Children=ImmutableArray.Create((ushort)3758)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {DestinationDungeons=ImmutableArray.Create(80)}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {Required=ImmutableArray.Create(ImmutableArray.Create((ushort)3733,(ushort)3732))}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(call with {UnsupportedReason="unsupported"}));
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(null));
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare([3734,3741]);
        var melvin=quests.Get(3734)!;var princess=quests.Get(3741)!;
        Check.True(melvin.UnsupportedReason is null&&princess.UnsupportedReason is null);
        Check.True(melvin.Kind==LocalQuestKind.MeetNpc&&princess.Kind==LocalQuestKind.MeetNpc);
        Check.True(melvin is {Grade:"epic",Parent:0,Subtype:-1});
        Check.True(melvin.Data.SequenceEqual(new[]{2000})&&princess.Data.SequenceEqual(new[]{2001}));
        Check.True(melvin.Required.Length==1&&melvin.Required[0].SequenceEqual(new ushort[]{3733}));
        Check.True(princess.Required.Length==1&&princess.Required[0].SequenceEqual(new ushort[]{3740}));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(melvin));
        Check.True(LocalVideoCommunicationModule.IsVideoCallQuest(princess));
        // 真实 PVF 任务一旦目标 NPC 不符也不认：白名单不依赖“形状巧合”。
        Check.True(!LocalVideoCommunicationModule.IsVideoCallQuest(melvin with {Data=ImmutableArray.Create(2001)}));
        return Task.CompletedTask;
    }
}