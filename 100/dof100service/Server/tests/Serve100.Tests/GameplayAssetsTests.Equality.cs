using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task ItemJsonReader()
    {
        var (store,path,account)=await New("item-json");
        var empty=await store.ReadAssetsAsync(account,default);
        var granted=await Write(store,account,empty,LocalAssetMutations.PlanGrant(account,empty,new LocalAssetGrant(Stack,2,new(0,0))));
        account=granted.Account;
        var before=await store.ReadAssetsAsync(account,default);
        var item=before.Items.Single();
        var template=item.Template with {StackLimit=101};
        var attributes=item.Attributes with {Binding=1};
        string t=JsonSerializer.Serialize(item.Template),a=JsonSerializer.Serialize(item.Attributes);
        string changedT=JsonSerializer.Serialize(template),changedA=JsonSerializer.Serialize(attributes);
        Check.Equal(t.Length,changedT.Length);Check.Equal(a.Length,changedA.Length);
        using(var db=Open(path))
        using(var sql=db.CreateCommand())
        {
            // SQLite owns the column buffer only until the next step. Read both
            // columns on different rows, then return to the first pair of values.
            sql.CommandText="""
                VALUES ($t,$a),($otherT,$otherA),($t,$a),('null','null'),('',''),('{','['),(NULL,NULL)
                """;
            sql.Parameters.AddWithValue("$t",t);sql.Parameters.AddWithValue("$a",a);
            sql.Parameters.AddWithValue("$otherT",changedT);sql.Parameters.AddWithValue("$otherA",changedA);
            using var rows=sql.ExecuteReader();
            foreach(bool changed in new[]{false,true,false})
            {
                Check.True(rows.Read());
                Check.Equal(changed?template:item.Template,SavedItemJson.Template(rows,0));
                Check.Equal(changed?attributes:item.Attributes,SavedItemJson.Attributes(rows,1));
            }
            Check.True(rows.Read());Check.True(SavedItemJson.Template(rows,0) is null&&SavedItemJson.Attributes(rows,1) is null);
            for(int i=0;i<2;i++)
            {
                Check.True(rows.Read());
                Check.Throws<JsonException>(()=>SavedItemJson.Template(rows,0));
                Check.Throws<JsonException>(()=>SavedItemJson.Attributes(rows,1));
            }
            Check.True(rows.Read());
            Check.Throws<InvalidOperationException>(()=>SavedItemJson.Template(rows,0));
            Check.Throws<InvalidOperationException>(()=>SavedItemJson.Attributes(rows,1));
        }
        // Editing the same slot and UID out of band does not advance either revision.
        var debit=LocalAssetMutations.Consume(account,before,new LocalAssetDebit(item.InstanceId,1,item));
        Edit(changedT,a);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>Write(store,account,before,debit));
        Edit(t,changedA);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>Write(store,account,before,debit));
        // Keep both JSON values and the BLOB length identical to the snapshot.
        var changedRaw=item.Raw119.ToArray();
        changedRaw[^1]^=1;
        Edit(t,a,changedRaw);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>Write(store,account,before,debit));
        Edit(t,a,detail:[1]);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>Write(store,account,before,debit));
        // Restoring the exact bytes must make the original debit valid again.
        Edit(t,a);
        var saved=await Write(store,account,before,debit);
        var remaining=(await store.ReadAssetsAsync(saved.Account,default)).Items.Single();
        Check.True(LocalItemRules.Same(item with {Count=1},remaining));

        void Edit(string templateJson,string attributesJson,byte[]? raw=null,byte[]? detail=null)
        {
            using var db=Open(path);using var sql=db.CreateCommand();
            sql.CommandText="UPDATE local_item_assets SET template_json=$t,attributes_json=$a,raw119=$raw,detail=$detail WHERE instance_id=$uid";
            sql.Parameters.AddWithValue("$t",templateJson);sql.Parameters.AddWithValue("$a",attributesJson);
            sql.Parameters.AddWithValue("$raw",raw??item.Raw119.ToArray());
            sql.Parameters.AddWithValue("$detail",detail??item.Detail.ToArray());
            sql.Parameters.AddWithValue("$uid",item.InstanceId.ToString("N"));
            Check.Equal(1,sql.ExecuteNonQuery());
        }
    }

    private static Task CompleteEquality()
    {
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Skills=[new(1,2,3),new(4,5,6)],
            Progression=LocalProgressionState.Empty with {Experience=ulong.MaxValue,Hp=uint.MaxValue},
            Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(7,new("synthetic-quest",[1,2],ImmutableHashSet.Create("kill:1"),Answer:3)),
                Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1))};
        var cold=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(profile))!;
        Check.True(LocalItemRules.SameProfile(profile,cold));
        Check.True(LocalItemRules.SameProfile(profile,profile));
        Check.True(LocalItemRules.SameProfile(profile,profile.MaterializePendingAssets(()=>throw new InvalidOperationException("No pending mail identity"))
            .MaterializeSpecialAssets(()=>throw new InvalidOperationException("No pending special identity"),()=>throw new InvalidOperationException("No pending pet serial"))));
        var character=new LocalCharacter(1,0,"Equal",0,100,0,1,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,3,new string('A',64))
            {Gameplay=profile};
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Characters=[character],Selected=character};
        Check.True(LocalAssetsRules.SameAccountFacts(account,account));
        Check.True(LocalAssetsRules.SameAccountFacts(account,account with {Selected=character with {},Characters=[character with {}]}));
        var different=character with {Gameplay=profile with {Progression=profile.Progression with {Hp=1}}};
        Check.True(!LocalAssetsRules.SameAccountFacts(account,account with {Selected=different}));
        Check.True(!LocalAssetsRules.SameAccountFacts(account,account with {Characters=[different]}));
        var variants=new[]{LocalGameplayProfile.Empty,profile,cold,
            cold with {Skills=cold.Skills.Reverse().ToImmutableArray()},
            cold with {Quests=cold.Quests with {Cleared=cold.Quests.Cleared.Remove(10000)}},
            cold with {Quests=cold.Quests with {Cleared=cold.Quests.Cleared.SetItem(10000,2)}},
            cold with {Progression=cold.Progression with {Experience=ulong.MaxValue-1}},
            cold with {Quests=cold.Quests with {Active=cold.Quests.Active.SetItem(7,cold.Quests.Active[7] with {Answer=null})}}};
        foreach(var left in variants)foreach(var right in variants)
            Check.Equal(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(left),JsonSerializer.SerializeToNode(right)),LocalItemRules.SameProfile(left,right));
        // Change every writable scalar in the serialized default and populated
        // profile. Keep the old full-tree comparison as an independent oracle.
        foreach(var value in new[]{LocalGameplayProfile.Empty,profile})
        {
            var json=JsonSerializer.SerializeToNode(value)!;int checkedChanges=0;
            foreach(var path in Leaves(json))
            {
                var changed=json.DeepClone();var parent=changed;
                for(int i=0;i<path.Length-1;i++)parent=Child(parent,path[i]);
                var leaf=Child(parent,path[^1]);JsonNode replacement=leaf!.GetValueKind() switch
                {
                    JsonValueKind.Number=>JsonValue.Create(leaf.ToJsonString()=="0"?1:0)!,
                    JsonValueKind.String=>JsonValue.Create("different-"+leaf.GetValue<string>())!,
                    JsonValueKind.True=>JsonValue.Create(false)!,JsonValueKind.False=>JsonValue.Create(true)!,
                    _=>throw new InvalidOperationException()
                };
                if(parent is JsonArray array)array[int.Parse(path[^1])]=replacement;else parent[path[^1]]=replacement;
                var restored=changed.Deserialize<LocalGameplayProfile>()!;
                bool expected=JsonNode.DeepEquals(json,JsonSerializer.SerializeToNode(restored));
                Check.Equal(expected,LocalItemRules.SameProfile(value,restored));if(!expected)checkedChanges++;
            }
            Check.True(checkedChanges>10);
        }
        var item=new LocalItemAsset(Guid.NewGuid(),Stack,2,0,57,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        // Each save maps the mailbox. An unchanged one keeps its identity; a changed attachment is still found.
        var claimed=item with {InstanceId=Guid.NewGuid()};
        var mailed=profile with {Mailbox=LocalMailboxState.Empty with {Mails=[new(1,"synthetic","fingerprint","GM","title","body",0,1,
            [new(1,item),new(2,claimed,Claimed:true)])]}};
        Check.True(ReferenceEquals(mailed.Mailbox,mailed.MapReservedAssets(row=>row).Mailbox));
        var copied=mailed.MapReservedAssets(row=>row with {});
        Check.True(!ReferenceEquals(mailed.Mailbox,copied.Mailbox));Check.True(LocalItemRules.SameProfile(mailed,copied));
        var mapped=mailed.MapReservedAssets(row=>row with {Count=1});
        Check.Equal(1U,mapped.Mailbox.Mails[0].Attachments[0].Asset.Count);
        Check.Equal(claimed,mapped.Mailbox.Mails[0].Attachments[1].Asset);Check.True(!LocalItemRules.SameProfile(mailed,mapped));
        // Equal saved text shares one immutable value; edited text never does.
        string saved=JsonSerializer.Serialize(item.Attributes),edited=JsonSerializer.Serialize(item.Attributes with {Locked=true});
        Check.Equal(item.Attributes,SavedItemJson.Attributes(saved));Check.True(SavedItemJson.Attributes(edited)!.Locked);
        Check.True(!SavedItemJson.Attributes(saved)!.Locked);Check.True(SavedItemJson.Attributes("null") is null);
        Check.Equal(item.Template,SavedItemJson.Template(JsonSerializer.Serialize(item.Template)));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[]){Items=[item]};
        Check.True(LocalItemRules.SameAssets(assets,assets with {Items=[item with {}]}));
        Check.True(!LocalItemRules.SameAssets(assets,assets with {AccountCargoGold=assets.AccountCargoGold+1}));
        foreach(var changed in new[]{item with {InstanceId=Guid.NewGuid()},item with {Count=1},item with {Slot=58},item with {Location=2},
            item with {Template=item.Template with {StackLimit=99}},item with {Attributes=item.Attributes with {Locked=true}},
            item with {Raw119=item.Raw119.SetItem(50,1)},item with {Detail=[1]}})
            Check.True(!LocalItemRules.SameAssets(assets,assets with {Items=[changed]}));
        return Task.CompletedTask;
        static JsonNode Child(JsonNode node,string key)=>node is JsonArray array?array[int.Parse(key)]!:node[key]!;
        static IEnumerable<string[]> Leaves(JsonNode node)
        {
            if(node is JsonObject obj)
            {
                foreach(var pair in obj)if(pair.Value is not null)foreach(var tail in Leaves(pair.Value))yield return new[]{pair.Key}.Concat(tail).ToArray();
            }
            else if(node is JsonArray array)
            {for(int i=0;i<array.Count;i++)if(array[i] is {} child)foreach(var tail in Leaves(child))yield return new[]{i.ToString()}.Concat(tail).ToArray();}
            else yield return [];
        }
    }
}
