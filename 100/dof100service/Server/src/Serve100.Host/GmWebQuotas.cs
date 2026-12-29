using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    /// <summary>每日特奖上限，来自游戏资源。</summary>
    public Func<uint,byte>? SpecialLimit {get;init;}

    private object ReadQuotas(SqliteConnection db,SqliteTransaction tx,long local)
    {
        var now=DateTimeOffset.UtcNow;var period=LocalOculusEntryRules.Periods(now);
        static string Date(long key)=>$"{key/10000:0000}-{key/100%100:00}-{key%100:00}";
        return new{editable=true,updatedAt=now,day=Date(period.Day),week=Date(period.Week),
            unlimited=LocalPlayPolicy.Current.UnlimitedEntries,quotas=LocalEntryQuotas.Read(LocalReceiptEditor.Read(db,tx,local),now,SpecialLimit)};
    }

    private sealed record QuotaSelection(string Scope,HashSet<string?> Keys)
    {
        internal static QuotaSelection Read(JsonElement input)=>new(Text(input,"scope")??"",
            TryGet(input,"keys",out var list)&&list.ValueKind==JsonValueKind.Array
                ?list.EnumerateArray().Select(key=>key.GetString()).ToHashSet():[]);
        internal bool Contains(string key)=>Scope switch
        {
            "all"=>true,"keys"=>Keys.Contains(key),"daily_special"=>key.StartsWith("daily:",StringComparison.Ordinal),
            "raid" or "weekly"=>key.StartsWith(Scope+":",StringComparison.Ordinal),_=>false
        };
    }

    // 只算出新凭证，写入放在 local 阶段，与角色版本一起提交。
    private (LocalAssetsSnapshot Before,LocalAssetsSnapshot Next,object Answer) PlanQuotaReset(SqliteConnection db,SqliteTransaction tx,long local,QuotaSelection selection)
    {
        var now=DateTimeOffset.UtcNow;var assets=LocalReceiptEditor.Read(db,tx,local);
        var all=LocalEntryQuotas.Read(assets,now,SpecialLimit);
        var selected=all.Where(q=>selection.Contains(q.Key)).ToArray();
        if(selected.Length==0||selection.Scope=="keys"&&selected.Length!=selection.Keys.Count)throw new InvalidDataException("请选择有效的副本项目。");
        var used=selected.Where(q=>!q.Empty).ToArray();
        return (assets,LocalEntryQuotas.Reset(assets,used.Select(q=>q.Key),now),new{changed=used.Length,
            message=used.Length==0?"所选副本的次数本来就是满的，不需要重置。":$"已重置：{string.Join("、",used.Select(q=>q.Name))}。"});
    }
}
