using System.Security.Cryptography;

namespace Serve100.Game;

public static class LocalMiningFurnace
{
    // event/universal/aiolitemining.evt [blast furnace material count],
    // [blast furnace daily count] and [blast furnace random]. The daily
    // limit uses the highest unlocked zero-based area index (0..4 or 5..9).
    private const int OreCost=1000;
    private static readonly (uint Template,int Weight)[] Rewards=
    [
        (490023726,20000),(490023727,15000),(490023728,15000),(490023729,5000),
        (490023719,10000),(490023720,10000),(490023721,10000),(490023722,4600),
        (490023723,10000),(490023724,300),(490023725,100)
    ];
    private static readonly int TotalWeight=Rewards.Sum(row=>row.Weight);
    public static uint[] RewardIds=>Rewards.Select(row=>row.Template).ToArray();

    public static uint Draw(LocalMiningState state)
    {
        int dailyLimit=state.UnlockedAreas>5?10:5;
        if(state.TotalOre<OreCost||state.FurnaceCount>=dailyLimit)return 0;
        int pick=RandomNumberGenerator.GetInt32(TotalWeight);
        foreach(var reward in Rewards)
        {
            if(pick<reward.Weight)
            {
                state.TotalOre-=OreCost;
                state.FurnaceCount++;
                return reward.Template;
            }
            pick-=reward.Weight;
        }
        throw new InvalidOperationException("Mining furnace reward table is inconsistent");
    }
}
