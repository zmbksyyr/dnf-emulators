// wireprobe is a protocol experiment gateway. It binds the game port on the
// host named by -game-listen, which accepts a wildcard (0.0.0.0:PORT) so
// clients on other machines can reach it, and publishes the dialable address
// through the channel directory via -advertise-host.
package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/channelrefresh"
	"dfolan/internal/localgm"
	"dfolan/internal/modpolicy"
	"dfolan/internal/ranking"
	"dfolan/internal/servermod"
	"dfolan/internal/social"
	"dfolan/internal/wiretext"
	"dfolan/mods"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"os"
	"path/filepath"
	"runtime/debug"
	"strconv"
	"strings"
	"sync"
	"time"
)

func main() {
	// Bound Go-managed memory during cold PVF preparation and later gameplay.
	// This default is local to the gateway; an explicit operator limit wins.
	if os.Getenv("GOMEMLIMIT") == "" {
		debug.SetMemoryLimit(2 << 30)
	}
	if _, err := ispinsWeeklyLimited(); err != nil {
		log.Fatal(err)
	}
	// >>> [115US-MOD:ispins] ispins流程
	// 5051 活动管理选项卡的持久化配置：在任何配置解析之前注入进程环境，
	// 让 loadConfig 的既有优先级链自然读到（显式环境仍优先，见 activity_settings.go）。
	if applied, err := applyActivitySettings(); err != nil {
		log.Printf("WARNING: %v（忽略该文件，按默认/环境继续启动）", err)
	} else if applied > 0 {
		log.Printf("activity settings: %s 注入 %d 个活动参数", activitySettingsPath, applied)
	}
	// <<< [115US-MOD:ispins]
	startup, configErr := loadConfig(os.Args[1:], os.Getenv, os.Stderr)
	if configErr != nil {
		if errors.Is(configErr, flag.ErrHelp) {
			return
		}
		// The private FlagSet already prints usage for malformed CLI input.
		os.Exit(2)
	}
	closeLog, err := configureRuntimeLog(startup.Output)
	if err != nil {
		log.Fatal(err)
	}
	defer closeLog()
	if err := runGateway(startup); err != nil {
		log.Fatal(err)
	}
}

