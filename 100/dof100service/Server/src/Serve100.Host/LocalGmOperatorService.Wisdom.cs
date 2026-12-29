using System.IO.Pipes;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> SupplyWisdomAsync(LocalGmWisdomSupplyCommand intent,CancellationToken token)
    {
        if(!policy.CanUse(intent.Account))return new("Forbidden",intent.OperationId,"Account has no operator permission");
        var (first,read)=await RunWebValueAsync(intent,token,webOperator:false);
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        if(first is {Result:LocalGmStatus.Granted,Apply:true})await NotifyValueChangeAsync(first.Account,intent);
        if(read?.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"Supply completed but readback was not confirmed");
        var receipt=assets.Receipts[$"gm-wisdom-supply:{intent.OperationId:N}"];
        var result=JsonSerializer.Deserialize<LocalGmWisdomSupplyResult>(receipt.Result)??throw new InvalidDataException("Supply result absent");
        return new(first.Status,intent.OperationId,CharacterRevision:assets.Revision,AccountRevision:assets.AccountRevision,
            ReadBack:true,WisdomSupply:result,CurrentFatigue:read.Account.Selected!.Gameplay.Progression.Fatigue);
    }
    public static async Task<LocalGmOperatorReply> CallWisdomSupplyAsync(string root,LocalGmWisdomSupplyCommand intent,CancellationToken token)
    {
        using var pipe=new NamedPipeClientStream(".",PipeName(root),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000,token);
        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(intent,Json),token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe,token),Json)??throw new InvalidDataException("Supply response absent");
    }
}
