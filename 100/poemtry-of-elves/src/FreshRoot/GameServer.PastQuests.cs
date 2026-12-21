using System;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task HandlePastQuestsAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool valid=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&s.Selected.Level>=17&&(op==1422?body.Length==4&&BitConverter.ToUInt32(body,0)==0:body.Length==0);
        if(op==1422){if(valid)_=PastQuests.Plan(s.Selected);await SendAsync(stream,s,1,1422,valid?new byte[]{1}:new byte[]{0,7,0},"past-quests-preview");return;}
        if(!valid)return;var beforeActive=CharStore.GetAcceptedQuests(s.Selected);var ids=PastQuests.Plan(s.Selected);var saved=_store.SkipPastQuests(s.Selected,ids);if(saved==null)throw new IOException("Past quests persistence failed");s.Selected=saved;s.AcceptedQuests=CharStore.GetAcceptedQuests(saved);int i=s.Roster.FindIndex(r=>r.Id==saved.Id);if(i>=0)s.Roster[i]=saved;
        await SendAsync(stream,s,0,342,QuestCatalog.Completed(saved),"past-quests-completed342",compressed:true);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,s.Selected),"past-quests-active561");
        await SendAsync(stream,s,0,21,Packets.QuestList(saved.Level,QuestCatalog.Available(saved)),"past-quests-manual21");
        _log.Write($"DIAG past-quests char={saved.Id} cleared={ids.Length} prunedActive={beforeActive.Count-s.AcceptedQuests.Count} active=[{string.Join(",",s.AcceptedQuests)}]");
    }
}
