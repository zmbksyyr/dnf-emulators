using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task GameplayJsonMemoProof()
    {
        var (store,path,account)=await New("gameplay-json-memo",2);
        var assets=await store.ReadAssetsAsync(account,default);
        var profile=account.Selected!.Gameplay with {Initialized=true,
            Progression=account.Selected.Gameplay.Progression with {Hp=80,Mp=40},
            Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,
                Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1))};
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(1),new("memo-profile","source","result"));
        var saved=await Write(store,account,assets,next,profile);account=saved.Account;assets=saved.Assets;
        // An equally large but different cleared set must not reuse the old
        // bytes. Compare the actual stored text with the default serializer.
        foreach(var snapshot in new[]{profile with {Quests=profile.Quests with
            {Cleared=profile.Quests.Cleared.Remove(10000).Add(15000,1)}},profile})
        {
            using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Gameplay=snapshot},assets,default))
            {
                write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
            }
            using var db=Open(path);using var sql=db.CreateCommand();
            sql.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";
            sql.Parameters.AddWithValue("$id",account.Selected!.Id);
            var stored=(string)sql.ExecuteScalar()!;
            Check.Equal(JsonSerializer.Serialize(snapshot),stored);
            using var document=JsonDocument.Parse(stored);
            Check.Equal(JsonSerializer.Serialize(snapshot.Quests.Cleared),
                document.RootElement.GetProperty("Quests").GetProperty("Cleared").GetRawText());
        }
        var first=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var again=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True(first.Characters.Zip(again.Characters).All(pair=>ReferenceEquals(pair.First.Gameplay,pair.Second.Gameplay)));
        var proposed=account.Selected!.Gameplay with {Progression=profile.Progression with {Hp=79}};
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,assets,account.Selected with {Gameplay=proposed},assets,default))
            Check.Equal(79U,abandoned.ProposedAccount.Selected!.Gameplay.Progression.Hp);
        var restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(80U,restored.Selected!.Gameplay.Progression.Hp);
        Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
        // Same owner/revision and same JSON length cannot authorize stale facts.
        string original=JsonSerializer.Serialize(profile),changed=JsonSerializer.Serialize(proposed);
        Check.Equal(original.Length,changed.Length);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="UPDATE local_entry_characters SET gameplay_json=$json WHERE id=$id";sql.Parameters.AddWithValue("$id",account.Selected.Id);sql.Parameters.AddWithValue("$json",changed);sql.ExecuteNonQuery();}
        restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(79U,restored.Selected!.Gameplay.Progression.Hp);
        Check.True(ReferenceEquals(first.Characters[1].Gameplay,restored.Characters[1].Gameplay));
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected,assets,default);});
        // Above the memo budget, opaque root content still survives normally.
        string large=changed[..^1]+",\"OpaqueMemoFixture\":\""+new string('Z',600000)+"\"}";
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="UPDATE local_entry_characters SET gameplay_json=$json WHERE id=$id";sql.Parameters.AddWithValue("$id",account.Selected.Id);sql.Parameters.AddWithValue("$json",large);sql.ExecuteNonQuery();}
        restored=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var before=await store.ReadAssetsAsync(restored,default);
        var final=await Write(store,restored,before,LocalAssetMutations.PlanChange(restored,before,[],[],new(1),new("large-profile","source","result")));
        Check.True(LocalItemRules.SameAssets(final.Assets,await new Serve100.Infrastructure.Storage.SqliteStateStore(path).ReadAssetsAsync(final.Account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="SELECT length(json_extract(gameplay_json,'$.OpaqueMemoFixture')) FROM local_entry_characters WHERE id=$id";sql.Parameters.AddWithValue("$id",account.Selected.Id);Check.Equal(600000L,(long)sql.ExecuteScalar()!);}
    }
}
