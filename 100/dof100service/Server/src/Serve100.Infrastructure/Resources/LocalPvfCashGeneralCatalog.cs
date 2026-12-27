using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record CashProductGap(uint Commodity,uint Item,string Section,string Reason);

/// <summary>商城表里没有专门处理的商品统一按“付款后发放原物品”上架，不检查物品字段。</summary>
internal static class LocalPvfCashGeneralCatalog
{
    private static readonly string[] Sections=["item","item etc","avatar cube","item event second category","item event","item event third category",
        "item mod or ext","avatar dye","material","recoveryitem","premium","creature","coin","package"];
    // 这些商品是账号或角色服务，由各自的目录处理，不能当物品塞进背包。
    private static readonly HashSet<uint> Services=[LocalCharacterSlots.TemplateId];

    internal static List<LocalCashOffer> Prepare(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts,
        IReadOnlyDictionary<uint,LocalCashOffer> existing,List<CashProductGap> gaps)
    {
        var result=new List<LocalCashOffer>();
        string shop=resources.Text("etc/(r)cerashop.etc");
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item")).Chunk(5)
            .Where(row=>row.Length==5&&row.All(value=>value is >=0 and <=int.MaxValue)).ToLookup(row=>(uint)row[1]);
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.OptionalText("etc/chn_coupon.etc")??"","coupon")).Chunk(3)
            .Where(row=>row.Length==3).Select(row=>(uint)row[2]).ToHashSet();
        // 同一限购编号只能有一种周期和次数，已有目录占用的编号沿用原定义。
        var accountRules=existing.Values.Where(o=>o.AccountRestriction!=0).GroupBy(o=>o.AccountRestriction)
            .ToDictionary(g=>g.Key,g=>(g.First().AccountPeriod,g.First().AccountLimit));
        var characterRules=existing.Values.Where(o=>o.CharacterRestriction!=0).GroupBy(o=>o.CharacterRestriction)
            .ToDictionary(g=>g.Key,g=>(g.First().CharacterPeriod,g.First().CharacterDailyLimit));
        var seen=existing.Keys.ToHashSet();
        foreach(string section in Sections)
        {
            bool package=section=="package";
            var rows=Regex.Matches(CommerceResourceTexts.Block(shop,section),package
                ?@"(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)\s+-?\d+\s+-?\d+\s+\d+"
                :@"(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
            foreach(Match row in rows)
            {
                uint Number(int field)=>uint.TryParse(row.Groups[field].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?value:0;
                uint sku=Number(1),id=Number(2),count=package?1:Number(3),gold=package?0:Number(4),price=package?Number(5):Number(6),code=package?0:Number(8);
                if(sku is 0 or >int.MaxValue||seen.Contains(sku))continue;
                void Gap(string reason)=>gaps.Add(new(sku,id,section,reason));
                if(Services.Contains(id)||sku==LocalCharacterRenameRules.Commodity){Gap("Service");continue;}
                if(coupons.Contains(sku)){Gap("Coupon");continue;}
                if(price==0&&gold==0||count is 0 or >ushort.MaxValue||price>int.MaxValue||gold>int.MaxValue){Gap("Price");continue;}
                // 点券和金币都写了价格时按点券结算。
                if(price!=0)gold=0;
                var offer=new LocalCashOffer(sku,id,count,price){Gold=gold};
                if(resources.TryResolve("equipment",id) is {} equipment)
                {
                    string text=resources.Text(equipment);
                    if(CommerceResourceTexts.Section(text,"equipment type").Contains("[creature]",StringComparison.Ordinal))
                        try{offer=offer with {Count=1,PetTemplate=LocalPvfSpecialTemplates.Parse(id,text,resources.Hash(equipment))};}
                        catch(InvalidDataException ex){Gap(ex.Message);continue;}
                }
                else if(resources.TryResolve("stackable",id) is null){Gap("Missing");continue;}
                if(offer.PetTemplate is null&&!gifts.PrepareSource(id)){Gap("Template");continue;}
                if(restrictions[sku].FirstOrDefault() is {} limit&&limit[0]>0&&limit[3]>0)
                {
                    uint identity=(uint)limit[0],maximum=(uint)Math.Min(byte.MaxValue,limit[3]);
                    var period=limit[2] switch {1=>LocalCashPurchasePeriod.Daily,101=>LocalCashPurchasePeriod.Weekly,102=>LocalCashPurchasePeriod.Monthly,_=>LocalCashPurchasePeriod.Lifetime};
                    if(limit[4]==1)
                    {
                        if(characterRules.ContainsKey(identity)||accountRules.TryGetValue(identity,out var known)&&known!=(period,maximum)){Gap("Limit");continue;}
                        accountRules[identity]=(period,maximum);
                        offer=offer with {AccountRestriction=identity,AccountLimit=maximum,AccountPeriod=period};
                    }
                    else
                    {
                        if(accountRules.ContainsKey(identity)||characterRules.TryGetValue(identity,out var known)&&known!=(period,maximum)){Gap("Limit");continue;}
                        characterRules[identity]=(period,maximum);
                        offer=offer with {CharacterRestriction=identity,CharacterDailyLimit=maximum,CharacterPeriod=period};
                    }
                }
                else if(code is >0 and <=int.MaxValue)
                {
                    // 行尾的购买编号表示账号只能买一次。
                    if(characterRules.ContainsKey(code)||accountRules.TryGetValue(code,out var known)&&known!=(LocalCashPurchasePeriod.Lifetime,1u)){Gap("Limit");continue;}
                    accountRules[code]=(LocalCashPurchasePeriod.Lifetime,1);
                    offer=offer with {AccountRestriction=code,AccountLimit=1,AccountPeriod=LocalCashPurchasePeriod.Lifetime};
                }
                seen.Add(sku);result.Add(offer);
            }
        }
        return result;
    }
}
