using System.Text.RegularExpressions;

namespace Serve100.Game;

/// <summary>
/// 当前代码路径属于哪个账号。单机只有 <see cref="LocalAccountSnapshot.LocalAccount"/>；
/// 外网开服时每个会话在游戏登录（1/1 带登录令牌）时绑定自己的账号。
/// 会话的命令循环和连接收包循环开头调用 <see cref="Attach"/>，之后它们调用到的存储层都按这个账号读写。
/// 没有挂会话的后台路径（GM 运维命令、启动检查）仍然是 local 账号。
/// </summary>
public static partial class LocalAccountContext
{
    private static readonly AsyncLocal<GameSession?> CurrentSession=new();
    private static readonly AsyncLocal<string?> Override=new();

    public static string Current=>Override.Value??CurrentSession.Value?.Account??LocalAccountSnapshot.LocalAccount;

    public static void Attach(GameSession session)=>CurrentSession.Value=session;

    /// <summary>临时以指定账号执行（测试与运维用）。</summary>
    public static IDisposable Use(string account)
    {
        if(!ValidName(account))throw new ArgumentException("Invalid account name",nameof(account));
        var previous=Override.Value;Override.Value=account;
        return new Restore(previous);
    }
    private sealed class Restore(string? previous) : IDisposable {public void Dispose()=>Override.Value=previous;}

    /// <summary>账号名：小写字母、数字、下划线，2~16 位（与 115 登录器一致的简单规则）。</summary>
    public static bool ValidName(string? account)=>account is not null&&NamePattern().IsMatch(account);
    [GeneratedRegex("^[a-z0-9_]{2,16}$")]
    private static partial Regex NamePattern();
}
