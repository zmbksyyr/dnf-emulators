using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed record LocalAuctionFilter(ushort Category=0,byte Rarity=8,byte MinUpgrade=0,byte MaxUpgrade=31,
    byte MinLevel=0,byte MaxLevel=0,byte MinForge=0,byte MaxForge=0)
{
    internal const string DefaultOrder="CASE WHEN l.total=4294967295 THEN COALESCE(NULLIF(b.amount,0),b.opening) ELSE 1.0*l.total/l.quantity END";
    internal string OrderBy=>DefaultOrder;
    internal string Where(List<object?> args)
    {
        string Param(int value){args.Add(value);return "@p"+(args.Count-1);}
        string clause="";
        if(Category is not (0 or 40119 or 50031 or ushort.MaxValue))
            clause+=" AND "+Param(Category)+" IN (t.family,t.branch,t.leaf)";
        if(Rarity<8)clause+=" AND t.rarity="+Param(Rarity);
        if(MinUpgrade>0)clause+=" AND t.upgrade>="+Param(MinUpgrade);
        if(MaxUpgrade is >0 and <31)clause+=" AND t.upgrade<="+Param(MaxUpgrade);
        if(MinLevel>0)clause+=" AND t.min_level>="+Param(MinLevel);
        if(MaxLevel>0)clause+=" AND t.min_level<="+Param(MaxLevel);
        if(MinForge>0)clause+=" AND t.forge>="+Param(MinForge);
        if(MaxForge>0)clause+=" AND t.forge<="+Param(MaxForge);
        return clause;
    }
}

public sealed partial class SqliteStateStore
{
    private const string AuctionTraitsSchema="""
        CREATE TABLE IF NOT EXISTS s9a1_auction_traits(
            listing INTEGER PRIMARY KEY REFERENCES s9a1_auction_listing(id) ON DELETE CASCADE,
            family INTEGER,branch INTEGER,leaf INTEGER,rarity INTEGER,min_level INTEGER,upgrade INTEGER,forge INTEGER
        );
        """;
    private sealed record Traits(int Family,int Branch,int Leaf,int Rarity,int Level,int Upgrade,int Forge);
    private static void SaveAuctionTraits(Db sql,long id,Traits traits)
        =>sql.Execute("INSERT INTO s9a1_auction_traits VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)",
            id,traits.Family,traits.Branch,traits.Leaf,traits.Rarity,traits.Level,traits.Upgrade,traits.Forge);

    private static readonly (string Job,string[] Types)[] AuctionWeapons=[
        ("swordman",["ssword","katana","club","hsword","beamsword"]),
        ("fighter",["knuckle","gauntlet","claw","boxglove","tonfa"]),
        ("gunner",["revolver","automatic","musket","hcannon","bowgun"]),
        ("mage",["spear","pole","rod","staff","broom"]),
        ("priest",["cross","rosary","totem","scythe","axe"]),
        ("thief",["dagger","twinsword","wand","chakraweapon"]),
        ("",[]),("demoniclancer",["pike","halberd","beamspear","javelin"]),
        ("gunblader",["lblade","sblade","mswd","coreswd"])];
    private static Traits AuctionTraits(LocalItemAsset row,ILocalPlayerMailPolicy policy)
    {
        var (path,text)=policy is LocalPlayerMailPolicy pvf?pvf.AuctionDefinition(row.Template.TemplateId):("","");
        int.TryParse(CommerceResourceTexts.Section(text,"rarity").Trim(),out int rarity);
        Traits Make(int family,int branch=0,int leaf=0)=>new(family,branch,leaf,rarity,row.Template.MinimumLevel,
            row.Attributes.Reinforcement,row.Attributes.Forge);
        if(row.Template.Kind==LocalItemKind.Weapon)
        {
            for(int i=0;i<AuctionWeapons.Length;i++)
            {
                var (job,types)=AuctionWeapons[i];
                if(job.Length==0||!path.Contains("/"+job+"/",StringComparison.Ordinal))continue;
                int group=10101+i*100;
                int type=Array.FindIndex(types,t=>path.Contains("/"+t+"/",StringComparison.Ordinal));
                return Make(10000,group,type<0?0:group+type+1);
            }
            return Make(10000);
        }
        if(row.Template.Kind==LocalItemKind.Equipment)
        {
            int slot=row.Template.WornSlot;
            if(slot is >=14 and <=18)
            {
                string[] materials=["cloth","leather","larmor","harmor","plate"];
                int index=Array.FindIndex(materials,t=>path.Contains("/"+t+"/",StringComparison.Ordinal));
                int group=index<0?0:index==0?11001:11000+index*100;
                return Make(11000,group,group==0?0:group+slot-13);
            }
            return slot switch
            {
                19=>Make(12000,12001),21=>Make(12000,12002),20=>Make(12000,12003),13=>Make(12000,12004),
                22=>Make(32000,32001),23=>Make(32000,32100),32=>Make(32000,32200),_=>Make(34000)
            };
        }
        string typeName=CommerceResourceTexts.Section(text,"stackable type").Trim().Split('`').ElementAtOrDefault(1)??"";
        return typeName switch
        {
            "[recipe]"=>Make(31000),"[material expert job]"=>Make(33000,33004),"[material]"=>Make(13000,13002),
            "[throw]"=>Make(13000,13003),"[quest]" or "[quest receive]"=>Make(13000,13005),
            _=>Make(13000,row.Template.FirstBagSlot==121?13002:row.Template.FirstBagSlot==65?13001:13006)
        };
    }
}
