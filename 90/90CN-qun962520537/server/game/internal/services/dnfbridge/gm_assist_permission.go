package dnfbridge

// 聊天管理命令仍需 GM 白名单。玩家内辅只接受 open_assist.go 定义的结构化请求。
const gmAssistDeniedReply = "[GM] 该功能未开放"

// 登录并选角后，所有玩家使用同一套功能。状态查询和操作分发共享此列表。
var playerAssistFeatures = [...]string{"tp", "sss", "pick", "sell", "disjoint"}
