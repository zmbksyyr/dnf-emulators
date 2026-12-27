namespace FreshRoot;

internal static partial class LostLandCN
{
    // Each of the six groups of merchant potions has five STK level ranges.
    internal static bool WithinLevel(long item,int level)
    {
        if(item is <10092913 or >10092942)return true;
        int minimum=25+(int)((item-10092913)%5)*10;
        return level>=minimum && level<=(minimum==65 ? 85 : minimum+9);
    }

    internal static string LevelHint(long item)
    {
        int minimum=25+(int)((item-10092913)%5)*10;
        return $"此药剂适用于 Lv.{minimum}～{(minimum==65?85:minimum+9)} 的角色";
    }
}
