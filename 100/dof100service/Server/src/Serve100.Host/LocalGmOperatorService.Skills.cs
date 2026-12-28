using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> ResetSkillsAsync(string account,ushort character,long revision,CancellationToken token)
    {
        var reset=new LocalGmResetSkillsCommand(account,character,revision);
        var (result,_)=await RunWebValueAsync(reset,token);
        if(result.Result!=LocalGmStatus.Granted)return new(result.Status,Guid.Empty,result.Reason);
        if(result.Apply)await NotifyValueChangeAsync(result.Account,reset);
        return new("SkillsReset",Guid.Empty);
    }
}
