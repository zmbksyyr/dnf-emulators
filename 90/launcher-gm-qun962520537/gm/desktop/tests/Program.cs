using MokeGM;
using System.Text.Json;

// 只调用配置解析和导航策略，不创建窗口、读取个人配置或请求网络。
int checks = 0;
void Check(bool accepted, string label)
{
    if (!accepted) throw new InvalidOperationException(label);
    checks++;
}
void Reject(string[] args, string? json = null)
{
    try { ConsoleEndpoint.Resolve(args, () => json); }
    catch (Exception ex) when (ex is FormatException or JsonException) { checks++; return; }
    throw new InvalidOperationException("Expected rejection");
}

var defaults = ConsoleEndpoint.Resolve([], () => null);
Check(defaults.Home.AbsoluteUri == "http://127.0.0.1:18082/console/" && !defaults.ShowUrlBar, "default");
Check(defaults.Allows("http://127.0.0.1:18082/api/v1/capabilities"), "capabilities");
Check(defaults.Allows("http://127.0.0.1:18082/console/#players"), "navigation");
Check(defaults.Allows("http://127.0.0.1:18082/api/auth/login"), "login");
var configured = ConsoleEndpoint.Resolve(["--show-url"], () => "{\"consoleUrl\":\"https://localhost:8443/console\"}");
Check(configured.ShowUrlBar && configured.Home.AbsoluteUri == "https://localhost:8443/console/", "config");
Check(ConsoleEndpoint.Resolve(["--console-url", ConsoleEndpoint.DefaultUrl], () => throw new Exception()).Home == defaults.Home, "arguments override file");
Check(ConsoleEndpoint.Resolve(["--console-url=http://[::1]:18082/console/"], () => null).Home.IsLoopback, "IPv6");

foreach (var value in new[] { "", "//localhost/console/", "file:///console/", "http://127.0.0.1.example.invalid/console/",
    "http://localhost:0/console/", "https://example.invalid/console/", "http://user@localhost/console/",
    "https://127.0.0.1:18082/console/", "http://127.0.0.1:18083/console/", "http://localhost:18082/console/" })
    Check(!defaults.Allows(value), "same origin");
foreach (var value in new[] { "http://localhost/other/", "https://example.invalid/console/", "http://localhost/console/?q=x",
    "http://localhost/console/#items", "http://user@localhost/console/", "http://localhost:0/console/", "file:///console/" })
    Reject(["--console-url", value]);
Reject(["--console-url"]);
Reject(["--unknown"]);
Reject(["--console-url", ConsoleEndpoint.DefaultUrl, "--console-url", ConsoleEndpoint.DefaultUrl]);
foreach (var invalid in new[] { "{", "{}", "[]", "{\"consoleUrl\":true}", "{\"consoleUrl\":\"http://localhost/console/\",\"extra\":true}" }) Reject([], invalid);
Console.WriteLine($"PASS {checks} offline endpoint checks");
