using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private readonly Channel<(LocalAccountSnapshot Account,bool MaxLevel,bool SecondAwakening)> progressNotices=
        Channel.CreateUnbounded<(LocalAccountSnapshot,bool,bool)>(new(){SingleReader=true});

    // GameSession 在提交后、会话锁内发布前后快照。只在同一角色跨过目标时入队，重放和重新选角不会重新触发。
    private void QueueProgressNotices(SessionSnapshot before,SessionSnapshot after)
    {
        if(before.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} prior} old
            ||after.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} hero} account
            ||ReferenceEquals(prior,hero)||old.OwnerGuid!=account.OwnerGuid||old.Epoch!=account.Epoch
            ||old.Account!=account.Account||prior.Id!=hero.Id)return;

        bool maxLevel=prior.Level<LocalProgressionRules.MaximumLevel&&hero.Level==LocalProgressionRules.MaximumLevel;
        // 交付任务和使用任务完成券都会以 RewardGrowType 保留分支、推进一阶，并写入已完成任务。
        // 单独改职业、阶段，或仅达到觉醒要求等级都不是完成二觉。
        byte grow=prior.Gameplay.Progression.GrowType;
        bool secondAwakening=grow>>4==1&&hero.Gameplay.Progression.GrowType==grow+0x10
            &&hero.Gameplay.Quests.Cleared.Any(q=>q.Value!=0&&prior.Gameplay.Quests.Cleared.GetValueOrDefault(q.Key)==0);
        if(maxLevel||secondAwakening)progressNotices.Writer.TryWrite((account,maxLevel,secondAwakening));
    }

    private async Task PumpProgressNoticesAsync(CancellationToken token)
    {
        await foreach(var (account,maxLevel,secondAwakening) in progressNotices.Reader.ReadAllAsync(token))
        {
            var hero=account.Selected!;
            try
            {
                if(maxLevel)await BroadcastNativeNoticeAsync(account,LocalEntryPackets.MaxLevelNotice(hero.Name),false,token);
                if(secondAwakening)await BroadcastNativeNoticeAsync(account,LocalEntryPackets.SecondAwakeningNotice(hero.Name),false,token);
            }
            catch(Exception error) when(!token.IsCancellationRequested)
            {
                log.LogWarning(error,"ProgressNoticeSkipped Character={Character}",hero.Id);
            }
        }
    }
}
