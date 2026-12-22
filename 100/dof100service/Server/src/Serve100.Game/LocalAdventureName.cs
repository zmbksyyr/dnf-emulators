using System.Text;

namespace Serve100.Game;

/// <summary>名单阶段读取冒险团（Name 为空），C1436 预检（Confirm=false），C1430 确认。</summary>
public sealed record LocalAdventureNameCommand(string? Name=null,bool Confirm=false):SessionCommand;
/// <summary>上次预检通过的名字；只有随后同名的确认才落库。</summary>
public sealed record LocalAdventureNamePending(string? Name):IModuleState;
public sealed record LocalAdventureNameOutcome(bool Accepted,LocalAccountSnapshot Account,LocalAdventureProfile? Profile,
    LocalAdventureNamePending? Pending=null):IModuleOutcome
{
    public string Status=>Accepted?"Accepted":"Rejected";
    public System.Collections.Immutable.ImmutableArray<IModuleState> StateChanges=>Pending is null?[]:[Pending];
}

/// <summary>冒险团名称规则：GB18030 编码 1–16 字节。</summary>
public static class LocalAdventureName
{
    // 旧版本服把占位名直接写进了存档，按“还没命名”处理。
    public const string Placeholder="本地冒险团";
    public const int MaximumBytes=16;
    public static bool Named(string? name)=>!string.IsNullOrWhiteSpace(name)&&name!=Placeholder;
    public static bool Valid(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl))return false;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding("GB18030");
        var bytes=encoding.GetBytes(name);
        return bytes.Length<=MaximumBytes&&encoding.GetString(bytes)==name;
    }
    public static long Today(DateTimeOffset now)
    {
        var date=now.ToOffset(TimeSpan.FromHours(8));
        return date.Year*10000+date.Month*100+date.Day;
    }
}
