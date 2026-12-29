#nullable enable
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110MailReplayResultR126(string Notice,bool RefreshInventory,bool RefreshMail);

public sealed partial class Cn110MailReplayWireR126(Cn115Mail mail,Cn110MailReplayStoreR126 receipts)
{
    public async Task<Cn110MailReplayResultR126> Execute(GameConnectionState connection,Cn110MailReplayCommandR126 command,CancellationToken ct)
    {
        var owner=connection.Session.ReadIdentity();
        if(owner.Account is not long account || owner.Character is not long character || !connection.Session.Owns(owner))
            return new("当前角色已切换。",false,false);
        if(command.Verb=="delete")
        {
            var deleted=receipts.Delete(account,character,command);
            return new(deleted.Notice,false,deleted.Accepted && deleted.Committed);
        }
        var prepared=receipts.PrepareClaim(account,character,command);
        if(!prepared.Accepted) return new(prepared.Notice,false,false);
        if(prepared.Committed) return new(prepared.Notice,true,true);
        if(!mail.Claim(account,character,command.Ids))
            return new("邮件领取条件暂不满足；请求已保留，请腾出空间后用相同请求号重试。",false,false);
        string response=$"已领取邮件：{string.Join(",",command.Ids)}。";
        if(!receipts.CompleteClaim(account,character,command.Request,prepared.Fingerprint,response))
            return new("附件已原子入库，但结果回执待恢复；请用相同请求号重试。",true,true);
        if(!connection.Session.Owns(owner)) return new("角色已切换；邮件领取结果已保存。",false,false);
        // R1240 lets the outer command projection persist the alarm stage.
        return new(response,true,true);
    }

    public Task RefreshAlarmAsync(GameConnectionState connection,CancellationToken ct)=>mail.RefreshAlarmAsync(connection,ct);
}
