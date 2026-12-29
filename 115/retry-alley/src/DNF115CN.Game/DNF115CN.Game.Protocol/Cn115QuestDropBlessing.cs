using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115QuestDropBlessing
{
    public const uint Item=2600018;
    public const uint BonusPercent=50;
    public const int Duration=1800000;
    public const string Policy="local-cn562170-quest-drop-relative50-r1";
    public const string Path="stackable/professional/potion/ptn_treasurehuntersecret.stk";
    public const string Sha256="4a3c082d4bdc61998e886e0861ea5aca94ba8dfb8e8938432d05603f3bb95b39";
    public static int ChanceThreshold(int chance,bool active)
    {
        if(chance is <0 or >100)throw new ArgumentOutOfRangeException(nameof(chance));
        return Math.Min(10000,checked(chance*(active?150:100)));
    }
    public static bool Validate(PvfContentRecord script)
    {
        if(script.Id!=Item)return false;
        if(script.Path!=Path || !script.Sha256.Equals(Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Quest-drop blessing source identity changed");
        if(!Numbers("[minimum level]",1) || !Numbers("[cool time]",Duration) || !Numbers("[cooltime group]",770)
            || !Numbers("[cooltime maintenance]",1,1,1) || !Numbers("[effect maintenance]",1,1,1,0))throw new InvalidDataException("Quest-drop blessing profile changed");
        var duration=Values("[stat change duration]");
        if(duration.Length!=2 || !Number(duration[0],Duration) || duration[1].ValueKind!=JsonValueKind.String || duration[1].GetString()!="myself" || Values("[inventory quick slot auto use]").Length!=0)
            throw new InvalidDataException("Quest-drop blessing duration changed");
        var type=Values("[stackable type]");var expert=Values("[expert type]");
        if(type.Length!=2 || type[0].ValueKind!=JsonValueKind.String || type[0].GetString()!="[waste]" || !Number(type[1],0)
            || expert.Length!=1 || expert[0].ValueKind!=JsonValueKind.String || expert[0].GetString()!="[alchemist]")
            throw new InvalidDataException("Quest-drop blessing type changed");
        return true;
        JsonElement[] Values(string tag)
        {
            if(!script.Sections.TryGetProperty(tag,out var rows) || rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()!=1 || rows[0].ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("Ambiguous quest-drop blessing "+tag);
            return rows[0].EnumerateArray().ToArray();
        }
        bool Numbers(string tag,params int[] expected){var row=Values(tag);return row.Length==expected.Length && !row.Where((v,i)=>!Number(v,expected[i])).Any();}
    }
    private static bool Number(JsonElement v,int expected)=>v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out int n) && n==expected;

    public static InventoryUseResult Use(CharacterRecord character,SqliteInventoryStore store,Cn115Inventory inventory,
        PvfContentRecord script,InventoryItemRecord source,StackableUseCn115.Request request,string key,byte[] identity,
        TimeProvider clock,Action? beforeCommit,Cn115TitleUseRuntime? titleUse)
    {
        if(!Validate(script) || source.Address.Space!=0 || source.State.Length!=212)throw new InvalidDataException("Invalid quest-drop blessing source");
        var rule=PvfConsumableRules.Read(script,inventory.ItemsNeverExpire);
        if(rule.UnhandledSections.Any(x=>x is not ("[expert type]" or "[cooltime maintenance]" or "[effect maintenance]" or "[stat change duration]" or "[inventory quick slot auto use]")))throw new InvalidDataException("Unsupported quest-drop blessing metadata");
        var exchange=new Cn115ItemExchange(inventory.MaterialItems(character),source,new[]{(Item,1u)});
        var costs=exchange.ResolveCosts(source);
        void Eligible()
        {
            beforeCommit?.Invoke();
            if(character.Level<1 || Cn115ItemExpiration.IsExpired(source.State,rule.ExpirationLocal,clock.GetUtcNow(),inventory.ItemsNeverExpire))
                throw new InvalidDataException("Quest-drop blessing eligibility changed");
        }
        Eligible();long started=clock.GetUtcNow().ToUnixTimeMilliseconds();var expected=store.ReadQuestDropBlessing(character.AccountId,character.Id);
        if(expected?.Active(started)==true)throw new InvalidDataException("Quest-drop blessing already active");
        // [SERVER_POLICY] The pinned localization supplies +50% quest-item drop for 30 minutes.
        // Apply a relative multiplier capped at 100%, preserving base quantity and quest limits.
        var next=new TimedQuestDropBlessing(Item,BonusPercent,started,checked(started+Duration),key);
        var cooldown=new InventoryUseCooldown("group:770",started,checked(started+rule.CooldownMilliseconds))
            {CurrentUnixMilliseconds=()=>clock.GetUtcNow().ToUnixTimeMilliseconds()};
        return store.UseOnceValidated(Eligible,character.AccountId,character.Id,key,identity,source,costs.Source.Remaining,
            Array.Empty<InventoryGrant>(),StackableUseCn115.BuildSuccess(request),cooldown:cooldown,nowSeconds:started/1000,
            successfulUse:titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter,1,Item,script),ensureCurrentSelection:beforeCommit,
            commitDomain:(c,t)=>SqliteInventoryStore.ActivateQuestDropBlessing(c,t,character.AccountId,character.Id,expected,next,clock.GetUtcNow().ToUnixTimeMilliseconds()));
    }
}