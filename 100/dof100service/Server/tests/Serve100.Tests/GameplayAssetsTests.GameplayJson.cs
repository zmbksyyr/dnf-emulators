using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static string GameplayJson(string path,ushort character)
    {
        using var db=Open(path);using var command=db.CreateCommand();
        command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";
        command.Parameters.AddWithValue("$id",character);return (string)command.ExecuteScalar()!;
    }
    private static void PutGameplayJson(string path,ushort character,string json)
    {
        using var db=Open(path);using var command=db.CreateCommand();
        command.CommandText="UPDATE local_entry_characters SET gameplay_json=$json WHERE id=$id";
        command.Parameters.AddWithValue("$json",json);command.Parameters.AddWithValue("$id",character);command.ExecuteNonQuery();
    }
    private static void AssertUnknownRoot(string json)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        Check.True(root.TryGetProperty("LegacyAssetExtension",out var legacy),"Inventory save erased an unknown persisted gameplay field");
        Check.Equal("保留原始事实",legacy.GetProperty("note").GetString());
        Check.Equal("18446744073709551615",legacy.GetProperty("large").GetRawText());
        Check.Equal(JsonValueKind.Null,root.GetProperty("UnrecognizedNull").ValueKind);
        Check.Equal(JsonValueKind.False,root.GetProperty("UnrecognizedFlag").ValueKind);
        Check.True(!root.TryGetProperty("CharacterRename",out _),"Known omitted state was treated as an unknown extension");
    }
    private static string SeedGameplayExtensions(string path,ushort character)
    {
        var root=System.Text.Json.Nodes.JsonNode.Parse(GameplayJson(path,character))!.AsObject();
        root["LegacyAssetExtension"]=System.Text.Json.Nodes.JsonNode.Parse("""{"note":"保留原始事实","large":18446744073709551615,"nested":[null,false,{"UID":"preserved-fixture"}]}""");
        root["UnrecognizedNull"]=null;root["UnrecognizedFlag"]=false;root["CharacterRename"]=null;
        PutGameplayJson(path,character,root.ToJsonString());return GameplayJson(path,character);
    }
    private static async Task GameplayUnknownRoot()
    {
        var (store,path,account)=await New("unknown-root");var before=await store.ReadAssetsAsync(account,default);
        var initial=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,4,new(0,0))));
        account=initial.Account;before=initial.Assets;ushort character=account.Selected!.Id;
        string original=SeedGameplayExtensions(path,character);
        // Typed loading currently accepts these persisted extensions; it must be read-only.
        before=await store.ReadAssetsAsync(account,default);Check.Equal(original,GameplayJson(path,character));
        var item=before.Items.Single();var plan=LocalAssetsRules.Plan(account,before,Move(item,2,0,item.Count)).Next;
        using(var abandoned=await store.PrepareAssetsAsync(account,before,plan,default)){}
        Check.Equal(original,GameplayJson(path,character));
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="CREATE TRIGGER reject_json_move BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'isolated move fault'); END";command.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await store.PrepareAssetsAsync(account,before,plan,default);});
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="DROP TRIGGER reject_json_move";command.ExecuteNonQuery();}
        Check.Equal(original,GameplayJson(path,character));Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var write=await store.PrepareAssetsAsync(account,before,plan,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        AssertUnknownRoot(GameplayJson(path,character));
        var reloaded=new SqliteStateStore(path);LocalAccountSnapshot login;
        using(var write=await reloaded.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();login=write.Proposed;}
        using(var select=await reloaded.PrepareSaveAsync(login,login with {Phase=LocalEntryPhase.TownReady,Selected=login.Characters[0]},false,default))
        {select.Commit();account=select.Proposed;}
        var restored=await reloaded.ReadAssetsAsync(account,default);
        Check.Equal(item.InstanceId,restored.Items.Single().InstanceId);Check.Equal((byte)2,restored.Items.Single().Location);
        var reward=LocalAssetsRules.PlanChange(account,restored,[],[],new(3),new("json-extension-reward","input","result"));
        await Write(reloaded,account,restored,reward);
        AssertUnknownRoot(GameplayJson(path,character));
    }
    private static async Task GameplayKnownReplacement()
    {
        var (store,path,account)=await New("known-json-root");var before=await store.ReadAssetsAsync(account,default);
        var active=account.Selected!.Gameplay with {Quests=LocalQuestState.Empty with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(17,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))}};
        var added=await Write(store,account,before,before,active);account=added.Account;before=added.Assets;
        SeedGameplayExtensions(path,account.Selected!.Id);
        var completed=account.Selected.Gameplay with {Quests=account.Selected.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty,Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(17,1)}};
        var saved=await Write(store,account,before,before,completed);
        string json=GameplayJson(path,account.Selected.Id);AssertUnknownRoot(json);
        using var document=JsonDocument.Parse(json);var quests=document.RootElement.GetProperty("Quests");
        Check.True(!quests.GetProperty("Active").TryGetProperty("17",out _));Check.Equal(1,quests.GetProperty("Cleared").GetProperty("17").GetInt32());
        var restored=await store.ReadLocalEntryAsync(saved.Account.OwnerGuid,saved.Account.Epoch,default);
        Check.True(!restored.Selected!.Gameplay.Quests.Active.ContainsKey(17));Check.Equal((byte)1,restored.Selected.Gameplay.Quests.Cleared[17]);
    }
}
