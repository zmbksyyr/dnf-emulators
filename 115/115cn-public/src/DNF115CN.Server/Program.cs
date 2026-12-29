using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Channel;
using DNF115CN.Pvf;
using DNF115CN.Server.Administration;
using DNF115CN.Server.Api;
using DNF115CN.Server.Configuration;
using DNF115CN.Server.Diagnostics;
using DNF115CN.Server.Hosting;
using DNF115CN.Server.Preflight;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

public class Program
{
	private static async Task<int> Main(string[] args)
	{
		Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		TimerResolution.Raise();
		try
		{
			return await RunMainAsync(args);
		}
		finally
		{
			TimerResolution.Restore();
		}
	}

	private static async Task<int> RunMainAsync(string[] args)
	{
		if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
		{
			Console.WriteLine("用法: DNF115CN.Server --client-directory <DOF 115 台改客户端目录> [--config <server.json>] [--check]");
			Console.WriteLine("  --check   只做配置与环境预检，不监听端口");
			Console.WriteLine("  --credit-cash <account> --amount <positive integer> --receipt <unique key>   Local-only credit with backup; no listeners");
			Console.WriteLine("  --build-pvf-cache   预先建立当前客户端的 PVF 缓存（含物品索引），逐行输出进度；不监听端口、不碰存档");
			Console.WriteLine("  --pvf-cache-status  只检查当前客户端的 PVF 缓存是否已完整建立");
			Console.WriteLine("  --sync-shop-pvf     将 shop-extra.json 商品安全同步到 Script.pvf 的 etc/(r)cerashop.etc（支持 --organized-packages / --source-pvf / --dry-run / --extra / --sections / --target-section / --limit / --output）");
			Console.WriteLine("  --audit-save <db>   只读审计存档 SQLite 数据库完整性、212B 状态与孤儿物品并输出 JSON 报告（健康返 0、发现异常返 1）");
			Console.WriteLine("  --decode-wire <dir> 只读解析 WireCapture 抓包目录的频道/游戏包头统计并输出 JSON 摘要");
			Console.WriteLine("  --launcher-control  登录器后台托管：标准输入关闭（或收到一行 stop）时正常停止");
			Console.WriteLine("编解码自检已移到测试工程，用 test.bat 运行。");
			return 0;
		}
		if (args.Contains("--audit-save", StringComparer.OrdinalIgnoreCase))
		{
			string? auditPath;
			try
			{
				auditPath = ReadOption(args, "--audit-save");
			}
			catch (ConfigException ex)
			{
				Console.Error.WriteLine(ex.Message);
				return 2;
			}
			return SaveAuditCommand.Run(auditPath!, Console.Out, Console.Error);
		}
		if (args.Contains("--decode-wire", StringComparer.OrdinalIgnoreCase))
		{
			string? wireDir;
			try
			{
				wireDir = ReadOption(args, "--decode-wire");
			}
			catch (ConfigException ex)
			{
				Console.Error.WriteLine(ex.Message);
				return 2;
			}
			return WireDecodeCommand.Run(wireDir!, Console.Out, Console.Error);
		}
		string text;
		ServerConfig config;
		try
		{
			text = ReadOption(args, "--config") ?? FindDefaultConfig();
			config = ServerConfig.Load(text);
			string text2 = ReadOption(args, "--client-directory");
			if (text2 != null)
			{
				config.ClientDirectory = Path.GetFullPath(text2);
			}
		}
		catch (Exception ex) when (((ex is ConfigException || ex is IOException || ex is JsonException) ? 1 : 0) != 0)
		{
			Console.Error.WriteLine("配置错误: " + ex.Message);
			return 2;
		}
		if (args.Contains("--check", StringComparer.OrdinalIgnoreCase))
		{
			return RunPreflight(config, text);
		}
		if (args.Contains("--build-pvf-cache", StringComparer.OrdinalIgnoreCase))
		{
			return await PvfCacheBuilder.BuildAsync(config, Console.Out);
		}
		if (args.Contains("--pvf-cache-status", StringComparer.OrdinalIgnoreCase))
		{
			return await PvfCacheBuilder.StatusAsync(config, Console.Out);
		}
		if (args.Contains("--sync-shop-pvf", StringComparer.OrdinalIgnoreCase))
		{
			return RunSyncShopPvf(args, config, text);
		}
		string cashAccount = ReadOption(args, "--credit-cash");
		if (cashAccount != null)
		{
			try
			{
				using PvfContentSource source = await PvfContentSource.OpenAsync(config.RequireClientDirectory(), config.ResolvePvfCacheDirectory());
				new PvfDocuments(source).Index("stackable");
				if (int.TryParse(ReadOption(args, "--amount"), out var result))
				{
					string text3 = ReadOption(args, "--receipt");
					if (text3 != null)
					{
						CashShopResult cashShopResult = LocalCashCredit.Apply(config.ResolveDatabasePath(), cashAccount, result, text3);
						Console.WriteLine($"Local cash credit: {cashShopResult.Status}; balance={cashShopResult.Balance}");
						CashShopStatus status = cashShopResult.Status;
						return ((uint)status > 1u) ? 2 : 0;
					}
				}
				throw new ArgumentException("Cash credit requires --amount and --receipt");
			}
			catch (Exception ex2)
			{
				Console.Error.WriteLine(ex2.Message);
				return 2;
			}
		}
		bool launcherControl = args.Contains("--launcher-control", StringComparer.OrdinalIgnoreCase);
		if (launcherControl && !Console.IsInputRedirected)
		{
			Console.Error.WriteLine("--launcher-control 只供登录器使用，需要重定向的标准输入");
			return 2;
		}
		CancellationTokenSource stop = new CancellationTokenSource();
		try
		{
			if (launcherControl)
			{
				Task.Run(() => WatchLauncherAsync(stop));
			}
			ServerComposition composition = ServerComposition.Create(config);
			Cn115GmConsole gmConsole = composition.Console;
			if (gmConsole != null && gmConsole.HasIndex)
			{
				Task.Run(() =>
				{
					try
					{
						gmConsole.Categories();
						gmConsole.Browse(new ItemIndexFilter(null, null, null, null, 0, 0, null), 50, 0);
					}
					catch (Exception)
					{
					}
				});
			}
			(long, long) tuple = MemoryTrim.Run();
			composition.Log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "MEMORY", $"启动装载完成，工作集 {tuple.Item1}MB → {tuple.Item2}MB");
			int result2;
			try
			{
				ServerLog log = composition.Log;
				DateTimeOffset now = DateTimeOffset.Now;
				log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", "配置 " + text);
				log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "PROFILE", $"client={config.ClientProfile} capture={log.Capture?.RunId ?? "disabled"}；协议布局仍是参考实现，待 DOF 115 台改 实机请求验证");
				log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"bind={config.BindAddress} advertise={composition.AdvertiseAddress} channelPort={config.ChannelPort} httpPort={config.HttpPort}");
				log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"回包头={config.Channel.ReplyDialect} msg1布局={config.Channel.ListLayoutForMsg1} msg17布局={config.Channel.ListLayoutForMsg17} msg17回包号={config.Channel.AckMsgNoForMsg17} msg17补发脚本={config.Channel.SendScriptWithMsg17} batchRepliesPerRead={config.Channel.BatchRepliesPerRead} writeGapMs={config.Channel.WriteGapMs}");
				if (config.Channel.ListLayoutForMsg17 == ChannelListLayout.Probe)
				{
					log.Write(DNF115CN.Server.Diagnostics.LogLevel.Warn, "BOOT", $"msg17布局=probe：共 {ChannelProbePlan.Steps.Count} 个候选，每条连接换一个 —— " + string.Join(" → ", ChannelProbePlan.Steps) + "。只用于实测定位：客户端每 3 秒重连一次，看它停止重试时用的是哪个候选，然后把它固定回 config。");
				}
				log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"频道脚本 {composition.Catalog.ScriptPlaintext.Length}B；游戏首包模式={config.Game.FirstPacket}；已注册频道消息 [{string.Join(", ", composition.ChannelDispatcher.RegisteredMessages.Order())}]");
				log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"账号 {composition.Accounts.AccountCount} 个，autoRegister={config.Login.AutoRegister} tokenMode={config.Login.TokenMode}");
				foreach (ChannelServer server in composition.Catalog.Servers)
				{
					foreach (ChannelEndpoint channel in server.Channels)
					{
						log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"目录 server={server.ServerId}/{server.WireName} channel={channel.ChannelNo} name={channel.WireName} {channel.Host}:{channel.Port}");
					}
				}
				int num;
				await using (TcpListenerHost tcp = new TcpListenerHost(IPAddress.Parse(config.BindAddress), log))
				{
					try
					{
						tcp.Start(composition.BuildListeners());
					}
					catch (IOException ex3)
					{
						log.Write(DNF115CN.Server.Diagnostics.LogLevel.Error, "BOOT", ex3.Message);
						num = 1;
						goto end_IL_0d68;
					}
					WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
					{
						Args = args,
						ContentRootPath = config.BaseDirectory
					});
					webApplicationBuilder.Logging.ClearProviders();
					webApplicationBuilder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
					webApplicationBuilder.WebHost.ConfigureKestrel((KestrelServerOptions kestrel) =>
					{
						kestrel.Listen(IPAddress.Parse(config.BindAddress), config.HttpPort);
					});
					WebApplication app = webApplicationBuilder.Build();
					app.Use(async (HttpContext context, RequestDelegate next) =>
					{
						long startTicks = Stopwatch.GetTimestamp();
						await next(context);
						TimeSpan elapsedTime = Stopwatch.GetElapsedTime(startTicks);
						if (elapsedTime.TotalMilliseconds >= 1000.0)
						{
							log.Write(DNF115CN.Server.Diagnostics.LogLevel.Warn, "HTTP-SLOW", $"{context.Request.Method} {context.Request.Path}{context.Request.QueryString} → {context.Response.StatusCode} 用时 {elapsedTime.TotalMilliseconds:F0}ms");
						}
					});
					LoginApi.Map(app, composition, now);
					GmApi.Map(app, composition);
					BufferRentalGameApi.Map(app, composition);
					PlatformCompatApi.Map(app, config, log, composition.AdvertiseAddress);
					try
					{
						await app.StartAsync();
					}
					catch (Exception ex4) when (((ex4 is IOException || ex4 is SocketException || ex4 is InvalidOperationException) ? 1 : 0) != 0)
					{
						log.Write(DNF115CN.Server.Diagnostics.LogLevel.Error, "BOOT", $"HTTP {config.HttpPort} 启动失败：{ex4.Message}");
						num = 1;
						goto end_IL_0d68;
					}
					WebApplication gmApp = null;
					try
					{
						try
						{
							gmApp = GmV18Host.Build(composition);
							await gmApp.StartAsync();
							log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"GM 增强控制台 http://127.0.0.1:{7002}/ 已就绪");
						}
						catch (Exception ex5)
						{
							log.Write(DNF115CN.Server.Diagnostics.LogLevel.Warn, "BOOT", $"GM 增强控制台端口 {7002} 启动跳过：{ex5.Message}");
							if (gmApp != null)
							{
								try
								{
									await gmApp.DisposeAsync();
								}
								catch
								{
								}
								gmApp = null;
							}
						}
						log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", $"HTTP 登录接口 http://{config.BindAddress}:{config.HttpPort}/api/login ；" + (launcherControl ? "由登录器在后台托管" : "按 Ctrl+C 停止"));
						Console.CancelKeyPress += (object? _, ConsoleCancelEventArgs e) =>
						{
							e.Cancel = true;
							stop.Cancel();
						};
						app.Lifetime.ApplicationStopping.Register(() =>
						{
							stop.Cancel();
						});
						using (new Timer((object? _) =>
						{
							int num2 = composition.Sessions.Collect(DateTimeOffset.Now);
							if (num2 > 0)
							{
								log.Write(DNF115CN.Server.Diagnostics.LogLevel.Debug, "SESSION", $"回收空闲逻辑会话 {num2} 个");
							}
						}, null, TimeSpan.FromMinutes(1L), TimeSpan.FromMinutes(1L)))
						{
							_ = 6;
							try
							{
								await Task.Delay(-1, stop.Token);
							}
							catch (OperationCanceledException)
							{
							}
							log.Write(DNF115CN.Server.Diagnostics.LogLevel.Info, "BOOT", "正在停止…");
							num = 0;
						}
					}
					finally
					{
						if (gmApp != null)
						{
							try
							{
								await gmApp.StopAsync();
							}
							catch
							{
							}
							try
							{
								await gmApp.DisposeAsync();
							}
							catch
							{
							}
						}
						try
						{
							await app.StopAsync();
						}
						catch
						{
						}
						try
						{
							await app.DisposeAsync();
						}
						catch
						{
						}
					}
					end_IL_0d68:;
				}
				result2 = num;
			}
			finally
			{
				if (composition != null)
				{
					await composition.DisposeAsync();
				}
			}
			return result2;
		}
		finally
		{
			if (stop != null)
			{
				((IDisposable)stop).Dispose();
			}
		}
		static string FindDefaultConfig()
		{
			string[] array = new string[5]
			{
				Path.Combine(AppContext.BaseDirectory, "server.json"),
				Path.Combine(AppContext.BaseDirectory, "config", "server.json"),
				null,
				null,
				null
			};
			InlineArray8<string> buffer = default;
			buffer[0] = AppContext.BaseDirectory;
			buffer[1] = "..";
			buffer[2] = "..";
			buffer[3] = "..";
			buffer[4] = "..";
			buffer[5] = "..";
			buffer[6] = "config";
			buffer[7] = "server.json";
			array[2] = Path.GetFullPath(Path.Combine(buffer));
			array[3] = Path.Combine(Environment.CurrentDirectory, "config", "server.json");
			array[4] = Path.Combine(Environment.CurrentDirectory, "server.json");
			string[] array2 = array;
			return array2.FirstOrDefault(File.Exists) ?? array2[0];
		}
		static string? ReadOption(string[] array, string name)
		{
			int num2 = Array.FindIndex(array, (string a) => a.Equals(name, StringComparison.OrdinalIgnoreCase));
			if (num2 < 0)
			{
				return null;
			}
			if (num2 + 1 >= array.Length)
			{
				throw new ConfigException(name + " 需要一个参数");
			}
			return array[num2 + 1];
		}
		static int RunPreflight(ServerConfig config2, string configPath)
		{
			Console.WriteLine("预检 " + configPath);
			IReadOnlyList<PreflightFinding> readOnlyList = PreflightCheck.Run(config2);
			foreach (PreflightFinding item in readOnlyList)
			{
				Console.ForegroundColor = item.Severity switch
				{
					PreflightSeverity.Error => ConsoleColor.Red, 
					PreflightSeverity.Warning => ConsoleColor.Yellow, 
					_ => ConsoleColor.Green, 
				};
				Console.WriteLine($"{item.Severity,-7} {item.Item,-18} {item.Message}");
				Console.ResetColor();
			}
			int num2 = Enumerable.Count(readOnlyList, (PreflightFinding f) => f.Severity == PreflightSeverity.Error);
			Console.WriteLine((num2 == 0) ? "预检通过" : $"预检发现 {num2} 项错误");
			return (num2 != 0) ? 1 : 0;
		}
		static int RunSyncShopPvf(string[] cliArgs, ServerConfig serverConfig, string configPath)
		{
			try
			{
				string clientDirectory = serverConfig.RequireClientDirectory();
				string text4 = ReadOption(cliArgs, "--extra");
				if (string.IsNullOrWhiteSpace(text4))
				{
					string directoryName = Path.GetDirectoryName(Path.GetFullPath(configPath));
					string text5 = (string.IsNullOrEmpty(directoryName) ? "shop-extra.json" : Path.Combine(directoryName, "shop-extra.json"));
					text4 = (File.Exists(text5) ? text5 : Path.Combine(AppContext.BaseDirectory, "config", "shop-extra.json"));
				}
				string targetSection = ReadOption(cliArgs, "--target-section") ?? "item event third category";
				string text6 = ReadOption(cliArgs, "--sections");
				HashSet<string> includeSections = null;
				if (!string.IsNullOrWhiteSpace(text6))
				{
					includeSections = new HashSet<string>(text6.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
				}
				int? limit = null;
				string text7 = ReadOption(cliArgs, "--limit");
				if (!string.IsNullOrWhiteSpace(text7))
				{
					if (!int.TryParse(text7, out var result3) || result3 <= 0)
					{
						throw new ArgumentException("--limit 必须为正整数");
					}
					limit = result3;
				}
				bool dryRun = cliArgs.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);
				string outputPath = ReadOption(cliArgs, "--output");
				bool flag = cliArgs.Contains("--no-backup", StringComparer.OrdinalIgnoreCase);
				bool flag2 = cliArgs.Contains("--organized-packages", StringComparer.OrdinalIgnoreCase);
				bool flag3 = cliArgs.Contains("--no-menu-patch", StringComparer.OrdinalIgnoreCase);
				bool flag4 = cliArgs.Contains("--no-filter-patch", StringComparer.OrdinalIgnoreCase);
				bool flag5 = cliArgs.Contains("--no-preview-patch", StringComparer.OrdinalIgnoreCase);
				bool flag6 = cliArgs.Contains("--keep-need-material", StringComparer.OrdinalIgnoreCase);
				bool flag7 = cliArgs.Contains("--keep-native-head", StringComparer.OrdinalIgnoreCase);
				bool flag8 = cliArgs.Contains("--keep-native-community", StringComparer.OrdinalIgnoreCase);
				string sourcePvfPath = ReadOption(cliArgs, "--source-pvf");
				CeraShopPvfSync.SyncOptions syncOptions = new CeraShopPvfSync.SyncOptions(targetSection, includeSections, limit, SkipMileageTransition: true, dryRun, outputPath, !flag, flag2, !flag3, !flag4, FilterByPvfItems: true, 9000000u, sourcePvfPath, flag2 && !flag7, (flag2 && !flag8) ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "community package" } : null, flag2 && !flag5, flag2 && !flag6);
				CeraShopPvfSync.ArchiveSyncResult archiveSyncResult = CeraShopPvfSync.SyncPaged115Archive(clientDirectory, text4, syncOptions);
				Console.WriteLine($"[sync-shop-pvf] mode={(archiveSyncResult.DryRun ? "DRY-RUN" : "WRITE")} layout={(flag2 ? "ORGANIZED-PACKAGES" : "SINGLE-SECTION")} source={archiveSyncResult.SourcePvfPath}");
				Console.WriteLine($"[sync-shop-pvf] extra={text4} targetSection=[{archiveSyncResult.TargetSection}]");
				Console.WriteLine($"[sync-shop-pvf] candidates={archiveSyncResult.CandidateCount} inserted={archiveSyncResult.InsertedCount} removedManaged={archiveSyncResult.RemovedManagedCount} skippedDup={archiveSyncResult.SkippedDuplicateCount} skippedMissingPvf={archiveSyncResult.SkippedMissingPvfItemCount}");
				if (archiveSyncResult.InsertedBySection != null && archiveSyncResult.InsertedBySection.Count > 0)
				{
					Console.WriteLine("[sync-shop-pvf] sections: " + string.Join(", ", archiveSyncResult.InsertedBySection.Select((KeyValuePair<string, int> kv) => $"[{kv.Key}]={kv.Value}")));
				}
				Console.WriteLine($"[sync-shop-pvf] cerashop.etc bytes: {archiveSyncResult.OriginalScriptBytes:N0} -> {archiveSyncResult.PatchedScriptBytes:N0} (menuPatched={archiveSyncResult.OptionMenuPatched}, searchFilterInserted={archiveSyncResult.SearchFilterInsertedCount}, extraUnicode={archiveSyncResult.AddedUnicodeBytes:N0}B)");
				if (syncOptions.FixMissingPreviews || syncOptions.StripNeedMaterial)
				{
					Console.WriteLine($"[sync-shop-pvf] stk preview patches: converted={archiveSyncResult.ConvertedPreviewCount}, needMatStrippedOnly={archiveSyncResult.StrippedNeedMaterialOnlyCount}, unconvertible={archiveSyncResult.SkippedUnconvertiblePreviewCount}");
				}
				Console.WriteLine($"[sync-shop-pvf] page budget: pages={archiveSyncResult.PageBudget.OriginalPages}->{archiveSyncResult.PageBudget.ProposedPages} (+{archiveSyncResult.PageBudget.AddedBytes:N0}B, remaining={archiveSyncResult.PageBudget.RemainingInOriginalPages:N0}B, opaqueHashPreserved={archiveSyncResult.OpaqueHashPreserved})");
				if (!archiveSyncResult.DryRun)
				{
					Console.WriteLine("[sync-shop-pvf] output=" + archiveSyncResult.OutputPvfPath);
					if (!string.IsNullOrEmpty(archiveSyncResult.BackupPvfPath))
					{
						Console.WriteLine("[sync-shop-pvf] backup=" + archiveSyncResult.BackupPvfPath);
					}
				}
				return 0;
			}
			catch (Exception ex7)
			{
				Console.Error.WriteLine("[sync-shop-pvf] 失败: " + ex7.Message);
				return 2;
			}
		}
		static async Task WatchLauncherAsync(CancellationTokenSource cancellationTokenSource)
		{
			try
			{
				using StreamReader input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				string text4;
				do
				{
					text4 = await input.ReadLineAsync(cancellationTokenSource.Token);
				}
				while (text4 != null && !text4.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase));
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (ObjectDisposedException)
			{
				return;
			}
			catch (IOException)
			{
			}
			try
			{
				await cancellationTokenSource.CancelAsync();
			}
			catch (ObjectDisposedException)
			{
			}
		}
	}
}
