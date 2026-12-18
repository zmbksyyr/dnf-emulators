using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private static async Task NativeProtection()
    {
        var source=await LocalGmGameTests.New("native-protection");
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,1,new('A',64));
        LocalItemAsset Stack(ushort slot)=>new(Guid.Empty,template,1,0,slot,new(0,0),[..new byte[119]],[]);
        await source.Save(source.Account.Selected!,source.Assets with {Items=[Stack(66),Stack(68),Stack(70)]});
        var protectedItem=source.Assets.Items.Single(row=>row.Slot==66);
        var pinned=source.Assets.Items.Single(row=>row.Slot==68);
        var free=source.Assets.Items.Single(row=>row.Slot==70);
        string path=Path.Combine(Program.Work,"native-protection-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        object? Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=text;return command.ExecuteScalar();
        }
        Sql("""
            INSERT INTO native_item_protection(character_id,list,slot,template,instance,state,unlock_at,sort_lock)
            SELECT character_id,list,slot,CASE WHEN slot=70 THEN template+1 ELSE template END,'native-'||slot,
                   CASE WHEN slot=68 THEN 0 ELSE 1 END,0,CASE WHEN slot=68 THEN 1 ELSE 0 END
            FROM native_item WHERE list=0 AND slot IN (66,68,70)
            """);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))
        {login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        Check.True(before.Items.Single(i=>i.InstanceId==protectedItem.InstanceId).Attributes is {Locked:true,NativeLockOverlay:true});
        Check.True(before.Items.Single(i=>i.InstanceId==pinned.InstanceId).Attributes is {Locked:false,NativeSortLocked:true});
        Check.True(!before.Items.Single(i=>i.InstanceId==free.InstanceId).Attributes.PinnedForSort);
        var sorted=LocalInventorySortRules.Plan(account,before,new(2,0));
        Check.Equal((ushort)65,sorted.Items.Single(i=>i.InstanceId==free.InstanceId).Slot);
        Check.Equal((ushort)66,sorted.Items.Single(i=>i.InstanceId==protectedItem.InstanceId).Slot);
        Check.Equal((ushort)68,sorted.Items.Single(i=>i.InstanceId==pinned.InstanceId).Slot);
        Check.Equal(0L,(long)Sql("SELECT count(*) FROM native_item_growth WHERE cargo_locked<>0")!);
        Check.Equal(0L,(long)Sql("SELECT count(*) FROM s9a1_local_item_assets WHERE json_extract(attributes_json,'$.Locked')<>0")!);
        Sql("DELETE FROM native_item_protection");
        var clear=await store.ReadAssetsAsync(account,default);
        Check.True(clear.Items.All(i=>!i.Attributes.PinnedForSort));
    }
}
