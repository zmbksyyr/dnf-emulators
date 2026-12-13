using Serve100.Game;
namespace Serve100.Infrastructure.Storage;
// SQLite 存储：战令战斗与任务进度的预写入。
public sealed partial class SqliteStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,CancellationToken token)
        =>PrepareBattlePassCombatAsync(expected,before,character,next,proof,null,token);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,LocalPetGrowthPlan? petGrowth,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,petGrowth:petGrowth,battlePassCombat:proof);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassMissionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassMissionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,battlePassMission:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassClaimAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassPlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,battlePass:plan,battlePassTemplates:templates);
}
