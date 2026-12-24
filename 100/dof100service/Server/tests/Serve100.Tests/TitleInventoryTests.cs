using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class TitleInventoryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Title inventory checks worn equipment grade, level, slot and white drops",Equipment);
        yield return("Title inventory counts split bag stacks and shared materials once, excluding cargo",Materials);
        yield return("Title inventory distinguishes rare clones, costumes, eggs and unique live pets",Special);
    }

    private static readonly string[] Parts=["weapon","coat","shoulder","pants","shoes","waist","amulet","wrist","ring","support","magic stone"];
    private static readonly string[] Avatars=["hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar","waist avatar"];
    private static readonly string Hash=new('A',64);
    private static readonly LocalCharacter Role=new(1,0,"试验",0,100,0,1,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,Hash);
    private static readonly LocalAssetsSnapshot Bag=new(Guid.NewGuid(),1,1,1,[]);
    private static LocalTitleRule Rule(uint id,params int[] data)=>new(id,1,0,1,1,10,"seeking",[..data],false);
    private static LocalTitleRule Worn(uint id,string[] tags,int rarity,int level)=>new(id,1,0,1,1,10,"equipped item",
        [..tags.SelectMany(_=>new[]{rarity,level})],false){Tags=[..tags],SubType=id==6582?1:0};
    private static LocalTitleInventory Catalog()
    {
        var texts=new Dictionary<string,string>();
        var equipment=new Dictionary<long,string>();
        void Add(int id,string name,int rarity,string rest="")
        {
            string path=$"equipment/{id}.equ";
            equipment.Add(id,path);
            texts.Add(path,$"[equipment type]\n`[{name}]` 0\n[rarity]\n{rarity}\n"+rest);
        }
        for(int i=0;i<Parts.Length;i++)Add(100+i,Parts[i],3);
        Add(120,"weapon",0);Add(121,"weapon",5);
        for(int i=0;i<Avatars.Length;i++)Add(200+i,Avatars[i],2,$"[grade]\n{3+i%2}\n[item category]\n`clear avatar`\n");
        Add(220,"hat avatar",0,"[grade]\n3\n");Add(221,"hat avatar",2,"[grade]\n2\n[item category]\n`clear avatar`\n");
        Add(300,"creature",0,"[sub type]\n0\n[creature species]\n3\n");
        Add(301,"creature",0,"[sub type]\n1\n[creature species]\n3\n");
        texts.Add("creature/pet.cre","[max level]\n20\n");
        return new(new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
            {["equipment"]=equipment,["creature"]=new Dictionary<long,string>{{3,"creature/pet.cre"}}}));
    }
    private static LocalItemAsset Item(uint id,uint count,byte location,ushort slot,byte level=55)
    {
        var kind=location!=3?LocalItemKind.Stackable:slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment;
        return new(Guid.NewGuid(),new(id,kind,9,64,slot,count,1,level,ushort.MaxValue,Hash){WornSlotIsNative=kind==LocalItemKind.Equipment},
            count,location,slot,new(1,0),[],[]);
    }
    private static void Earned(LocalCharacter character,params uint[] ids)
        =>Check.True((character.Gameplay.TitleQuestRemaining??ImmutableDictionary<uint,ushort>.Empty)
            .Where(p=>p.Value==0).Select(p=>p.Key).Order().SequenceEqual(ids));

    private static Task Equipment()
    {
        var catalog=Catalog();
        Check.True(catalog.IsWhite(120)&&!catalog.IsWhite(121)&&!catalog.IsWhite(220)&&!catalog.IsWhite(300)&&!catalog.IsWhite(999));
        ImmutableArray<LocalTitleRule> rules=[Worn(6565,Parts[..9],2,1),Worn(6566,Parts,2,50),Worn(6567,["weapon"],3,55),Worn(6568,Parts[6..9],3,50)];
        var rows=Enumerable.Range(0,11).Select(i=>Item((uint)(100+i),1,3,(ushort)(i==0?12:13+i))).ToImmutableArray();
        var bag=Bag with {Weapons=[LocalItemRules.ToWeapon(rows[0])],Items=rows[1..]};
        catalog.Prepare(Role,bag);
        Earned(catalog.Apply(Role,bag,rules,100),6565,6566,6567,6568);
        Earned(catalog.Apply(Role,bag with {Items=rows[1..9]},rules,100),6565,6567,6568);
        Earned(catalog.Apply(Role,bag with {Weapons=[LocalItemRules.ToWeapon(Item(121,1,3,12))]},rules,100),6568);
        Earned(catalog.Apply(Role,bag with {Weapons=[LocalItemRules.ToWeapon(Item(100,1,3,12,54))]},rules,100),6565,6566,6568);
        return Task.CompletedTask;
    }
    private static Task Materials()
    {
        var catalog=Catalog();
        ImmutableArray<LocalTitleRule> rules=[Rule(6580,7463,1000,7464,1000),Rule(6585,3033,5000,3034,5000,3035,5000,3036,5000,3262,5000),
            Rule(6586,3243,200),Rule(6587,3244,50),Rule(6588,10158124,20)];
        var bag=Bag with {Items=[Item(7463,600,0,65),Item(7463,400,0,66),Item(7464,1000,0,67),Item(3243,200,2,0),
            Item(3244,50,0,129),Item(10158124,20,0,374),Item(3033,5000,0,363),Item(3034,5000,0,364),
            Item(3035,5000,0,365),Item(3036,5000,0,366),Item(3262,4999,0,368)]};
        Earned(catalog.Apply(Role,bag,rules,100),6580,6587,6588);
        bag=bag with {Items=bag.Items.SetItem(3,Item(3243,200,0,130)).SetItem(10,Item(3262,5000,0,368))};
        var saved=catalog.Apply(Role,bag,rules,100);
        Earned(saved,6580,6585,6586,6587,6588);
        Check.True(ReferenceEquals(saved,catalog.Apply(saved,Bag,rules,100)));
        Earned(catalog.Apply(Role with {Level=9},bag,rules,100));
        return Task.CompletedTask;
    }
    private static Task Special()
    {
        var catalog=Catalog();
        ImmutableArray<LocalTitleRule> rules=[Rule(6581,-7,30),Worn(6582,Avatars,2,1),Rule(6583,-7,5)];
        LocalSpecialAsset Avatar(uint id,byte location,ushort slot)=>new(Guid.NewGuid(),
            new(id,LocalSpecialItemKind.Avatar,(ushort)(id>=220?0:id-200),1,1,1,Hash),location,slot,new(1,1),[],Avatar:new(Guid.NewGuid(),[],[],0));
        LocalSpecialAsset Pet(uint id,ushort slot,uint serial)=>new(Guid.NewGuid(),new(id,LocalSpecialItemKind.Pet,26,0,1,1,Hash),
            7,slot,new(1,0),[],Pet:new(Guid.NewGuid(),serial,"宠物",1,0,0,0,0,0,0,0));
        var items=Enumerable.Range(0,8).Select(i=>Avatar((uint)(200+i),3,(ushort)i))
            .Concat(Enumerable.Range(0,22).Select(i=>Avatar(220,1,(ushort)i)))
            .Concat(Enumerable.Range(0,5).Select(i=>Pet(300,(ushort)i,(uint)i+1))).ToImmutableArray();
        LocalCharacter Grant(ImmutableArray<LocalSpecialAsset> rows)=>catalog.Apply(Role with
            {Gameplay=Role.Gameplay with {SpecialAssets=new(rows)}},Bag,rules,100);
        Earned(Grant(items),6581,6582,6583);
        Earned(Grant(items.SetItem(0,Avatar(220,3,0)).SetItem(34,Pet(301,4,5))),6581);
        Earned(Grant(items.SetItem(0,Avatar(221,3,0)).SetItem(34,Pet(300,4,4))),6581);
        Earned(Grant(items.SetItem(0,items[0] with {Attributes=new(1,1,ExpiresAt:100)})),6583);
        return Task.CompletedTask;
    }
}
