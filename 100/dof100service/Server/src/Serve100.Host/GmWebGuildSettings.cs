using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>网页 GM 公会管理：自动入会 / 禁止退会两个全局开关。</summary>
public sealed partial class GmWebService
{
    private void MapGuildSettings(WebApplication web)
    {
        web.MapGet("/api/guild-settings",()=>GuardAsync(async()=>
        {
            var guilds=Guilds??throw new InvalidDataException("服务端未启用公会服务。");
            return JsonResult(await guilds.GmGuildSettingsAsync(CancellationToken.None));
        }));
        web.MapPost("/api/guild-settings",(HttpContext context,CancellationToken token)=>GuardAsync(async()=>
        {
            var guilds=Guilds??throw new InvalidDataException("服务端未启用公会服务。");
            if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} input)
                throw new InvalidDataException("请求格式不正确。");
            bool? autoJoin=null,blockLeave=null;
            if(input.TryGetProperty("autoJoin",out var auto)&&auto.ValueKind is JsonValueKind.True or JsonValueKind.False)
                autoJoin=auto.GetBoolean();
            if(input.TryGetProperty("blockLeave",out var leave)&&leave.ValueKind is JsonValueKind.True or JsonValueKind.False)
                blockLeave=leave.GetBoolean();
            uint? guildId=input.TryGetProperty("guildId",out var raw)&&raw.TryGetUInt32(out var id)&&id>0?id:null;
            if(autoJoin is null&&blockLeave is null)throw new InvalidDataException("请求未包含要修改的开关。");
            return JsonResult(await guilds.GmSetGuildSwitchesAsync(autoJoin,blockLeave,guildId,token));
        }));
    }
}
