using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115DivineProtection
{
    public const uint Item=2600027;
    public const int Duration=3000;
    public const int Cooldown=600000;
    public const string Policy="local-cn562170-divine-three-second-outcome-gate-r1";
    public const string Path="stackable/professional/potion/protection_god.stk";
    public const string Sha256="da41d9913e132bbf5692b00ffd9c202ce21c8d8ba4cb6c1405bfb68f321ff054";
    public static bool Validate(PvfContentRecord script)
    {
        if(script.Id!=Item)return false;
        if(script.Path!=Path || !script.Sha256.Equals(Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Divine protection source identity changed");
        bool Number(string tag,params int[] numbers)
        {
            if(!script.Sections.TryGetProperty(tag,out var rows) || rows.GetArrayLength()!=1)return false;
            var values=rows[0].EnumerateArray().ToArray();return values.Length==numbers.Length && values.Select((v,i)=>v.TryGetInt32(out int n) && n==numbers[i]).All(x=>x);
        }
        if(!Number("[minimum level]",1) || !Number("[cool time]",Cooldown) || !Number("[cooltime group]",88)
            || !Number("[inventory quick slot group]",14) || !Number("[cooltime maintenance]",1,1,1))
            throw new InvalidDataException("Divine protection profile changed");
        var type=script.Sections.GetProperty("[stackable type]")[0];
        if(type.GetArrayLength()!=2 || type[0].GetString()!="[waste]" || type[1].GetInt32()!=0
            || script.Sections.GetProperty("[expert type]")[0][0].GetString()!="[alchemist]")throw new InvalidDataException("Divine protection type changed");
        return true;
    }
    public static InventoryUseResult Use(GameConnectionState connection,CharacterRecord character,SqliteInventoryStore store,Cn115Inventory inventory,
        PvfContentRecord script,InventoryItemRecord source,StackableUseCn115.Request request,string key,byte[] identity,
        TimeProvider clock,Action? beforeCommit,Cn115TitleUseRuntime? titleUse)
    {
        if(!Validate(script) || source.Address.Space!=0 || source.State.Length!=212)throw new InvalidDataException("Invalid divine protection source");
        var rule=PvfConsumableRules.Read(script,inventory.ItemsNeverExpire);
        if(rule.UnhandledSections.Any(x=>x is not ("[expert type]" or "[cooltime maintenance]" or "[inventory quick slot group]" or "[item category]")))throw new InvalidDataException("Unsupported divine protection metadata");
        var exchange=new Cn115ItemExchange(inventory.MaterialItems(character),source,new[]{(Item,1u)});var costs=exchange.ResolveCosts(source);
        void Eligible()
        {
            beforeCommit?.Invoke();var current=connection.QuestAdventure;
            if(character.Level<1 || current is not null && (!current.Loaded || current.Settled || current.Clear || current.DeferredLayerMove || current.Life?.Dead==true)
                || connection.WeiyangRecoveryPending || Cn115ItemExpiration.IsExpired(source.State,rule.ExpirationLocal,clock.GetUtcNow(),inventory.ItemsNeverExpire))
                throw new InvalidDataException("Divine protection eligibility changed");
        }
        Eligible();long now=clock.GetUtcNow().ToUnixTimeMilliseconds();var expected=store.ReadDivineProtection(character.AccountId,character.Id);
        if(expected?.Active(now)==true)throw new InvalidDataException("Divine protection already active");
        // [SERVER_POLICY] The pinned localization describes a three-second protection and silence.
        // The current server gates skill use and death outcomes. Per-hit HP and native visuals remain unverified.
        var next=new DivineProtection(Item,now,checked(now+Duration),key);
        var cooldown=new InventoryUseCooldown("group:88",now,checked(now+Cooldown)){CurrentUnixMilliseconds=()=>clock.GetUtcNow().ToUnixTimeMilliseconds()};
        return store.UseOnceValidated(Eligible,character.AccountId,character.Id,key,identity,source,costs.Source.Remaining,Array.Empty<InventoryGrant>(),StackableUseCn115.BuildSuccess(request),
            cooldown:cooldown,nowSeconds:now/1000,materials:costs.Materials,successfulUse:titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter,1,Item,script),ensureCurrentSelection:Eligible,
            commitDomain:(c,t)=>SqliteInventoryStore.ActivateDivineProtection(c,t,character.AccountId,character.Id,expected,next,clock.GetUtcNow().ToUnixTimeMilliseconds()))
            ??throw new InvalidDataException("Divine protection cooldown or inventory conflict");
    }
    public static bool BlocksOutcome(GameConnectionState connection,GameServices services,byte category,ushort opcode,TimeProvider clock)
    {
        if(category!=1 || opcode is not (38 or 39 or 40) || connection.Session.State!=SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || services.AuctionInventory is not { } inventory || services.AuctionCharacters?.Find(account,character) is null)return false;
        return inventory.PersistenceStore.ReadDivineProtection(account,character)?.Active(clock.GetUtcNow().ToUnixTimeMilliseconds())==true;
    }
}