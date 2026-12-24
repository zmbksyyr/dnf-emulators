using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;
public sealed partial class GameServer
{
    private static bool IsActiveStoryStep(GameSession session, ushort id)
    {
        uint parent = EpicQuests.ParentOf(id);
        return parent != 0 && session.AcceptedQuests.Contains(parent);
    }

    private async Task SendQuestSettlementAsync(Stream stream, GameSession s, ushort id, uint exp,
        string ackTag, string activeTag, string completedTag, bool refreshJob = false)
    {
        var row = s.Selected;
        if(ClassQuestRules.Stage(id)!=0)
        {
            await ProjectCompletionTicketsAsync(stream,s,[],awakeningCompleted:true,finishedQuest:id,earnedExp:exp);
            return;
        }
        if(ClassQuestRules.Slot(id)!=0)
        {
            await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"slot-debit14");
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"slot-summary2");
            await SendSelfActorAsync(stream,s,TownUserInfo549For(s),"slot-details2");
        }
        bool child = IsActiveStoryStep(s, id);
        Task Completed() => SendAsync(stream,s,0,342,QuestCatalog.Completed(row,s.Town,s.Area),completedTag,compressed:true);
        Task Active() => SendAsync(stream,s,0,561,
            Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),activeTag);

        // Match map-step synchronization. Retire the step before its ACK can
        // trigger another turn-in. Parent quests keep their ordinary ACK first.
        if (child)
        {
            await Completed();
            await Active();
            _log.Write($"DIAG story-step-sync char={row.Id} parent={EpicQuests.ParentOf(id)} quest={id}");
        }
        var ack = new List<byte>{1};
        Wire.PutU16(ack,id);
        ack.Add(0);
        Wire.PutU32(ack,exp);
        ack.AddRange(new byte[3]);
        await SendAsync(stream,s,1,34,ack.ToArray(),ackTag);
        if (child) return;

        if (refreshJob)
        {
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"expert-job-summary2");
            await SendAsync(stream,s,0,205,ExpertJobs.Info(row),"expert-job205");
        }
        await Active();
        await Completed();
    }
}
