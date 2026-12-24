// [115US-NEW:login-ticket] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"crypto/subtle"
	"encoding/binary"
	"log"
	"os"
	"time"
)

// CMD1 登录请求体（C2S）解析：每连接账号绑定的数据入口。
//
// 布局来自参考实现（多账号 DFO 服务端的 DecodeLoginTicket，与
// 《DFO-115US-抓包协议完全解析》附录 A 的 LOGIN 明文互证）：
//
//	u32 账号名长度（LE） + 账号名 + u32 票据长度（LE，正常 0x20） + 票据字节 + 尾部
//
// DFO.exe 命令行 payload 的第 4 段（账号名）与第 5 段（32 位票据）会被客户端
// 原样放进这个包发给网关；单机版网关从不解析它（会话身份用 -account 启动参数
// UPSERT 一个全网共享的 development account），联机多账号时这里就是每连接
// 身份的来源。
//
// 解析失败一律返回 ok=false，调用方保持启动账号的旧语义——探测/单机/机器人
// 模式完全不受影响（§0.8：结构改动不许改变既有入口行为）。
func parseLoginIdentity(plaintext []byte) (account, ticket string, ok bool) {
	// 最短 8 字节：4 名长 + 名字 + 4 票长。名字按 launcher 注册规则是 3-20 位，
	// 这里放宽到 1-64 做防御（异常大 = 布局不符，宁可放弃绑定也不误绑）。
	if len(plaintext) < 8 {
		return "", "", false
	}
	nameLen := binary.LittleEndian.Uint32(plaintext[0:4])
	if nameLen == 0 || nameLen > 64 || int(4+nameLen+4) > len(plaintext) {
		return "", "", false
	}
	account = string(plaintext[4 : 4+nameLen])
	if account == "" {
		return "", "", false
	}
	ticketLen := binary.LittleEndian.Uint32(plaintext[4+nameLen : 8+nameLen])
	if ticketLen == 0 || ticketLen > 64 || int(8+nameLen)+int(ticketLen) > len(plaintext) {
		// 名字有效但票据段异常：账号照样绑定（第一版不做票据强校验），
		// 票据留空供日志/后续强校验使用。
		return account, "", true
	}
	return account, string(plaintext[8+nameLen : 8+nameLen+ticketLen]), true
}

// loginTicketCheckEnabled 报告票据强校验是否开启。默认开启：玩家登录器全量自研
// （clientlogin 永远携带 gmtool 签发的票据），外网部署没有第三方客户端兼容包袱。
// 单机/探测排障时可设 DFO_LOGIN_TICKET_CHECK=0 显式关闭，启动日志会打印当前模式。
func loginTicketCheckEnabled() bool {
	return os.Getenv("DFO_LOGIN_TICKET_CHECK") != "0"
}

// bindLoginIdentity 把 CMD1 请求里的账号名绑定到**这个连接**：
//
//   - gameConnection 有自己的 developmentAccount 字段（遮蔽嵌入 runtime 的共享值），
//     绑定后本连接全部 client.developmentAccount 引用（角色列表/建角/存档/仓库…）
//     自动按该账号走，无需逐站改动；
//   - worldState.account 是 handleClient 构造时的快照（启动账号），必须在这里回填；
//   - gameStore 缺失（无持久化的探测模式）或解析失败时静默保持旧语义。
//
// 票据强校验（2026-10-21 起）：账号名与票据必须和 gmtool 登录时签发落库的
// accounts.login_ticket 完全一致，否则拒绝绑定并断开连接——此前只认账号名，
// 任何人构造 payload 即可登录他人账号（外网裸奔）。校验不可用的降级场景：
// login_ticket 列缺失/查询失败（纯 wireprobe 部署、gmtool 从未跑迁移）→ 记事件
// 并放行旧语义，避免锁死无 gmtool 的单机环境。
func (client *gameConnection) bindLoginIdentity(plaintext []byte) {
	if client.gameStore == nil {
		return
	}
	account, ticket, ok := parseLoginIdentity(plaintext)
	if !ok || account == "" {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if loginTicketCheckEnabled() {
		expected, ticketErr := client.gameStore.AccountLoginTicket(ctx, account)
		switch {
		case ticketErr != nil:
			// 校验不可用（列缺失/引擎故障）：降级放行，事件里留证据。
			client.event(map[string]any{"kind": "login_ticket_check_unavailable", "account": account, "error": ticketErr.Error()})
			log.Printf("login ticket check unavailable for %s: %v (fallback to legacy bind)", account, ticketErr)
		case expected == "" || ticket == "" || subtle.ConstantTimeCompare([]byte(expected), []byte(ticket)) != 1:
			client.event(map[string]any{"kind": "login_ticket_rejected", "account": account, "peer": client.peer})
			log.Printf("login ticket rejected: account=%s peer=%s", account, client.peer)
			// 让拒绝事件先落盘再断开；不绑定任何账号，伪装者拿不到会话。
			if client.output != nil && client.output.conn != nil {
				go func() {
					time.Sleep(100 * time.Millisecond)
					_ = client.output.conn.Close()
				}()
			}
			return
		}
	}
	id, err := client.gameStore.DevelopmentAccount(ctx, account)
	if err != nil {
		client.event(map[string]any{"kind": "login_bind_error", "account": account, "error": err.Error()})
		return
	}
	if id == 0 {
		return
	}
	client.developmentAccount = id
	client.loginAccount = account
	if client.worldState != nil {
		client.worldState.account = id
	}
	log.Printf("login account: %s (id=%d) peer=%s", account, id, client.peer)
	client.event(map[string]any{"kind": "login_account_bound", "account": account, "account_id": id, "peer": client.peer})
	// 同账号顶号：踢掉目录里该账号的其他在线连接，保证任意时刻同账号最多
	// 一条连接在世界里——双开两个 worldSession 各读各写会互踩存档（后写覆盖
	// 先写）。被踢方走正常断线路径（departArea 写回存档），数据无损。
	client.kickSameAccountPeers(account, nil)
}

// kickSameAccountPeers 踢掉在线目录里账号名为 account 的全部连接（exclude 除外）。
// 两处调用：CMD1 绑定后（旧连接在世界里被顶号）与进世界登记前（旧连接停在角色
// 列表、新连接已在世界时，后进世界的一方把对方顶掉）。两种方向都收敛到同一语义：
// 任意时刻同账号最多一条连接占用世界。
func (client *gameConnection) kickSameAccountPeers(account string, exclude *lanPeer) {
	if account == "" {
		return
	}
	for _, e := range onlinePeers.lookupByAccountName(account, exclude) {
		if e.peer == nil || e.peer.kick == nil {
			continue
		}
		client.event(map[string]any{"kind": "login_account_kick", "account": account, "kicked_actor": e.actor, "kicked_channel": e.channel})
		log.Printf("login account kick: account=%s actor=%d channel=%d (superseded)", account, e.actor, e.channel)
		e.peer.kick()
	}
}

// dispatchLoginIdentity 是 dispatch 链首站：收到 CMD1 请求立刻绑定连接身份。
// 只观察、永远 dispatchNext —— 登录应答仍走原有路径（fixture 模板/频道改写），
// 绑定与应答机制完全解耦（部署里 responses 是否配置都不影响绑定）。
func (client *gameConnection) dispatchLoginIdentity(requestData *clientRequest) dispatchAction {
	if requestData.frame.Type != 1 || requestData.frame.ID != 1 {
		return dispatchNext
	}
	client.bindLoginIdentity(requestData.plaintext)
	return dispatchNext
}