// runGateway owns listening sockets and runtime resources until serving stops.
func runGateway(startup Config) error {
	// 模式策略（internal/modpolicy）是**进程级**状态，而网关可以在同一进程里被反复起停
	// ——测试 TestRunGatewayReleasesListenerOnStartupError 就会真起一次网关。
	// 所以策略的生命周期必须跟着**这一次服务端实例**：进来先清空（不继承上一次的规则），
	// 退出再清空（不给下一次/下一个用例留残留）。少任何一半，都会让「上一台服务端的规则」
	// 影响本进程里的其它测试：实测 2026-10-06 装上带 server.boot 钩子的 mod 后，
	// 上游的复活用例与默认放行用例都因此失败。
	modpolicy.Reset()
	defer modpolicy.Reset()
	// servermod 的注册表（钩子 / mod 清单 / 奖励规则脚本）与 modpolicy 同理，跟着这一次实例走。
	// 实测：本机装了带规则脚本的 mod 后，跑过网关的测试进程里，之后构造的奖励管线仍会看到
	// 那份脚本，"磁盘同名脚本盖住内置"的门禁断言因此多出的一笔金币而失败。
	servermod.Reset()
	defer servermod.Reset()
	// —— 服务端层 mod：注册阶段（必须在 prepareRuntime **之前**）——
	//
	// 为什么这么早：奖励管线是在 prepareRuntime 内部构造的
	// （bootstrap.go 的 buildRewardService），它会读一遍 mod 提供的规则脚本。
	// 若把注册放在 prepareRuntime 之后，规则脚本就赶不上那次构造 ——
	// 表现是 mod 的规则**静默不生效**，而日志仍显示"已装载/已登记"。
	// 这正是 2026-10-06 02:22 现场：新角色创建后没收到 mod 的邮件。
	//
	// 顺序（三者不能颠倒）：
	//  1. LoadEnabledList —— 先读"哪些 mod 被勾选"。mod 的 Register() 会问
	//     servermod.Enabled()，所以清单必须在注册之前就位；
	//  2. RegisterMods() —— 由 modkit 生成的 mods/zz_mods_gen.go，
	//     import 每个已装 mod 并按稳定顺序调用它们的 Register()。
	//     此阶段 mod 只应**登记钩子/规则**，不要读配置或访问存储（都还没就绪）；
	//  3. prepareRuntime —— 配置与存储初始化，并构造奖励管线（此时能看到规则）；
	//  4. Boot() —— 跑各 mod 的自检，此时配置与存储已就绪（失败即拒绝启动）。
	servermod.LoadEnabledList(serverModsDir())
	mods.RegisterMods()

	prepared, cleanup, err := prepareRuntime(startup)
	if err != nil {
		return err
	}
	// PVF check mode completed without starting the runtime.
	if prepared == nil {
		return nil
	}
	defer cleanup()
	// mod 收尾排在存储关闭**之前**（defer 是后进先出）：boot 钩子改过的进程级状态
	// 由 mod 自己经 server.shutdown 撤销，而撤销时它可能还要读配置/写日志。
	defer shutdownMods()
	startup = prepared.config
	// >>> [115US-MOD:login-ticket] 登录票据绑定
	// 票据强校验模式必须进启动日志：外网安全依赖它，排障"玩家被踢下线"时
	// 第一眼要确认它没被 DFO_LOGIN_TICKET_CHECK=0 意外关闭（login_identity.go）。
	if loginTicketCheckEnabled() {
		log.Print("login ticket check: enforced (DFO_LOGIN_TICKET_CHECK=0 disables)")
	} else {
		log.Print("login ticket check: DISABLED by environment — 仅限单机/探测排障，外网部署必须移除")
	}
	// <<< [115US-MOD:login-ticket]

	// —— 服务端层 mod：自检阶段（配置与存储已就绪，还没开始监听）——
	//
	// mod 的自检失败必须让服务端"起不来"，而不是起一个半残的服务端让玩家撞上。
	servermod.SetEnvSnapshot(os.Environ())
	if err := servermod.Boot(&servermod.BootContext{
		Version:      versionString(),
		ChannelCount: 0,
	}); err != nil {
		return err
	}
	log.Print(servermod.Description())
	// —— 声明与注册的一致性核对 ——
	//
	// mod.json 里声明了钩子、Go 里却忘了注册 → "装成功、编成功、什么也没发生"，
	// 这是最难查的一类失败（只有读 mod 源码才看得出来）。所以在开始监听之前
	// 就把它变成**启动失败**，口径与 Boot 的 fail-closed 一致。
	// 唯一出路是把该 mod 写进 mods/enabled.json（启动器「MOD 工具」页可做，
	// 不需要服务端起得来）。
	if problems, declErr := servermod.CheckDeclarations(serverModsDir()); declErr != nil {
		return fmt.Errorf("核对 mod 声明失败：%w", declErr)
	} else if len(problems) > 0 {
		lines := make([]string, 0, len(problems))
		for _, p := range problems {
			log.Printf("servermod: %s", p)
			lines = append(lines, p.String())
		}
		return fmt.Errorf("mod 声明与注册不一致（%d 个）：%s", len(problems), strings.Join(lines, "；"))
	}
	if _, disabled, note := servermod.EnabledInfo(); true {
		if note != "" {
			log.Printf("servermod: 启用清单：%s", note)
		}
		if len(disabled) > 0 {
			log.Printf("servermod: 已禁用 %d 个 mod（%s）", len(disabled), strings.Join(disabled, ", "))
		}
	}
	if names := servermod.RewardScriptNames(); len(names) > 0 {
		log.Printf("servermod: mod 提供的奖励规则脚本 %d 份：%s", len(names), strings.Join(names, ", "))
	}
	if claims := servermod.ContentClaims(); len(claims) > 0 {
		for _, c := range claims {
			log.Printf("servermod: mod 声明的内容扩展意图 → %s", c)
		}
	}
	// 模式规则（由 mod 通过 internal/modpolicy 设置）：开没开、谁开的都要在日志里。
	// server/AGENTS §6 的教训是"默认路径悄悄坏掉最难查"，所以这里留一行可核对的证据。
	logModPolicy()
	// 启动期一次性 mod 命令（可选）：DFO_SERVERMOD_CONSOLE="<mod-id> <name> [args]"
	// 服务端没有可交互控制台（启动器以隐藏窗口拉起），所以命令是一次性的、结果进日志。
	if spec := os.Getenv("DFO_SERVERMOD_CONSOLE"); spec != "" {
		if err := servermod.RunConsoleOnce(spec); err != nil {
			return fmt.Errorf("启动期 mod 命令失败：%w", err)
		}
	}
	// —— mod 热开关与运行时实况 ——
	//
	// 钩子登记表此刻已经完整（RegisterMods + Boot + 声明核对都过了），所以现在是
	// 写第一份实况文件的唯一正确时机：它等于"这个进程真实装载了什么"。
	// 之后由它轮询 mods/enabled.json，把管理器勾选的结果搬进活进程。
	stopModLive := startModLive()
	defer stopModLive()

	// >>> [115US-MOD:drop-rate] 掉宝倍率
	// 5051 爆率控制：热加载 configs/drop-rates.json（每 2 秒检查修改时间）。
	// 与 startModLive 同口径：goroutine 跟着这次网关实例走，退出即停。
	stopDropRates := make(chan struct{})
	defer close(stopDropRates)
	go watchDropRates(stopDropRates)

	// <<< [115US-MOD:drop-rate]
	gameHost := prepared.gameHost
	moonConfig := prepared.moonConfig
	raw := prepared.raw

	// One game port per channel. The client dials the port listed for the channel
	// it picked, and the game connection itself never carries a channel number,
	// so the port a client arrives on is the only way to tell channels apart.
	type channelListener struct {
		channel uint32
		ln      net.Listener
	}
	var listeners []channelListener
	var channelCfg channelrefresh.Config
	var endpoints map[uint32]channelrefresh.ChannelEndpoint
	// channelTypes maps a channel id to the Type of its directory row. The game
	// connection carries no channel number, so the port a client dialled is the
	// only channel identity a session has (see the listeners below); this map
	// turns that identity back into the script value handlers report.
	channelTypes := map[uint32]uint32{}
	if startup.ChannelRefreshConfig != "" {
		channelCfg, err = channelrefresh.Load(startup.ChannelRefreshConfig)
		if err != nil {
			return err
		}
		// 规则层直读：频道属性来自 etc/clientchannelinfo.etc，普通频道的 ID/Area/SourceValues
		// 与 [dungeon] 区域表来自 etc/channel_info.etc。configs 只声明 {ID, Name}
		// （外加必要的本地 Type 覆盖，见 channelrefresh.Config.Resolve）。
		if prepared.channelDirectory == nil || prepared.channelInfo == nil {
			return errors.New("频道目录需要 PVF 直读投影（preparePVFChannels 未装载）")
		}
		ordinary := map[uint32]catalog.ChannelInfoRow{}
		if rows, ok := prepared.channelInfo.Rows(channelCfg.ServerID); ok {
			for _, row := range rows {
				ordinary[row.ID] = row
			}
		}
		if err = channelCfg.Resolve(func(id uint32) (channelrefresh.ChannelAttributes, bool) {
			// 普通频道优先：channel_info.etc 带 Area 与 11 个 SourceValues。
			if row, ok := ordinary[id]; ok {
				values := make([]int32, 0, len(row.SourceValues))
				for _, s := range row.SourceValues {
					v, convErr := strconv.ParseInt(s, 10, 32)
					if convErr != nil {
						log.Fatalf("频道 %d 的 SourceValue %q 不是整数", id, s)
					}
					values = append(values, int32(v))
				}
				return channelrefresh.ChannelAttributes{Type: row.Type, Area: row.Area, SourceValues: values}, true
			}
			// 特殊频道：clientchannelinfo.etc 给属性，源里没有区域与 SourceValues（用 [none] 与 0）。
			if a, ok := prepared.channelDirectory.Attributes(id); ok {
				return channelrefresh.ChannelAttributes{Type: a.Type, Area: "[none]", SourceValues: make([]int32, 11)}, true
			}
			return channelrefresh.ChannelAttributes{}, false
		}); err != nil {
			return err
		}
		channelCfg.Dungeons = prepared.channelInfo.AreaDungeons
		for _, ch := range channelCfg.Channels {
			channelTypes[ch.ID] = ch.Type
		}
		if moonConfig != nil {
			found := false
			for _, ch := range channelCfg.Channels {
				if ch.ID == moonConfig.Channel {
					found = ch.Type == 101
				}
			}
			if !found {
				return errors.New("Moon channel must exist with source online type 101")
			}
		}
	}

	// 主监听与频道端口是**一组**：任一端口抽到 Windows 保留段（WinNAT/Hyper-V 动态保留）就整组重抽
	// —— 见 listen.go。频道端口是主监听基准端口之后的连续端口（base+1 … base+N），所以必须在打开
	// 监听之前就知道要几个频道。
	extraPorts := 0
	if len(channelCfg.Channels) > 1 {
		extraPorts = len(channelCfg.Channels) - 1
	}
	block, err := openGameListeners(startup.GameListen, extraPorts)
	if err != nil {
		return err
	}
	defer closeGameListeners(block)
	l := block[0]
	advertised, err := advertisedGameAddress(startup.AdvertiseHost, gameHost, l.Addr())
	if err != nil {
		return err
	}
	if startup.ChannelRefreshConfig != "" {
		_, portText, _ := net.SplitHostPort(l.Addr().String())
		basePort, convErr := strconv.Atoi(portText)
		if convErr != nil {
			return convErr
		}
		advHost, _, _ := net.SplitHostPort(advertised)
		endpoints = map[uint32]channelrefresh.ChannelEndpoint{}
		for i, ch := range channelCfg.Channels {
			ln := block[i]
			listeners = append(listeners, channelListener{channel: ch.ID, ln: ln})
			endpoints[ch.ID] = channelrefresh.ChannelEndpoint{ID: ch.ID, Host: advHost, Port: uint16(basePort + i)}
		}
	} else {
		listeners = append(listeners, channelListener{channel: 0, ln: l})
	}
	// >>> [115US-MOD:gateway-core] 网关核心
	// 真人组队 UDP 公告地址：与频道目录同源（-advertise-host 解析值），避免
	// NAT 云服用 TCP LocalAddr 把内网地址公告给外网队员。解析不出 IPv4 时
	// 留零值，组队路径回退旧的 LocalAddr 行为（单机/回环不受影响）。
	if advHost, _, splitErr := net.SplitHostPort(advertised); splitErr == nil {
		if v := net.ParseIP(advHost).To4(); v != nil {
			copy(prepared.advertiseGameIP[:], v)
		}
	}
	// <<< [115US-MOD:gateway-core]
	ready, _ := json.Marshal(map[string]any{"address": l.Addr().String(), "advertise": advertised, "pid": os.Getpid(), "fixture_bytes": len(raw), "channels": len(listeners)})
	f, err := openEventLog(filepath.Join(startup.Output, "events.jsonl"))
	if err != nil {
		return err
	}
	defer f.Close()
	var mu sync.Mutex
	event := func(v map[string]any) {
		mu.Lock()
		defer mu.Unlock()
		v["time"] = time.Now().UTC().Format(time.RFC3339Nano)
		if err := json.NewEncoder(f).Encode(v); err != nil {
			log.Print(err)
		}
	}
	if prepared.rankingRules != nil {
		rankingServer, rankingListener, e := prepared.rankingRules.Serve(ranking.LocalAddress, event)
		if e != nil {
			return fmt.Errorf("ranking HTTP: %w", e)
		}
		defer rankingServer.Close()
		event(map[string]any{"kind": "ranking_http_ready", "address": rankingListener.Addr().String(), "source_paths": len(prepared.rankingRules.Paths), "score_writer": "unavailable"})
	}
	if prepared.socialProfiles {
		communityServer, e := social.Serve(prepared.gameStore.SocialCharacterInfo, event)
		if e != nil {
			return fmt.Errorf("social HTTP: %w", e)
		}
		defer communityServer.Close()
		event(map[string]any{"kind": "social_http_ready", "address": social.LocalAddress})
	}
	if endpoints != nil {
		cl, e := channelrefresh.Serve(channelCfg, endpoints, event)
		if e != nil {
			return e
		}
		defer cl.Close()
		event(map[string]any{"kind": "channel_refresh_ready", "address": cl.Addr().String(), "channels": len(endpoints)})
	}
	if err = os.WriteFile(filepath.Join(startup.Output, "ready.json"), ready, 0600); err != nil {
		return err
	}
	fmt.Println(string(ready))

	if os.Getenv("DFO_LOCAL_GM") == "1" && prepared.gameStore != nil {
		db, e := prepared.gameStore.DatabaseName(context.Background())
		if e != nil {
			return e
		}
		// >>> [115US-MOD:fatigue] 疲劳度
		prepared.onlineGM = &onlineGMRegistry{database: db, fatigue: prepared.fatigueService}
		// <<< [115US-MOD:fatigue]
		closeGM, e := localgm.Serve(db, prepared.onlineGM.execute)
		if e != nil {
			return fmt.Errorf("local GM: %w", e)
		}
		defer closeGM()
	}
	gateway := &gameGateway{runtime: prepared, channels: channelCfg, channelTypes: channelTypes, event: event}
	for _, set := range listeners {
		go func(set channelListener) {
			for {
				c, err := set.ln.Accept()
				if err != nil {
					log.Print(err)
					return
				}
				go gateway.handleClient(c, set.channel)
			}
		}(set)
	}
	// >>> [115US-MOD:login-ticket] 登录票据绑定
	// 完成提示必须放在所有监听器进入 accept 之后、进程阻塞之前：控制台最后一行
	// 就是「已启动完成」，运维不必再去日志里翻找（2026-10-21 用户要求）。
	log.Print("--------------------------------------------------")
	log.Printf("监听地址: %s", l.Addr())
	log.Printf("对外公告: %s", advertised)
	log.Printf("频道数量: %d", len(listeners))
	if loginTicketCheckEnabled() {
		log.Print("票据校验: 已强制")
	} else {
		log.Print("票据校验: 已关闭（DFO_LOGIN_TICKET_CHECK=0）")
	}
	// 线路文本编码启动必打印：B-1 的开关是进程级环境变量，日志里看不到对应行就是
	// 变量没进网关进程（与红门探针同一口径）。
	if wiretext.UTF8() {
		log.Print("线路文本: UTF-8（DFO_WIRE_TEXT_UTF8=1）— 必须与客户端 wire_codepage=65001 同批启用")
	} else {
		log.Print("线路文本: GBK（现网口径；中文角色名需 DFO_WIRE_TEXT_UTF8=1）")
	}
	log.Print("✅ 已启动完成，等待玩家连接...")
	// <<< [115US-MOD:login-ticket]
	select {}
}
