// [115US-NEW:chat] 二开新增（上游基线无此文件）
package protocol

import (
	"encoding/binary"
	"fmt"
)

// 聊天链路：CMD 17 ENUM_CMDPACKET_SEND_MESSAGE → NOTI 12 ENUM_NOTIPACKET_MESSAGE。
//
// 2026-10-05 双机抓包的私聊配对（A 机 actor 0x43e1/角色名 QQWQW，B 机 actor 0x43d8|0x43df/
// 角色名 PPPPPP）：
//
//	A→B 悄悄话（A 发、A 收、B 收三份完全相同的字节）：
//	  c2s 03 df43 00000000 08000000 "@12355*1" 0000…
//	  s2c 03 df43 01 08000000 "@12355*1" 05000000 "QQWQW" 00000000 <5B戳> 补零
//	B→A 悄悄话（B 发、A 收、B 收三份完全相同）：
//	  c2s 03 e143 00000000 03000000 "123" 0000
//	  s2c 03 e143 01 03000000 "123" 06000000 "PPPPPP" 00000000 <5B戳> 补零
//
// 结论（关键）：offset3 的标记字节在「回显给自己」与「转发给对端」两份里**都是 0x01**，
// 不存在旧样本 20261002-211855 的 0x03 分叉；且两份 s2c 的 u16 都是请求里的**目标
// actor**（A→B 是 df43，B→A 是 e143），name 都是**发送者名字**（QQWQW/PPPPPP）。
// 因此 NOTI12 对每个收件人都发同一份：u16=目标 actor，name=发送者名字，标记 0x01。
//
// 已确证的结构：
//
//	c2s：u8 类型 | u16 目标 actor | u32 0 | u32 文本长度 | 文本 | [u32 名字长度 + 名字]
//	s2c：u8 类型 | u16 目标 actor | u8 0x01 | u32 文本长度 | 文本 |
//	     u32 发送者名字长度 + 发送者名字 | u32 0 | 5 字节尾段
//
// NOTI 体再按 16 字节对齐补零：官服样本长度全是 16 的倍数（32/48/64/160/176）。
// 文本原样透传（编解码由客户端线路码页全局 14F0FC530 决定：宿主为 936 时是 GBK，
// B-1 用 wire_codepage=65001 钉成 UTF-8 后同一批翻转，服务端始终不做转码）。
const (
	// MessageRequestSize 是 CMD17 body 的最小长度；不足即拒绝。
	MessageRequestSize = 16
	messageTextOffset  = 11
	// messageNoticeMark 是 s2c NOTI12 offset3 的标记字节。2026-10-05 双机抓包的
	// 自回显/转发两份样本都是 0x01（旧样本 0x03 来自另一批抓包，已不适用）。
	messageNoticeMark = 0x01
	messageNoticePad  = 16
	// messageNoticeTrailerSize 是官服 NOTI12 在 u32 0 之后固定带的 5 字节，语义未坐实，
	// 这里补零，只为让客户端按官服长度读完整包体。
	messageNoticeTrailerSize = 5
)

// MessageRequest 是 CMD17 的解析结果。
type MessageRequest struct {
	// Type 是请求体首字节（官方速查表叫「频道类型」），本仓库原样透传、不解释。
	Type byte
	// Target 是请求体 u16（官方速查表叫「角色ID」），原样透传。
	Target uint16
	// Text 是聊天正文（客户端编码，原样透传）。
	Text []byte
	// TargetName 是正文之后可选的名字块；悄悄话带目标名，普通聊天不带。
	TargetName string
	// Raw 是原始请求体，供诊断留证。
	Raw []byte
}

func DecodeSendMessage(p []byte) (MessageRequest, error) {
	var r MessageRequest
	if len(p) < MessageRequestSize {
		return r, fmt.Errorf("short message request: %d bytes", len(p))
	}
	r.Type = p[0]
	r.Target = binary.LittleEndian.Uint16(p[1:])
	n := int(binary.LittleEndian.Uint32(p[7:]))
	if n < 0 || messageTextOffset+n > len(p) {
		return r, fmt.Errorf("message text length %d out of range", n)
	}
	r.Text = append([]byte(nil), p[messageTextOffset:messageTextOffset+n]...)
	if rest := p[messageTextOffset+n:]; len(rest) >= 4 {
		if nameLen := int(binary.LittleEndian.Uint32(rest)); nameLen > 0 && 4+nameLen <= len(rest) {
			r.TargetName = string(rest[4 : 4+nameLen])
		}
	}
	r.Raw = append([]byte(nil), p...)
	return r, nil
}

