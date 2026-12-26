namespace Serve100.Game;

/// <summary>本版 equipmentupgradesystem.etc 的合成分组，装备材质按 equipment.lst 路径核对。</summary>
public static partial class LocalAmalgamation
{
    public const uint Iolite=10312876,Soul=10309021,Petal=10316031;
    public const int IoliteCost=50,SoulCost=10,PetalCost=8;

    public static int Texture(uint item)
    {
        int low=0,high=Armor.Length-1;
        while(low<=high)
        {
            int index=(low+high)/2;
            var range=Armor[index];
            if(item<range.First)high=index-1;
            else if(item>range.Last)low=index+1;
            else return range.Kind;
        }
        return 0;
    }

    // 本服角色装备栏的武器格是 12，护肩、裤子、鞋、腰带分别是 15 至 18。
    public static bool Match(LocalItemTemplate target,LocalItemTemplate source,int rarity)
    {
        int group=Group(source.TemplateId);
        if(group==0||Group(target.TemplateId)!=0||target.MinimumLevel is 0 or >100)return false;
        if(group is 1 or 3)
            return target is {Kind:LocalItemKind.Weapon,WornSlot:12,MinimumLevel:100}
                &&source.Kind==LocalItemKind.Stackable&&rarity==4&&Weapon(target.TemplateId)>0;
        if(rarity is not (4 or 6)||target is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true}
            ||source is not {Kind:LocalItemKind.Equipment,WornSlotIsNative:true}||target.WornSlot!=source.WornSlot)return false;
        if(target.WornSlot is 19 or 21 or 22 or 23)return true;
        int texture=Texture(source.TemplateId);
        return target.WornSlot is >=15 and <=18&&texture>0&&Texture(target.TemplateId)==texture;
    }

    // 残香的两列独立抽取。普通表按类别交替三档，协同表按档分组，每档六项。
    public static byte[] Roll(int group,int seed)
    {
        if(group is not (1 or 3))throw new ArgumentOutOfRangeException(nameof(group));
        var random=new Random(seed);
        var options=new byte[5];
        for(int field=0;field<2;field++)
        {
            int draw=random.Next(30);
            for(int i=0;i<18;i++)
            {
                int tier=group==3?i/6:i%3;
                draw-=tier==2?1:2;
                if(draw<0){options[field]=(byte)(i+1);break;}
            }
        }
        return options;
    }

    public static bool Valid(uint material,ReadOnlySpan<byte> options)=>Group(material) switch
    {
        1 or 3=>options is [>=1 and <=18,>=1 and <=18,0,0,0],
        2=>options is [0,0,0,0,0],
        4=>options is [>=1 and <=3,0,0,0,0],
        _=>false
    };
}
