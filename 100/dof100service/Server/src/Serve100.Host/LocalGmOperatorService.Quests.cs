using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal bool CanEditQuests(string account,ushort character)=>webExecutor!=null||IsCharacterOnline(account,character);

    internal async Task<(int Success,string? Error,bool Notified)> EditWebQuestsAsync(string account,ushort character,
        LocalGmWebQuestAction action,ushort[] ids,Guid request,ILocalQuestCatalog quests,CancellationToken token)
    {
        var command=new LocalGmQuestBatchCommand(account,character,action,[..ids],request);
        var (result,_)=await RunWebValueAsync(command,token);
        if(result.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay or LocalGmStatus.Unchanged))
            return (0,result.Reason??result.Status,false);
        bool refreshSlots=action is LocalGmWebQuestAction.Complete or LocalGmWebQuestAction.Uncomplete
            &&ids.Any(id=>LocalEquipmentSlotRules.IsTerminal(id));
        bool shown=result.Result==LocalGmStatus.Unchanged || !IsCharacterOnline(account,character)
            || await NotifyCommittedAsync(result.Account,(context,ct)=>
                ProjectWebQuestsAsync(context,result.Account.Selected!,result.Assets!,quests,ct,refreshSlots),CancellationToken.None);
        return (checked((int)result.Count),result.Reason,shown);
    }

    private static async ValueTask ProjectWebQuestsAsync(RouteContext context,LocalCharacter actor,LocalAssetsSnapshot assets,
        ILocalQuestCatalog quests,CancellationToken ct,bool refreshSlots=false)
    {
        foreach(var packet in LocalQuestsModule.ProjectionPackets(actor,assets,quests,InDungeon(context)))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,0,packet.Body,
                compressed:packet.Opcode==356),ct);
        if(refreshSlots)await LocalQuestsModule.ProjectEquipmentSlotsAsync(context,0,actor,ct);
    }
}
