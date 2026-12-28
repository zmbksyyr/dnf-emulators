package main

import (
	"dfolan/internal/game/wire"
	"dfolan/internal/servermod"
	"encoding/hex"
)

// dispatchAction distinguishes checking the next handler, reading the next
// frame, and closing the connection. It preserves the original loop control.
type dispatchAction uint8

const (
	dispatchNext dispatchAction = iota
	dispatchHandled
	dispatchClose
)

type clientRequest struct {
	frame     wire.Frame
	plaintext []byte
	verified  bool
	err       error
}
type clientDispatchStage func(*gameConnection, *clientRequest) dispatchAction

// Order is part of the routing contract; the type gate stays between the lists.
var beforeClientTypeDispatch = [...]clientDispatchStage{
	// >>> [115US-MOD:ispins] ispins流程
	// dispatchLoginIdentity 必须首位：CMD1 的每连接账号绑定要先于一切账号相关
	// 处理（login_identity.go）。它只观察 plaintext、永远 dispatchNext。
	(*gameConnection).dispatchLoginIdentity,
	// <<< [115US-MOD:ispins]
	// dispatchIspins 必须首位（next79）：伊斯族 CMD2043/2045/2046 与末世录
	// 共用信封、按内容号分流，终局剧情 191 也须先于通用 191 处理器。
	(*gameConnection).dispatchIspins,
	// Current content102/103 requests must precede legacy captured Cloister
	// routing and the generic Apocalypse family.
	(*gameConnection).dispatchNativeLegion,
	// dispatchVenus 紧随其后：维纳斯待机区 CMD12/13 与家族拦截（内容 106）
	// 必须先于 dispatchLegion，防止落进末世录处理器。
	(*gameConnection).dispatchVenus,
	// dispatchBakal 再其后：巴卡尔频道（type 82）的 raid 信封（656/2089/
	// 2069-2074/2261/1134）必须先于 dispatchLegion 与通用副本处理器。
	(*gameConnection).dispatchBakal,
	// dispatchRaidEntrance 紧随巴卡尔：雾神(93)/纳波尔(98/107)/雾岚(111)/
	// 狄瑞吉(120/112) 这些 PVF 已绑定入口的团本频道共用通用 raid 信封
	// （650/656/657/658/661/1353/2089/2121）；巴卡尔 82 由上一站全权接管，
	// 本站对 82 直接放行。见 raid_entrance_flow.go。
	(*gameConnection).dispatchRaidEntrance,
	// dispatchForest 再随后：苏醒之森（Type 96）待机区 CMD12/13，同理由
	// （各内容自带的队伍类型字节互不相认）。
	(*gameConnection).dispatchForest,
	// dispatchEvildom 再随后：次元回廊（Type 50）待机区 CMD12/13 与开战
	// CMD2043（内容 0x0d）。该内容的队伍类型字节是 0x0d，同样互不相认；
	// 而且 legion.Requests 不含 CMD12，不在这里接管就会被通用队伍链丢掉。
	(*gameConnection).dispatchEvildom,
	// >>> [115US-MOD:town-party] 城镇组队/机器人
	// dispatchPlayerContext 必须在 dispatchTownRobotParty 之前：统一处理
	// CMD10 action 15（REQUEST_PEER / 点击玩家弹出菜单），真人玩家和城镇机器
	// 人两种目标都在这里完成。dispatchTownRobotParty / dispatchRealParty 只处理
	// action 0/CMD13/14/2116，从不接手 action 15。
	(*gameConnection).dispatchPlayerContext,
	// dispatchTownRobotInspect：城镇机器人的「查看详细信息」处理
	// CMD 8 mode 3 + 机器人目标；真人目标 return dispatchNext，交给
	// dispatchOtherUserInfo 继续处理。reply 用 NOTI 2 (mode-3 other view)。
	(*gameConnection).dispatchTownRobotInspect,
	// dispatchOtherUserInfo：真人玩家的「查看详细信息」统一入口。
	// 同时处理 CMD 8 mode 3 真人目标和 CMD 116 (OTHER_USER_INFO)。
	// reply 用 NOTI 501 (GIVE_USER_INFO)。
	(*gameConnection).dispatchOtherUserInfo,
	// dispatchTownRobotParty：机器人 CMD10 邀请/CMD13/14/2116 的第一站；
	// 真人邀请在这里查无机器人目标时落给下一站。
	(*gameConnection).dispatchTownRobotParty,
	// dispatchRealParty 紧随其后：真人城内组队（CMD10 邀请真人、CMD13 离队、
	// CMD14 踢人、CMD2116 连接检查）与 CMD2 SET_UDP_IP_PORT 上报捕获。
	// 见 town_party.go。
	(*gameConnection).dispatchRealParty,
	// <<< [115US-MOD:town-party]
	(*gameConnection).dispatchSpecialContent,
	(*gameConnection).dispatchCashshopAndBoxes,
	(*gameConnection).dispatchStoryAndAdvancement,
	(*gameConnection).dispatchSpecialEquipment,
	(*gameConnection).dispatchLegion,
	(*gameConnection).dispatchAccountVault,
	(*gameConnection).dispatchEquipmentSkillsAndMoves,
}

