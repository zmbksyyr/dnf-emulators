namespace Serve100.Game;

/// <summary>
/// 使用道具时共用的基础检查：格子里确有该道具、没锁定、没过期，等级和职业符合。
/// 除此以外的字段差异不作为拒绝理由。
/// </summary>
public static class LocalUseItemRules
{
    /// <summary>给玩家看的拒绝原因，正文就是中文提示。</summary>
    public static InvalidDataException Refuse(string message)=>LocalGiftBoxRules.Refusal(message);

    /// <summary>使用失败时弹给玩家的文字；内部校验的英文原因不直接显示。</summary>
    public static string Notice(string? reason)=>reason is not null&&reason.Any(c=>c is >='\u4e00' and <='\u9fff')?reason
        :"暂时无法使用该道具，道具已保留。";

    public static LocalItemAsset Source(LocalAssetsSnapshot assets,ushort slot,uint template,long nowMilliseconds)
    {
        var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==slot);
        if(source is null||source.Template.TemplateId!=template||source.Template.Kind!=LocalItemKind.Stackable||source.Count==0
            ||source.InstanceId==Guid.Empty)throw Refuse("背包里没有这个道具，请重新打开背包。");
        if(!LocalItemQuickSlots.OpenInventory(source,assets))throw Refuse("该道具所在的格子尚未开放。");
        if(source.Attributes.Locked)throw Refuse("道具已锁定，请先解锁。");
        if(source.Attributes.ExpiresAt is {} expiry&&expiry<=nowMilliseconds/1000)throw Refuse("道具已过期。");
        return source;
    }
    public static void RequireCharacter(LocalCharacter character,uint minimum,uint maximum,ushort jobs,ushort impossible=0)
    {
        if(character.Level<minimum)throw Refuse($"需要达到 {minimum} 级才能使用。");
        if(character.Level>maximum)throw Refuse($"超过 {maximum} 级后不能使用。");
        if((jobs&(1<<character.Job))==0||(impossible&(1<<character.Job))!=0)throw Refuse("当前职业不能使用该道具。");
    }
    public static void RequirePlace(System.Collections.Immutable.ImmutableArray<string> places,bool inDungeon)
    {
        if(places.IsDefaultOrEmpty)return;
        if(inDungeon?!places.Contains("dungeon"):!places.Contains("village")&&!places.Contains("seria room"))
            throw Refuse(inDungeon?"该道具不能在副本内使用。":"该道具只能在副本内使用。");
    }
}
