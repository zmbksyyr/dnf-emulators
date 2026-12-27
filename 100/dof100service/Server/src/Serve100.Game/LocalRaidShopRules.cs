using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>攻坚商店由攻坚界面打开，不绑定城镇里摆放的 NPC，在城镇和攻坚大厅都能购买。</summary>
public static class LocalRaidShopRules
{
    public static readonly ImmutableArray<(uint Npc,uint Shop)> Shops=
        [(619,274),(20478,400000052),(100000558,100000334),(100000767,100000372)];
    public static bool Contains(uint npc,uint shop)=>Shops.Contains((npc,shop));
}