// MessageNotice 构造 NOTI 12 响应体。
//
// id 是**收这份 notice 的连接自己的 actor**：20261005-181716 实测同一连接收到的 op12
// 里 u16 恒等于本连接 actor（0x43e1），而 name 才是说话者（name=QQWQW / PPPPPP）；
// 20261006-012113 本机 actor 0x52c1 的普通聊天 echo u16 也是 0x52c1。故普通聊天回显/
// 广播用发送者 actor，而悄悄话投给收件人时要用**收件人自己的 actor**（不能用请求里的
// 目标 actor 一把梭——那正是「自己的私聊显示在收件人头上」的根因，见 cmd/wireprobe/
// world_flow.go 的 whisperRoutingEnabled）。
//
// name 是发送者角色名；末尾补 5 字节尾段并对齐到 16 字节。
func MessageNotice(req MessageRequest, id uint16, senderName string) ([]byte, error) {
	if len(req.Text) == 0 {
		return nil, fmt.Errorf("empty message text")
	}
	p := []byte{req.Type, 0, 0, messageNoticeMark}
	binary.LittleEndian.PutUint16(p[1:], id)
	p = add32(p, uint32(len(req.Text)))
	p = append(p, req.Text...)
	name := []byte(senderName)
	p = add32(p, uint32(len(name)))
	p = append(p, name...)
	p = add32(p, 0)
	p = append(p, make([]byte, messageNoticeTrailerSize)...)
	for len(p)%messageNoticePad != 0 {
		p = append(p, 0)
	}
	return p, nil
}

// MessageOtherChannelSubType 是 NOTI65 悄悄话体里紧跟发送者角色名的子类型字节。
// 官服 20261006-012113 与 20261002-211855 两批抓包都是 0x03。
const MessageOtherChannelSubType = 0x03

// MessageOtherChannel 构造 NOTI 65 ENUM_NOTIPACKET_MESSAGE_OTHER_CHANNEL 的包体。
//
// === 证据（官服抓包，逐字节）===
//
// 官服 20261006-012113（本机角色名 "123321AA"、冒险团名 "CLUBID1"，发给 FlamingNP）
// 与 20261002-211855（角色名 "naiqiang"、冒险团名 "test2"，发给 GodOfMine）两批抓包
// **完全同构**，且都由对应的 CMD17 悄悄话上行触发（时间上紧随其后）：
//
//	c2s 26 bb50 00000000 03000000 "123" 09000000 "FlamingNP" 01 000000 00
//	s2c 2600 08000000 "123321AA" 03 03000000 "123" 07000000 "CLUBID1" 09000000 "FlamingNP" 01 27c4858f37 …
//
// 逐字段（样本共 80 字节，为 16 的倍数）：
//
//	+0   u16  消息类型        = 0x0026（与 CMD17 悄悄话请求首字节同值）
//	+2   u32  名长 + 发送者**角色名**   （"123321AA"；= USERINFO 里紧贴发送者 actor 的名字块）
//	+..  u8   0x03            子类型
//	+..  u32  正文长 + 正文
//	+..  u32  名长 + 发送者**显示名**    （"CLUBID1"；= 发送者的冒险团名/账号代表名）
//	+..  u32  名长 + 收件人**显示名**    （"FlamingNP"）
//	+..  u8   0x01
//	+..      5 字节尾段（抓包非零，语义未坐实；本实现补零，与 NOTI12 一致）
//	+..      零填充，总长对齐到 16 字节
//
// 关键：该体**不含 actor u16**（区别于 NOTI12 的 `u16 收件 actor`），所以发送者回显
// 与收件人通知是**同一条字节**——客户端靠两个显示名定位说话者/收件人，而不是靠 u16。
// 这正是旧实现（用 NOTI12 且把 u16 塞成"收件人 actor"）会把消息渲染到错误角色头上的
// 原因：NOTI12 的 u16 会被客户端当成说话者 actor。
//
// senderCharacter 是发送者角色名，senderName 是发送者显示名（冒险团名），
// receiverName 是收件人显示名，text 原样透传（跟随客户端线路码页，服务端不转码）。
func MessageOtherChannel(kind uint16, senderCharacter, text, senderName, receiverName string) ([]byte, error) {
	if len(text) == 0 {
		return nil, fmt.Errorf("empty message text")
	}
	p := make([]byte, 0, 64)
	p = binary.LittleEndian.AppendUint16(p, kind)
	p = add32(p, uint32(len(senderCharacter)))
	p = append(p, senderCharacter...)
	p = append(p, MessageOtherChannelSubType)
	p = add32(p, uint32(len(text)))
	p = append(p, text...)
	p = add32(p, uint32(len(senderName)))
	p = append(p, senderName...)
	p = add32(p, uint32(len(receiverName)))
	p = append(p, receiverName...)
	p = append(p, messageNoticeMark)
	p = append(p, make([]byte, messageNoticeTrailerSize)...)
	for len(p)%messageNoticePad != 0 {
		p = append(p, 0)
	}
	return p, nil
}
