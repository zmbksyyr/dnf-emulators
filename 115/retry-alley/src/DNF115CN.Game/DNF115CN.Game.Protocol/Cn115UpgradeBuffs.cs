using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115UpgradeBuffs
{
    public const string Policy = "local-cn562170-upgrade-buff-relative-r1";
    public static bool Matches(PvfContentRecord script) => script.Id == PvfAlchemyReinforcementElixir.Item || PvfStackableInventoryRules.Read(script).Type
        is "[item upgrad buff usual upgrade]" or "[item upgrad buff amplify upgrade]";

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[stat change duration]","[cooltime maintenance]","[effect maintenance]","[need material]",
        "[action usable condition]","[action usable place]","[expert type]","[icon marks]",
        "[impossible contents]","[item category]","[purchase limit]"
    };

    public static InventoryUseResult Use(CharacterRecord character, SqliteInventoryStore store,
        Cn115Inventory inventory, PvfContentRecord script, InventoryItemRecord source,
        StackableUseCn115.Request request, string key, byte[] identity, string place, TimeProvider clock,
        Func<uint,PvfContentRecord?> findStackable,
        Action? beforeCommit, Cn115TitleUseRuntime? titleUse)
    {
        if (!Matches(script) || source.Address.Space != 0 || source.State.Length != 212)
            throw new InvalidDataException("Invalid upgrade buff source");
        var rule = PvfConsumableRules.Read(script,inventory.ItemsNeverExpire);
        bool elixir = PvfAlchemyReinforcementElixir.Validate(script);
        byte mode = (byte)(elixir || rule.Type == "[item upgrad buff usual upgrade]" ? 0 : 1);
        var type = PvfUpgradeTicket.Values(script,"[stackable type]");
        var duration = PvfUpgradeTicket.Values(script,"[stat change duration]");
        int bonus = elixir ? 100 : type.Length == 2 && type[1].TryGetInt32(out int declaredBonus) ? declaredBonus : 0;
        if ((!elixir && (type.Length != 2 || bonus is not (1000 or 3000)))
            || duration.Length != 2 || !duration[0].TryGetInt32(out int milliseconds)
            || milliseconds is not (180000 or 600000 or 1800000) || duration[1].GetString() != "myself"
            || rule.CooldownMilliseconds <= 0 || rule.CooldownGroup != (mode == 0 ? 351 : 352))
            throw new InvalidDataException("Unsupported current PVF upgrade buff shape");
        var conditions = PvfUpgradeTicket.Values(script,"[action usable condition]");
        if (conditions.Any(x => x.GetString() != "[guildmember]"))
            throw new InvalidDataException("Unsupported upgrade buff prerequisite");
        bool requiresGuild = conditions.Length > 0;
        var places = PvfUpgradeTicket.Values(script,"[action usable place]");
        if (places.Length > 0 && !places.Any(x => x.ValueKind == System.Text.Json.JsonValueKind.String && x.GetString() == place))
            throw new InvalidDataException("Upgrade buff cannot be used in this place");
        var dates = inventory.LocalCalendar?.ReadItemDates(script);
        bool Handles(string tag) => Metadata.Contains(tag) || dates?.Handles(tag) == true
            || tag == "[daily delete item]" && script.Id == 490005584 && dates?.RelativeDays == 1;
        if (rule.UnhandledSections.Any(x => !Handles(x)))
            throw new InvalidDataException("Unhandled upgrade buff metadata " + string.Join(',',rule.UnhandledSections.Where(x => !Handles(x))));
        // [SERVER_POLICY] The pinned alchemy elixir consumes itself. Authored shop materials are acquisition metadata.
        var costs = elixir ? Array.Empty<System.Text.Json.JsonElement>() : PvfUpgradeTicket.Values(script,"[need material]");
        if (costs.Length % 2 != 0) throw new InvalidDataException("Invalid upgrade buff material pairs");
        var required = new List<(uint Item,uint Count)> { (source.Item,1u) };
        for (int i=0;i<costs.Length;i+=2)
        {
            if (!costs[i].TryGetUInt32(out uint item) || item is 0 or uint.MaxValue
                || !costs[i+1].TryGetUInt32(out uint quantity) || quantity == 0)
                throw new InvalidDataException("Invalid upgrade buff material");
            required.Add((item,quantity));
        }
        bool CanConsume(InventoryItemRecord row)
        {
            var material = findStackable(row.Item);
            return material != null && Cn115MaterialInventory.CanConsume(row,PvfStackableInventoryRules.Read(material))
                && !Cn115ItemExpiration.IsExpired(row.State,PvfStackableInventoryRules.Read(material).ExpirationLocal,clock.GetUtcNow(),inventory.ItemsNeverExpire);
        }
        // Material lookup is supplied through the same current-PVF inventory facade.
        var stored = inventory.MaterialItems(character);
        var exchange = new Cn115ItemExchange(stored,source,required,canConsume:CanConsume);
        var resolved = exchange.ResolveCosts(source);
        void EnsureEligible()
        {
            beforeCommit?.Invoke();
            var now = clock.GetUtcNow();
            int? maximum = PvfConsumableRules.MaximumLevel(script);
            if (character.Level < rule.MinimumLevel || maximum.HasValue && character.Level > maximum.Value
                || rule.Jobs.Length > 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))
                || dates?.MayUse(now) == false || Cn115ItemExpiration.IsExpired(source.State,rule.ExpirationLocal,now,inventory.ItemsNeverExpire)
                || resolved.Materials.Any(x => !CanConsume(x.Before)))
                throw new InvalidDataException("Upgrade buff eligibility or deadline changed");
        }
        EnsureEligible();
        long quotedAt = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var expected = store.ReadUpgradeBuff(character.AccountId,character.Id,mode);
        if (expected?.Active(quotedAt) == true) throw new InvalidDataException("Upgrade buff already active");
        var next = new UpgradeProbabilityBuff(mode,source.Item,bonus,quotedAt,checked(quotedAt+milliseconds),key);
        var cooldown = new InventoryUseCooldown("group:"+rule.CooldownGroup,quotedAt,checked(quotedAt+rule.CooldownMilliseconds))
            { CurrentUnixMilliseconds = () => clock.GetUtcNow().ToUnixTimeMilliseconds() };
        var response = StackableUseCn115.BuildSuccess(request);
        return store.UseOnceValidated(EnsureEligible,character.AccountId,character.Id,key,identity,source,
            resolved.Source.Remaining,Array.Empty<InventoryGrant>(),response,cooldown:cooldown,
            nowSeconds:quotedAt/1000,materials:resolved.Materials,
            successfulUse:titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter,1,source.Item,script),
            ensureCurrentSelection:beforeCommit,
            commitDomain:(c,t)=>SqliteInventoryStore.ActivateUpgradeBuff(c,t,character.AccountId,character.Id,expected,next,
                clock.GetUtcNow().ToUnixTimeMilliseconds(),requiresGuild))
            ?? throw new InvalidDataException("Upgrade buff source, material, cooldown or prerequisite changed");
    }
}