var commandDispatch = [...]clientDispatchStage{
	(*gameConnection).dispatchAccountQueries,
	(*gameConnection).dispatchUnifiedOptions,
	(*gameConnection).dispatchSessionTransitions,
	(*gameConnection).dispatchCharacterSkills,
	(*gameConnection).dispatchCosmeticsAndGold,
	(*gameConnection).dispatchEnhancementAndConsumables,
	(*gameConnection).dispatchEquipmentTransactions,
	(*gameConnection).dispatchCharacterNotice,
	// dispatchPvp 排在 dispatchDungeon 之前：决斗场频道的 cmd 50-59 与副本内命令
	// 共用同一套 cmd 表，但频道类型互斥（只有 type 13 才进这里），先判频道更清晰。
	(*gameConnection).dispatchPvp,
	(*gameConnection).dispatchDungeon,
	(*gameConnection).dispatchWorldAndQuests,
	(*gameConnection).dispatchCharacterEntry,
	(*gameConnection).dispatchRoster,
	(*gameConnection).dispatchAttendance,
	(*gameConnection).dispatchWeekly,
	(*gameConnection).dispatchAnytime,
	// dispatchAttendanceClaim 排在 dispatchBoostEvent 之前：两者都处理 CMD680，
	// 签到那一站只在载荷里的活动号 == 331 时接管，其余原样放行（见 attendance_claim.go）。
	(*gameConnection).dispatchAttendanceClaim,
	// dispatchHoneyTimeClaim 紧挨着签到那一站：同样是 CMD680 的分流，
	// 只在活动号 == 313 时接管（见 honey_time_claim.go）。
	(*gameConnection).dispatchHoneyTimeClaim,
	// dispatchAradPass 再挨一站：CMD680/681 上活动号 == 516/10005 的是战令
	// （阿拉德通行证）的领奖/查询（见 aradpass_flow.go）。
	(*gameConnection).dispatchAradPass,
	// dispatchSimResearchAction 处理活动 685 的三条动作命令（2412/2413/2414 = 生产/组装/分解）。
	(*gameConnection).dispatchSimResearchAction,
	(*gameConnection).dispatchBoostEvent,
	// dispatchAvatarCloset 处理衣柜（寄存衣柜）的 cmd1102/1103。
	(*gameConnection).dispatchAvatarCloset,
	// >>> [115US-MOD:guild] 公会创建
	// dispatchGuild 只接管 CMD156 名称查重并回通用 ACK；公会其他指令继续
	// 原样落给后面的站点与取证日志。见 guild_flow.go。
	(*gameConnection).dispatchGuild,
	// <<< [115US-MOD:guild]
	(*gameConnection).dispatchFixtureResponse,
}

