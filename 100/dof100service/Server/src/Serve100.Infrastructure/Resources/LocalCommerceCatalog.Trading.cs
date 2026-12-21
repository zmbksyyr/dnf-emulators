using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    // The trading menu has no ordinary itemshop ID. Bind each price to its
    // declared NPC and purchase kind; the same material has two payment paths.
    private readonly Dictionary<(uint Npc,uint Item,byte Kind),LocalNpcOffer> _trades=[];
    private readonly HashSet<uint> _tradingNpcs=[];
    private void PrepareTradingNpc(uint npc,string text,Dictionary<(uint Item,bool Product),LocalItemTemplate> templates,HashSet<uint> supported)
    {
        var blocks=Regex.Matches(text,@"\[trade item list\]\s+(\d+)\s+(.*?)\[/trade item list\]",RegexOptions.Singleline)
            .Where(m=>m.Groups[1].Value==npc.ToString(CultureInfo.InvariantCulture)).ToArray();
        if(blocks.Length!=1)return;
        try
        {
            var data=new GiftResourceScript(blocks[0].Groups[2].Value);
            string[] fields=data.Section("item list").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length!=4||fields[3]!="1"||!decimal.TryParse(fields[2],NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out var rate)||rate<=0)throw new InvalidDataException("Unsupported trading price row");
            uint item=Number(fields[0],"trading product"),price=Number(fields[1],"trading unit price");
            if(price==0||rate>100||price*rate<1||price*rate>int.MaxValue)throw new InvalidDataException("Invalid trading price");
            var source=new GiftResourceScript(_resources.Text(_resources.Resolve("stackable",item)));
            if(!GiftResourceScript.Integers(source.Section("sale npc index")).Contains(npc)
                ||!GiftResourceScript.Integers(new GiftResourceScript(text).Section("is enable only gold or material")).Contains(item))
                throw new InvalidDataException("Trading product does not declare this NPC or pricing mode");
            var exchange=ReadNpcPurchase(item,templates);
            if(exchange.Equipment||exchange.Purchase is not {Limit:{Account:true,Period:LocalCashPurchasePeriod.Daily}} rule)
                throw new InvalidDataException("Trading product requires an account daily limit");
            _trades.Add((npc,item,1),exchange with {UnitPrice=(uint)decimal.Floor(price*rate),Materials=[],
                Purchase=rule with {Payments=[],ChooseOneMaterial=false}});
            _tradingNpcs.Add(npc);
            supported.Add(item);
            foreach(uint product in GiftResourceScript.Integers(data.Section("shop item")).Distinct())
            {
                var offer=product==item?exchange:ReadNpcPurchase(product,templates);
                if(offer.Equipment||offer.UnitPrice!=0||offer.Purchase is not {Payments.Length:>0} purchase)continue;
                _trades.Add((npc,product,product==item?(byte)2:(byte)0),offer);
                supported.Add(product);
                foreach(var payment in purchase.Payments)supported.Add(payment.Template.TemplateId);
            }
        }
        catch(InvalidDataException ex){_townGaps.Add(new(npc,uint.MaxValue,"etc/tradingsystem.etc",ex.Message));}
    }
    public bool TradingAvailable(LocalCharacter character,uint npc)=>_tradingNpcs.Contains(npc)
        &&_townScenes!.HasNpc(character,npc)&&_visibility!.Allows(character,npc);
    public LocalNpcOffer ResolveTradingNpc(LocalCharacter character,uint npc,uint template,byte kind)
    {
        Ready();
        if(!TradingAvailable(character,npc)||!_trades.TryGetValue((npc,template,kind),out var offer))
            throw new InvalidDataException("Trading NPC, product or payment is unavailable in the current scene");
        return QualifiedPurchase(character,offer);
    }
}
