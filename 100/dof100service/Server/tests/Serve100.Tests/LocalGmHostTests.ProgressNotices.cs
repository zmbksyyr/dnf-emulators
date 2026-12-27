using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ProgressNotices()
    {
        var policy=new LocalGmPolicy([]);
        await using var h=await Harness.New("progress-notices",policy);
        using var socket=await h.Connect();
        using var service=new LocalGmOperatorService(Path.Combine(Program.Work,"progress-notices"),policy,NullLogger<LocalGmOperatorService>.Instance,
            route:h.Server.GameRoute);
        service.Register(h.Owner);
        await service.StartAsync(default);
        try
        {
            async Task Publish(LocalCharacter hero)
            {
                h.Fixture.Account=h.Fixture.Account with {Selected=hero,Characters=[hero]};
                await h.Owner.SubmitAsync(new BootstrapSeed());
            }
            var start=h.Fixture.Account.Selected!;
            var first=start with {Name="勇士",Level=99,Gameplay=start.Gameplay with
                {Progression=start.Gameplay.Progression with {GrowType=0x11}}};
            await Publish(first);
            // 切换至已经满级的角色、直接修改阶段但没有完成任务时都不播报。
            await Publish(first with {Id=checked((ushort)(first.Id+1)),Level=100});
            await Publish(first);
            await Publish(first with {Gameplay=first.Gameplay with
                {Progression=first.Gameplay.Progression with {GrowType=0x21}}});
            await Publish(first);
            await NoReply(socket);

            var capped=first with {Level=100};
            await Publish(capped);
            await Publish(capped with {Revision=capped.Revision+1});
            Check.Bytes([6,4,0,0,0,0xd3,0xc2,0xca,0xbf],(await LocalEntryTests.ReadExpected(socket,0,86,0)).Body);
            LocalQuestDefinition quest=new(4929,LocalQuestKind.MeetNpc,-1,[],"TEST",75,100,0,1,-1,
                "achievement",0,[],[],[],[],[],[],[],[],new(0,1,2)){AdvancementChain=3};
            var awakened=LocalQuestsRules.MarkCompleted(capped,quest);
            await Publish(awakened);
            await Publish(awakened with {Revision=awakened.Revision+2});
            Check.Bytes([20,4,0,0,0,0xd3,0xc2,0xca,0xbf],(await LocalEntryTests.ReadExpected(socket,0,86,0)).Body);
            await NoReply(socket);
        }
        finally{await service.StopAsync(default);}
    }
}
