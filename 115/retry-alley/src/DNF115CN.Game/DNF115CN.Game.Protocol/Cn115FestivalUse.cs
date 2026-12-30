#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Personal, explicit town fallback only for the three dated
// festival items. The result is an inventory receipt, not a native animation.
public sealed class Cn115FestivalUse(ICharacterStore characters, Cn115Inventory inventory,
    Cn115ShopInventory shop, TimeProvider? time = null)
{
    public sealed record Outcome(int Index, int Weight, uint Reward);
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private SqliteInventoryStore Store => inventory.PersistenceStore;
    public Func<int,int> Draw { private get; init; } = RandomNumberGenerator.GetInt32;
    private static bool Supports(uint id) => id is 490019476 or 490037406 or 490037407;
    private static readonly WindowOutcome Invalid = new(false, "当前角色、物品或确认信息无效；未消耗。");

    public static Outcome[] ReadTable(PvfContentRecord script)
    {
        var raw = PvfUpgradeTicket.Values(script, "[chn random image percent]");
        var share = PvfUpgradeTicket.Values(script, "[shared effect]");
        if (script.Id < 1 || script.Id > uint.MaxValue || !Supports((uint)script.Id)
            || share.Length != 1 || share[0].ValueKind != JsonValueKind.Number || !share[0].TryGetInt32(out int flag) || flag != 1
            || raw.Length != (script.Id == 490019476 ? 10 : 15))
            throw new InvalidDataException("Unexpected festival table");
        var rows = new Outcome[raw.Length/5];
        for (int i=0; i<rows.Length; ++i)
        {
            int p=i*5;
            int Number(int at) => raw[at].ValueKind == JsonValueKind.Number && raw[at].TryGetInt32(out int n)
                ? n : throw new InvalidDataException("Invalid festival row");
            int reward=Number(p+2), weight=Number(p+1);
            if (Number(p)!=i || weight is <1 or >100000 || (reward<=0 && !(i==0 && script.Id==490019476 && reward==-1))
                || raw[p+3].ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(raw[p+3].GetString())
                || raw[p+4].ValueKind!=JsonValueKind.String || raw[p+4].GetString()!="")
                throw new InvalidDataException("Unsupported festival outcome");
            rows[i]=new(i,weight,reward==-1 ? 0u : (uint)reward);
        }
        if (rows.Sum(o=>o.Weight)!=100000 || rows.Select(o=>o.Reward).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Invalid festival weight or duplicate reward");
        return rows;
    }

    private static string Code(long character, InventoryItemRecord row, long revision)
    {
        var identity=FormattableString.Invariant($"v1:{character}:{row.Instance}:{row.Address.Slot}:{row.Item}:{revision}:{Convert.ToHexString(row.State)}");
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(identity)))[..16];
    }
    private static WindowOutcome Result(InventoryUseResult receipt)
    {
        if (receipt.Response.Length!=12) throw new InvalidDataException("Invalid festival receipt");
        uint source=BinaryPrimitives.ReadUInt32LittleEndian(receipt.Response);
        uint reward=BinaryPrimitives.ReadUInt32LittleEndian(receipt.Response.AsSpan(4));
        string title=receipt.Replayed?"[节庆记录]":"[节庆]";
        return new(true, $"{title} 已使用 {source} ×1，"+(reward==0?"本次没有额外奖励。":$"获得 {reward} ×1。"),true,Value:checked((int)reward));
    }

    public WindowOutcome Execute(long account,long character,string[] args,Action selected)
    {
        selected();
        if (inventory.LocalCalendar is not { } calendar || args.Length==0 || args[0]!="!festival"
            || characters.Find(account,character) is not { TutorialCompleted:true } role) return Invalid;
        if (args.Length==1)
        {
            var owned=Store.List(account,character).Where(x=>x.Address.Space==0 && Supports(x.Item)).OrderBy(x=>x.Address.Slot).Take(4);
            var locations=string.Join("，",owned.Select(x=>$"{x.Item} 在槽 {x.Address.Slot}"));
            return new(true,locations.Length==0?"[节庆] 背包中没有相应节庆道具。":$"[节庆] {locations}。输入 !festival 槽号 预览。");
        }
        if (args.Length is not (2 or 3) || !short.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out short slot))return Invalid;
        bool commit=args.Length==3;string code=commit?args[2]:"";
        if(commit && (code.Length!=16 || !code.All(char.IsAsciiHexDigitUpper))) return Invalid;
        string key=FormattableString.Invariant($"local-festival:{slot}:{code}");
        byte[] identity=Encoding.ASCII.GetBytes(key);
        if(commit && Store.FindUse(account,character,key,identity) is {} prior){ selected();return Result(prior); }
        var stored=Store.List(account,character);
        var row=stored.SingleOrDefault(x=>x.Address==new ItemAddress(0,slot));
        if(row==null || !Supports(row.Item) || row.State.Length!=212 || row.Instance<=0 || row.Sockets.Length!=0
            || row.Auxiliary.Length!=0 || row.Fusion is {Length:>0} || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2))!=row.Item
            || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)) is 0 or >int.MaxValue || shop.Stackable(row.Item) is not {} script) return Invalid;
        var dates=calendar.ReadItemDates(script);var rule=PvfConsumableRules.Read(script);
        if(rule.Type!="[random reward item]" || rule.MinimumLevel>role.Level || !rule.Jobs.SequenceEqual(new[]{"[all]"})
            || rule.CooldownMilliseconds!=1000 || rule.CooldownGroup!=null || rule.Dungeons.Length!=0 || rule.Package.Length!=0
            || rule.Hp!=null || rule.Mp!=null || rule.Cure!=null || rule.Sanity!=null || dates.UsableFrom==null
            || rule.UnhandledSections.Any(s=>s is not ("[usable datetime]" or "[shared effect]" or "[chn random image percent]" or "[icon marks]")))return Invalid;
        bool Allowed(DateTimeOffset now) => dates.MayUse(now) && !Cn115ItemExpiration.IsExpired(row.State,rule.ExpirationLocal,now,false);
        var instant=clock.GetUtcNow();long ms=instant.ToUnixTimeMilliseconds();
        if(!Allowed(instant))return new(false,"当前不在可用期，未消耗。");
        string cooldownKey=$"item:{row.Item}";
        long revision=Store.ItemUseCooldowns(account,character).GetValueOrDefault(cooldownKey);
        var expected=Code(character,row,revision);
        if(!commit)return new(true,$"[节庆] 确认使用 {row.Item} ×1：!festival {slot} {expected}",Code:expected);
        if(code!=expected)return Invalid;
        if(ms<revision)return new(false,"节庆道具冷却中，未消耗。");
        var table=ReadTable(script);
        var exchange=new Cn115ItemExchange(stored,row,new[]{(row.Item,1u)});
        var remaining=exchange.AfterCosts();
        var plans=new Dictionary<uint,Cn115StackGrantPlanner.Plan>();
        foreach(var choice in table.Where(c=>c.Reward!=0))
        {
            if(shop.Reject(choice.Reward,false)!=null || shop.Plan(remaining,new[]{(choice.Reward,1u)}) is not {} draft)
                return new(false,"请预留背包空间，未消耗。");
            plans.Add(choice.Reward,draft);
        }
        selected();int ticket=Draw(100000);
        if(ticket is <0 or >=100000)throw new InvalidDataException("Festival draw outside range");
        int threshold=0;
        var pick=table.First(p=>ticket<(threshold+=p.Weight));
        var plan=pick.Reward!=0 ? plans[pick.Reward] : new Cn115StackGrantPlanner.Plan(Array.Empty<CashShopDelivery>(),Array.Empty<InventoryStackUpdate>());
        var resolved=exchange.Resolve(row,plan);
        byte[] answer=new byte[12];BinaryPrimitives.WriteUInt32LittleEndian(answer,row.Item);
        BinaryPrimitives.WriteUInt32LittleEndian(answer.AsSpan(4),pick.Reward);BinaryPrimitives.WriteInt32LittleEndian(answer.AsSpan(8),pick.Index);
        void Verify()
        {
            selected();if(!Allowed(clock.GetUtcNow()))throw new InvalidDataException("Festival item time changed");
        }
        var cooldown=new InventoryUseCooldown(cooldownKey,ms,checked(ms+rule.CooldownMilliseconds))
            {CurrentUnixMilliseconds=()=>clock.GetUtcNow().ToUnixTimeMilliseconds()};
        var receipt=Store.UseOnce(account,character,key,identity,row,resolved.Source.Remaining,Array.Empty<InventoryGrant>(),answer,
            stackUpdates:resolved.Updates,cooldown:cooldown,fullDeliveries:plan.NewItems,ensureCurrentSelection:Verify);
        return receipt==null?Invalid:Result(receipt);
    }
}
