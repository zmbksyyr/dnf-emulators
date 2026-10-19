using Serve100.Game;
namespace Serve100.Infrastructure.Storage;
public sealed partial class SqliteStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassCombatAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof proof,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,battlePassCombat:proof);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassMissionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassMissionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,battlePassMission:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassClaimAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalBattlePassPlan plan,ILocalItemTemplates templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,battlePass:plan,battlePassTemplates:templates);
}