func (client *gameConnection) dispatch(requestData *clientRequest) dispatchAction {
	// server 层 mod 的 protocol.request 接入点：内置分发之前的唯一咽喉。
	// 这里拿到的是**已解密、已判校验和**的报文（client_connection.go 的读循环负责），
	// 所以钩子看到的内容与内置 handler 看到的完全一致。
	// 没有登记任何钩子时零开销跳过（HasRequestHooks 不加锁之外不做任何分配）。
	if servermod.HasRequestHooks() {
		handled := servermod.ObserveRequest(
			client.peer,
			requestData.frame.Type,
			requestData.frame.ID,
			requestData.frame.Raw,
			requestData.plaintext,
			requestData.verified,
			func(kind byte, id uint16, payload []byte) error {
				return client.output.send(kind, id, payload)
			})
		if handled {
			// 钩子整条接手：内置分发表不再看它（应答由 mod 自己经 Reply 发出）。
			return dispatchHandled
		}
	}
	for _, handler := range beforeClientTypeDispatch {
		if result := handler(client, requestData); result != dispatchNext {
			return result
		}
	}
	if result := client.dispatchClientType(requestData); result != dispatchNext {
		return result
	}
	for _, handler := range commandDispatch {
		if result := handler(client, requestData); result != dispatchNext {
			return result
		}
	}
	// Fixture responses intentionally return dispatchNext after sending.
	// Record only requests that neither a live handler nor a fixture answered.
	if _, answered := client.responses[requestData.frame.ID]; !answered {
		client.logUnhandledRaidRequest(requestData)
	}
	return dispatchNext
}

func (client *gameConnection) dispatchClientType(requestData *clientRequest) dispatchAction {
	if requestData.frame.Type != 1 {
		client.event(map[string]any{"kind": "unsupported_client_type", "type": requestData.frame.Type})
		return dispatchHandled
	}

	return dispatchNext
}

func (client *gameConnection) dispatchFixtureResponse(requestData *clientRequest) dispatchAction {
	if response, ok := client.responses[requestData.frame.ID]; ok {
		if requestData.frame.ID == 1 && client.channelNotice != nil {
			response, requestData.err = channelLoginResponse(client.keys, response, client.channelNotice[12])
			if requestData.err != nil {
				client.event(map[string]any{"kind": "channel_login_error", "error": requestData.err.Error()})
				return dispatchClose
			}
		}
		if requestData.frame.ID == 1 && client.moonConfig != nil && client.channel == client.moonConfig.Channel {
			var e error
			response, e = moonLoginResponse(response, client.keys)
			if e != nil {
				client.event(map[string]any{"kind": "moon_login_error", "error": e.Error()})
				return dispatchClose
			}
		}
		if requestData.frame.ID == 1 && client.socialProfiles {
			var e error
			response, e = socialLoginResponse(client.keys, response)
			if e != nil {
				client.event(map[string]any{"kind": "social_login_error", "error": e.Error()})
				return dispatchClose
			}
		}
		if err := client.output.writeRaw(response); err != nil {
			client.event(map[string]any{"kind": "write_error", "error": err.Error()})
			return dispatchClose
		}
		client.event(map[string]any{"kind": "server_response", "peer": client.peer, "id": requestData.frame.ID, "hex": hex.EncodeToString(response)})
		if requestData.frame.ID == 1 {
			client.bootstrapped = true
			// 固定 CMD1 登录模板不经过 NOTI1 的服务器时钟初始化。
			// 145257F70 是已注册的 CMD1960 原生同步入口；1459A2D70
			// 按 opcode 直接分发，无请求等待态依赖。必须在角色/UI包前
			// 建立时钟，不能等冒险团日期判断已访问空指针后再补发。
			if requestData.err = client.sendServerTime("登录初始化"); requestData.err != nil {
				return dispatchClose
			}
			if requestData.err = client.sendRankingUserKey(); requestData.err != nil {
				client.event(map[string]any{"kind": "ranking_identity_error", "error": requestData.err.Error()})
				return dispatchClose
			}
			if client.channelNotice != nil {
				if requestData.err = client.output.send(0, 2435, client.channelNotice); requestData.err != nil {
					return dispatchClose
				}
				client.event(map[string]any{"kind": "channel_identity_sent", "server": client.channelCfg.ServerID, "channel": client.channel})
			}
		}
	}

	return dispatchNext
}
