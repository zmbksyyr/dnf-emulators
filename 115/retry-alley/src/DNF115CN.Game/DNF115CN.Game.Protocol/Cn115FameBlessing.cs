using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115FameBlessing
{
    public const uint Item=2600017;
    public const uint Amount=30;
    public const int Duration=1800000;
    public const string Policy="local-cn562170-fame-blessing30-r1";
    public const string Path="stackable/professional/potion/nostrum_antidevil.stk";
    public const string Sha256="a1c2fba5c57b006782c385dfb9e81de37abd0c8802fabe23ab39705656215893";
    public static bool Validate(PvfContentRecord script)
    {
        if(script.Id!=Item)return false;
        if(script.Path!=Path || !script.Sha256.Equals(Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Fame blessing source identity changed");
        if(!Numbers("[minimum level]",55) || !Numbers("[cool time]",Duration) || !Numbers("[cooltime group]",774)
            || !Numbers("[cooltime maintenance]",1,1,1))throw new InvalidDataException("Fame blessing profile changed");
        var type=Values("[stackable type]");var expert=Values("[expert type]");
        if(type.Length!=2 || type[0].ValueKind!=JsonValueKind.String || type[0].GetString()!="[expert town potion]" || !Number(type[1],0)
            || expert.Length!=1 || expert[0].ValueKind!=JsonValueKind.String || expert[0].GetString()!="[alchemist]")
            throw new InvalidDataException("Fame blessing type changed");
        return true;
        JsonElement[] Values(string tag)
        {
            if(!script.Sections.TryGetProperty(tag,out var rows) || rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()!=1 || rows[0].ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("Ambiguous fame blessing "+tag);
            return rows[0].EnumerateArray().ToArray();
        }
        bool Numbers(string tag,params int[] expected){var row=Values(tag);return row.Length==expected.Length && !row.Where((v,i)=>!Number(v,expected[i])).Any();}
    }
    private static bool Number(JsonElement v,int expected)=>v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out int n) && n==expected;

    public static InventoryUseResult Use(CharacterRecord character,SqliteInventoryStore store,Cn115Inventory inventory,
        PvfContentRecord script,InventoryItemRecord source,StackableUseCn115.Request request,string key,byte[] identity,
        TimeProvider clock,Action? beforeCommit,Cn115TitleUseRuntime? titleUse)
    {
        if(!Validate(script) || source.Address.Space!=0 || source.State.Length!=212)throw new InvalidDataException("Invalid fame blessing source");
        var rule=PvfConsumableRules.Read(script,inventory.ItemsNeverExpire);
        if(rule.UnhandledSections.Any(x=>x is not ("[expert type]" or "[cooltime maintenance]")))throw new InvalidDataException("Unsupported fame blessing metadata");
        var exchange=new Cn115ItemExchange(inventory.MaterialItems(character),source,new[]{(Item,1u)});
        var costs=exchange.ResolveCosts(source);
        void Eligible()
        {
            beforeCommit?.Invoke();
            if(character.Level<55 || Cn115ItemExpiration.IsExpired(source.State,rule.ExpirationLocal,clock.GetUtcNow(),inventory.ItemsNeverExpire))
                throw new InvalidDataException("Fame blessing eligibility changed");
        }
        Eligible();long started=clock.GetUtcNow().ToUnixTimeMilliseconds();var expected=store.ReadFameBlessing(character.AccountId,character.Id);
        if(expected?.Active(started)==true)throw new InvalidDataException("Fame blessing already active");
        // [SERVER_POLICY] The pinned localization supplies +30 fame and 30 minutes.
        // Persisting this effect across town, death and logout follows that description.
        var next=new TimedFameBlessing(Item,Amount,started,checked(started+Duration),key);
        var cooldown=new InventoryUseCooldown("group:774",started,checked(started+rule.CooldownMilliseconds))
            {CurrentUnixMilliseconds=()=>clock.GetUtcNow().ToUnixTimeMilliseconds()};
        return store.UseOnceValidated(Eligible,character.AccountId,character.Id,key,identity,source,costs.Source.Remaining,
            Array.Empty<InventoryGrant>(),StackableUseCn115.BuildSuccess(request),cooldown:cooldown,nowSeconds:started/1000,
            successfulUse:titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter,1,Item,script),ensureCurrentSelection:beforeCommit,
            commitDomain:(c,t)=>SqliteInventoryStore.ActivateFameBlessing(c,t,character.AccountId,character.Id,expected,next,clock.GetUtcNow().ToUnixTimeMilliseconds()));
    }
}