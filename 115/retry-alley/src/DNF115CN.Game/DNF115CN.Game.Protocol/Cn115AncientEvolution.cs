#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY V5-EV-1] A private, two-step local action for authored direct conversion books. Do not infer PVP eligibility or turn random outcomes into client choices.
// Ticket families have different attribute policies, independent of the window name.
public sealed class Cn115AncientEvolution(PvfGameContent live,SqliteCharacterStore characters,SqliteInventoryStore store,
    Cn115Inventory inventory,Cn115ShopInventory shop,Cn115BootstrapOptions options)
{
    private const uint Extract=10424744, Transfer=10424746;
    // [SERVER_POLICY V5-EV-ASCEND] Only authored single-input 115 epic recipes.
    // These books take neither the armory refund nor a separate awakening charge.
    private static bool AscendPlan(uint book)=>book is (>=10420343 and <=10420385) or 10424446;
    private static bool Conquest(uint book)=>book is 10409654 or 10409655 or 490039788;
    private static bool StarWeapon(uint book)=>book is (>=10410755 and <=10410759) or (>=10414756 and <=10414760) or (>=490041395 and <=490041399);
    private static bool ProfessionWeapon(uint book)=>StarWeapon(book) || book is (>=10417748 and <=10417752) or (>=10422220 and <=10422224) or 10423538 or 10423539;
    private static bool FreeProfession(uint book)=>book is (>=490041395 and <=490041399) or (>=10422220 and <=10422224) or 10423539;
    private static bool VenusStone(uint b)=>b is (>=10408239 and <=10408241) or (>=10414776 and <=10414778) or (>=490041280 and <=490041282);
    private static bool AccessoryStone(uint b)=>b is (>=10408253 and <=10408256) or (>=10414779 and <=10414782) or (>=490041283 and <=490041286);
    private static bool ChangingStone(uint b)=>VenusStone(b) || b is (>=10408253 and <=10408264) or (>=10414779 and <=10414790) or (>=490041283 and <=490041294);
    private static bool SetCoupon(uint b)=>b is (>=490013221 and <=490013229) or (>=490703903 and <=490703911);
    private static bool ClothPlan(uint b)=>b is (>=10305605 and <=10305609) or 10308046;
    private static bool JewelPlan(uint b)=>b is 10306619 or 10306620 or 490010268 or 490010269;
    private static bool SpecialPlan(uint b)=>b is >=490012249 and <=490012258;
    private static bool AlternativePlan(uint b)=>ChangingStone(b) || SetCoupon(b) || ClothPlan(b) || JewelPlan(b) || SpecialPlan(b) || b==5300;
    private static int AlternativeGroups(uint b)=>b switch
    {
        5300=>1,_ when VenusStone(b)=>10,_ when ChangingStone(b)=>6,
        (>=490013221 and <=490013225) or (>=490703903 and <=490703907) or (>=490012251 and <=490012255) or 490012258=>5,
        _ when ClothPlan(b)=>5,_=>3
    };
    private static int AlternativeMinLevel(uint b)=>b==5300?14:ChangingStone(b) || SetCoupon(b)?1:95;
    // [SERVER_POLICY V5-EV-ALT] Each zero-index row is another eligible source for
    // ONE equipment slot. Only the selected instance changes. Shop costs are not debits.
    private static bool AlternativeInput(uint b,int[] items,int output,int[] image,HashSet<int> seen,out int sources)
    {
        sources=0;
        if(items.Length==0 || items.Length%3!=0 || output<=0)return false;
        int offset=0;
        while(offset<items.Length && items[offset+2]==0)
        {
            if(items[offset]<=0 || items[offset+1]!=1 || items[offset]==output || !seen.Add(items[offset]))return false;
            sources++;offset+=3;
        }
        var fees=items.AsSpan(offset);
        if(ChangingStone(b))return fees.IsEmpty && (VenusStone(b)?sources==2 && image is [1]:
            sources==(AccessoryStone(b)?3:7) && image is [2]);
        if(image.Length!=0)return false;
        if(SetCoupon(b))return fees.IsEmpty && sources==(AlternativeGroups(b)==5?30:3);
        if(ClothPlan(b))
        {
            int material=b switch {10305605 or 10308046=>3137,10305606=>3141,10305607=>3146,10305608=>3160,_=>3150};
            return sources==5 && fees is [3262,100,1,_,20,2,3155,10,3] && fees[3]==material;
        }
        if(JewelPlan(b))return sources==(b is 10306619 or 490010268?4:2) && fees is [10309021,3,1,10401346,100,2];
        if(b==490012258)return sources==5 && fees is [10309021,3,2,10158964,5,3];
        // The repeated destination in slot 1 is not a second consumable. Use the
        // explicit group amounts (3 + 5), not the conflicting localized 10 + 20.
        if(SpecialPlan(b))return sources==(b is 490012250 or 490012257?1:2) &&
            fees is [_,1,1,10309021,3,2,10158964,5,3] && fees[0]==output;
        return b==5300 && sources==2 && items[0]==31003 && items[3]==404000091 && output==31032 &&
            fees is [3037,166,1,3024,1,2,3047,1,3,3019,1,4];
    }
    private static Recipe? ReadAlternative(PvfGameContent live,uint book,uint source,uint target,int[] fees,
        PvfContentRecord original,PvfContentRecord dest)
    {
        var left=PvfUpgradeTicket.Values(original,"[equipment type]");var right=PvfUpgradeTicket.Values(dest,"[equipment type]");
        if(left.Length!=2 || right.Length!=2 || left[0].ToString()!=right[0].ToString() || source==target)return null;
        string part=left[0].ToString();
        static string Only(PvfContentRecord item,string key)=>PvfUpgradeTicket.Values(item,key).SingleOrDefault().ToString();
        int level=PvfAvatarRecastCatalog.Number(original,"[minimum level]"),next=PvfAvatarRecastCatalog.Number(dest,"[minimum level]");
        int rank=PvfAvatarRecastCatalog.Number(original,"[rarity]"),rarity=PvfAvatarRecastCatalog.Number(dest,"[rarity]");
        if(book==5300)
        {
            if(part!="[weapon]" || level!=5 || next!=15 || rank!=1 || rarity!=2 ||
                Only(original,"[attach type]")!="[free]" || Only(dest,"[attach type]")!="[sealing]")return null;
        }
        else
        {
            if(Only(original,"[attach type]")!="[trade]" || Only(dest,"[attach type]")!="[trade]" ||
                Only(original,"[usable job]")!="[all]" || Only(dest,"[usable job]")!="[all]")return null;
            if(ChangingStone(book))
            {
                var slot=Only(original,"[amalgamation part]");
                if(part!="[amalgamation stone]" || left[1].ToString()!="21" || right[1].ToString()!="21" ||
                    level!=115 || next!=115 || rank!=rarity || rank is not (3 or 4) || slot!=Only(dest,"[amalgamation part]") ||
                    (VenusStone(book)?slot is not ("[coat]" or "[pants]" or "[shoulder]" or "[waist]" or "[shoes]"):
                     AccessoryStone(book)?slot is not ("[amulet]" or "[ring]" or "[wrist]"):
                     slot is not ("[support]" or "[magic stone]" or "[earring]")))return null;
            }
            else
            {
                // Cloth conversion can change the material subtype, never the slot.
                // Eight mismatched coat/pants rows on 490012258 stop before the quote.
                if(next!=95 || rarity!=4 || (ClothPlan(book)?level!=95 || rank!=6:
                    rank!=4 || (SetCoupon(book) || book==490012258?level!=95:level is not (90 or 95))))return null;
                if(AlternativeGroups(book)==5 ? part is not ("[coat]" or "[pants]" or "[shoulder]" or "[waist]" or "[shoes]"):
                    part is not ("[amulet]" or "[ring]" or "[wrist]" or "[support]" or "[magic stone]" or "[earring]"))return null;
            }
        }
        for(int i=0;i<fees.Length;i+=3)if(live.Items.FindStackable((uint)fees[i])==null)return null;
        uint At(int index)=>index<fees.Length?(uint)fees[index]:0;
        return new Recipe(21,source,target,book,At(0),At(1),At(3),At(4),At(6),At(7),At(9),At(10));
    }
    private static bool DimensionBook(uint b)=>b is 10405481 or 10405485;
    private static bool EpicShuffle(uint b)=>b is 10409418 or 490039787 or 490039825;
    private static bool StarShuffle(uint b)=>b is >=10426950 and <=10426952;
    private static bool WeightedDirect(uint b)=>DimensionBook(b) || EpicShuffle(b) || StarShuffle(b);

    // Only direct, non-selectable outcomes. The data contains both per-ten-thousand
    // and per-candidate weights. The sum of the current group is the draw range.
    public sealed class WeightedPlan
    {
        private readonly (uint Item,int End)[] ranges;
        private readonly Recipe prototype;
        public int Group {get;}
        public int Total=>ranges[^1].End;
        public int Length=>ranges.Length;
        internal WeightedPlan(int group,Recipe recipe,(uint Item,int End)[] buckets)
        {
            Group=group;prototype=recipe;ranges=buckets;
        }
        public Recipe Pick(int draw)
        {
            if((uint)draw>=(uint)Total)throw new ArgumentOutOfRangeException(nameof(draw));
            foreach(var bucket in ranges)if(draw<bucket.End)return prototype with{Target=bucket.Item};
            throw new InvalidDataException("Invalid direct outcome intervals");
        }
        internal Recipe Draw()=>Pick(RandomNumberGenerator.GetInt32(Total));
    }
    private static readonly ConditionalWeakTable<PvfGameContent,System.Collections.Concurrent.ConcurrentDictionary<uint,Lazy<Dictionary<uint,WeightedPlan>>>> DirectTables=new();
    public static WeightedPlan? ReadWeightedDirect(PvfGameContent live,uint book,uint source)
    {
        if(!WeightedDirect(book) || live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline || source==0)return null;
        var groups=DirectTables.GetValue(live,_=>new()).GetOrAdd(book,id=>new Lazy<Dictionary<uint,WeightedPlan>>(()=>LoadDirect(live,id)));
        return groups.Value.GetValueOrDefault(source);
    }
    private static Dictionary<uint,WeightedPlan> LoadDirect(PvfGameContent live,uint book)
    {
        bool dimension=DimensionBook(book),epic=EpicShuffle(book),star=StarShuffle(book);
        if(!WeightedDirect(book) || live.Items.FindStackable(book) is not {} ticket)return new();
        var t=live.Source.Read(ticket.Path).ToArray();
        static bool Exact(PvfToken[] tokens,string label,params int[] values)
        {
            int i=Array.FindIndex(tokens,v=>v.Label==label);
            if(i<0 || tokens.Count(v=>v.Label==label)!=1)return false;
            var row=tokens.Skip(i+1).TakeWhile(v=>v.Label==null).ToArray();
            return row.Length==values.Length && row.All(v=>v.IsInteger) && row.Select(v=>v.Bits).SequenceEqual(values);
        }
        static bool One(PvfContentRecord item,string key,string value)
        {
            var field=PvfUpgradeTicket.Values(item,key);return field.Length==1 && field[0].ToString()==value;
        }
        int rarity=book switch {10405481=>3,10405485 or 10426950=>6,10426952=>8,_=>4};
        int groups=dimension?11:epic?132:12;
        // [SERVER_POLICY V5-EV-DRAW] The extra soul/gold/seal charges use the pinned
        // descriptions. Ticket purchase costs do not belong to the conversion.
        uint soul=book switch {10405481=>10361513,10405485=>10361514,_ when epic=>10361515,_=>0};
        uint gold=book switch {10426950=>100000,10426951=>500000,10426952=>1000000,_ when epic=>4000000,_=>0};
        int[] purchase=book switch {10409418=>[10409360,360],490039825=>[490039811,10],_ when star=>[10409360,1920],_=>[]};
        if(!Exact(t,"emancipate ticket",21) || !Exact(t,"minimum level",1) || !Exact(t,"rarity",rarity) ||
            !One(ticket,"[usable job]","[all]") || !One(ticket,"[attach type]","[account]") ||
            (purchase.Length==0?t.Any(x=>x.Label=="need material"):!Exact(t,"need material",purchase)) ||
            t.Count(x=>x.Label=="maintain socket stat")!=(dimension?1:0) ||
            (star?!Exact(t,"emancipate result selection fx type",1):t.Any(x=>x.Label=="emancipate result selection fx type")) ||
            t.Count(x=>x.Label=="ban input item enchent")!=(epic?groups:0) ||
            t.Any(x=>x.Label is "recipe result selection" or "emancipate result selection" or "need awakening reset" or "success rate" or "possible job and grow type" or "transformation bonus item" or "output item") ||
            t.Count(x=>x.Label=="emancipate group")!=groups || t.Count(x=>x.Label=="/emancipate group")!=groups)return new();
        var typed=new Dictionary<uint,(string Part,int Set,int Cap,bool Source)>();
        (string Part,int Set,int Cap,bool Source) Equipment(uint id)
        {
            if(typed.TryGetValue(id,out var known))return known;
            var item=live.Items.FindEquipment(id)??throw new InvalidDataException("Missing direct conversion equipment");
            var rule=PvfEquipmentRules.Read(item);var type=PvfUpgradeTicket.Values(item,"[equipment type]");
            if(rule==null || type.Length!=2 || rule.MinimumLevel!=115 || type[0].ToString()!=rule.Type ||
                !One(item,"[attach type]","[trade]") || !One(item,"[usable job]","[all]") || PvfAvatarRecastCatalog.Number(item,"[rarity]")!=rarity)
                throw new InvalidDataException("Inconsistent direct equipment type or rarity");
            int set=0;
            if(item.Sections.TryGetProperty("[part set index]",out var setRows))
            {
                // Some dimension gear repeats the exact same set tag. Conflicts are invalid.
                if(star || setRows.GetArrayLength() is <1 or >2)throw new InvalidDataException("Unexpected part set");
                foreach(var row in setRows.EnumerateArray())
                {
                    if(row.GetArrayLength()!=1 || !row[0].TryGetInt32(out int tag) || tag is <16201 or >16213 ||
                        (set!=0 && (set!=tag || tag!=16213)))throw new InvalidDataException("Conflicting part set");
                    set=tag;
                }
            }
            if(star?(rule.Type!="[primer]" || type[1].ToString()!="21" || rule.Durability.HasValue):set==0)
                throw new InvalidDataException("Unexpected equipment family");
            bool source=One(item,"[emancipate type]","21");
            if(!source && item.Sections.TryGetProperty("[emancipate type]",out _))throw new InvalidDataException("Unexpected equipment mode");
            return typed[id]=(rule.Type,set,rule.Durability.GetValueOrDefault(),source);
        }
        Dictionary<uint,WeightedPlan> result=new();
        for(int i=0;i<t.Length;i++)
        {
            if(t[i].Label!="emancipate group")continue;
            int j=Array.FindIndex(t,i+1,v=>v.Label=="/emancipate group");if(j<=i+1)return new();
            var block=t[(i+1)..j];i=j;int ordinal=result.Count;
            if(!block[0].IsInteger || block[0].Bits!=ordinal || block.Length<4 || block[1].Label!="thumbnail item" || !block[2].IsInteger || block[2].Bits<=0 || block[3].Label!="input item")return new();
            int endInput=Array.FindIndex(block,v=>v.Label=="/input item");int endOutput=Array.FindIndex(block,v=>v.Label=="/random output item");
            int n=dimension?12:epic?10:11;
            if(endInput!=(dimension?10:7) || endOutput!=endInput+2+2*n || block.Length!=endOutput+(epic?4:3) ||
                block[endInput+1].Label!="random output item" || block[endOutput+1].Label!="recipe image type" ||
                !block[endOutput+2].IsInteger || block[endOutput+2].Bits!=(dimension && ordinal>=5?2:1) ||
                (epic && block[^1].Label!="ban input item enchent") || !block[4].IsInteger || block[4].Bits<=0)return new();
            int src=block[4].Bits;
            if(dimension?!Exact(block,"input item",src,1,0,(int)soul,2,1):!Exact(block,"input item",src,1,0))return new();
            uint source=checked((uint)src);var original=Equipment(source);
            if(!original.Source || (dimension && original.Set!=16213) || (epic && original.Set is <16201 or >16212))return new();
            var buckets=new (uint Item,int End)[n];var ids=new HashSet<uint>{source};var parts=new HashSet<string>{original.Part};var sets=new HashSet<int>();int total=0;
            for(int k=0;k<n;k++)
            {
                int offset=endInput+2+2*k;var id=block[offset];var weight=block[offset+1];
                if(!id.IsInteger || !weight.IsInteger || id.Bits<=0 || weight.Bits!=(dimension?(k<8?833:834):10000))return new();
                uint candidate=checked((uint)id.Bits);var dest=Equipment(candidate);
                if(!ids.Add(candidate) || dest.Source==dimension ||
                    (dimension && (dest.Part!=original.Part || dest.Cap!=original.Cap || dest.Set is <16201 or >16212 || !sets.Add(dest.Set))) ||
                    (epic && (dest.Set!=original.Set || !parts.Add(dest.Part))))return new();
                total=checked(total+weight.Bits);buckets[k]=(candidate,total);
            }
            var entry=new Recipe(21,source,0,book,soul,soul==0?0u:2u,Gold:gold){AlternativeSeals=gold/5000};
            if(!result.TryAdd(source,new WeightedPlan(ordinal,entry,buckets)))return new();
        }
        if(result.Count!=groups || (!dimension && typed.Keys.Any(id=>!result.ContainsKey(id))))return new();
        return result;
    }
    private static byte[] WeightedState(InventoryItemRecord item,Recipe recipe,Cn115Inventory? inventory)
    {
        var from=inventory?.Rule(item.Item);var to=inventory?.Rule(recipe.Target);
        if(inventory==null || from==null || to==null || item.State[13]!=0 || item.State[186]!=0 || recipe.Target==item.Item)
            throw new InvalidDataException("Missing direct equipment or unexpected seal");
        byte tuning=EquipmentAwakeningCn115.Level(item.State);
        if(tuning>(DimensionBook(recipe.Book) || recipe.Book is 10426950 or 10426951?3:0))throw new InvalidDataException("Incompatible tuning");
        int wear=BinaryPrimitives.ReadUInt16LittleEndian(item.State.AsSpan(11));
        if(wear>from.Durability.GetValueOrDefault())throw new InvalidDataException("Invalid direct source durability");
        if(DimensionBook(recipe.Book))
        {
            if(from.Type!=to.Type || from.Durability!=to.Durability)throw new InvalidDataException("Incompatible dimension equipment");
            var copy=item.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(2),recipe.Target);return copy;
        }
        // [SERVER_POLICY] Never erase an unrecognised attribute. Compare against the
        // source defaults except for quality, current wear and supported tuning.
        uint quality=BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
        var basic=inventory.NewItemState(item.Item,quality);basic[197]=tuning;
        BinaryPrimitives.WriteUInt16LittleEndian(basic.AsSpan(11),checked((ushort)wear));
        if(!basic.AsSpan(2).SequenceEqual(item.State.AsSpan(2)))throw new InvalidDataException("Modified random conversion input");
        var output=inventory.NewItemState(recipe.Target,quality);item.State.AsSpan(0,2).CopyTo(output);output[197]=tuning;
        if(from.Durability.HasValue && to.Durability is int cap)
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(11),checked((ushort)Math.Min(wear,cap)));
        return output;
    }
    private static bool LocalPair(uint book)=>Conquest(book) || ProfessionWeapon(book);
    private static string ProfessionJob(uint book)=>book is 10423538 or 10423539?"[imperial knight]":"[archer]";
    public static bool AllowsProfession(uint book,string? job,int growth)
    {
        if(!ProfessionWeapon(book) || job!=ProfessionJob(book))return false;
        uint first=book switch {>=490041395=>490041395,>=10423538=>book,>=10422220=>10422220,
            >=10417748=>10417748,>=10414756=>10414756,_=>10410755};
        return growth==book-first+1;
    }
    private static bool PlainWeapon(uint book)=>book is 10415629 or 10418048;
    private static bool Exchange95(uint book)=>book is >=490705527 and <=490705544;
    private static bool ResetsAwakening(uint book)=>AscendPlan(book) || book==10415629;
    private static bool RebirthPlan(uint book)=>book is (>=10315591 and <=10315594) or 490016967;
    private static bool BlackPlan(uint book)=>book is Extract or Transfer;
    public sealed record TransferOptions(uint First,uint Second,uint Third);
    public sealed record Recipe(int Type,uint Source,uint Target,uint Book,uint Material,uint Count,
        uint Second=0,uint SecondCount=0,uint Third=0,uint ThirdCount=0,uint Fourth=0,uint FourthCount=0,uint Gold=0)
    {
        public TransferOptions? Choices { get; init; }
        public uint Bonus { get; init; }
        public int SuccessRate { get; init; }
        public uint AlternativeSeals { get; init; }
        public Dictionary<uint,long> SealCosts()
        {
            if(AlternativeSeals==0 || Gold==0 || !(LocalPair(Book) || EpicShuffle(Book) || StarShuffle(Book) || Book is 10414474 or 10417580))throw new InvalidDataException("No alternative seal payment");
            var result=Costs();
            if(!result.Remove(0))throw new InvalidDataException("Missing alternative gold value");
            result.Add(10401346,AlternativeSeals);
            return result;
        }
        public Dictionary<uint,long> Costs()=>Costs(0);
        public Dictionary<uint,long> Costs(uint chosen)
        {
            if(Type==EarlyGrowth)
            {
                if(chosen!=0 || this!=new Recipe(EarlyGrowth,Source,Target,0,10000224,1) || Source==0 || Target==0 || Source==Target)
                    throw new InvalidDataException("Invalid early growth price");
                return new Dictionary<uint,long>{{Material,Count}};
            }
            var result=new Dictionary<uint,long>{{Book,1}};
            if(Book==Transfer)
            {
                if(Choices is not {} c || chosen==0 || (chosen!=c.First && chosen!=c.Second && chosen!=c.Third))
                    throw new InvalidDataException("Missing authored transfer material");
                result.Add(chosen,1);
                return result;
            }
            if(chosen!=0)throw new InvalidDataException("Unexpected material selection");
            if(Type==21 && StarShuffle(Book))
            {
                if(Material!=0 || Count!=0 || Second!=0 || Third!=0 || Fourth!=0 || Gold==0 || AlternativeSeals==0)
                    throw new InvalidDataException("Unexpected primer price");
                result.Add(0,Gold);return result;
            }
            if(Type==21 && (SingleInput(Book) || Book==10422198) && Material==0 && Count==0 && Second==0 && Third==0 && Fourth==0)return result;
            result.Add(Material,Count);
            if(Second!=0)result.Add(Second,SecondCount);
            if(Third!=0)result.Add(Third,ThirdCount);
            if(Fourth!=0)result.Add(Fourth,FourthCount);
            if(Gold!=0)result.Add(0,Gold);
            return result;
        }
    }
    // [SERVER_POLICY V5-EV-LEGACY] Explicit local choice through the existing
    // private town action. The native selector field is not established. Do not
    // treat generic ticket tails or a guessed ordinal as an item choice.
    private static bool LegacyBook(uint b)=>b is 10414474 or 10417580 or 10422198 or 490040843;
    private static uint[] LegacyPool(uint source)=>source switch
    {
        102000897 or 102010944 or 102020843 or 102040879=>[102000897,102010944,102020843,102040879],
        102000912 or 102010959 or 102020858 or 102040892=>[102000912,102010959,102020858,102040892],
        102000913 or 102010960 or 102020859 or 102040893=>[102000913,102010960,102020859,102040893],
        102000914 or 102010961 or 102020860 or 102040894=>[102000914,102010961,102020860,102040894],
        _=>[]
    };
    public static bool AllowsLegacyChoice(uint book,string? job,int growth)=>LegacyBook(book) && job is "[fighter]" or "[at fighter]" &&
        (growth is 1 or 3 or 4 || (growth==0 && book!=490040843));
    public static Recipe? LegacyChoice(PvfGameContent live,uint book,uint source,uint target)
    {
        var pool=LegacyPool(source);
        if(!LegacyBook(book) || source==target || !pool.Contains(target) || live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline ||
           live.Items.FindStackable(book) is not {} ticket)return null;
        var fields=live.Source.Read(ticket.Path).ToArray();
        if(fields.Any(v=>v.Label is "emancipate group" or "random output item" or "recipe result selection" or "need material") ||
           fields.Count(v=>v.Label=="possible job and grow type")!=1 || fields.Count(v=>v.Label=="emancipate ticket")!=1 ||
           PvfAvatarRecastCatalog.Number(ticket,"[emancipate ticket]")!=21 ||
           PvfUpgradeTicket.Values(ticket,"[action type]").SingleOrDefault().ToString()!="[primeval legacy item change tickets]")return null;
        var eligibility=PvfUpgradeTicket.Values(ticket,"[possible job and grow type]");
        if(eligibility.Length!=(book==490040843?12:16))return null;
        var seen=new HashSet<(string,int)>();
        for(int i=0;i<eligibility.Length;i+=2)
        {
            var job=eligibility[i].ToString();
            if(!eligibility[i+1].TryGetInt32(out int growth) || !AllowsLegacyChoice(book,job,growth) || !seen.Add((job,growth)))return null;
        }
        foreach(uint id in new[]{source,target})
        {
            if(live.Items.FindEquipment(id) is not {} item || PvfEquipmentRules.Read(item) is not {Type:"[weapon]",MinimumLevel:115,Durability:48} ||
               PvfAvatarRecastCatalog.Number(item,"[rarity]")!=8 || PvfAvatarRecastCatalog.Number(item,"[sub type]") is not (0 or 1 or 2 or 5) ||
               !PvfUpgradeTicket.Values(item,"[usable job]").Select(t=>t.ToString()).Order().SequenceEqual(new[]{"[at fighter]","[fighter]"}.Order()))return null;
        }
        if(book==10422198)return new(21,source,target,book,0,0);
        // The fourth text has no separator and names a different currency. Only
        // offer its identified gold route, never substitute a pilgrimage stamp.
        if(live.Items.FindStackable(10361516)==null || (book!=490040843 && live.Items.FindStackable(10401346)==null))return null;
        return new Recipe(21,source,target,book,10361516,5,Gold:50000000){AlternativeSeals=book==490040843?0u:10000u};
    }
    public static byte[] LegacyState(InventoryItemRecord item,Recipe rule)
    {
        if(rule.Type!=21 || !LegacyBook(rule.Book) || rule.Source!=item.Item || rule.Source==rule.Target || !LegacyPool(item.Item).Contains(rule.Target) ||
           item.Address.Space!=0 || item.Address.Slot<9 || item.State.Length!=212 || item.Auxiliary.Length!=0 || item.AvatarSuffix!=0 ||
           item.Fusion is {Length:>0} || item.Sockets.Length!=0 || item.State[60]>2 || item.State[13]!=0 || item.State[186]!=0 ||
           BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2))!=item.Item || BinaryPrimitives.ReadUInt16LittleEndian(item.State.AsSpan(11))>48 ||
           EquipmentAwakeningCn115.Level(item.State)>3)throw new InvalidDataException("Incompatible legacy weapon");
        _=EquipmentEnhancementCn115.Read(item.State);_=EquipmentForgingCn115.Read(item.State);
        var bytes=item.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2),rule.Target);return bytes;
    }
    private sealed record LegacyPrice(short Slot,long BookInstance,long Version,bool Stamps);
    private sealed record LegacyQuote(InventoryItemRecord Gear,Recipe Rule,InventoryCraftRevision Revision,LegacyPrice Price,
        byte[] Result,Cn115EquipmentCosts.Plan Payment);
    private LegacyQuote? QuoteLegacy(CharacterRecord role,short ticketSlot,short gearSlot,uint target)
    {
        if(ticketSlot<2 || gearSlot<9 || gearSlot==ticketSlot || target==0)return null;
        var view=store.ReadBagCraftState(role.AccountId,role.Id,gearSlot);
        var paper=view.Items.SingleOrDefault(x=>x.Address==new ItemAddress(0,ticketSlot));
        var gear=view.Items.SingleOrDefault(x=>x.Address==new ItemAddress(0,gearSlot));
        if(gear==null || paper==null || gear.Instance==paper.Instance || view.Revision is not {} rev || rev.Instance!=gear.Instance ||
           !AllowsLegacyChoice(paper.Item,inventory.JobToken(role),role.Growth) || LegacyChoice(live,paper.Item,gear.Item,target) is not {} rule ||
           inventory.Rule(gear.Item)==null || inventory.Rule(target)==null)return null;
        byte[] result=LegacyState(gear,rule);
        var candidates=view.Items.Where(i=>i.Item!=paper.Item || i.Instance==paper.Instance).ToArray();
        var (expected,cost)=QuoteBook(role,candidates,rule);
        var materials=cost.Materials;
        if(cost.GoldCost!=expected.GetValueOrDefault(0u) || cost.AccountGold!=null || cost.Credits.Length!=0 ||
           cost.Shared.Length!=(rule.Material==0?0:1) || cost.Shared.Any(m=>m.Item!=10361516 || m.Count!=5) ||
           materials.Count(m=>m.Item.Item==paper.Item)!=1 || !materials.Any(m=>m.Item.Instance==paper.Instance && m.Item.Address==paper.Address && m.Count==1) ||
           materials.Any(m=>m.Item.Address.Space!=0 || m.Item.Fusion is {Length:>0} || m.Item.AvatarSuffix!=0 || m.Item.Instance==gear.Instance || m.Count==0 ||
               (m.Item.Item!=paper.Item && m.Item.Item!=10401346)) || materials.Select(m=>m.Item.Address).Distinct().Count()!=materials.Length ||
           materials.Where(m=>m.Item.Item==10401346).Sum(m=>(long)m.Count)!=expected.GetValueOrDefault(10401346u))return null;
        return new(gear,rule,rev,new(ticketSlot,paper.Instance,rev.Expected,expected.ContainsKey(10401346u)),result,cost);
    }
    private Result LegacyPreview(GameConnectionState connection,CharacterRecord role,long selection,string[] tokens)
    {
        pending.Remove(connection);
        if(tokens.Length is not (5 or 6) || !short.TryParse(tokens[3],NumberStyles.None,CultureInfo.InvariantCulture,out var ticketSlot) ||
           !short.TryParse(tokens[4],NumberStyles.None,CultureInfo.InvariantCulture,out var slot) || ticketSlot<2 || slot<9 || slot==ticketSlot)
            return new("[畅玩进化] 传世 票格 武器格 [目标编号]");
        if(tokens.Length==5)
        {
            var bag=store.List(role.AccountId,role.Id);
            var paper=bag.SingleOrDefault(x=>x.Address==new ItemAddress(0,ticketSlot));var gear=bag.SingleOrDefault(x=>x.Address==new ItemAddress(0,slot));
            if(paper==null || gear==null || !AllowsLegacyChoice(paper.Item,inventory.JobToken(role),role.Growth))return new("[畅玩进化] 传世券或职业不符");
            var choices=LegacyPool(gear.Item).Where(id=>id!=gear.Item && LegacyChoice(live,paper.Item,gear.Item,id)!=null).ToArray();
            if(choices.Length!=3)return new("[畅玩进化] 无适用传世武器");
            return new($"[畅玩进化] 传世 {ticketSlot} {slot} 目标任选：{string.Join(" ",choices)}");
        }
        if(!uint.TryParse(tokens[5],NumberStyles.None,CultureInfo.InvariantCulture,out var chosen))return new("[畅玩进化] 目标编号无效");
        LegacyQuote? quote;
        try{quote=QuoteLegacy(role,ticketSlot,slot,chosen);}
        catch(InvalidDataException){return new("[畅玩进化] 武器状态或材料不足");}
        if(quote==null)return new("[畅玩进化] 传世武器、职业或目标不符");
        string price=quote.Rule.Material==0?"仅扣券":quote.Price.Stamps?"太初灵魂5 巡礼之印10000":"太初灵魂5 金币50000000";
        string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        pending.AddOrUpdate(connection,new Offer(role.AccountId,role.Id,selection,quote.Gear.Instance,slot,quote.Rule,quote.Gear.State.ToArray(),code,
            Environment.TickCount64+60000,quote.Price));
        return new($"[畅玩进化] 传世 {quote.Rule.Source} → {quote.Rule.Target} 券{quote.Rule.Book} {price} 确认码 {code}");
    }
    private Result LegacyConfirm(CharacterRecord role,Offer op,LegacyPrice expected,Action current)
    {
        LegacyQuote? q;
        try{q=QuoteLegacy(role,expected.Slot,op.Slot,op.Recipe.Target);}
        catch(InvalidDataException){return new("[畅玩进化] 武器状态或材料不足");}
        if(q==null || q.Price!=expected || q.Rule!=op.Recipe || q.Gear.Instance!=op.Instance || !q.Gear.State.AsSpan().SequenceEqual(op.State))
            return new("[畅玩进化] 武器或报价已变化，请重新预览");
        string key=FormattableString.Invariant($"ancient-evolution:{op.Instance}:{q.Rule.Source}:legacy:{q.Rule.Book}:{expected.Version}");
        var identity=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{key}:27:{expected.BookInstance}:{expected.Slot}:{op.Slot}:{q.Rule.Target}:{(expected.Stamps?1:0)}"));
        byte[] saved=Encoding.UTF8.GetBytes(q.Rule.Target.ToString(CultureInfo.InvariantCulture));var cost=q.Payment;current();
        var result=store.EnhanceOnce(role.AccountId,role.Id,key,identity,q.Gear,q.Result,cost.Materials,cost.Gold,cost.GoldCost,cost.Shared,saved,
            q.Rule.Target,craftRevisions:[q.Revision],ensureCurrentSelection:current);
        if(result==null)return new("[畅玩进化] 库存已变化");
        return new($"[畅玩进化] 传世 {(result.Replayed?"已处理":"已完成")} {q.Rule.Source} → {q.Rule.Target}",true);
    }

    // [SERVER_POLICY V5-EV-CHOICE] Single 56.2.17.0 price catalogue. Validate
    // the live ticket, its typed inputs, and weighted outcomes independently.
    // Shop purchase rows are not a second transformation price.
    public sealed record SelectionPrice(string Kind,int Groups,int Keys,uint Souls,uint Gold,uint Stamps,uint Bonus,
        bool BanTag,bool DenyModified,bool KeepSockets,bool LocalPrice,bool AuthoredCosts);
    public static SelectionPrice? SelectionFee(uint book)=>book switch
    {
        10408229 or 10412092=>new("stone",30,30,0,0,200,0,false,false,false,false,true),
        10408230 or 10412093=>new("stone",30,30,0,0,100,0,false,false,false,false,true),
        10408242 or 10412094=>new("stone",72,72,0,0,200,0,false,false,false,false,true),
        10408243 or 10412095=>new("stone",72,72,0,0,100,0,false,false,false,false,true),
        10409416 or 10412129 or 10413676 or 490039823=>new("jewel",36,36,1,10000000,2000,10409489,false,false,false,false,false),
        10409417 or 10412130 or 10413677=>new("jewel",36,36,1,5000000,1000,10403609,true,true,false,false,false),
        10410743 or 10410745 or 10410747 or 10410748 or 10410750 or 10414744 or 10414746 or 10414748 or 10414749 or 10414751 or 10417736 or 10417738 or 10417740 or 10417741 or 10417743=>new("weapon",1,5,1,1500000,300,0,false,false,false,false,false),
        10410744 or 10410746 or 10410749 or 10410751 or 10410753 or 10410754 or 10414745 or 10414747 or 10414750 or 10414752 or 10414754 or 10414755 or 10417737 or 10417739 or 10417742 or 10417744 or 10417746 or 10417747=>new("weapon",1,4,1,1500000,300,0,false,false,false,false,false),
        10410752 or 10414753 or 10417745=>new("weapon",1,3,1,1500000,300,0,false,false,false,false,false),
        10412088=>new("jewel",36,36,1,0,1000,10403609,true,true,false,false,true),
        10413816 or 10413818 or 10413820 or 10413821 or 10413823 or 10414762 or 10414764 or 10414766 or 10414767 or 10414769=>new("weapon",20,20,1,10000000,2000,0,false,false,false,false,false),
        10413817 or 10413819 or 10413822 or 10413824 or 10413826 or 10413827 or 10414763 or 10414765 or 10414768 or 10414770 or 10414772 or 10414773=>new("weapon",16,16,1,10000000,2000,0,false,false,false,false,false),
        10413825 or 10414771=>new("weapon",12,12,1,10000000,2000,0,false,false,false,false,false),
        10415088 or 10417362 or 10417378 or 10417714 or 10417978 or 10419177 or 10419276=>new("stone",72,72,0,0,0,0,false,false,false,true,false),
        10419058 or 10419060 or 10419062 or 10419063 or 10419065=>new("weapon",20,20,0,0,0,0,false,false,false,false,false),
        10419059 or 10419061 or 10419064 or 10419066 or 10419068 or 10419069=>new("weapon",16,16,0,0,0,0,false,false,false,false,false),
        10419067=>new("weapon",12,12,0,0,0,0,false,false,false,false,false),
        10420613=>new("jewel",36,36,0,0,0,0,true,true,false,true,false),
        10422208 or 10422210 or 10422212 or 10422213 or 10422215 or 490041383 or 490041385 or 490041387 or 490041388 or 490041390=>new("weapon",1,5,0,0,0,0,false,false,false,false,false),
        10422209 or 10422211 or 10422214 or 10422216 or 10422218 or 10422219 or 490041384 or 490041386 or 490041389 or 490041391 or 490041393 or 490041394=>new("weapon",1,4,0,0,0,0,false,false,false,false,false),
        10422217 or 490041392=>new("weapon",1,3,0,0,0,0,false,false,false,false,false),
        10422579 or 10422583=>new("weapon",1,1,1,1500000,300,0,false,false,false,false,false),
        10424014=>new("jewel",36,36,0,0,0,0,false,false,false,true,false),
        490040076 or 490040078=>new("stone",72,72,0,0,0,0,false,false,false,false,false),
        490040077 or 490040079=>new("stone",30,30,0,0,0,0,false,false,false,false,false),
        490040870=>new("jewel",36,36,1,10000000,0,10409489,false,false,false,true,false),
        490040871=>new("jewel",36,36,1,5000000,0,10403609,true,true,false,true,false),
        490041454=>new("jewel",36,36,1,0,0,10409489,false,false,true,false,false),
        490042013=>new("jewel",36,36,1,0,0,10409489,false,false,true,false,true),
        490042679=>new("jewel",36,36,0,0,0,0,false,true,true,false,false),
        _=>null
    };

    public sealed class SelectionPlan
    {
        public SelectionPrice Price {get;}
        public WeightedPlan Choices {get;}
        private readonly HashSet<(string Job,int Growth)> allowed;
        internal SelectionPlan(SelectionPrice price,WeightedPlan choices,HashSet<(string Job,int Growth)> eligible)
        {Price=price;Choices=choices;allowed=eligible;}
        public bool Allows(string? job,int growth)=>Price.Kind!="weapon" || (job!=null && allowed.Contains((job,growth)));
    }
    private static readonly ConditionalWeakTable<PvfGameContent,System.Collections.Concurrent.ConcurrentDictionary<uint,Lazy<Dictionary<uint,SelectionPlan>>>> SelectionTables=new();
    public static SelectionPlan? ReadSelection(PvfGameContent live,uint book,uint source)
    {
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline || SelectionFee(book) is not {} price || source==0)return null;
        return SelectionTables.GetValue(live,_=>new()).GetOrAdd(book,b=>new Lazy<Dictionary<uint,SelectionPlan>>(()=>ParseSelection(live,b,price))).Value.GetValueOrDefault(source);
    }
    private static Dictionary<uint,SelectionPlan> ParseSelection(PvfGameContent live,uint book,SelectionPrice price)
    {
        if(live.Items.FindStackable(book) is not {} ticket)return new();
        var t=live.Source.Read(ticket.Path).ToArray();
        if(t.Count(x=>x.Label=="emancipate ticket")!=1 || PvfAvatarRecastCatalog.Number(ticket,"[emancipate ticket]")!=21 ||
           PvfAvatarRecastCatalog.Number(ticket,"[minimum level]")!=1 || t.Count(x=>x.Label=="emancipate group")!=price.Groups ||
           t.Count(x=>x.Label=="/emancipate group")!=price.Groups || t.Count(x=>x.Label=="recipe result selection")!=price.Groups ||
           t.Count(x=>x.Label=="maintain socket stat")!=(price.KeepSockets?1:0) ||
           t.Count(x=>x.Label=="possible job and grow type")!=(price.Kind=="weapon"?1:0) ||
           t.Count(x=>x.Label=="emancipate result selection fx type")!=(price.Kind=="stone"?0:1) ||
           (price.Kind!="stone" && PvfAvatarRecastCatalog.Number(ticket,"[emancipate result selection fx type]")!=1) ||
           t.Any(x=>x.Label is "success rate" or "output item" or "need awakening reset"))return new();
        if((price.Bonus>0&&live.Items.FindStackable(price.Bonus)==null) || (price.Souls>0&&live.Items.FindStackable(10361516)==null) ||
           (price.Stamps>0&&live.Items.FindStackable(10401346)==null))return new();
        var jobs=new HashSet<(string,int)>();
        if(price.Kind=="weapon")
        {
            var rules=PvfUpgradeTicket.Values(ticket,"[possible job and grow type]");
            if(rules.Length==0 || rules.Length%2!=0)return new();
            for(int k=0;k<rules.Length;k+=2)
            {
                string name=rules[k].ToString();if(!name.StartsWith("[") || !name.EndsWith("]") || !rules[k+1].TryGetInt32(out var growth) || growth<0 || !jobs.Add((name,growth)))return new();
            }
        }
        var verified=new Dictionary<uint,(string Part,int Rank)>();
        (string Part,int Rank) Gear(uint id)
        {
            if(verified.TryGetValue(id,out var found))return found;
            var item=live.Items.FindEquipment(id)??throw new InvalidDataException("Missing selection equipment");
            var rule=PvfEquipmentRules.Read(item);int rank=PvfAvatarRecastCatalog.Number(item,"[rarity]");
            if(rule==null || rule.MinimumLevel!=115 || PvfUpgradeTicket.Values(item,"[attach type]").SingleOrDefault().ToString()!="[trade]" ||
               !(price.Kind switch {
                   "weapon"=>rule.Type=="[weapon]" && rank==8 && rule.Durability==48,
                   "jewel"=>rule.Type is "[amulet]" or "[ring]" or "[wrist]" && rank==8 && !rule.Durability.HasValue,
                   "stone"=>rule.Type=="[amalgamation stone]" && rank is 3 or 4 && !rule.Durability.HasValue,
                   _=>false}))throw new InvalidDataException("Unexpected selection equipment family");
            return verified[id]=(rule.Type,rank);
        }
        int ordinal=0;var result=new Dictionary<uint,SelectionPlan>();
        for(int i=0;i<t.Length;i++)
        {
            if(t[i].Label!="emancipate group")continue;
            int j=Array.FindIndex(t,i+1,x=>x.Label=="/emancipate group");if(j<=i+1)return new();
            var block=t[(i+1)..j];i=j;int cursor=0;
            bool Label(string name)=>cursor<block.Length && block[cursor++].Label==name;
            int Number(){if(cursor>=block.Length || !block[cursor].IsInteger)throw new InvalidDataException("Invalid selection field");return block[cursor++].Bits;}
            uint Positive(){int n=Number();if(n<=0)throw new InvalidDataException("Invalid selection value");return (uint)n;}
            if(Number()!=ordinal || !Label("thumbnail item") || Positive()==0 || !Label("input item"))return new();
            var inputs=new HashSet<uint>();var extras=new Dictionary<uint,uint>();int index=0;
            while(cursor<block.Length && block[cursor].Label==null)
            {
                uint entry=Positive(),units=Positive();int flag=Number();
                if(flag==0){if(units!=1 || index!=0 || !inputs.Add(entry))return new();}
                else if(flag!=++index || !extras.TryAdd(entry,units))return new();
            }
            if(inputs.Count==0 || (inputs.Count>1 && price.Kind!="weapon") || !Label("/input item") || !Label("random output item"))return new();
            if(price.AuthoredCosts)
            {
                if(extras.GetValueOrDefault(10361516u)!=price.Souls || extras.GetValueOrDefault(10401346u)!=price.Stamps ||
                   extras.Keys.Any(k=>k is not (10361516 or 10401346)) || price.Gold>0)return new();
            }
            else if(extras.Count!=0)return new();
            var targets=new HashSet<uint>();var ranges=new List<(uint Item,int End)>();int total=0;
            while(cursor<block.Length && block[cursor].Label==null)
            {
                uint id=Positive();int weight=checked((int)Positive());
                if(inputs.Contains(id) || !targets.Add(id))return new();total=checked(total+weight);ranges.Add((id,total));
            }
            if(ranges.Count is <1 or >35 || !Label("/random output item"))return new();
            if(price.Bonus!=0 && (!Label("transformation bonus item") || Positive()!=price.Bonus || Number()!=1 || !Label("/transformation bonus item")))return new();
            if(!Label("recipe image type"))return new();int image=Number();
            if(!(price.Kind switch{"weapon"=>image==0,"jewel"=>image==1,"stone"=>image is 1 or 2,_=>false}) ||
               !Label("recipe result selection") || (price.BanTag && !Label("ban input item enchent")) || cursor!=block.Length)return new();
            var buckets=ranges.ToArray();
            foreach(uint id in inputs)
            {
                var source=Gear(id);if(targets.Any(n=>Gear(n).Rank!=source.Rank || (price.Kind=="jewel" && !price.DenyModified && Gear(n).Part!=source.Part)))return new();
                var model=new Recipe(21,id,0,book,price.Souls==0?0u:10361516u,price.Souls,Gold:price.Gold){AlternativeSeals=price.Gold==0?0:price.Stamps,Bonus=price.Bonus};
                if(!result.TryAdd(id,new SelectionPlan(price,new WeightedPlan(ordinal,model,buckets),jobs)))return new();
            }
            ordinal++;
        }
        return ordinal==price.Groups && result.Count==price.Keys?result:new();
    }

    // [SERVER_POLICY V5-EV-CHOICE] Validate every possible input before charging.
    // The paid result is an integer interval in the authenticated local catalogue;
    // the action never accepts a client-provided result ID or draw value.
    public static byte[] SelectionState(InventoryItemRecord item,SelectionPlan plan,int draw,Cn115Inventory inventory)
    {
        var rule=plan.Choices.Pick(draw);var fee=plan.Price;
        if(rule.Source!=item.Item || rule.Type!=21 || rule.Target==item.Item || rule.Source==0 || rule.Target==0 ||
           item.Address.Space!=0 || item.Address.Slot<9 || item.State.Length!=212 || item.Auxiliary.Length!=0 ||
           item.Fusion is {Length:>0} || item.AvatarSuffix!=0 || (!fee.KeepSockets && item.Sockets.Length!=0) ||
           BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2))!=item.Item || item.State[60]>2 || item.State[13]!=0 || item.State[186]!=0 ||
           inventory.Rule(item.Item) is not {} source || inventory.Rule(rule.Target) is not {} target || source.Durability!=target.Durability ||
           BinaryPrimitives.ReadUInt16LittleEndian(item.State.AsSpan(11))>source.Durability.GetValueOrDefault() || EquipmentAwakeningCn115.Level(item.State)>3)
            throw new InvalidDataException("Unsupported selection inventory state");
        _=EquipmentEnhancementCn115.Read(item.State);_=EquipmentForgingCn115.Read(item.State);
        if(fee.DenyModified || fee.Kind=="stone")
        {
            // Never carry an enchantment across incompatible slots or drop an
            // unknown modification. Preserve quality, inventory flags and any
            // separately stored sockets explicitly maintained by this ticket.
            uint quality=BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
            byte[] pristine=inventory.NewItemState(item.Item,quality);
            if(!pristine.AsSpan(2).SequenceEqual(item.State.AsSpan(2)))throw new InvalidDataException("Modified transformation input");
            byte[] changed=inventory.NewItemState(rule.Target,quality);item.State.AsSpan(0,2).CopyTo(changed);return changed;
        }
        if(source.Type!=target.Type)throw new InvalidDataException("Cross-slot conversion requires an unmodified item");
        var copy=item.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(2),rule.Target);return copy;
    }

    private sealed record ChoicePrice(short Ticket,long Paper,long Version,uint Gold,uint Stamps,byte[] Sockets);
    private sealed record ChoiceQuote(InventoryItemRecord Gear,SelectionPlan Plan,InventoryCraftRevision Revision,ChoicePrice Quote,Cn115EquipmentCosts.Plan Payment);
    private sealed record PaidChoice(int Schema,long Account,long Character,long Instance,short Slot,long Version,uint Book,uint Source,uint Target,
        int Group,int Roll,uint Bonus,string Code,byte[] State,byte[] Sockets);
    private static string ChoiceKey(long instance,long version)=>FormattableString.Invariant($"ev-option:{instance}:{version}");
    private ChoiceQuote? QuoteChoice(CharacterRecord role,short ticket,short slot)
    {
        if(ticket<2 || slot<9 || ticket==slot)return null;
        var view=store.ReadBagCraftState(role.AccountId,role.Id,slot);
        var paper=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,ticket));
        var gear=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,slot));
        if(paper==null || gear==null || paper.Instance==gear.Instance || view.Revision is not {} rev || rev.Instance!=gear.Instance || rev.Expected>=long.MaxValue-1 ||
           ReadSelection(live,paper.Item,gear.Item) is not {} plan || !plan.Allows(inventory.JobToken(role),role.Growth))return null;
        _=SelectionState(gear,plan,0,inventory);
        var price=plan.Price;var pricing=new Cn115EquipmentCosts(store,shop,options);
        var bag=view.Items.Where(x=>x.Item!=paper.Item || x.Instance==paper.Instance).ToArray();
        ChoiceQuote? Pay(uint stamps,uint gold)
        {
            var expected=new Dictionary<uint,long>{{paper.Item,1}};
            if(price.Souls!=0)expected.Add(10361516,price.Souls);
            if(stamps!=0)expected.Add(10401346,stamps);
            if(gold!=0)expected.Add(0,gold);
            var cost=pricing.QuoteReadOnly(role,bag,expected,TimeProvider.System);var rows=cost.Materials;
            if(cost.GoldCost!=gold || cost.AccountGold!=null || cost.Credits.Length!=0 ||
               cost.Shared.Length!=(price.Souls==0?0:1) || cost.Shared.Any(m=>m.Item!=10361516 || m.Count!=price.Souls) ||
               rows.Count(m=>m.Item.Item==paper.Item)!=1 || !rows.Any(m=>m.Item.Instance==paper.Instance && m.Item.Address==paper.Address && m.Count==1) ||
               rows.Length>64 || rows.Any(m=>m.Item.Address.Space!=0 || m.Item.Fusion is {Length:>0} || m.Item.AvatarSuffix!=0 || m.Count==0 ||
                   m.Item.Instance==gear.Instance || (m.Item.Item!=paper.Item && m.Item.Item!=10401346)) || rows.Select(m=>m.Item.Address).Distinct().Count()!=rows.Length ||
               rows.Where(m=>m.Item.Item==10401346).Sum(m=>(long)m.Count)!=stamps)return null;
            return new(gear,plan,rev,new(ticket,paper.Instance,rev.Expected,gold,stamps,gear.Sockets.ToArray()),cost);
        }
        if(price.Stamps>0)
        {
            try{if(Pay(price.Stamps,0) is {} stamped)return stamped;}
            catch(InvalidDataException)when(price.Gold>0){ /* Whole-price fallback only. */ }
            if(price.Gold==0)return null;
        }
        return Pay(0,price.Gold);
    }
    private static string ChoiceSummary(PaidChoice p)=>$"[畅玩进化] 待选 {p.Source} → {p.Target} 决定码 {p.Code} 接受或保留"+(p.Bonus==0?"":$" 均获{p.Bonus}×1");
    private Result ChoicePreview(GameConnectionState connection,CharacterRecord role,string[] words)
    {
        pending.Remove(connection);
        if(words.Length!=5 || !short.TryParse(words[3],NumberStyles.None,CultureInfo.InvariantCulture,out var ticket) ||
           !short.TryParse(words[4],NumberStyles.None,CultureInfo.InvariantCulture,out var slot))return new("[畅玩进化] 变换 票格 装备格");
        if(store.PendingTransformation(role.AccountId,role.Id)!=null)return new("[畅玩进化] 已有待选，请先查询并决定");
        var q=QuoteChoice(role,ticket,slot);
        if(q==null)return new("[畅玩进化] 变换券、职业、装备或费用不符");
        var fee=q.Plan.Price;var bill=q.Quote;var rule=q.Plan.Choices.Pick(0) with{Target=0};
        string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        pending.AddOrUpdate(connection,new Offer(role.AccountId,role.Id,connection.Session.SelectionRevision,q.Gear.Instance,slot,rule,q.Gear.State.ToArray(),code,
            Environment.TickCount64+60000,Choice:bill));
        string policy=fee.LocalPrice?" 单机定价":"";
        string cost=(fee.Souls>0?$" 太初灵魂{fee.Souls}":"")+(bill.Gold>0?$" 金币{bill.Gold}":bill.Stamps>0?$" 巡礼之印{bill.Stamps}":"");
        return new($"[畅玩进化] 变换 {rule.Source} 券{rule.Book}×1{cost}{policy} 确认即扣费，保留不退 确认码 {code}");
    }

    private Result ChargeChoice(CharacterRecord role,Offer op,ChoicePrice expected,Action current)
    {
        if(store.PendingTransformation(role.AccountId,role.Id)!=null)return new("[畅玩进化] 已有待选，请先查询并决定");
        var q=QuoteChoice(role,expected.Ticket,op.Slot);
        if(q==null || q.Gear.Instance!=op.Instance || q.Quote.Paper!=expected.Paper || q.Quote.Version!=expected.Version ||
           q.Quote.Gold!=expected.Gold || q.Quote.Stamps!=expected.Stamps || !q.Quote.Sockets.AsSpan().SequenceEqual(expected.Sockets) ||
           !q.Gear.State.AsSpan().SequenceEqual(op.State) || (q.Plan.Choices.Pick(0) with{Target=0})!=op.Recipe)
            return new("[畅玩进化] 装备、变换券或报价已变化，请重新预览");
        string key=ChoiceKey(op.Instance,expected.Version);var cost=q.Payment;var choices=q.Plan.Choices;
        var identity=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{key}:27:{expected.Ticket}:{expected.Paper}:{op.Slot}:{op.Recipe.Book}:{op.Recipe.Source}:{expected.Gold}:{expected.Stamps}"));
        int roll=RandomNumberGenerator.GetInt32(choices.Total);var rule=choices.Pick(roll);
        _=SelectionState(q.Gear,q.Plan,roll,inventory);
        var paid=new PaidChoice(1,role.AccountId,role.Id,q.Gear.Instance,op.Slot,expected.Version,rule.Book,rule.Source,rule.Target,
            choices.Group,roll,q.Plan.Price.Bonus,Convert.ToHexString(RandomNumberGenerator.GetBytes(6)),q.Gear.State,q.Gear.Sockets);
        byte[] saved=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(paid);
        var offer=new SqliteInventoryStore.SelectionReceipt(key,saved);current();
        // A draw advances the ordinary instance revision, but never replaces the
        // source item. A reconnect reads this exact result, not a second roll.
        var result=store.EnhanceOnceValidatedProjected(null,role.AccountId,role.Id,key,identity,q.Gear,q.Gear.State.ToArray(),cost.Materials,
            cost.Gold,cost.GoldCost,cost.Shared,saved,craftRevisions:[q.Revision],ensureCurrentSelection:current,
            commitDomain:(db,tx)=>SqliteInventoryStore.CheckTransformation(db,tx,role.AccountId,role.Id,offer,false));
        if(result==null)return new("[畅玩进化] 库存或待选已变化，请查询");
        if(result.Replayed)return new("[畅玩进化] 已处理，请查询待选",true);
        return new(ChoiceSummary(paid),true);
    }
    private Result SettleChoice(CharacterRecord role,string[] tokens,Action current)
    {
        bool query=tokens is [_,_,"待选"];bool accept=tokens[2]=="接受";
        if(!query && tokens is not [_,_,"接受" or "保留",_])return new("[畅玩进化] 待选 / 接受 决定码 / 保留 决定码");
        var offer=store.PendingTransformation(role.AccountId,role.Id);
        if(offer==null)return new("[畅玩进化] 没有待选变换");
        var p=System.Text.Json.JsonSerializer.Deserialize<PaidChoice>(offer.Result);
        if(p==null || p.Schema!=1 || p.Account!=role.AccountId || p.Character!=role.Id || p.Instance<=0 || p.Slot<9 || p.Version is <0 or >=long.MaxValue-1 ||
           p.State is not {Length:212} || p.Sockets==null || p.Code is not {Length:12} || ChoiceKey(p.Instance,p.Version)!=offer.Key ||
           ReadSelection(live,p.Book,p.Source) is not {} plan || plan.Price.Bonus!=p.Bonus || plan.Choices.Group!=p.Group ||
           (uint)p.Roll>=(uint)plan.Choices.Total || plan.Choices.Pick(p.Roll).Target!=p.Target)return new("[畅玩进化] 待选记录不符，未结算");
        if(query)return new(ChoiceSummary(p));
        if(tokens[3]!=p.Code)return new("[畅玩进化] 决定码不符");
        // Only the original, unchanged instance at its quoted location can be
        // transformed. A keep may safely resolve after sale or another craft;
        // it never restores or overwrites the paid snapshot.
        var view=store.ReadBagCraftState(role.AccountId,role.Id,p.Slot);
        var gear=view.Items.SingleOrDefault(i=>i.Instance==p.Instance && i.Address==new ItemAddress(0,p.Slot) && i.Item==p.Source);
        if(gear!=null && (view.Revision is not {} rev || rev.Instance!=p.Instance || rev.Expected!=p.Version+1 ||
           !gear.State.AsSpan().SequenceEqual(p.State) || !gear.Sockets.AsSpan().SequenceEqual(p.Sockets) || gear.Auxiliary.Length!=0 ||
           gear.Fusion is {Length:>0} || gear.AvatarSuffix!=0))gear=null;
        if(accept && (gear==null || !plan.Allows(inventory.JobToken(role),role.Growth)))return new("[畅玩进化] 原装备或职业已变化，仅可保留");
        byte[]? replacement=gear==null?null:accept?SelectionState(gear,plan,p.Roll,inventory):gear.State.ToArray();
        string key="ev-decide:"+offer.Key[10..];string action=accept?"accept":"keep";
        byte[] identity=Encoding.UTF8.GetBytes($"{key}:27:{action}:{p.Code}");
        byte[] saved=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{action}:{p.Source}:{p.Target}:{p.Bonus}"));
        current();bool completed;
        if(gear==null && p.Bonus==0)
            completed=store.CloseTransformationWithoutGrant(role.AccountId,role.Id,offer,identity,saved,current);
        else
        {
            Cn115StackGrantPlanner.Plan? grant=null;
            if(p.Bonus!=0)
            {
                grant=shop.Plan(view.Items,[(p.Bonus,1u)]);
                if(grant==null || grant.NewItems.Length+grant.Updates.Length!=1)return new("[畅玩进化] 奖励空间不足，待选保留");
            }
            var wallet=new Cn115EquipmentCosts(store,shop,options).QuoteReadOnly(role,view.Items,new Dictionary<uint,long>(),TimeProvider.System);
            var result=store.EnhanceOnceValidatedProjected(null,role.AccountId,role.Id,key,identity,gear,replacement,[],wallet.Gold,0,[],saved,
                accept?p.Target:null,deliveries:grant?.NewItems,replacements:grant?.Updates.Select(x=>new EquipmentReplacement(x.Before,x.After)).ToArray(),
                craftRevisions:gear==null?null:[view.Revision!],ensureCurrentSelection:current,
                commitDomain:(db,tx)=>SqliteInventoryStore.CheckTransformation(db,tx,role.AccountId,role.Id,offer,true));
            completed=result!=null;
        }
        if(!completed)return new("[畅玩进化] 库存或待选已变化，请查询");
        return new($"[畅玩进化] 已{(accept?"接受":"保留")} {(accept?p.Target:p.Source)}"+(p.Bonus==0?"":$" 奖励{p.Bonus}×1"),true);
    }
    private Result ChoiceCommand(GameConnectionState connection,CharacterRecord player,string[] tokens,Action current,Offer? op=null)
    {
        try
        {
            if(op?.Choice is {} quote)return ChargeChoice(player,op,quote,current);
            if(tokens[2]=="变换")return ChoicePreview(connection,player,tokens);
            return SettleChoice(player,tokens,current);
        }
        catch(InvalidDataException){return new("[畅玩进化] 变换物品、材料或状态不符，请检查后重试");}
        catch(System.Text.Json.JsonException){return new("[畅玩进化] 待选记录格式不符，未结算");}
    }

    // [SERVER_POLICY V5-EV-CHRONICLE] The source has an untyped conversion
    // block, not a mode-0 marker. Require BOTH an explicit ticket and a known
    // 65 -> 70 link. Nothing here changes the level of an unlevelled object.
    private static int ChronicleDurability(uint source) => source switch
    {
        >=130206 and <=130208 => 60, >=190206 and <=190208 => 50,
        >=250206 and <=250208 => 48, >=370206 and <=370208 => 40,
        _ => 0
    };
    public static Recipe? ChronicleRule(PvfGameContent content,uint ticket,uint source)
    {
        int durability=ChronicleDurability(source);
        if(durability==0 || ticket is not (1229 or 1230) || content.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline ||
           content.Items.FindStackable(ticket) is not {} paper || content.Items.FindEquipment(source) is not {} from ||
           content.Items.FindEquipment(source+18) is not {} to)return null;
        int mode=ticket==1229?0:1;
        var tag=PvfUpgradeTicket.Values(paper,"[emancipate ticket]");
        if(tag.Length!=1 || !tag[0].TryGetInt32(out var actual) || actual!=mode ||
           PvfEquipmentRules.Read(from) is not {MinimumLevel:65} first || PvfEquipmentRules.Read(to) is not {MinimumLevel:70} second ||
           first.Type!=second.Type || first.Durability!=durability || second.Durability!=durability ||
           PvfAvatarRecastCatalog.Number(from,"[rarity]")!=5 || PvfAvatarRecastCatalog.Number(to,"[rarity]")!=5)return null;
        var fields=content.Source.Read(from.Path).ToArray();
        int start=Array.FindIndex(fields,t=>t.Label=="emancipate");
        if(start<0 || fields.Count(t=>t.Label=="emancipate")!=1)return null;
        int stop=Array.FindIndex(fields,start+1,t=>t.Label=="/emancipate");
        if(stop<=start)return null;
        var body=fields[(start+1)..stop];
        if(!body.Where(x=>x.Label!=null).Select(x=>x.Label).SequenceEqual(new[]{"input","/input","output","/output","emancipate explain"}))return null;
        static bool Pair(PvfToken[] data,string label,uint id,int count)
        {
            int n=Array.FindIndex(data,x=>x.Label==label);
            return n>=0 && n+3<data.Length && data[n+1].IsInteger && data[n+1].Bits==id &&
                   data[n+2].IsInteger && data[n+2].Bits==count && data[n+3].Label=="/"+label;
        }
        // 3240 x 15/45 is an acquisition cost on the ticket, not an upgrade cost.
        return Pair(body,"input",3290,50) && Pair(body,"output",source+18,1)
            ?new Recipe(mode,source,source+18,ticket,3290,50):null;
    }
    public static byte[] ChronicleState(InventoryItemRecord gear,Recipe rule)
    {
        int durability=ChronicleDurability(gear.Item);
        if(durability==0 || gear.Instance<=0 || gear.Address.Space!=0 || gear.Address.Slot<9 ||
           rule.Book is not (1229 or 1230) || rule!=new Recipe(rule.Book==1229?0:1,gear.Item,gear.Item+18,rule.Book,3290,50) ||
           gear.Sockets.Length!=0 || gear.Auxiliary.Length!=0 || gear.Fusion is {Length:>0} || gear.AvatarSuffix!=0 ||
           gear.State.Length!=212 || gear.State[13]!=0 || gear.State[186]!=0 || gear.State[60]>2 ||
           BinaryPrimitives.ReadUInt32LittleEndian(gear.State.AsSpan(2))!=gear.Item ||
           BinaryPrimitives.ReadUInt16LittleEndian(gear.State.AsSpan(11))>durability ||
           EquipmentAwakeningCn115.Level(gear.State)!=0 || EquipmentForgingCn115.Read(gear.State)!=0)
            throw new InvalidDataException("Unsupported chronicle armour state");
        var attributes=EquipmentEnhancementCn115.Read(gear.State);
        if(attributes.Card==uint.MaxValue)throw new InvalidDataException("Invalid chronicle enchantment");
        var result=EquipmentEnhancementCn115.Apply(gear.State,rule.Type==0?new(0,0,0,0,0):attributes);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2),rule.Target);
        result.AsSpan(60,9).Clear(); // embedded emblems and sockets on armour, not avatar attachments
        return result;
    }
    private sealed record ChroniclePrice(short TicketSlot,long TicketInstance,long Version);
    private sealed record ChronicleOffer(Recipe Rule,InventoryItemRecord Gear,InventoryCraftRevision Revision,ChroniclePrice Price,
        Cn115EquipmentCosts.Plan Payment,byte[] Replacement);
    private ChronicleOffer? QuoteChronicle(CharacterRecord role,short ticket,short slot)
    {
        if(ticket<2 || slot<9 || ticket==slot)return null;
        var view=store.ReadBagCraftState(role.AccountId,role.Id,slot);
        var gear=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,slot));
        var paper=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,ticket));
        if(gear==null || paper==null || gear.Instance==paper.Instance || view.Revision is not {} rev || rev.Instance!=gear.Instance ||
           rev.Expected is <0 or long.MaxValue || Cn115ChronicleSources.Resolve(live,paper.Item,gear.Item) is not {} rule)return null;
        var result=Cn115ChronicleSources.Replace(live,gear,rule);
        var available=view.Items.Where(x=>x.Item!=paper.Item || x.Instance==paper.Instance).ToArray();
        var (_,cost)=QuoteBook(role,available,rule);var debit=cost.Materials;
        if(cost.GoldCost!=0 || cost.AccountGold!=null || cost.Shared.Length!=0 || cost.Credits.Length!=0 ||
           debit.Any(x=>x.Count==0 || x.Item.Address.Space!=0 || x.Item.Instance==gear.Instance || x.Item.AvatarSuffix!=0 ||
               x.Item.Fusion is {Length:>0} || (x.Item.Item!=paper.Item && x.Item.Item!=rule.Material)) ||
           debit.Select(x=>x.Item.Address).Distinct().Count()!=debit.Length || debit.Count(x=>x.Item.Item==paper.Item)!=1 ||
           !debit.Any(x=>x.Item.Instance==paper.Instance && x.Item.Item==paper.Item && x.Item.Address==paper.Address && x.Count==1) ||
           debit.Where(x=>x.Item.Item==rule.Material).Sum(x=>(long)x.Count)!=rule.Count)return null;
        return new(rule,gear,rev,new(ticket,paper.Instance,rev.Expected),cost,result);
    }
    private Result ChroniclePreview(GameConnectionState connection,CharacterRecord role,string[] words,Action current)
    {
        pending.Remove(connection);
        if(words is not [_,_,_,var book,var equip] || !short.TryParse(book,NumberStyles.None,CultureInfo.InvariantCulture,out short ticket) ||
           !short.TryParse(equip,NumberStyles.None,CultureInfo.InvariantCulture,out short slot))return new("[畅玩进化] 改造 券格 装备格");
        ChronicleOffer? q;
        try{q=QuoteChronicle(role,ticket,slot);}catch(InvalidDataException){q=null;}
        if(q==null)return new("[畅玩进化] 改造券、勇者装备或材料不符");
        string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));current();
        pending.AddOrUpdate(connection,new Offer(role.AccountId,role.Id,connection.Session.SelectionRevision,q.Gear.Instance,slot,q.Rule,
            q.Gear.State.ToArray(),code,Environment.TickCount64+60000,Chronicle:q.Price));
        string effect=q.Rule.Type==0?"清除":"保留";
        return new($"[畅玩进化] 改造 {q.Rule.Source} → {q.Rule.Target} 券{q.Rule.Book}×1 恶魔结晶×{q.Rule.Count} {effect}强化增幅附魔，清除徽章及槽，不返还 确认码 {code}");
    }
    private Result ChronicleConfirm(CharacterRecord role,Offer op,ChroniclePrice price,Action current)
    {
        ChronicleOffer? q;
        try{q=QuoteChronicle(role,price.TicketSlot,op.Slot);}catch(InvalidDataException){q=null;}
        if(q==null || price!=q.Price || op.Recipe!=q.Rule || op.Instance!=q.Gear.Instance || !q.Gear.State.AsSpan().SequenceEqual(op.State))
            return new("[畅玩进化] 改造报价已变化，请重新预览");
        string key=FormattableString.Invariant($"ancient-evolution:{op.Instance}:{q.Rule.Source}:chronicle:{q.Rule.Book}:{price.Version}");
        var identity=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{key}:27:{price.TicketInstance}:{price.TicketSlot}:{op.Slot}:{q.Rule.Target}"));
        byte[] receipt=Encoding.UTF8.GetBytes(q.Rule.Target.ToString(CultureInfo.InvariantCulture));var cost=q.Payment;current();
        var applied=store.EnhanceOnce(role.AccountId,role.Id,key,identity,q.Gear,q.Replacement,cost.Materials,cost.Gold,0,cost.Shared,receipt,
            q.Rule.Target,craftRevisions:[q.Revision],ensureCurrentSelection:current);
        if(applied==null)return new("[畅玩进化] 库存已变化");
        return new($"[畅玩进化] 改造 {(applied.Replayed?"已处理":"已完成")} {q.Rule.Source} → {q.Rule.Target}",true);
    }

    private sealed record LeapPrice(short Slot,long Scroll,long Version,int Limit,string Debits,bool Early=false);
    private sealed record LeapOffer(Recipe Rule,InventoryItemRecord Gear,InventoryCraftRevision Revision,LeapPrice Price,
        Cn115EquipmentCosts.Plan Cost,byte[] Replacement);
    private Result LeapStatus(CharacterRecord player,string[] words)
    {
        ItemAddress address;
        if(words.Length==3)address=new ItemAddress(3,12);
        else if(words.Length==4 && short.TryParse(words[3],NumberStyles.None,CultureInfo.InvariantCulture,out var slot) && slot>=9)
            address=new ItemAddress(0,slot);
        else return new("[畅玩进化] 成长 [背包格号]，省略查主武器");
        var gear=store.List(player.AccountId,player.Id).SingleOrDefault(x=>x.Address==address);
        if(gear==null || Cn115DragonLeap.Read(live.Items,gear.Item) is not {} s)return new("[畅玩进化] 不是龙跃武器");
        if(s.Stage==7)return new($"[畅玩进化] 龙跃 {s.Source} 7星 已满级");
        int now=store.LeapPoints(player.AccountId,player.Id,gear.Instance,gear.Item,s.Limit);
        if(now<0)return new("[畅玩进化] 武器已变化");
        string hint=s.Stage<=2 && now==s.Limit?" 满成长后在城镇背包使用 !畅玩 进化 升星 格号":"";
        return new($"[畅玩进化] 龙跃 {s.Source} {s.Stage}星 成长 {now}/{s.Limit} {100*now/s.Limit}% 装备主手击杀普通地下城怪物成长{hint}");
    }
    // Only private town commands use this sentinel, never a PVF ticket or client type.
    private const int EarlyGrowth=-1;
    private LeapOffer? QuoteEarly(CharacterRecord player,short slot)
    {
        if(slot<9)return null;
        var view=store.ReadBagCraftState(player.AccountId,player.Id,slot);
        var gear=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,slot));
        if(gear==null || view.Revision is not {} rev || rev.Instance!=gear.Instance || rev.Expected is <0 or long.MaxValue ||
            Cn115DragonLeap.Early(live.Items,gear.Item) is not {} step)return null;
        int earned=store.LeapPoints(player.AccountId,player.Id,gear.Instance,gear.Item,step.Limit);
        if(earned!=step.Limit)return null;
        var after=Cn115DragonLeap.TransformEarly(live.Items,gear,step,earned);
        var rule=new Recipe(EarlyGrowth,step.Source,step.Target,0,10000224,step.Furnace);
        var (_,cost)=QuoteBook(player,view.Items.ToArray(),rule);
        if(cost.GoldCost!=0 || cost.AccountGold!=null || cost.Shared.Length!=0 || cost.Credits.Length!=0 ||
           cost.Materials is not [var payment] || payment.Count!=1 || payment.Item.Item!=rule.Material ||
           payment.Item.Address.Space!=0 || payment.Item.Instance<=0 || payment.Item.Instance==gear.Instance ||
           payment.Item.AvatarSuffix!=0 || payment.Item.Fusion is {Length:>0})return null;
        var fuel=payment.Item;
        var exact=FormattableString.Invariant($"{fuel.Instance}:{fuel.Address.Slot}:{fuel.Item}:1:{Convert.ToHexString(SHA256.HashData(fuel.State))}");
        return new(rule,gear,rev,new(0,0,rev.Expected,earned,exact,Early:true),cost,after);
    }
    private LeapOffer? QuoteLeap(CharacterRecord player,short ticket,short slot)
    {
        if(ticket<2 || slot<9 || ticket==slot)return null;
        var view=store.ReadBagCraftState(player.AccountId,player.Id,slot);
        var gear=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,slot));
        var scroll=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,ticket));
        if(gear==null || scroll==null || gear.Instance==scroll.Instance || view.Revision is not {} rev || rev.Instance!=gear.Instance ||
           rev.Expected is <0 or long.MaxValue || Cn115DragonLeap.Quote(live.Items,gear.Item,scroll.Item) is not {} quote)return null;
        var step=quote.Step;int earned=store.LeapPoints(player.AccountId,player.Id,gear.Instance,gear.Item,step.Limit);
        if(earned!=step.Limit)return null;
        var after=Cn115DragonLeap.Transform(live.Items,gear,quote,earned);
        var rule=new Recipe(quote.Keep?3:2,gear.Item,step.Target,scroll.Item,10000224,step.Furnace);
        var bag=view.Items.Where(x=>x.Item!=scroll.Item || x.Instance==scroll.Instance).ToArray();
        var (_,cost)=QuoteBook(player,bag,rule);var debit=cost.Materials;
        if(cost.GoldCost!=0 || cost.AccountGold!=null || cost.Shared.Length!=0 || cost.Credits.Length!=0 ||
           debit.Any(x=>x.Count==0 || x.Item.Address.Space!=0 || x.Item.Instance==gear.Instance || x.Item.AvatarSuffix!=0 ||
               x.Item.Fusion is {Length:>0} || (x.Item.Item!=scroll.Item && x.Item.Item!=rule.Material)) ||
           debit.Select(x=>x.Item.Address).Distinct().Count()!=debit.Length || debit.Count(x=>x.Item.Item==scroll.Item)!=1 ||
           !debit.Any(x=>x.Item.Instance==scroll.Instance && x.Item.Item==scroll.Item && x.Item.Address==scroll.Address && x.Count==1) ||
           debit.Where(x=>x.Item.Item==rule.Material).Sum(x=>(long)x.Count)!=rule.Count)return null;
        var exact=string.Join(";",debit.OrderBy(d=>d.Item.Instance).Select(d=>FormattableString.Invariant(
            $"{d.Item.Instance}:{d.Item.Address.Slot}:{d.Item.Item}:{d.Count}:{Convert.ToHexString(SHA256.HashData(d.Item.State))}")));
        return new(rule,gear,rev,new(ticket,scroll.Instance,rev.Expected,earned,exact),cost,after);
    }
    private Result LeapPreview(GameConnectionState connection,CharacterRecord player,string[] words,Action current)
    {
        pending.Remove(connection);
        bool early=words[2]=="升星";
        short ticket=0,slot;
        if(early)
        {
            if(words is not [_,_,_,var bagSlot] || !short.TryParse(bagSlot,NumberStyles.None,CultureInfo.InvariantCulture,out slot))
                return new("[畅玩进化] 升星 武器格");
        }
        else if(words is not [_,_,_,var paper,var weapon] || !short.TryParse(paper,NumberStyles.None,CultureInfo.InvariantCulture,out ticket) ||
            !short.TryParse(weapon,NumberStyles.None,CultureInfo.InvariantCulture,out slot))return new("[畅玩进化] 龙跃 券格 武器格");
        LeapOffer? q;
        try{q=early?QuoteEarly(player,slot):QuoteLeap(player,ticket,slot);}catch(InvalidDataException){q=null;}
        if(q==null)return new(early?"[畅玩进化] 需要满成长的1或2星龙跃武器和火炉券":"[畅玩进化] 龙跃卷轴、满成长武器或火炉券不符");
        string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));current();
        pending.AddOrUpdate(connection,new Offer(player.AccountId,player.Id,connection.Session.SelectionRevision,q.Gear.Instance,slot,q.Rule,
            q.Gear.State.ToArray(),code,Environment.TickCount64+60000,Leap:q.Price));
        if(early)return new($"[畅玩进化] 升星 {q.Rule.Source} → {q.Rule.Target} 火炉券×1 无需卷轴 保留强化增幅锻造附魔徽章 确认码 {code}");
        var effect=q.Rule.Type==2?"清除":"保留";
        return new($"[畅玩进化] 龙跃 {q.Rule.Source} → {q.Rule.Target} 卷轴{q.Rule.Book}×1 火炉券×{q.Rule.Count} {effect}强化增幅锻造附魔徽章 确认码 {code}");
    }
    private Result LeapConfirm(CharacterRecord player,Offer op,LeapPrice price,Action current)
    {
        LeapOffer? q;
        try{q=price.Early?QuoteEarly(player,op.Slot):QuoteLeap(player,price.Slot,op.Slot);}catch(InvalidDataException){q=null;}
        if(q==null || q.Price!=price || op.Recipe!=q.Rule || op.Instance!=q.Gear.Instance || !q.Gear.State.AsSpan().SequenceEqual(op.State))
            return new("[畅玩进化] 龙跃报价已变化，请重新预览");
        string key=FormattableString.Invariant($"ancient-evolution:{op.Instance}:{q.Rule.Source}:leap:{q.Rule.Book}:{price.Version}");
        var identity=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{key}:27:{price.Scroll}:{price.Slot}:{op.Slot}:{q.Rule.Target}:{price.Limit}:{price.Debits}"));
        byte[] receipt=Encoding.UTF8.GetBytes(q.Rule.Target.ToString(CultureInfo.InvariantCulture));var cost=q.Cost;current();
        var applied=store.EnhanceOnceValidatedProjected(null,player.AccountId,player.Id,key,identity,q.Gear,q.Replacement,cost.Materials,
            cost.Gold,0,cost.Shared,receipt,q.Rule.Target,craftRevisions:[q.Revision],ensureCurrentSelection:current,
            commitDomain:(db,tx)=>SqliteInventoryStore.LeapFull(db,tx,player.Id,op.Instance,q.Rule.Source,price.Limit));
        if(applied==null)return new("[畅玩进化] 库存或成长已变化");
        return new($"[畅玩进化] 龙跃 {(applied.Replayed?"已处理":"已完成")} {q.Rule.Source} → {q.Rule.Target}",true);
    }


    private sealed record EnergyPrice(short Slot,long Scroll,long Version,int Before,int After,string Debits);
    private sealed record EnergyOffer(Recipe Rule,InventoryItemRecord Gear,InventoryCraftRevision Revision,EnergyPrice Price,Cn115EquipmentCosts.Plan Cost);
    private Result EnergyStatus(CharacterRecord player,string[] words)
    {
        ItemAddress address;
        if(words.Length==3)address=new ItemAddress(3,12);
        else if(words.Length==4 && short.TryParse(words[3],NumberStyles.None,CultureInfo.InvariantCulture,out var slot) && slot>=9)address=new ItemAddress(0,slot);
        else return new("[畅玩进化] 能量 [背包格号]，省略查主武器");
        var gear=store.List(player.AccountId,player.Id).SingleOrDefault(x=>x.Address==address);
        if(gear==null || Cn115EnergyLevel.Read(live.Items,gear.Item) is not {} basis)return new("[畅玩进化] 不是可补充能量的勇者装备");
        int level=store.EnergyLevel(player.AccountId,player.Id,gear.Instance,gear.Item);
        if(level<0)return new("[畅玩进化] 装备已变化");
        var stats=new Dictionary<string,long>();Cn115EnergyLevel.AddStats(stats,basis,level);
        return new($"[畅玩进化] 能量 {gear.Item} {level}/90 穿戴增量 物攻{stats.GetValueOrDefault("physical attack")} 物防{stats.GetValueOrDefault("physical defense")} 魔攻{stats.GetValueOrDefault("magical attack")} 魔防{stats.GetValueOrDefault("magical defense")}");
    }
    private EnergyOffer? QuoteEnergy(CharacterRecord player,short ticket,short slot)
    {
        if(ticket<2||slot<9||ticket==slot)return null;
        var view=store.ReadBagCraftState(player.AccountId,player.Id,slot);
        var gear=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,slot));
        var scroll=view.Items.SingleOrDefault(i=>i.Address==new ItemAddress(0,ticket));
        if(gear==null||scroll==null||gear.Instance==scroll.Instance||view.Revision is not {} rev||rev.Instance!=gear.Instance||rev.Expected is <0 or long.MaxValue)return null;
        int level=store.EnergyLevel(player.AccountId,player.Id,gear.Instance,gear.Item);
        if(Cn115EnergyLevel.Price(live.Items,gear,scroll.Item,level) is not {} quote)return null;
        var rule=new Recipe(5,gear.Item,gear.Item,scroll.Item,quote.Material,quote.Count);
        var (_,cost)=QuoteBook(player,view.Items.Where(i=>i.Item!=scroll.Item||i.Instance==scroll.Instance).ToArray(),rule);var debit=cost.Materials;
        if(cost.GoldCost!=0 || cost.AccountGold!=null || cost.Shared.Length!=0 || cost.Credits.Length!=0 ||
           debit.Any(x=>x.Count==0 || x.Item.Address.Space!=0 || x.Item.Instance==gear.Instance || x.Item.AvatarSuffix!=0 ||
               x.Item.Fusion is {Length:>0} || (x.Item.Item!=scroll.Item && x.Item.Item!=rule.Material)) ||
           debit.Select(x=>x.Item.Address).Distinct().Count()!=debit.Length || debit.Count(x=>x.Item.Item==scroll.Item)!=1 ||
           !debit.Any(x=>x.Item.Instance==scroll.Instance && x.Item.Item==scroll.Item && x.Item.Address==scroll.Address && x.Count==1) ||
           debit.Where(x=>x.Item.Item==rule.Material).Sum(x=>(long)x.Count)!=rule.Count)return null;
        var exact=string.Join(";",debit.OrderBy(d=>d.Item.Instance).Select(d=>FormattableString.Invariant(
            $"{d.Item.Instance}:{d.Item.Address.Slot}:{d.Item.Item}:{d.Count}:{Convert.ToHexString(SHA256.HashData(d.Item.State))}")));
        return new(rule,gear,rev,new(ticket,scroll.Instance,rev.Expected,level,quote.After,exact),cost);
    }
    private Result EnergyPreview(GameConnectionState connection,CharacterRecord player,string[] words,Action current)
    {
        pending.Remove(connection);
        if(words is not [_,_,_,var paper,var weapon] || !short.TryParse(paper,NumberStyles.None,CultureInfo.InvariantCulture,out var ticket) ||
            !short.TryParse(weapon,NumberStyles.None,CultureInfo.InvariantCulture,out var slot))return new("[畅玩进化] 次元 券格 装备格");
        EnergyOffer? q;
        try{q=QuoteEnergy(player,ticket,slot);}catch(InvalidDataException){q=null;}
        if(q==null)return new("[畅玩进化] 次元卷轴、装备等级或异次元碎片不符");
        string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));current();
        pending.AddOrUpdate(connection,new Offer(player.AccountId,player.Id,connection.Session.SelectionRevision,q.Gear.Instance,slot,q.Rule,
            q.Gear.State.ToArray(),code,Environment.TickCount64+60000,Energy:q.Price));
        return new($"[畅玩进化] 次元 {q.Rule.Source} {q.Price.Before}→{q.Price.After}级 卷轴{q.Rule.Book}×1 异次元碎片×{q.Rule.Count} 保留原属性 确认码 {code}");
    }
    private Result EnergyConfirm(CharacterRecord player,Offer op,EnergyPrice price,Action current)
    {
        EnergyOffer? q;
        try{q=QuoteEnergy(player,price.Slot,op.Slot);}catch(InvalidDataException){q=null;}
        if(q==null || q.Price!=price || op.Recipe!=q.Rule || op.Instance!=q.Gear.Instance || !q.Gear.State.AsSpan().SequenceEqual(op.State))
            return new("[畅玩进化] 能量报价已变化，请重新预览");
        string key=FormattableString.Invariant($"ancient-evolution:{op.Instance}:{q.Rule.Source}:energy:{price.Before}:{price.After}:{q.Rule.Book}:{q.Rule.Count}:{price.Version}");
        var identity=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{key}:27:{price.Scroll}:{price.Slot}:{op.Slot}:{Convert.ToHexString(SHA256.HashData(op.State))}:{price.Debits}"));
        var cost=q.Cost;current();
        var applied=store.EnhanceOnceValidatedProjected(null,player.AccountId,player.Id,key,identity,q.Gear,q.Gear.State.ToArray(),cost.Materials,
            cost.Gold,0,cost.Shared,identity,q.Gear.Item,craftRevisions:[q.Revision],ensureCurrentSelection:current,
            commitDomain:(db,tx)=>SqliteInventoryStore.EnergyCommitted(db,tx,player.Id,op.Instance,q.Rule.Source,price.After));
        if(applied==null)return new("[畅玩进化] 库存或等级已变化");
        return new($"[畅玩进化] 次元 {(applied.Replayed?"已处理":"已完成")} {q.Rule.Source} {price.Before}→{price.After}级",true);
    }

    public sealed record Result(string Text,bool Refresh=false);
    private sealed record Offer(long Owner,long Character,long Revision,long Instance,short Slot,Recipe Recipe,byte[] State,string Code,long Until,LegacyPrice? Legacy=null,ChoicePrice? Choice=null,ChroniclePrice? Chronicle=null,LeapPrice? Leap=null,EnergyPrice? Energy=null);
    private readonly ConditionalWeakTable<GameConnectionState,Offer> pending=new();
    public static bool Reserved(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["!畅玩" or "!mm","进化",..];
    private static uint DirectBook(int mode)=>mode switch
    {
        4=>10089568,6=>10099317,18=>10149519,
        >=8 and <=17=>(uint)(10149512+mode),19=>10150749,20=>10164871,22=>10305525,23=>10308623,
        _=>0
    };
    private static bool ClearsOptions(int mode)=>mode is >=8 and <=17 or 20 or 22;
    private static bool MagicTarget(int mode,int level,string part)
    {
        bool inRange=mode switch
        {
            8=>level==15,9=>level is 20 or 25,10=>level is 30 or 35,11=>level is 40 or 45,12=>level is 50 or 55,
            13=>level==60,14=>level==65,15=>level==70,16=>level==80,17=>level==85,20=>level==90,22=>level==95,_=>false
        };
        if(!inRange || (level<=40 && part is "[shoulder]" or "[waist]") || (level<=20 && part=="[shoes]"))return false;
        if(level is 60 or 65 or 70 or 80 or 85 && part=="[support]")return false;
        return !(level is 65 or 70 or 80 or 85 && part is "[magic stone]" or "[magicstone]");
    }
    // [SERVER_POLICY V5-EV-PLAN] Single-source fixed blueprints only. The selected ticket
    // disambiguates recipes that share a source. A ticket's exchange price is not an ingredient.
    // [SERVER_POLICY V5-EV-PLAN-M] Resolve exactly one source plus the authored ordered
    // material inputs. No price, alternate ingredient, weighted or bonus branch is inferred.
    // [SERVER_POLICY V5-EV-GOLD] Current 115 jewelry plans have one wallet row, not
    // a zero-ID stack. Return zero for any ticket outside these authored variants.
    private static int GoldGrade(uint ticket)=>ticket switch
    {
        >=10402857 and <=10402868 or >=10417601 and <=10417612=>4,
        >=10402869 and <=10402880 or >=10425899 and <=10425910 or >=490039832 and <=490039850 or
            490039871 or >=490042696 and <=490042699=>8,
        _=>0
    };
    // [SERVER_POLICY V5-EV-STONE] Only these explicit group pairs convert a loose
    // amalgamation stone to a primer. Neither shop limits nor ticket prices are inputs.
    private static bool PrimerPlan(uint book)=>book is >=10417856 and <=10417866;
    // [SERVER_POLICY V5-EV-ARCHER] The five authored weapon rows require an
    // exact profession and growth. Never infer eligibility from the selected weapon.
    private static bool ArcherPlan(uint book)=>book is >=10413828 and <=10413832;
    private static bool ArcherTicket(PvfContentRecord item,uint book)
    {
        var restriction=PvfUpgradeTicket.Values(item,"[possible job and grow type]");
        return restriction.Length==2 && restriction[0].ToString()=="[archer]" &&
            restriction[1].TryGetInt32(out var growth) && growth==book-10413827;
    }
    public static bool AllowsArcherPlan(uint book,string? job,byte growth)=>
        ArcherPlan(book) && job=="[archer]" && growth==book-10413827;
    private static bool KeepsSockets(uint book)=>!EpicShuffle(book) && !StarShuffle(book) && book!=5300 && !ChangingStone(book) && !LocalPair(book) && !PlainWeapon(book) && !Exchange95(book) && book is not (10315591 or 10315592) && !AscendPlan(book) && !BlackPlan(book) && !ArcherPlan(book) && !PrimerPlan(book) && book!=10306618 && book is not ((>=10314092 and <=10314096) or
        (>=10314100 and <=10314118) or 10317152 or (>=10417601 and <=10417612) or (>=10425899 and <=10425910));
    private static int PlanGroups(uint book)=>book switch
    {
        10315591 or 10315592=>5,10315593 or 10315594 or 490016967=>1,
        _ when AlternativePlan(book)=>AlternativeGroups(book),
        _ when Conquest(book)=>11,_ when ProfessionWeapon(book)=>1,
        10415629=>43,10418048=>42,_ when Exchange95(book)=>2,
        Extract or Transfer or 10420385=>36,
        >=10420343 and <=10420367 or >=10420380 and <=10420384=>10,
        >=10420368 and <=10420379=>8,10424446=>2,
        _ when ArcherPlan(book)=>1,
        10306618 or >=10417856 and <=10417860=>3,>=10417861 and <=10417863=>4,>=10417864 and <=10417866=>8,
        >=10305808 and <=10305810=>31,10404052=>72,>=490014162 and <=490014166=>25,
        >=10305610 and <=10305615 or 490013744 or 490013745=>3,
        >=10314092 and <=10314096=>25,
        >=10314100 and <=10314117 or >=490014670 and <=490014687=>2,
        10314118 or 10317152=>37,10406852 or 10407237 or 10407238=>11,
        >=490010327 and <=490010331=>30,_=>GoldGrade(book)>0?3:0
    };
    private static bool FixedPlan(uint book)=>PlanGroups(book)>0;
    private static bool SingleInput(uint id)=>ChangingStone(id) || SetCoupon(id) || FreeProfession(id) || PlainWeapon(id) || Exchange95(id) || AscendPlan(id) || id is Extract or (>=10305808 and <=10305810) or 10404052 or (>=490014162 and <=490014166);
    private static bool PlanInput(uint book,int[] input)
    {
        if(input is not [>0,1,0,..])return false;
        if(LocalPair(book))return input.Length==3;
        if(GoldGrade(book)==4)return input is [_,_,_,10361515,3,1,10401346,500,2,0,2200000,3];
        if(GoldGrade(book)==8)return input is [_,_,_,10361516,1,1,10401346,4000,2,0,12000000,3];
        return book switch
        {
            // The item description for 10306618 differs from its three authored input rows.
            // Prefer the structured item quantities to the conflicting short description.
            _ when RebirthPlan(book)=>input is [_,_,_,10312876,52,1,3167,132,2,3262,50,3],
            Transfer=>input is [_,_,_,>=10425899 and <=10425910,1,1,>0,1,1,>=10402869 and <=10402880,1,1]
                && input[6] is (>=490039832 and <=490039838) or 490039871 or (>=490042696 and <=490042699),
            _ when ArcherPlan(book)=>input is [_,_,_,10361516,5,1,10401346,4000,2],
            10306618=>input is [_,_,_,10309021,17,1,10158964,38,2,10000224,1,3],
            _ when PrimerPlan(book)=>input is [_,_,_,10415191,5,1,10417867,1,2],
            >=10305610 and <=10305612 or 490013744=>input is [_,_,_,3262,100,1,3160,30,2],
            >=10305613 and <=10305615 or 490013745=>input is [_,_,_,3262,100,1,3155,30,2],
            >=10314092 and <=10314096=>input is [_,_,_,10306750,96,1],
            >=10314100 and <=10314117 or >=490014670 and <=490014687=>input is [_,_,_,10308559,190,1],
            10314118 or 10317152=>input is [_,_,_,10308559,228,1],
            10406852 or 10407237 or 10407238=>input is [_,_,_,10361514,1,1],
            >=490010327 and <=490010331=>input is [_,_,_,10309021,3,1,10401346,100,2],
            _=>SingleInput(book) && input.Length==3
        };
    }
    private static bool PlanExchange(uint book,int[] need)=>book switch
    {
        _ when ClothPlan(book)=>need is [10305892,500],
        _ when JewelPlan(book)=>need is [10305616,480,10401346,200],
        _ when SpecialPlan(book)=>need is [10305616,480,10158964,15],
        _ when PlainWeapon(book)=>need is [10404613,20],
        _ when RebirthPlan(book)=>need is [10315596,600],
        10306618=>need is [10305616,480],
        _ when PrimerPlan(book)=>need is [0,50000],
        >=10305808 and <=10305810=>need is [10161538,15],
        >=10305610 and <=10305615 or 490013744 or 490013745=>need is [10305892,500],
        10407237=>need is [10406851,40],10407238=>need is [10406849,300],
        >=490010327 and <=490010331=>need is [10305616,480,10401346,200],
        _=>need.Length==0
    };
    private static bool PlanLevels(uint book,int level,int grade,int nextLevel,int nextGrade)=>book switch
    {
        10409654=>level==115 && nextLevel==115 && grade==6 && nextGrade==4,
        10409655 or 490039788=>level==115 && nextLevel==115 && grade==3 && nextGrade==6,
        _ when ProfessionWeapon(book)=>level==115 && nextLevel==115 && grade==8 && nextGrade==8,
        _ when PlainWeapon(book)=>level==115 && nextLevel==115 && grade==6 && nextGrade==4,
        _ when Exchange95(book)=>level==95 && nextLevel==95 && grade==4 && nextGrade==4,
        _ when RebirthPlan(book)=>level==100 && nextLevel==100 && grade==6 && nextGrade==4,
        _ when AscendPlan(book)=>level==115 && nextLevel==115 && grade==4 && nextGrade==8,
        _ when ArcherPlan(book) || BlackPlan(book)=>level==115 && nextLevel==115 && grade==8 && nextGrade==8,
        10306618=>level==90 && nextLevel==95 && grade==4 && nextGrade==4,
        _ when PrimerPlan(book)=>level==115 && nextLevel==115 && grade==4 && nextGrade==6,
        >=10305808 and <=10305810=>level==90 && nextLevel==90 && grade==6 && nextGrade==6,
        10404052=>level==115 && nextLevel==115 && grade is 4 or 8 && nextGrade==grade,
        >=10305610 and <=10305615 or 490013744 or 490013745=>level==95 && nextLevel==95 && grade==6 && nextGrade==4,
        10406852 or 10407237 or 10407238=>level==115 && nextLevel==115 && grade==3 && nextGrade==6,
        >=490010327 and <=490010331=>level is 90 or 95 && nextLevel==95 && grade==4 && nextGrade==4,
        _ when GoldGrade(book)>0=>level==115 && nextLevel==115 && grade==GoldGrade(book) && nextGrade==grade,
        _=>level==95 && nextLevel==95 && grade==4 && nextGrade==4
    };
    public static Recipe? ReadFixedPlan(PvfGameContent live,uint book,uint source)
    {
        if(!FixedPlan(book) || live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline ||
            live.Items.FindStackable(book) is not {} ticket || live.Items.FindEquipment(source) is not {} original)return null;
        var t=live.Source.Read(ticket.Path).ToArray();var e=live.Source.Read(original.Path).ToArray();
        static int[] Values(PvfToken[] tokens,string key)
        {
            int i=Array.FindIndex(tokens,x=>x.Label==key);if(i<0 || tokens.Count(x=>x.Label==key)!=1)return [];
            return tokens.Skip(i+1).TakeWhile(x=>x.Label==null).Select(x=>x.IsInteger?x.Bits:-1).ToArray();
        }
        HashSet<int>? seen=null;
        if(AlternativePlan(book))
        {
            string attach=book==5300?"[free]":(ChangingStone(book) && book is not (>=10414776 and <=10414790)) ||
                book is >=490013221 and <=490013229?"[account]":"[trade]";
            if(!Values(t,"minimum level").SequenceEqual([AlternativeMinLevel(book)]) || !Values(t,"rarity").SequenceEqual([book==5300?2:4]) ||
                PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!=attach ||
                PvfUpgradeTicket.Values(ticket,"[usable job]").SingleOrDefault().ToString()!="[all]")return null;
            seen=new();
        }
        bool rebirth=RebirthPlan(book);
        int mode=rebirth?24:21;
        if(!Values(t,"emancipate ticket").SequenceEqual([mode]) || !Values(e,"emancipate type").SequenceEqual([mode]) ||
            t.Count(x=>x.Label=="success rate")!=(rebirth?1:0) ||
            t.Count(x=>x.Label=="need awakening reset")!=(ResetsAwakening(book)?1:0) ||
            t.Count(x=>x.Label=="transformation bonus item")!=(book==Extract?36:0) ||
            t.Count(x=>x.Label=="/transformation bonus item")!=(book==Extract?36:0))return null;
        if(LocalPair(book))
        {
            int rarity=Conquest(book)?(book==10409654?4:6):8;
            string attach=book is >=10410755 and <=10410759?"[trade]":"[account]";
            if(Values(t,"minimum level") is not [1] || !Values(t,"rarity").SequenceEqual([rarity]) ||
                PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!=attach ||
                PvfUpgradeTicket.Values(ticket,"[usable job]").SingleOrDefault().ToString()!="[all]")return null;
        }
        if(PlainWeapon(book) && (Values(t,"minimum level") is not [1] || Values(t,"rarity") is not [4] ||
            Values(t,"need awakening reset").Length!=0 || PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!="[account]"))return null;
        if(Exchange95(book) && (Values(t,"minimum level") is not [95] || Values(t,"rarity") is not [3] ||
            PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!="[account]"))return null;
        if(rebirth && (Values(t,"minimum level") is not [100] || Values(t,"rarity") is not [4] ||
            Values(t,"success rate") is not [1000] || t.Count(x=>x.Label=="maintain ability")!=1 ||
            PvfUpgradeTicket.Values(ticket,"[maintain ability]").SingleOrDefault().ToString()!="grade enchant" ||
            PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!="[account]"))return null;
        if(AscendPlan(book) && (Values(t,"minimum level") is not [1] || Values(t,"rarity") is not [8] ||
            Values(t,"need awakening reset").Length!=0 ||
            PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!="[account]" ||
            PvfUpgradeTicket.Values(ticket,"[usable job]").SingleOrDefault().ToString()!="[all]"))return null;
        if(BlackPlan(book) && (Values(t,"minimum level") is not [115] || Values(t,"rarity") is not [8] ||
            PvfUpgradeTicket.Values(ticket,"[attach type]").SingleOrDefault().ToString()!="[account]"))return null;
        if(ArcherPlan(book))
        {
            if(t.Count(x=>x.Label=="possible job and grow type")!=1 || !ArcherTicket(ticket,book))return null;
        }
        else if(ProfessionWeapon(book))
        {
            var restriction=PvfUpgradeTicket.Values(ticket,"[possible job and grow type]");
            if(t.Count(x=>x.Label=="possible job and grow type")!=1 || restriction.Length!=2 ||
                !restriction[1].TryGetInt32(out var growth) || !AllowsProfession(book,restriction[0].ToString(),growth))return null;
        }
        else if(t.Any(x=>x.Label=="possible job and grow type"))return null;
        bool keepSockets=KeepsSockets(book);
        if(t.Count(x=>x.Label=="maintain socket stat")!=(keepSockets?1:0))return null;
        var need=Values(t,"need material");
        if(!PlanExchange(book,need) || (need.Length==0 && t.Any(x=>x.Label=="need material")))return null;
        uint target=0;int groups=0;int[] selected=[];
        for(int i=0;i<t.Length;i++)
        {
            if(t[i].Label!="emancipate group")continue;
            int j=Array.FindIndex(t,i+1,x=>x.Label=="/emancipate group");if(j<=i+1)return null;
            var block=t[(i+1)..j];
            if(!block[0].IsInteger || block[0].Bits!=groups || block.Any(x=>x.Label is not (null or "input item" or "/input item" or "output item" or "/output item" or "recipe image type" or "transformation bonus item" or "/transformation bonus item")))return null;
            if(book==Extract && (Values(block,"transformation bonus item") is not [10424746,1] ||
                block.Count(x=>x.Label=="/transformation bonus item")!=1))return null;
            if(Conquest(book) && Values(block,"recipe image type") is not [1])return null;
            if((ProfessionWeapon(book) || PlainWeapon(book)) && Values(block,"recipe image type") is not [0])return null;
            if(Exchange95(book) && block.Any(t=>t.Label=="recipe image type"))return null;
            if((BlackPlan(book) || AscendPlan(book)) && Values(block,"recipe image type") is not [2])return null;
            var input=Values(block,"input item");var output=Values(block,"output item");
            if(seen!=null)
            {
                if(output is not [>0,1] || block.Count(x=>x.Label=="recipe image type")!=(ChangingStone(book)?1:0) ||
                    block.Count(x=>x.Label=="/input item")!=1 || block.Count(x=>x.Label=="/output item")!=1 ||
                    !AlternativeInput(book,input,output[0],Values(block,"recipe image type"),seen,out int count))return null;
                for(int slot=0;slot<count;slot++)
                {
                    if(input[slot*3]!=source)continue;
                    if(target!=0)return null;
                    target=(uint)output[0];
                    int skip=count*3+(SpecialPlan(book) && book!=490012258?3:0);
                    selected=input[skip..];
                }
                groups++;i=j;continue;
            }
            if(!PlanInput(book,input) || output is not [>0,1] || input[0]==output[0])return null;
            if(input[0]==source)
            {
                if(target!=0)return null;
                target=(uint)output[0];selected=input;
            }
            groups++;i=j;
        }
        if(groups!=PlanGroups(book) || target==0 || live.Items.FindEquipment(target) is not {} dest)return null;
        if(seen!=null)return ReadAlternative(live,book,source,target,selected,original,dest);
        var left=PvfUpgradeTicket.Values(original,"[equipment type]");var right=PvfUpgradeTicket.Values(dest,"[equipment type]");
        int grade=PvfAvatarRecastCatalog.Number(original,"[rarity]"),level=PvfAvatarRecastCatalog.Number(original,"[minimum level]");
        if(left.Length!=2 || right.Length!=2)return null;
        if(PrimerPlan(book))
        {
            if(left[0].ToString()!="[amalgamation stone]" || right[0].ToString()!="[primer]" ||
                left[1].ToString()!="21" || right[1].ToString()!="21")return null;
        }
        else if(left[0].ToString()!=right[0].ToString())return null;
        // Only authored epic weapon groups can cross weapon subtypes. Both the selected
        // ticket and the current equipment-awakening catalog must specify the same pair.
        // [SERVER_POLICY V5-EV-PLAIN] 10418048's display name differs from its
        // structured rows. Use the authored 6 -> 4 pairs only, never a guessed 4 -> 8.
        if(PlainWeapon(book))
        {
            var entry=live.GetPvfEquipment115().Quote(source,115,"legendary",0,0,1);
            if(left[0].ToString()!="[weapon]" || entry==null || !entry.Upgrades.Contains(target))return null;
        }
        if(Exchange95(book) && left[0].ToString() is not ("[wrist]" or "[ring]" or "[amulet]" or "[support]" or "[magic stone]" or "[earring]"))return null;
        bool ascendWeapon=AscendPlan(book) && book!=10420385;
        if(AscendPlan(book))
        {
            if(ascendWeapon ? left[0].ToString()!="[weapon]" ||
                left[1].ToString() is not ("17" or "18" or "24" or "25") ||
                right[1].ToString() is not ("17" or "18" or "24" or "25") :
                left[0].ToString() is not ("[amulet]" or "[wrist]" or "[ring]") || left[1].ToString()!="21")return null;
            var entry=live.GetPvfEquipment115().Quote(source,115,"epic",ascendWeapon?0:2,0,1);
            if(entry==null || !entry.Upgrades.Contains(target))return null;
        }
        // Only the eight explicit hero-support / stone upgrades cross the 21 -> 22 subtype boundary.
        bool subtypeChange=(book is 10305613 or 10305614 or 10305615 or 490013745) &&
            (left[0].ToString() is "[support]" or "[magic stone]") && left[1].ToString()=="21" && right[1].ToString()=="22";
        if((!ascendWeapon && !subtypeChange && left[1].ToString()!=right[1].ToString()) ||
            !PlanLevels(book,level,grade,PvfAvatarRecastCatalog.Number(dest,"[minimum level]"),PvfAvatarRecastCatalog.Number(dest,"[rarity]")) ||
            PvfUpgradeTicket.Values(original,"[attach type]").SingleOrDefault().ToString()!="[trade]" ||
            PvfUpgradeTicket.Values(dest,"[attach type]").SingleOrDefault().ToString()!=(rebirth?"[sealing]":"[trade]"))return null;
        if(rebirth)
        {
            var part=book switch{10315591 or 10315592=>"[coat]",10315594=>"[earring]",_=>"[wrist]"};
            if(left[0].ToString()!=part || (part=="[coat]" ? left[1].ToString() is not ("19" or "20" or "21" or "22" or "23") : left[1].ToString()!="21"))return null;
        }
        if(ArcherPlan(book) && (left[0].ToString()!="[weapon]" ||
            PvfUpgradeTicket.Values(original,"[usable job]").SingleOrDefault().ToString()!="[archer]" ||
            PvfUpgradeTicket.Values(dest,"[usable job]").SingleOrDefault().ToString()!="[archer]"))return null;
        if(LocalPair(book))
        {
            // The one equipment row is the selected source. Additional fees come from
            // this ticket's localized description, not the shop or the tuning table.
            string role=Conquest(book)?"[all]":ProfessionJob(book);
            if(PvfUpgradeTicket.Values(original,"[usable job]").SingleOrDefault().ToString()!=role ||
                PvfUpgradeTicket.Values(dest,"[usable job]").SingleOrDefault().ToString()!=role ||
                (ProfessionWeapon(book)?left[0].ToString()!="[weapon]":left[0].ToString() is not
                    ("[coat]" or "[pants]" or "[shoulder]" or "[waist]" or "[shoes]" or "[amulet]" or "[wrist]" or "[ring]" or "[support]" or "[magic stone]" or "[earring]")))return null;
            if(FreeProfession(book))return new Recipe(21,source,target,book,0,0);
            (uint soul,uint count,uint gold,uint seals)=book switch
            {
                10409654=>(10361515u,20u,4300000u,860u),
                10409655 or 490039788=>(10361514u,40u,1700000u,340u),
                _=>(10361516u,1u,1500000u,300u)
            };
            if(live.Items.FindStackable(soul)==null || live.Items.FindStackable(10401346)==null)return null;
            return new Recipe(21,source,target,book,soul,count,Gold:gold){AlternativeSeals=seals};
        }
        bool wallet=GoldGrade(book)>0;
        if((wallet || BlackPlan(book)) && left[0].ToString() is not ("[amulet]" or "[wrist]" or "[ring]"))return null;
        for(int i=3;i<selected.Length-(wallet?3:0);i+=3)
            if(live.Items.FindStackable((uint)selected[i])==null)return null;
        uint At(int index)=>index<selected.Length?(uint)selected[index]:0;
        if(BlackPlan(book))
        {
            if(left[1].ToString()!="21" || live.Items.FindStackable(Transfer)==null)return null;
            var pair=new Recipe(21,source,target,book,0,0);
            if(book==Extract)return pair with{Bonus=Transfer};
            // Group 1 is one input with three authored alternatives. Verify each mapping;
            // never charge the soul, seal or gold from that book's standalone recipe.
            var choices=new TransferOptions(At(3),At(6),At(9));
            foreach(uint id in new[]{choices.First,choices.Second,choices.Third})
                if(GoldGrade(id)!=8 || ReadFixedPlan(live,id,source)?.Target!=target)return null;
            return pair with{Choices=choices};
        }
        if(rebirth)return new Recipe(24,source,target,book,At(3),At(4),At(6),At(7),At(9),At(10))
            {SuccessRate=Values(t,"success rate")[0]};
        return new Recipe(21,source,target,book,At(3),At(4),At(6),At(7),wallet?0:At(9),wallet?0:At(10),Gold:wallet?At(10):0);
    }
    // [SERVER_POLICY V5-EV-ARENA] The server has no private-PvP character flag.
    // In local town play require the actual book, the authored arena piece and the
    // source's level. This is not permission for the generic chat conversion path.
    private const uint ArenaBook=10148296;
    public static Recipe? ReadArenaPlan(PvfGameContent live,uint source,byte level)
    {
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline ||
            live.Items.FindStackable(ArenaBook) is not {} ticket ||
            live.Items.FindStackable(2) is not {Path:"stackable/medal.stk"} ||
            live.Items.FindEquipment(source) is not {} gear)return null;
        var cond=PvfUpgradeTicket.Values(ticket,"[action usable condition]");
        if(cond.Length!=1 || cond[0].ToString()!="[privatePvpChar]" ||
            PvfAvatarRecastCatalog.Number(ticket,"[emancipate ticket]")!=7)return null;
        var fields=live.Source.Read(gear.Path).ToArray();
        int start=Array.FindIndex(fields,t=>t.Label=="emancipate");
        if(start<0 || fields.Count(t=>t.Label=="emancipate")!=1 || fields.Count(t=>t.Label=="/emancipate")!=1)return null;
        int end=Array.FindIndex(fields,t=>t.Label=="/emancipate");
        if(end-start!=11)return null;
        var body=fields[(start+1)..end];
        if(body[0].Label!="input" || !body[1].IsInteger || body[1].Bits!=2 || !body[2].IsInteger || body[3].Label!="/input" ||
            body[4].Label!="output" || !body[5].IsInteger || body[5].Bits<=0 || !body[6].IsInteger || body[6].Bits!=1 || body[7].Label!="/output" ||
            body[8].Label!="emancipate type" || !body[9].IsInteger || body[9].Bits!=7)return null;
        uint target=(uint)body[5].Bits;
        if(target==source || live.Items.FindEquipment(target) is not {} next)return null;
        var left=PvfUpgradeTicket.Values(gear,"[equipment type]");var right=PvfUpgradeTicket.Values(next,"[equipment type]");
        if(left.Length!=2 || right.Length!=2 || left[0].ToString()!=right[0].ToString() ||
            PvfUpgradeTicket.Values(gear,"[attach type]").SingleOrDefault().ToString()!="[trade]" ||
            PvfUpgradeTicket.Values(next,"[attach type]").SingleOrDefault().ToString()!="[trade]")return null;
        int price=body[2].Bits,srcLevel=PvfAvatarRecastCatalog.Number(gear,"[minimum level]"),dstLevel=PvfAvatarRecastCatalog.Number(next,"[minimum level]");
        int grade=PvfAvatarRecastCatalog.Number(gear,"[rarity]"),dstGrade=PvfAvatarRecastCatalog.Number(next,"[rarity]");
        if(level<srcLevel || (price,srcLevel,dstLevel,grade,dstGrade) is not
            ((1750,70,80,3,3) or (3500,80,80,3,3) or (7000,80,80,3,6) or
            (14000,80,85,6,6) or (28000,85,85,6,6) or (49000,85,90,6,4)))return null;
        return new(7,source,target,ArenaBook,2,(uint)price);
    }
    public static Recipe? ReadRecipe(PvfGameContent live,uint source)
    {
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline || live.Items.FindEquipment(source) is not {} item)return null;
        var fields=live.Source.Read(item.Path).ToArray();int start=Array.FindIndex(fields,t=>t.Label=="emancipate");
        if(start<0)return null;
        int end=Array.FindIndex(fields,start+1,t=>t.Label=="/emancipate");if(end<0)return null;
        var body=fields[(start+1)..end];
        static int[] Numbers(PvfToken[] data,string label)
        {
            int offset=Array.FindIndex(data,t=>t.Label==label);if(offset<0 || data.Count(t=>t.Label==label)!=1)return [];
            return data.Skip(offset+1).TakeWhile(t=>t.Label==null).Select(t=>t.IsInteger && t.Bits>0?t.Bits:-1).ToArray();
        }
        var type=Numbers(body,"emancipate type");var input=Numbers(body,"input");var output=Numbers(body,"output");
        if(type.Length!=1 || output is not [>0,1] || (uint)output[0]==source)return null;
        int mode=type[0];uint book=DirectBook(mode);if(book==0)return null;
        var ticket=live.Items.FindStackable(book);var target=live.Items.FindEquipment((uint)output[0]);
        if(ticket==null || target==null)return null;
        var tokens=live.Source.Read(ticket.Path).ToArray();
        if(!Numbers(tokens,"emancipate ticket").SequenceEqual(type))return null;
        if(mode is 4 or 6)
        {
            if(input.Length!=2)return null;
        }
        else
        {
            // [SERVER_POLICY V5-EV-DIRECT] The book's [need material] is acquisition data.
            // Conversion consumes exactly one book and the equipment block's [input], never both lists.
            if(fields.Count(t=>t.Label=="emancipate")!=1)
            {
                // Three current mode-23 weapons repeat the very same block. Never flatten or pay it twice.
                if(mode!=23 || fields.Count(t=>t.Label=="emancipate")!=2 || fields.Count(t=>t.Label=="/emancipate")!=2)return null;
                int next=Array.FindIndex(fields,end+1,t=>t.Label=="emancipate");
                if(next<0)return null;
                int last=Array.FindIndex(fields,next+1,t=>t.Label=="/emancipate");if(last<=next)return null;
                var other=fields[(next+1)..last];
                if(!Numbers(other,"input").SequenceEqual(input) || !Numbers(other,"output").SequenceEqual(output) ||
                   !Numbers(other,"emancipate type").SequenceEqual(type))return null;
            }
            var left=PvfUpgradeTicket.Values(item,"[equipment type]");var right=PvfUpgradeTicket.Values(target,"[equipment type]");
            var attach=PvfUpgradeTicket.Values(target,"[attach type]");
            if(left.Length!=2 || right.Length!=2 || !left.Select(x=>x.ToString()).SequenceEqual(right.Select(x=>x.ToString())) ||
                attach.Length!=1 || attach[0].ToString()!="[trade]")return null;
            int grade=PvfAvatarRecastCatalog.Number(item,"[rarity]"),dest=PvfAvatarRecastCatalog.Number(target,"[rarity]");
            string part=left[0].ToString();var need=Numbers(tokens,"need material");
            if(mode==18)
            {
                if(input.Length is not (2 or 6) || input[0]!=10099774 || tokens.Any(t=>t.Label=="need material") || grade!=2 || dest!=3)return null;
            }
            else
            {
                int lvl=PvfAvatarRecastCatalog.Number(item,"[minimum level]");
                if(lvl!=PvfAvatarRecastCatalog.Number(target,"[minimum level]"))return null;
                if(ClearsOptions(mode))
                {
                    int shard=mode switch {20=>10164869,22=>10305524,_=>10149501+mode};
                    if(grade!=2 || dest!=3 || !MagicTarget(mode,lvl,part) || !fields.Any(x=>x.Label=="random option") ||
                       need is not [10163959,20] || input is not [_,10,10099773,12,10100116,24,10100115,36] || input[0]!=shard)return null;
                }
                else if(part!="[weapon]" || grade!=dest || (mode switch
                {
                    19=>grade!=6 || need is not [10150748,4] || input is not [10000204,15,10000327,75],
                    23=>grade!=2 || need is not [10308622,8] || input is not [10308622,2],
                    _=>true
                }))return null;
            }
        }
        var unique=new HashSet<uint>{book};
        for(int i=0;i<input.Length;i+=2)
            if(input[i]<=0 || input[i+1]<=0 || !unique.Add((uint)input[i]) || live.Items.FindStackable((uint)input[i])==null)return null;
        if(type[0] is 4 or 18 && (Numbers(tokens,"emancipate grade max") is not [10] || Numbers(tokens,"emancipate amplify max") is not [10] ||
            Numbers(tokens,"emancipate genuinegrade max") is not [4]))throw new InvalidDataException("Equipment evolution book limits changed");
        uint At(int index)=>index<input.Length?(uint)input[index]:0;
        return new(type[0],source,(uint)output[0],book,At(0),At(1),At(2),At(3),At(4),At(5),At(6),At(7));
    }
    public static byte[] EvolveState(InventoryItemRecord item,Recipe recipe)=>EvolveState(item,recipe,null);
    public static byte[] EvolveState(InventoryItemRecord item,Recipe recipe,Cn115Inventory? inventory)
    {
        bool rebirth=recipe.Type==24 && RebirthPlan(recipe.Book);
        bool arena=recipe is {Type:7,Book:ArenaBook,Material:2,Count:1750 or 3500 or 7000 or 14000 or 28000 or 49000};
        bool plan=rebirth || (recipe.Type==21 && (FixedPlan(recipe.Book) || WeightedDirect(recipe.Book)) && !RebirthPlan(recipe.Book));
        if(item.Address.Space!=0 || item.Address.Slot<9 || item.Item!=recipe.Source || (!plan && !arena && (DirectBook(recipe.Type)==0 || DirectBook(recipe.Type)!=recipe.Book)) || item.State.Length!=212 ||
            BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2))!=item.Item || item.State[60]>2 || (item.Sockets.Length!=0 && (!plan || !KeepsSockets(recipe.Book))) ||
            item.Auxiliary.Length!=0 || (item.Fusion is {Length:>0} && !(plan && (recipe.Book is 10404052 or 10406852 or 10407237 or 10407238 || GoldGrade(recipe.Book)>0))) || item.AvatarSuffix!=0)
            throw new InvalidDataException("Unsupported ancient equipment instance");
        var enhance=EquipmentEnhancementCn115.Read(item.State);byte forge=EquipmentForgingCn115.Read(item.State);
        if(plan && WeightedDirect(recipe.Book))return WeightedState(item,recipe,inventory);
        if(arena)
        {
            // Preserve the complete enhancement, enchant, forging and dimensional state.
            // For a source with no durability field initialise the destination's durability;
            // never repair an existing worn piece by changing its grade.
            var source=inventory?.Rule(item.Item);var target=inventory?.Rule(recipe.Target);
            if(source==null || target==null || source.Type!=target.Type || item.State[13]!=0 || item.State[186]!=0 ||
                EquipmentAwakeningCn115.Level(item.State)!=0)throw new InvalidDataException("Unexpected arena instance");
            var copy=item.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(2),recipe.Target);
            if(!source.Durability.HasValue && target.Durability is int durability)
                BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(11),checked((ushort)durability));
            return copy;
        }
        if(rebirth)
        {
            // PVF: grade enchant. Keep the owner's quality, card and card level; strip
            // reinforcement and amplification, never establish a fresh trade seal.
            if(item.State[13]!=0 || item.State[186]!=0 || EquipmentAwakeningCn115.Level(item.State)!=0)
                throw new InvalidDataException("Unexpected seal or awakening on rebirth source");
            var result=EquipmentEnhancementCn115.Apply(item.State,enhance with{Reinforcement=0,AmplifyType=0,AmplifyValue=0});
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2),recipe.Target);
            return result;
        }
        // [SERVER_POLICY] No implicit tuning reset on these pairs. Only the star
        // weapons have both ends in the tuning table. Refuse an unsupported state.
        if(plan && LocalPair(recipe.Book) && EquipmentAwakeningCn115.Level(item.State)>(StarWeapon(recipe.Book)?3:0))
            throw new InvalidDataException("Unexpected paired equipment tuning");
        if(plan && (Exchange95(recipe.Book) || recipe.Book==10418048))
        {
            // Only the counterpart 10415629 carries the reset flag. No reset means
            // no soul refund. Reject incompatible values rather than clamping them.
            if(EquipmentAwakeningCn115.Level(item.State)>(Exchange95(recipe.Book)?0:3))
                throw new InvalidDataException("Unexpected retained tuning level");
        }
        if(plan && ResetsAwakening(recipe.Book))
        {
            if(EquipmentAwakeningCn115.Level(item.State)>3)throw new InvalidDataException("Invalid awakening level");
            return EquipmentAwakeningCn115.Apply(item.State,0,recipe.Target,upgrade:true);
        }
        if(plan && AlternativePlan(recipe.Book) && (EquipmentAwakeningCn115.Level(item.State)!=0 || item.State[13]!=0 || item.State[186]!=0))
            throw new InvalidDataException("Unexpected alternative tuning or seal");
        if(plan && AlternativePlan(recipe.Book) && !ChangingStone(recipe.Book))
        {
            // [SERVER_POLICY V5-EV-ALT] Neither repair worn gear nor carry durability
            // above the target cap. Never mark an inherited badge as ineligible.
            var from=inventory?.Rule(item.Item);var into=inventory?.Rule(recipe.Target);
            if(from==null || into==null || from.Durability.HasValue!=into.Durability.HasValue)
                throw new InvalidDataException("Missing alternative durability data");
            var copy=item.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(2),recipe.Target);
            if(from.Durability is int limit && into.Durability is int cap)
            {
                int worn=BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(11));
                if(worn>limit)throw new InvalidDataException("Invalid alternative source durability");
                BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(11),checked((ushort)Math.Min(worn,cap)));
            }
            return copy;
        }
        if(plan && (PrimerPlan(recipe.Book) || ChangingStone(recipe.Book)))
        {
            // Rebuild from the target defaults, preserving quality and the slot. Refuse
            // modified sources instead of stripping any player-owned attributes.
            if(inventory==null)throw new InvalidDataException("Missing primer projection");
            uint quality=BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
            var plain=inventory.NewItemState(item.Item,quality);
            if(!plain.AsSpan(2).SequenceEqual(item.State.AsSpan(2)))throw new InvalidDataException("Non-default loose fusion stone");
            var result=inventory.NewItemState(recipe.Target,quality);
            item.State.AsSpan(0,2).CopyTo(result);
            return result;
        }
        if(plan)
        {
            // Same-slot, same-type transformation. The store compares and retains sockets and
            // (only for plans that explicitly preserve fusion) the existing fusion snapshot atomically.
            var copy=item.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(2),recipe.Target);
            return copy;
        }
        if(recipe.Type is 4 or 18)
        {
            enhance=enhance with{Reinforcement=Math.Min(enhance.Reinforcement,(byte)10)};
            forge=Math.Min(forge,(byte)4);
        }
        if(ClearsOptions(recipe.Type))
        {
            _=MagicSealCn115.Read(item.State);
            enhance=new(0,0,0,0,0);forge=0;
        }
        var state=EquipmentForgingCn115.Apply(EquipmentEnhancementCn115.Apply(item.State,enhance),forge);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2),recipe.Target);
        // [SERVER_POLICY] Weapon conversions retain all attached enhancements. A magical relic
        // is a different family: clear random options as well as the attributes named by its book.
        if(recipe.Type is not (19 or 23))state.AsSpan(60,9).Clear();
        if(ClearsOptions(recipe.Type))state.AsSpan(71,16).Clear();
        // [SERVER_POLICY] No old seal or reseal counter on the non-resealable relic.
        if(recipe.Type is not (4 or 6)){state[13]=0;state[186]=0;}
        return state;
    }
    // [SERVER_POLICY V5-EV-BLACK] Select the first affordable candidate in PVF order,
    // using the same eligibility checks as an ordinary debit. Quotes never mutate inventory.
    private (Dictionary<uint,long> Expected,Cn115EquipmentCosts.Plan Cost) QuoteBook(
        CharacterRecord role,InventoryItemRecord[] candidates,Recipe rule)
    {
        var pricing=new Cn115EquipmentCosts(store,shop,options);
        // [SERVER_POLICY] No confirmed selector for these prices. Prefer an entire
        // bag seal payment, otherwise quote the entire carried-gold alternative.
        // Both plans include the exact selected ticket and any mandatory soul.
        if(rule.AlternativeSeals!=0 && candidates.Any(i=>i.Item==10401346 && i.Address.Space==0))
        {
            var seals=rule.SealCosts();
            try
            {
                var payment=pricing.QuoteReadOnly(role,candidates,seals,TimeProvider.System);
                if(payment.GoldCost==0 && payment.Materials.All(m=>m.Item.Address.Space==0 && m.Item.AvatarSuffix==0 && m.Item.Fusion is not {Length:>0}))
                    return (seals,payment);
            }
            catch(InvalidDataException){ /* Never combine partial seals with gold. */ }
        }
        if(rule.Choices is not {} c)
        {
            var expected=rule.Costs();
            return (expected,pricing.QuoteReadOnly(role,candidates,expected,TimeProvider.System));
        }
        foreach(uint choice in new[]{c.First,c.Second,c.Third})
        {
            if(!candidates.Any(i=>i.Item==choice && i.Address.Space==0))continue;
            var expected=rule.Costs(choice);
            try
            {
                var cost=pricing.QuoteReadOnly(role,candidates,expected,TimeProvider.System);
                if(cost.Materials.Any(m=>m.Item.Item==choice && m.Item.Address.Space==0 &&
                    m.Item.Fusion is not {Length:>0} && m.Item.AvatarSuffix==0))return (expected,cost);
            }
            catch(InvalidDataException){ /* Not an eligible stack; try the next alternative. */ }
        }
        throw new InvalidDataException("Missing matching black fang book");
    }
    public static uint AscensionRefund(PvfGameContent content,Recipe rule,byte level)
    {
        if(content.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline || !ResetsAwakening(rule.Book) || rule.Type!=21)
            throw new InvalidDataException("Unrecognized awakening plan");
        // Payment groups 1 and 2 share one refund table; use the source's category and
        // pre-conversion level. Do not count the gold, seals or the upgrade step itself.
        int category=rule.Book==10420385?2:0;
        bool legendary=rule.Book==10415629;
        var quote=content.GetPvfEquipment115().Quote(rule.Source,115,legendary?"legendary":"epic",category,level,1);
        if(quote==null || quote.Maximum!=3 || quote.Rate!=100 || !quote.Upgrades.Contains(rule.Target))
            throw new InvalidDataException("Missing matching awakening mapping");
        if(level==0 && quote.Refund.Length==0)return 0;
        if(level==0 || quote.Refund is not [{Count:>0}] || quote.Refund[0].Item!=(legendary?10361514u:10361515u))
            throw new InvalidDataException("Unexpected awakening refund");
        return quote.Refund[0].Count;
    }
    private Cn115StackGrantPlanner.Plan? AwakeningReward(IReadOnlyList<InventoryItemRecord> bag,Recipe rule,InventoryItemRecord source)
    {
        uint count=AscensionRefund(live,rule,EquipmentAwakeningCn115.Level(source.State));
        if(count==0)return null;
        // The inventory transaction normalizes this shared delivery into account_material
        // and records its grant key before commit. Never post an out-of-band credit.
        uint soul=rule.Book==10415629?10361514u:10361515u;
        var plan=shop.Plan(bag,[(soul,count)]);
        if(plan==null || plan.Updates.Length!=0 || plan.NewItems is not [{Address.Space:36}] || plan.NewItems[0].Item!=soul ||
            BinaryPrimitives.ReadUInt32LittleEndian(plan.NewItems[0].State.AsSpan(6))!=count)
            throw new InvalidDataException("Invalid soul refund projection");
        return plan;
    }
    private Cn115StackGrantPlanner.Plan ExtractionReward(IReadOnlyList<InventoryItemRecord> bag,
        InventoryItemRecord ticket,EquipmentMaterialConsumption[] materials)
    {
        if(materials.Length!=1 || materials[0].Item.Instance!=ticket.Instance || materials[0].Count!=1 || ticket.Item!=Extract)
            throw new InvalidDataException("Unexpected extraction debit");
        // Only a fully consumed ticket releases its slot. The equipment stays in place.
        var projected=BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6))==1
            ? bag.Where(i=>i.Instance!=ticket.Instance).ToArray():bag;
        var grant=shop.Plan(projected,[(Transfer,1u)]);
        if(grant==null || grant.NewItems.Length+grant.Updates.Length!=1)
            throw new InvalidDataException("No space for transfer book");
        return grant;
    }
    // [SERVER_POLICY V5-EV-REBIRTH] The five PVF books give 1000 and their descriptions
    // require both outcomes. A 10,000-point local scale is policy, not a proven official
    // denominator. A paid miss consumes one book and the three material rows, not the gear.
    public static bool RebirthSuccess(Recipe recipe,int draw)
    {
        if(!RebirthPlan(recipe.Book) || recipe.Type!=24 || recipe.SuccessRate!=1000 || draw is <0 or >=10000)
            throw new InvalidDataException("Unexpected rebirth probability");
        return draw<recipe.SuccessRate;
    }
    // [SERVER_POLICY V5-EV-2] The byte from the target object is not a trusted recipe id.
    internal InventoryUseResult? ApplyBook(CharacterRecord role,EmancipateEnchantCn115.Request request,Action current)
    {
        current();
        if(request.SourceSlot is <2 or >(ushort)short.MaxValue || request.TargetSlot is <9 or >(ushort)short.MaxValue ||
            request.SourceSlot==request.TargetSlot || (!WeightedDirect(request.SourceItem) && !FixedPlan(request.SourceItem) && request.SourceItem is not (ArenaBook or 10089568u or 10099317u or 10149519u or (>=10149520u and <=10149529u) or 10150749u or 10164871u or 10305525u or 10308623u)) ||
            request.TailWord!=ushort.MaxValue || request.TailDword!=ushort.MaxValue || request.TailBuffer!=0)
            return null;
        if(AlternativePlan(request.SourceItem) && role.Level<AlternativeMinLevel(request.SourceItem))return null;
        if(((BlackPlan(request.SourceItem) || PlainWeapon(request.SourceItem)) && role.Level<115) ||
            (Exchange95(request.SourceItem) && role.Level<95) || (RebirthPlan(request.SourceItem) && role.Level<100))return null;
        (IReadOnlyList<InventoryItemRecord> Items,InventoryCraftRevision? Revision)? snapshot=(WeightedDirect(request.SourceItem) || AlternativePlan(request.SourceItem) || LocalPair(request.SourceItem) || PlainWeapon(request.SourceItem) || Exchange95(request.SourceItem) || request.SourceItem==ArenaBook || BlackPlan(request.SourceItem) || AscendPlan(request.SourceItem) || RebirthPlan(request.SourceItem))?store.ReadBagCraftState(role.AccountId,role.Id,(short)request.TargetSlot):null;
        var bag=snapshot?.Items??store.List(role.AccountId,role.Id);
        InventoryItemRecord? Slot(ushort slot)=>bag.SingleOrDefault(i=>i.Address==new ItemAddress(0,(short)slot));
        var book=Slot(request.SourceSlot);var original=Slot(request.TargetSlot);
        if(book==null || original==null || book.Item!=request.SourceItem || original.Item!=request.TargetItem ||
            book.Instance==original.Instance || book.Fusion is {Length:>0} || book.AvatarSuffix!=0 ||
            (book.Item==ArenaBook?ReadArenaPlan(live,original.Item,role.Level):
             WeightedDirect(book.Item)?ReadWeightedDirect(live,book.Item,original.Item)?.Draw():
             FixedPlan(book.Item)?ReadFixedPlan(live,book.Item,original.Item):ReadRecipe(live,original.Item)) is not {} rule || rule.Book!=book.Item || rule.Book==rule.Material ||
            inventory.Rule(original.Item)==null || inventory.Rule(rule.Target)==null)return null;
        if(ProfessionWeapon(rule.Book) && !AllowsProfession(rule.Book,inventory.JobToken(role),role.Growth))return null;
        if(ArcherPlan(rule.Book) && !AllowsArcherPlan(rule.Book,inventory.JobToken(role),role.Growth))return null;
        if((PrimerPlan(rule.Book) && role.Level<115) || (rule.Book==10306618 && role.Level<95))return null;
        var after=EvolveState(original,rule,inventory);
        // Keep normal material validation, but never spend another copy of the selected book.
        var candidates=bag.Where(i=>i.Item!=book.Item || i.Instance==book.Instance).ToArray();
        var (expected,cost)=QuoteBook(role,candidates,rule);
        var materials=cost.Materials;
        // [SERVER_POLICY V5-EV-STONE] Radiant souls are stack-in-account-inventory
        // material, not space 36. The quote already checks PVF and available quantity.
        bool AccountStone(EquipmentMaterialConsumption m)=>PrimerPlan(rule.Book) && m.Item.Item==10415191 &&
            m.Item.Address.Space==SqliteAccountCommonItemStore.AccountInventorySpace && m.Item.Address.Slot is >=0 and <=63;
        if(cost.GoldCost!=expected.GetValueOrDefault(0u) || (rule.AlternativeSeals==0 && cost.GoldCost!=rule.Gold) ||
            cost.Credits.Length!=0 || cost.Shared.Length!=expected.Keys.Count(SqliteAccountMaterialStore.Contains) || cost.AccountGold!=null ||
            materials.Any(m=>(m.Item.Address.Space!=0 && !AccountStone(m)) || m.Item.Instance==original.Instance ||
                m.Item.Fusion is {Length:>0} || m.Item.AvatarSuffix!=0 || m.Count==0) ||
            materials.Select(m=>m.Item.Address).Distinct().Count()!=materials.Length ||
            materials.Count(m=>m.Item.Item==rule.Book)!=1 ||
            !materials.Any(m=>m.Item.Instance==book.Instance && m.Item.Address==book.Address && m.Count==1) ||
            materials.Any(m=>!expected.ContainsKey(m.Item.Item)))return null;
        var rows=materials.Select(m=>new EmancipateEnchantCn115.Debit(checked((ushort)m.Item.Address.Slot),m.Count,m.Item.Item,m.Item.Address.Space)).ToList();
        foreach(var shared in cost.Shared)
        {
            int index=SqliteAccountMaterialStore.ItemIds.ToList().IndexOf(shared.Item);
            if(index<0 || !expected.TryGetValue(shared.Item,out long amount) || shared.Count!=amount)return null;
            rows.Add(new(checked((ushort)(363+index)),shared.Count,shared.Item,36));
        }
        // Wallet projection is already part of the authoritative bag refresh. S271
        // describes only stacks and account materials; never emit a synthetic item 0.
        if(expected.Any(pair=>pair.Key!=0 && rows.Where(r=>r.Item==pair.Key).Sum(r=>(long)r.Amount)!=pair.Value))return null;
        var reply=rule.Type==21 && (SingleInput(rule.Book) || (StarShuffle(rule.Book) && rows.Count==1)) ? EmancipateEnchantCn115.FixedPlanResult(rows.Single()) : EmancipateEnchantCn115.BookResult(rows.ToArray());
        string key=FormattableString.Invariant($"ancient-evolution:{original.Instance}:{rule.Source}:{rule.Target}");
        Cn115StackGrantPlanner.Plan? reward=ResetsAwakening(rule.Book)?AwakeningReward(bag,rule,original):null;
        InventoryCraftRevision[]? revisions=null;
        InventoryUseCooldown? cooldown=null;
        uint resultItem=rule.Target;
        string selection="";
        if(snapshot is {} view)
        {
            if(view.Revision?.Instance!=original.Instance)return null;
            long version=view.Revision.Expected;
            // Each conversion advances the source's revision in the same transaction.
            // A stale read cannot create a second bonus or another awakening refund.
            if(rule.Type==24)
            {
                bool transformed=RebirthSuccess(rule,RandomNumberGenerator.GetInt32(10000));
                // The committed receipt records the outcome. S271 represents the paid
                // attempt; the following authoritative bag shows the actual item.
                key+=FormattableString.Invariant($":rebirth:{version}:{(transformed?1:0)}");
                if(!transformed){after=original.State.ToArray();resultItem=original.Item;}
                // No client action ID: coalesce a double click, then permit a paid retry.
                // The store checks the clock under the same write lock as the revision.
                long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                cooldown=new(FormattableString.Invariant($"rebirth:{original.Instance}"),now,checked(now+1000))
                    {CurrentUnixMilliseconds=()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()};
            }
            else if(WeightedDirect(rule.Book))
            {
                // The paid action is identified before any random result. A second
                // attempt against the same revision cannot debit again or reroll it.
                key=FormattableString.Invariant($"ancient-evolution:{original.Instance}:{rule.Source}:draw:{rule.Book}:{version}");
            }
            // Record coupon provenance on this instance in the same receipt transaction.
            // Same-target plans are not laboratory-excluded coupons.
            else if(AlternativePlan(rule.Book))key+=SetCoupon(rule.Book)?
                FormattableString.Invariant($":no-lab:{rule.Book}:{version}"):
                FormattableString.Invariant($":alternative:{rule.Book}:{version}");
            else if(LocalPair(rule.Book))key+=FormattableString.Invariant($":pair:{version}");
            else if(PlainWeapon(rule.Book) || Exchange95(rule.Book))key+=FormattableString.Invariant($":plain:{version}");
            else if(rule.Type==7)key+=FormattableString.Invariant($":arena:{version}");
            else key+=BlackPlan(rule.Book)?FormattableString.Invariant($":black:{version}"):
                FormattableString.Invariant($":ascend:{version}");
            revisions=[new(original.Instance,version)];
            selection=FormattableString.Invariant($":{book.Item}:{materials.FirstOrDefault(m=>m.Item.Item!=book.Item)?.Item.Instance??0}");
            if(rule.Bonus==Transfer)reward=ExtractionReward(bag,book,materials);
        }
        byte[] identity=Encoding.UTF8.GetBytes(FormattableString.Invariant($"{key}:271:{book.Instance}:{request.SourceSlot}:{request.TargetSlot}{selection}"));
        current();
        return store.EnhanceOnce(role.AccountId,role.Id,key,identity,original,after,materials,cost.Gold,cost.GoldCost,cost.Shared,reply,
            resultItem,cooldown:cooldown,deliveries:reward?.NewItems,replacements:reward?.Updates.Select(u=>new EquipmentReplacement(u.Before,u.After)).ToArray(),
            craftRevisions:revisions,ensureCurrentSelection:current);
    }

    public Result Execute(GameConnectionState connection,long owner,long character,string text,Action check)
    {
        check();var tokens=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(!Reserved(text))throw new ArgumentException("Unexpected local action");
        if(tokens is [_,_,"取消"]){pending.Remove(connection);return new("[畅玩进化] 已取消");}
        if(!connection.QuestTownId.HasValue || connection.QuestAdventure!=null || connection.QuestDungeonMenu ||
            (connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.PendingReturnTownCharacterId!=null || connection.ReturnRosterPending)
        {pending.Remove(connection);return new("[畅玩进化] 仅限城镇背包");}
        var player=characters.Find(owner,character)??throw new InvalidDataException("Missing equipment owner");
        if(tokens is [_,_,"变换" or "待选" or "接受" or "保留",..])return ChoiceCommand(connection,player,tokens,check);
        if(tokens is [_,_,"改造",..])return ChroniclePreview(connection,player,tokens,check);
        if(tokens is [_,_,"成长",..])return LeapStatus(player,tokens);
        if(tokens is [_,_,"龙跃" or "升星",..])return LeapPreview(connection,player,tokens,check);
        if(tokens is [_,_,"能量",..])return EnergyStatus(player,tokens);
        if(tokens is [_,_,"次元",..])return EnergyPreview(connection,player,tokens,check);
        if(tokens is [_,_,"传世",..])return LegacyPreview(connection,player,connection.Session.SelectionRevision,tokens);
        var bag=store.List(owner,character);long revision=connection.Session.SelectionRevision;
        InventoryItemRecord? At(short slot)=>bag.SingleOrDefault(i=>i.Address==new ItemAddress(0,slot));
        if(tokens is [_,_,"预览",var raw] && short.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out short slot) && slot>=9)
        {
            pending.Remove(connection);
            var item=At(slot);if(item==null || ReadRecipe(live,item.Item) is not {} r)return new("[畅玩进化] 无适用进化配方");
            if(inventory.Rule(item.Item)==null || inventory.Rule(r.Target)==null)return new("[畅玩进化] 装备定义缺失");
            _=EvolveState(item,r);string code=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
            var offer=new Offer(owner,character,revision,item.Instance,slot,r,item.State.ToArray(),code,Environment.TickCount64+60000);
            check();pending.AddOrUpdate(connection,offer);
            var details=string.Join("、",r.Costs().Where(x=>x.Key!=r.Book).Select(x=>$"{x.Key}×{x.Value}"));
            var effect=r.Type switch
            {
                4=>"保留附魔 清除徽章及镶嵌栏 强化增幅上限10 锻造上限4",
                6=>"保留附魔 清除徽章及镶嵌栏 保留强化增幅锻造",
                18=>"保留附魔 清除徽章及镶嵌栏 强化增幅上限10 锻造上限4 不可交易",
                19 or 23=>"保留附魔、强化、增幅、锻造及异次元属性 不可交易",
                _=>"清除附魔、异次元、强化、增幅、锻造、魔法封印与徽章 不返还 不可交易"
            };
            return new($"[畅玩进化] {r.Source} → {r.Target} 进化书 {r.Book}×1 材料 {details} {effect} 确认码 {code}");
        }
        if(tokens is not [_,_,"确认",var confirm])return new("[畅玩进化] 预览 背包格号 / 确认 确认码 / 取消");
        if(!pending.TryGetValue(connection,out var op) || op.Owner!=owner || op.Character!=character || op.Revision!=revision ||
            op.Until<Environment.TickCount64 || op.Code!=confirm || !pending.Remove(connection))return new("[畅玩进化] 请重新预览");
        if(op.Choice!=null)return ChoiceCommand(connection,player,tokens,check,op);
        if(op.Chronicle is {} chronicle)return ChronicleConfirm(player,op,chronicle,check);
        if(op.Leap is {} leap)return LeapConfirm(player,op,leap,check);
        if(op.Energy is {} energy)return EnergyConfirm(player,op,energy,check);
        if(op.Legacy is {} legacy)return LegacyConfirm(player,op,legacy,check);
        var original=At(op.Slot);
        if(original==null || original.Instance!=op.Instance || !original.State.AsSpan().SequenceEqual(op.State) || ReadRecipe(live,original.Item)!=op.Recipe)
            return new("[畅玩进化] 装备已变化");
        var rule=op.Recipe;var after=EvolveState(original,rule);
        Cn115EquipmentCosts.Plan cost;
        try{cost=new Cn115EquipmentCosts(store,shop,options).Quote(player,bag,rule.Costs());}
        catch(InvalidDataException){return new("[畅玩进化] 进化书或材料不足");}
        if(cost.GoldCost!=0 || cost.Credits.Length!=0)throw new InvalidDataException("Unexpected equipment evolution cost");
        string key=FormattableString.Invariant($"ancient-evolution:{op.Instance}:{rule.Source}:{rule.Target}");
        byte[] identity=Encoding.UTF8.GetBytes(key);byte[] saved=Encoding.UTF8.GetBytes(rule.Target.ToString(CultureInfo.InvariantCulture));
        var result=store.EnhanceOnce(owner,character,key,identity,original,after,cost.Materials,cost.Gold,cost.GoldCost,cost.Shared,saved,rule.Target,
            ensureCurrentSelection:check);
        if(result==null)return new("[畅玩进化] 库存已变化");
        return new($"[畅玩进化] {(result.Replayed?"已处理":"已完成")} {rule.Source} → {rule.Target}",true);
    }
}
