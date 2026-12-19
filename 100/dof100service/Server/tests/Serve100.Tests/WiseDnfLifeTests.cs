using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class WiseDnfLifeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("WiseDnfLife event 2585 request kinds snapshots and persisted daily reward",Run);
    }
    private static readonly LocalItemTemplate Reward=
        new(LocalWiseDnfLifeRules.DailyLoginTemplate,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('A',64))
        {AccountCommonInventory=true};
    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==LocalWiseDnfLifeRules.DailyLoginTemplate?Reward:null;
    }
    private sealed class CharacterTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    private static async Task Run()
    {
        var open=Convert.FromHexString("0700000000000000E1C774612A03000000030000000000000000000000000000");
        var daily=Convert.FromHexString("801FF80F00000000EB5A4C400102000000000000000000000000000000000000");
        var level=Convert.FromHexString("0000D52000000000EB5A4C400101000000010000000000000000000000000000");
        var finish=Convert.FromHexString("A0D89304000000001E8CD9440103000000000000000000000000000000000000");
        Check.Equal(LocalWiseDnfLifeAction.Open,LocalWiseDnfLifeRules.Read(open));
        Check.Equal(LocalWiseDnfLifeAction.DailyLogin,LocalWiseDnfLifeRules.Read(daily));
        Check.Equal(LocalWiseDnfLifeAction.LevelGift,LocalWiseDnfLifeRules.Read(level));
        Check.Equal(LocalWiseDnfLifeAction.Finish,LocalWiseDnfLifeRules.Read(finish));
        Check.Equal(LocalWiseDnfLifeAction.Standard,LocalWiseDnfLifeRules.Read(Convert.FromHexString("AC00000000000000D5EC45400104000000000000000000000000000000000000")));
        Check.Equal(LocalWiseDnfLifeAction.Standard,LocalWiseDnfLifeRules.Read(new byte[31]));

        var baseline=LocalWiseDnfLifeModule.State(0,1234567);
        Check.Equal(376,baseline.Length);Check.Equal(1234567u,BitConverter.ToUInt32(baseline,105));Check.Equal((byte)1,baseline[129]);
        var opened=LocalWiseDnfLifeModule.State(LocalWiseDnfLifeRules.OpenFlag,1234567);
        Check.Equal((byte)100,opened[129]);Check.Equal((byte)100,opened[169]);Check.Equal((byte)144,opened[225]);Check.Equal((byte)8,opened[357]);
        var claimed=LocalWiseDnfLifeModule.State(LocalWiseDnfLifeRules.OpenFlag|LocalWiseDnfLifeRules.DailyFlag,1234567);
        Check.Equal((byte)10,claimed[1]);Check.Equal((byte)10,claimed[109]);Check.Equal((byte)1,claimed[117]);Check.Equal((byte)117,claimed[129]);Check.Equal((byte)161,claimed[225]);
        var all=LocalWiseDnfLifeModule.State(15,1234567);
        Check.Equal((byte)1,all[5]);Check.Equal((byte)123,all[129]);Check.Equal((byte)167,all[225]);Check.Equal((byte)1,all[362]);Check.Equal((byte)9,all[357]);

        string path=Path.Combine(Program.Work,"wise-dnf-life-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(8,new LocalWiseDnfLifeExecutor(store,new Templates(),
            new LocalEntryExecutor(store,new CharacterTemplates())));
        foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"畅玩验收"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()})await session.SubmitAsync(command);
        var openedResult=await session.SubmitAsync(new LocalWiseDnfLifeCommand(open));
        Check.Equal("Changed",openedResult.Status);
        Check.Equal(LocalWiseDnfLifeRules.OpenFlag,((LocalWiseDnfLifeOutcome)openedResult.Outcome!).Flags);
        var first=await session.SubmitAsync(new LocalWiseDnfLifeCommand(daily));
        Check.True(first.Status=="Changed","daily outcome="+first.Status+" reason="+((LocalWiseDnfLifeOutcome)first.Outcome!).Reason);
        var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(assets.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
        var granted=LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==LocalWiseDnfLifeRules.DailyLoginTemplate);
        Check.Equal(5u,granted.Count);Check.Equal((byte)45,granted.Location);Check.Equal((ushort)0,granted.Slot);
        var replay=await session.SubmitAsync(new LocalWiseDnfLifeCommand(daily));
        Check.Equal("Replay",replay.Status);
        var after=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(assets.Receipts.Count,after.Receipts.Count);
        Check.Equal(5u,LocalItemRules.All(after).Single(row=>row.Template.TemplateId==LocalWiseDnfLifeRules.DailyLoginTemplate).Count);
        var second=await session.SubmitAsync(new LocalWiseDnfLifeCommand(level));
        Check.Equal("Changed",second.Status);Check.Equal((byte)7,((LocalWiseDnfLifeOutcome)second.Outcome!).Flags);
        var third=await session.SubmitAsync(new LocalWiseDnfLifeCommand(finish));
        Check.Equal("Changed",third.Status);Check.Equal((byte)15,((LocalWiseDnfLifeOutcome)third.Outcome!).Flags);

        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var persisted=await store.ReadAssetsAsync(account,default);
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.OpenKey));
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.DailyKey));
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.LevelKey));
        Check.True(persisted.Receipts.ContainsKey(LocalWiseDnfLifeRules.FinishKey));
        Check.Equal(5u,LocalItemRules.All(persisted).Single(row=>row.Template.TemplateId==LocalWiseDnfLifeRules.DailyLoginTemplate).Count);
        Check.Equal(15,LocalWiseDnfLifeRules.Flags(persisted));
    }
}
