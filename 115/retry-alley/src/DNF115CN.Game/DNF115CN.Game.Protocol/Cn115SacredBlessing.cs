using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115SacredBlessing
{
    public const uint Item=2600020;
    public const int Duration=1200000;
    public const string Policy="local-cn562170-sacred-one-shot-run-r1";
    public const string Path="stackable/professional/potion/blessing_sacred.stk";
    public const string Sha256="ce74eb337e6e8e22580f46abe5ad104a755fea4aa81d67dad389b3f5fb162662";
    public static bool Validate(PvfContentRecord script)
    {
        if(script.Id!=Item)return false;
        if(script.Path!=Path || !script.Sha256.Equals(Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Sacred blessing source identity changed");
        bool Number(string tag,params int[] numbers)
        {
            if(!script.Sections.TryGetProperty(tag,out var rows) || rows.GetArrayLength()!=1)return false;
            var values=rows[0].EnumerateArray().ToArray();return values.Length==numbers.Length && values.Select((v,i)=>v.TryGetInt32(out int n) && n==numbers[i]).All(x=>x);
        }
        if(!Number("[minimum level]",1) || !Number("[cool time]",Duration) || !Number("[cooltime group]",354)
            || !Number("[inventory quick slot group]",13) || !Number("[cooltime maintenance]",1,1,1)
            || !Number("[limit dungeon]",400002169,400002170,400002171,400002172,400002173,400002174,400002175,400002176,400002177))
            throw new InvalidDataException("Sacred blessing profile changed");
        var type=script.Sections.GetProperty("[stackable type]")[0];
        if(type.GetArrayLength()!=2 || type[0].GetString()!="[waste]" || type[1].GetInt32()!=0
            || script.Sections.GetProperty("[expert type]")[0][0].GetString()!="[alchemist]")throw new InvalidDataException("Sacred blessing type changed");
        return true;
    }
    public static bool DungeonAllowed(uint dungeon)=>dungeon is <400002169 or >400002177;
    public static InventoryUseResult Use(GameConnectionState connection,CharacterRecord character,SqliteInventoryStore store,Cn115Inventory inventory,
        PvfContentRecord script,InventoryItemRecord source,StackableUseCn115.Request request,string key,byte[] identity,
        TimeProvider clock,Action? beforeCommit,Cn115TitleUseRuntime? titleUse)
    {
        if(!Validate(script) || source.Address.Space!=0 || source.State.Length!=212)throw new InvalidDataException("Invalid sacred blessing source");
        var rule=PvfConsumableRules.Read(script,inventory.ItemsNeverExpire);
        if(rule.UnhandledSections.Any(x=>x is not ("[expert type]" or "[cooltime maintenance]" or "[inventory quick slot group]" or "[limit dungeon]" or "[item category]")))throw new InvalidDataException("Unsupported sacred blessing metadata");
        var exchange=new Cn115ItemExchange(inventory.MaterialItems(character),source,new[]{(Item,1u)});var costs=exchange.ResolveCosts(source);
        string? run=connection.QuestAdventure?.RunId;
        void Eligible()
        {
            beforeCommit?.Invoke();var current=connection.QuestAdventure;
            if(character.Level<1 || current?.RunId!=run || current is not null && (!current.Loaded || current.Settled || current.Clear || current.DeferredLayerMove || current.Life?.Dead==true || !DungeonAllowed(current.Profile.Id))
                || connection.WeiyangRecoveryPending || Cn115ItemExpiration.IsExpired(source.State,rule.ExpirationLocal,clock.GetUtcNow(),inventory.ItemsNeverExpire))
                throw new InvalidDataException("Sacred blessing eligibility changed");
        }
        Eligible();long now=clock.GetUtcNow().ToUnixTimeMilliseconds();var expected=store.ReadSacredBlessing(character.AccountId,character.Id);
        if(expected?.Active(now)==true)throw new InvalidDataException("Sacred blessing already armed");
        // [SERVER_POLICY] The fixed localization grants one revival within 20 minutes.
        // Bind it to the admitted run and retain the ordinary durable group cooldown.
        var next=new SacredBlessing(Item,now,checked(now+Duration),key,run,"armed",0,now);
        var cooldown=new InventoryUseCooldown("group:354",now,checked(now+Duration)){CurrentUnixMilliseconds=()=>clock.GetUtcNow().ToUnixTimeMilliseconds()};
        return store.UseOnceValidated(Eligible,character.AccountId,character.Id,key,identity,source,costs.Source.Remaining,Array.Empty<InventoryGrant>(),StackableUseCn115.BuildSuccess(request),
            cooldown:cooldown,nowSeconds:now/1000,materials:costs.Materials,successfulUse:titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter,1,Item,script),ensureCurrentSelection:Eligible,
            commitDomain:(c,t)=>SqliteInventoryStore.ActivateSacredBlessing(c,t,character.AccountId,character.Id,expected,next,clock.GetUtcNow().ToUnixTimeMilliseconds()))
            ??throw new InvalidDataException("Sacred blessing cooldown or inventory conflict");
    }
}
