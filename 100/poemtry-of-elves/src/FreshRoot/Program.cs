using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public static class Program
{
	public static async Task<int> Main(string[] args)
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		try
		{
			string root = Directory.GetCurrentDirectory();
			int num = Array.IndexOf(args, "--root");
			if (num >= 0)
			{
				if (num + 1 >= args.Length)
				{
					throw new ArgumentException("--root requires a directory");
				}
				root = Path.GetFullPath(args[num + 1]);
			}
			Directory.CreateDirectory(root);
			string text = args.FirstOrDefault() ?? "status";
			FileLog fileLog = new FileLog(root, backgroundConsole: text == "run");
			AppConfig appConfig = AppConfig.Load(root, fileLog);
			int num2 = Array.IndexOf(args, "--game-ip");
			if (num2 >= 0)
			{
				if (num2 + 1 >= args.Length)
				{
					throw new ArgumentException("--game-ip requires an IP address");
				}
				string text2 = args[num2 + 1].Trim();
				if (!IPAddress.TryParse(text2, out IPAddress _))
				{
					throw new ArgumentException("--game-ip invalid IP address: " + args[num2 + 1]);
				}
				appConfig.PublicAddress = text2;
                // Direct LAN launches should use the same local IP as the launcher.
                // Keep explicit overrides and the loopback default for other installations.
                string lanFile = Path.Combine(root, "server-ip.txt");
                if (text == "run" && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF100_AUTH_BIND"))
                    && File.Exists(lanFile) && File.ReadAllText(lanFile).Trim() == text2
                    && IPAddress.Parse(text2).GetAddressBytes() is [192,168,_,_] or [10,_,_,_] or [172,>=16 and <=31,_,_]
                    && System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Any(a => a.Address.ToString() == text2))
                {
                    Environment.SetEnvironmentVariable("DNF100_AUTH_BIND", text2);
                    fileLog.Write("config auth bind from local server-ip.txt=" + text2);
                }
				fileLog.Write("config game-ip override public=" + appConfig.PublicAddress);
			}
			switch (text)
			{
			case "check-update":
				return await ServerUpdates.Check(root, fileLog);
			case "run":
				if (await ServerUpdates.BeforeStart(root, fileLog, args) is int exitCode) return exitCode;
				fileLog.Write("DIAG blade2021 enabled=" + Blade2021.Enabled);
				return await RunAsync(root, appConfig, fileLog);
			case "start":
				return Start(root, fileLog);
			case "stop":
				return Stop(root, fileLog);
			case "status":
				return Status(root, appConfig, fileLog);
			case "preflight":
				return Preflight(root, appConfig, fileLog);
			case "initialize-db":
			{
				CharStore charStore3 = new CharStore(appConfig, fileLog, root);
				var (flag2, text4) = charStore3.InitializeDb();
				fileLog.Write("initialize-db " + (flag2 ? "PASS " : "FAIL ") + text4 + " backend=" + charStore3.Backend);
				return (!flag2) ? 1 : 0;
			}
			case "validate-db":
			{
				CharStore charStore2 = new CharStore(appConfig, fileLog, root);
				var (flag, text3) = charStore2.ValidateDb();
				fileLog.Write("validate-db " + (flag ? "PASS " : "FAIL ") + text3 + " backend=" + charStore2.Backend);
				return (!flag) ? 1 : 0;
			}
			case "create-account":
			{
				string[] array = args.Where((string a) => a != "--root" && a != root).ToArray();
				if (array.Length < 3)
				{
					Console.WriteLine("usage: create-account <account> <password> [--root <dir>]");
					return 1;
				}
				CharStore charStore = new CharStore(appConfig, fileLog, root);
				charStore.CreateAccount(array[1], array[2]);
				fileLog.Write("create-account " + array[1] + " backend=" + charStore.Backend);
				return 0;
			}
			default:
				Console.WriteLine("Commands: run | check-update | start | stop | status | preflight | initialize-db | validate-db | create-account <account> <password>");
				Console.WriteLine("Options: --root <dir>  --game-ip <ip>  (overrides config.json publicAddress for run)");
				return 1;
			}
		}
		catch (Exception value)
		{
			Console.Error.WriteLine(value);
			return 1;
		}
	}

	private static string PidPath(string root)
	{
		return Path.Combine(root, "state", "server.pid");
	}

	private static string ReadyPath(string root)
	{
		return Path.Combine(root, "state", "ready");
	}

	private static async Task<int> RunAsync(string root, AppConfig cfg, FileLog log)
	{
		Directory.CreateDirectory(Path.Combine(root, "state"));
		File.WriteAllText(PidPath(root), Environment.ProcessId.ToString());
		PvfResources.Initialize(cfg, log, root);
		CharStore charStore = new CharStore(cfg, log, root);
		// 点券是账号级的：启动时把同一账号下各角色的余额对齐成该账号最大值（幂等）。
		charStore.BackfillMythOptions();
		charStore.AlignAccountCera();
		// File mode must not retry an unavailable database for each warmup module.
		if (charStore.PostgresUp)
			PvfModuleCache.Initialize(cfg, log);
		else
			log.Write("DIAG pvf-cache database skipped backend=file-fallback");
		try
		{
			Stopwatch cacheWatch = Stopwatch.StartNew();
			string autoReport = AutogenDungeons.Warmup();
			int noDropCount = DungeonDropRules.Warmup();
			int questCount = QuestCatalog.Warmup();
			int skillCount = SkillBranches.Warmup();
			string equipReport = EquipmentCatalog.Warmup();
			int npcQuestCount = NpcQuests.Warmup();
			int pastQuestCount = PastQuests.Warmup();
			int rewardCount = QuestRewards.Warmup();
			int shopCount = NpcShopCatalog.Warmup();
			int emblemCount = EmblemCatalog.Warmup();
			int enchantCount = EnchantCatalog.Warmup();
			int giftCount = GiftCatalog.Warmup();
			if (PvfResources.CareerAvailable) GiftCatalog.WarmCareerBoxes();
			int avatarConvertCount = AvatarConversionCatalog.Warmup();
			int cargoCount = AccountCargoPolicy.Warmup();
			int growthCount = GrowthBoosterCatalog.Warmup();
			int battlePassCount = BattlePassCatalog.Warmup();
			int namedMonsterCount = NamedMonsterCatalog.Warmup();
			string talismanPoolReport = CharStore.WarmupTalismanPools();
			string runeBoxReport = RuneBoxCatalog.Warmup();
			string specialRewardReport = SpecialRewardCatalog.Warmup()+" "+SpecialRewardCatalog.BuildReport;
			string bossDropReport = BossDropCatalog.Warmup()+" "+BossDropCatalog.BuildReport;
			string assetReport = PvfAssetCache.WarmupAll();
			log.Write($"DIAG pvf-cache warmup autogen=[{autoReport}] noDrop={noDropCount} quests={questCount} skills={skillCount} equip=[{equipReport}] npcQuests={npcQuestCount} pastQuests={pastQuestCount} rewards={rewardCount} shops={shopCount} emblems={emblemCount} enchants={enchantCount} gifts={giftCount} avatarConversions={avatarConvertCount} cargoPolicy={cargoCount} growth={growthCount} battlePass={battlePassCount} namedMonsters={namedMonsterCount} talisman=[{talismanPoolReport}] runeBoxes=[{runeBoxReport}] specialRewards=[{specialRewardReport}] bossDrops=[{bossDropReport}] {assetReport} ms={cacheWatch.ElapsedMilliseconds}");
		}
		catch (Exception ex)
		{
			log.Write($"DIAG pvf-cache warmup-failed reason=\"{ex.Message}\"");
		}
		PvfResources.ReleaseArchive();
		ChannelTable channelTable = ChannelTable.Load(Path.Combine(root, cfg.ChannelScriptPath), log);
		log.Write($"freshroot starting backend={charStore.Backend} channels={channelTable.Channels.Count} endpoints={channelTable.Endpoints.Count} channelPort={cfg.ChannelPort} gamePort={cfg.GamePort} public={cfg.PublicAddress}");
		TcpListener channelListener = new TcpListener(IPAddress.Any, cfg.ChannelPort);
		channelListener.Start();
		int[] array = (from p in channelTable.Endpoints.Select((ChannelTable.ChanEndpoint e) => e.Port).Append(cfg.GamePort).Distinct()
			orderby p
			select p).ToArray();
		List<TcpListener> gameListeners = new List<TcpListener>();
		int[] array2 = array;
		foreach (int num2 in array2)
		{
			try
			{
				TcpListener tcpListener = new TcpListener(IPAddress.Any, num2);
				tcpListener.Start();
				gameListeners.Add(tcpListener);
			}
			catch (Exception ex)
			{
				log.Write($"DIAG game listener port={num2} failed: {ex.Message}");
			}
		}
		log.Write($"freshroot game listeners={gameListeners.Count} ports={string.Join(",", gameListeners.Select((TcpListener l) => ((IPEndPoint)l.LocalEndpoint).Port))}");
		channelTable.SetBoundGamePorts(gameListeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port));
		if (cfg.RelayPort == cfg.ChannelPort || array.Contains(cfg.RelayPort))
            throw new InvalidOperationException("Relay port must be separate from channel and game ports");
        TcpListener relayListener = new TcpListener(IPAddress.Any, cfg.RelayPort);
        relayListener.Start();
        log.Write($"freshroot native relay listening port={cfg.RelayPort}");
        File.WriteAllText(ReadyPath(root), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
		log.Write("DIAG town-avatar-summary=dynamic-v4 initial-room-refresh=full-scene-ready actor-name=selected-character gifts=pvf-catalog-v1");
        log.Write("freshroot ready");
		CancellationTokenSource cts = new CancellationTokenSource();
		try
		{
			Console.CancelKeyPress += (object? _, ConsoleCancelEventArgs e) =>
			{
				e.Cancel = true;
				cts.Cancel();
			};
			ChannelServer channelServer = new ChannelServer(cfg, channelTable, log, (ChanDef _) => 0u);
			AuthPending pending = AuthPending.Load(root, log);
			GameServer game = new GameServer(cfg, charStore, log, pending, channelTable, new ChannelHandoff(log));
			_ = game.MonitorDispatchAsync(cts.Token);
            game.LoadTownRobots(root);
            _ = game.RunTownRobotsAsync(cts.Token);
			_ = Task.Run(() => ServerUpdates.Monitor(root, log, cts.Token));
			game.StartAuctionBot();
			AuthHttpHost authHost = new AuthHttpHost(charStore, log, pending, game);
			Task task = authHost.RunAsync(cts.Token);
			GmApplication app = new GmApplication(charStore, game, log);
			GmPipeHost gmHost = new GmPipeHost(root, app, log);
			gmHost.Start();
			Task relayTask = game.RunRelayAsync(relayListener, cts.Token);
			Task task2 = channelServer.RunAsync(channelListener, cts.Token);
			Task[] second = gameListeners.Select((TcpListener l) => game.RunAsync(l, cts.Token)).ToArray();
			try
			{
				await Task.WhenAll(new Task[3] { task2, task, relayTask }.Concat(second));
			}
			catch (OperationCanceledException)
			{
			}
			authHost.Stop();
			await gmHost.StopAsync();
			channelListener.Stop();
            relayListener.Stop();
			foreach (TcpListener item in gameListeners)
			{
				item.Stop();
			}
			try
			{
				File.Delete(ReadyPath(root));
			}
			catch
			{
			}
			log.Write("freshroot stopped");
			return 0;
		}
		finally
		{
			if (cts != null)
			{
				cts.Cancel();
				((IDisposable)cts).Dispose();
			}
		}
	}

	private static int Start(string root, FileLog log)
	{
		string processPath = Environment.ProcessPath;
		ProcessStartInfo startInfo = new ProcessStartInfo
		{
			FileName = "setsid",
			Arguments = $"\"{processPath}\" run --root \"{root}\"",
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		try
		{
			log.Write("start spawned pid=" + (Process.Start(startInfo)?.Id.ToString() ?? "?"));
			return 0;
		}
		catch
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = processPath,
				Arguments = "run --root \"" + root + "\"",
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			});
			log.Write("start spawned (no setsid fallback)");
			return 0;
		}
	}

	private static int Stop(string root, FileLog log)
	{
		string path = PidPath(root);
		if (!File.Exists(path))
		{
			log.Write("stop: no pid file");
			return 1;
		}
		if (!int.TryParse(File.ReadAllText(path).Trim(), out var result))
		{
			log.Write("stop: bad pid file");
			return 1;
		}
		try
		{
			Process.GetProcessById(result).Kill(entireProcessTree: true);
			log.Write("stop killed pid=" + result);
		}
		catch (Exception ex)
		{
			log.Write("stop: " + ex.Message);
			return 1;
		}
		try
		{
			File.Delete(path);
		}
		catch
		{
		}
		try
		{
			File.Delete(ReadyPath(root));
		}
		catch
		{
		}
		return 0;
	}

	private static int Status(string root, AppConfig cfg, FileLog log)
	{
		string path = PidPath(root);
		bool flag = false;
		if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var result))
		{
			try
			{
				flag = !Process.GetProcessById(result).HasExited;
			}
			catch
			{
				flag = false;
			}
		}
		bool flag2 = File.Exists(ReadyPath(root));
		log.Write($"status alive={flag} ready={flag2} channelPort={cfg.ChannelPort} gamePort={cfg.GamePort} log={log.Path}");
		Console.WriteLine(JsonSerializer.Serialize(new
		{
			alive = flag,
			ready = flag2
		}));
		return (!flag) ? 1 : 0;
	}

	private static int Preflight(string root, AppConfig cfg, FileLog log)
	{
		int fails = 0;
		ChannelTable channelTable = ChannelTable.Load(Path.Combine(root, cfg.ChannelScriptPath), log);
		Check("config", ok: true, $"channel={cfg.ChannelPort} game={cfg.GamePort} public={cfg.PublicAddress}");
		Check("channel-script", channelTable.Channels.Count > 0, $"channels={channelTable.Channels.Count} endpoints={channelTable.Endpoints.Count}");
		Check("channel-port-free", PortFree(cfg.ChannelPort), "port " + cfg.ChannelPort);
		Check("game-port-free", PortFree(cfg.GamePort), "port " + cfg.GamePort);
        Check("relay-port-free", PortFree(cfg.RelayPort), "port " + cfg.RelayPort);
		CharStore charStore = new CharStore(cfg, log, root);
		Check("postgres", charStore.PostgresUp, "backend=" + charStore.Backend + (charStore.PostgresUp ? "" : " (file fallback active; initialize-db needs a real Postgres)"));
		return (fails != 0) ? 1 : 0;
		void Check(string name, bool ok, string detail)
		{
			log.Write($"preflight {name} {(ok ? "PASS" : "FAIL")} {detail}");
			if (!ok)
			{
				fails++;
			}
		}
	}

	private static bool PortFree(int port)
	{
		try
		{
			TcpListener tcpListener = new TcpListener(IPAddress.Any, port);
			tcpListener.Start();
			tcpListener.Stop();
			return true;
		}
		catch
		{
			return false;
		}
	}
}
