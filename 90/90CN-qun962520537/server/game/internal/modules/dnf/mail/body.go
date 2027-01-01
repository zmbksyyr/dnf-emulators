package mail

import (
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"math"
	"strconv"
	"strings"
	"time"

	"golang.org/x/text/encoding/simplifiedchinese"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	dnfequip "longheng.io/server/internal/modules/dnf/equip"
	"longheng.io/server/internal/modules/dnf/itemquality"
	dnfproto "longheng.io/server/internal/modules/dnf/protocol"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

const (
	mailboxListNotificationMessageID   uint16 = 0x0061
	mailboxRemoveNotificationMessageID uint16 = 0x0062
	MailboxAlarmNotificationMessageID  uint16 = 0x0063
	// MailboxListNotificationMessageID 是 class0 邮箱列表通知(0x61)。op96 的应答里
	// ACK 与列表帧是两条独立响应，桥接层按这个 id 把列表帧延后投递（见
	// dnfbridge/mailbox_open_delivery.go）。
	MailboxListNotificationMessageID uint16 = 0x0061
	// Current NoPack.exe registers class0/op718 beside mailbox op97/op98/op99
	// notifications as the response that fills IDC_TREE_MYCHARACTER after
	// class1/op789 requests a server node.
	mailboxRecipientListMessageID    uint16 = 718
	mailboxRecipientListNameMaxBytes        = 29
	mailboxItemRawSize                      = 0x77
	// 客户端 dstring 边界（mail-re 2026-11-22 静态结论）：长度 >= 上限时客户端走
	// "截断分支且不消费长度字节"，整包从下一字段开始错位。所以下行文本必须 <= 上限-1。
	mailboxSafeRecipientBytes = maxMailboxRecipientBytes - 1
	mailboxSafeMessageBytes   = maxMailboxMessageBytes - 1
)

func class1Response(opcode uint16, body []byte) alignedcmd.UpperResponse {
	return alignedcmd.UpperResponse{
		MsgID:          opcode,
		Body:           append([]byte(nil), body...),
		Classification: dnfproto.DefaultChannelClassification,
		AllowCodec:     true,
	}
}

func class0Response(messageID uint16, body []byte) alignedcmd.UpperResponse {
	return alignedcmd.UpperResponse{
		MsgID:          messageID,
		Body:           append([]byte(nil), body...),
		Classification: 0,
		AllowCodec:     true,
	}
}

// buildMailboxOpenAck builds the 3-byte op96 ACK body: 0x01 success + u16 pending.
//
// 语义（mail-re 2026-11-22，客户端 op96 应答读取点）：这个 WORD 是客户端展示的
// **"未接收/未加载"的数量**，>0 会触发提示文本（强推断就是玩家看到的
// 「邮箱中存在未接收的邮件…」）。打开邮箱本身不携带该数量，成功 ACK 一律填 0，
// 即 body = 01 00 00。列表/详情全部在随后的 class0/0x61 里，由桥接层延迟投递。
func buildMailboxOpenAck(pending int) []byte {
	if pending < 0 {
		pending = 0
	}
	if pending > 0xffff {
		pending = 0xffff
	}
	body := []byte{0x01, 0x00, 0x00}
	binary.LittleEndian.PutUint16(body[1:], uint16(pending))
	return body
}

// BuildMailboxOpenAck 返回 op96 成功 ACK 的 3 字节 body（01 00 00）。
//
// 用途（RE2 2026-11-22）：客户端在收到 op96 ACK 时才建邮箱窗口/刷新列表，而
// class0/0x61 列表 handler 只填仓库、不置 UI 脏标记。桥接层默认走 list-first：
// 先立即发 0x61，再延迟约 80ms 补发这一帧 ACK 触发刷新。
func BuildMailboxOpenAck() []byte {
	return buildMailboxOpenAck(0)
}

func buildSuccessAck() []byte {
	return []byte{0x01}
}

func buildExtractAck(mailIDs []uint32) []byte {
	objects := make([]mailboxClaimObject, len(mailIDs))
	for i, id := range mailIDs {
		objects[i] = mailboxClaimObject{MailID: id, ClaimID: id}
	}
	return buildExtractObjectAck(objects)
}

func buildExtractObjectAck(objects []mailboxClaimObject) []byte {
	body := make([]byte, 1+4+len(objects)*12)
	body[0] = 0x01
	binary.LittleEndian.PutUint32(body[1:5], uint32(len(objects)))
	offset := 5
	for _, object := range objects {
		binary.LittleEndian.PutUint32(body[offset:offset+4], object.MailID)
		// 原生先定位父信，再按独立领取编号移除对应附件；尾部 mode 保持零。
		binary.LittleEndian.PutUint32(body[offset+4:offset+8], object.ClaimID)
		offset += 12
	}
	return body
}

func buildChangeStateAck(mailIDs []uint32, status uint16) []byte {
	body := make([]byte, 1+4+len(mailIDs)*6)
	body[0] = 0x01
	binary.LittleEndian.PutUint32(body[1:5], uint32(len(mailIDs)))
	offset := 5
	for _, mailID := range mailIDs {
		binary.LittleEndian.PutUint32(body[offset:offset+4], mailID)
		binary.LittleEndian.PutUint16(body[offset+4:offset+6], status)
		offset += 6
	}
	return body
}

func buildQueryCharacterAck(nameRaw []byte, grow byte, level uint16, job byte) []byte {
	body := make([]byte, 0, 1+4+len(nameRaw)+8)
	body = append(body, 0x01)
	var scratch [4]byte
	binary.LittleEndian.PutUint32(scratch[:], uint32(len(nameRaw)))
	body = append(body, scratch[:]...)
	body = append(body, nameRaw...)
	body = append(body, grow)
	var levelBytes [2]byte
	binary.LittleEndian.PutUint16(levelBytes[:], level)
	body = append(body, levelBytes[:]...)
	// sub_1D0BAD0 reads job plus four trailing state bytes after level. The
	// 1 in the third state field matches the handler's initialized normal state.
	body = append(body, job, 0x00, 0x01, 0x00, 0x00)
	return body
}

func buildRecipientCharacterListBody(serverID byte, characters []dnfrepo.CharacterRecord, selectedCharacterID uint16) ([]byte, error) {
	writer := mailboxBodyWriter{}
	writer.u8(serverID)
	writer.u8(0)
	count := 0
	for _, character := range characters {
		if count == math.MaxUint8 {
			break
		}
		characterID, err := strconv.ParseUint(strings.TrimSpace(character.CharacterID), 10, 32)
		if err != nil || characterID == 0 {
			return nil, fmt.Errorf("%w: invalid mailbox account-role character id %q", ErrMailboxInvalidRequest, character.CharacterID)
		}
		if uint32(characterID) == uint32(selectedCharacterID) {
			continue
		}
		name := strings.TrimSpace(character.Name)
		if name == "" {
			return nil, fmt.Errorf("%w: mailbox account-role character %d has no name", ErrMailboxInvalidRequest, characterID)
		}
		nameRaw, err := encodeMailboxText(name, mailboxRecipientListNameMaxBytes)
		if err != nil {
			return nil, fmt.Errorf("%w: mailbox account-role name %q: %v", ErrMailboxInvalidRequest, name, err)
		}
		writer.u32(uint32(characterID))
		writer.u32(uint32(len(nameRaw)))
		writer.raw(nameRaw)
		writer.u8(0)
		count++
	}
	writer.data[1] = byte(count)
	return writer.bytes(), nil
}

func buildErrorAck(code byte) []byte {
	if code == 0 {
		code = 1
	}
	return []byte{0x00, code}
}

// projectMailboxSummaries 对应当前原生0x2043b90：附件/金币摘要、未加载数及正文。
// 前部字段与0x77实例行均按原生顺序保留，不以数量覆盖装备的品质等实例属性。
func projectMailboxSummaries(mails []dnfrepo.MailRecord) ([]mailboxSummary, error) {
	if len(mails) > math.MaxUint16 {
		return nil, fmt.Errorf("%w: mailbox page has %d mails", ErrMailboxInvalidRequest, len(mails))
	}

	summaries := make([]mailboxSummary, 0, len(mails))
	// 直接编码调用也使用独立编号；在线路径已在 Open 的邮件事务中持久化相同编号。
	record := dnfrepo.MailboxRecord{Mails: make(map[string]dnfrepo.MailRecord, len(mails))}
	for _, mail := range mails {
		record.Mails[mail.MailID] = mail
	}
	if _, err := ensureMailboxClaimIDs(&record); err != nil {
		return nil, err
	}
	projected := make([]dnfrepo.MailRecord, len(mails))
	for i, mail := range mails {
		projected[i] = record.Mails[mail.MailID]
	}
	mails = projected
	for _, durableMail := range mails {
		mail := mailboxPresentationMail(durableMail)
		mailID, err := mailboxWireID(mail.MailID)
		if err != nil {
			return nil, err
		}
		wrote := false
		claimIDs, _, err := mailboxStoredClaimIDs(mail)
		if err != nil {
			return nil, err
		}
		for index, attachment := range mail.Attachments {
			if attachment.ItemID <= 0 || attachment.Count <= 0 {
				return nil, fmt.Errorf("%w: invalid attachment mail=%d item=%d count=%d", ErrMailboxInvalidRequest, mailID, attachment.ItemID, attachment.Count)
			}
			summaries = append(summaries, mailboxSummary{
				mail:        mail,
				mailID:      mailID,
				claimID:     claimIDs[index],
				attachment:  &attachment,
				includeGold: !wrote,
			})
			wrote = true
		}
		if !wrote && mail.Gold > 0 {
			summaries = append(summaries, mailboxSummary{mail: mail, mailID: mailID, claimID: claimIDs[0], includeGold: true})
			wrote = true
		}
		// The client keeps the current message identity from the summary pass.
		// A text-only mail therefore needs one intentionally empty seed record.
		if !wrote {
			summaries = append(summaries, mailboxSummary{mail: mail, mailID: mailID, claimID: mailID, seedOnly: true})
		}
	}

	return summaries, nil
}

func buildMailboxListNotification(mails []dnfrepo.MailRecord, notLoaded int, now time.Time) ([]byte, error) {
	summaries, err := projectMailboxSummaries(mails)
	if err != nil {
		return nil, err
	}
	if len(summaries) > math.MaxUint8 {
		return nil, fmt.Errorf("%w: mailbox page has more than %d summaries", ErrMailboxInvalidRequest, math.MaxUint8)
	}
	return encodeMailboxListPacket(summaries, mails, notLoaded, now, false)
}

// buildMailboxListNotificationWithTypeResolver applies the runtime-PVF item
// type to a send-only copy of the mailbox before framing 0x61. The older
// builder remains the compatibility entry point for domain fixtures and
// callers that have no item catalog; protocol handlers use this one.
func buildMailboxListNotificationWithTypeResolver(
	mails []dnfrepo.MailRecord,
	notLoaded int,
	now time.Time,
	resolver alignedcmd.MailboxItemResolver,
) ([]byte, error) {
	normalized, err := normalizeMailboxAttachmentTypesForWire(mails, resolver)
	if err != nil {
		return nil, err
	}
	return buildMailboxListNotification(normalized, notLoaded, now)
}

// 原生0x2043c72明确支持续包：首包清空，后续包追加。同封超过255件也不截断。
func buildMailboxListNotifications(mails []dnfrepo.MailRecord, notLoaded int, now time.Time) ([][]byte, error) {
	summaries, err := projectMailboxSummaries(mails)
	if err != nil {
		return nil, err
	}
	if len(summaries) == 0 {
		body, e := encodeMailboxListPacket(nil, nil, notLoaded, now, false)
		return [][]byte{body}, e
	}
	var packets [][]byte
	for start := 0; start < len(summaries); {
		end := start + math.MaxUint8
		if end > len(summaries) {
			end = len(summaries)
		}
		var body []byte
		for {
			batch := summaries[start:end]
			seen := map[string]bool{}
			details := make([]dnfrepo.MailRecord, 0, len(batch))
			for _, summary := range batch {
				if !seen[summary.mail.MailID] {
					seen[summary.mail.MailID] = true
					details = append(details, summary.mail)
				}
			}
			var err error
			body, err = encodeMailboxListPacket(batch, details, notLoaded, now, start != 0)
			if err != nil {
				return nil, err
			}
			// 时装扩展、姓名及正文也是变长字段；留足包头空间，避免只限制条数。
			if len(body) <= 60*1024 {
				break
			}
			if end == start+1 {
				return nil, fmt.Errorf("%w: mailbox summary exceeds packet budget", ErrMailboxInvalidRequest)
			}
			end--
		}
		packets = append(packets, body)
		start = end
	}
	return packets, nil
}

// buildMailboxListNotificationsWithTypeResolver is the protocol-facing list
// builder. It must be used for the op96 open and op134
// post-delete refreshes so attachment row widths come from the same runtime PVF
// type that the client parses.
func buildMailboxListNotificationsWithTypeResolver(
	mails []dnfrepo.MailRecord,
	notLoaded int,
	now time.Time,
	resolver alignedcmd.MailboxItemResolver,
) ([][]byte, error) {
	// 排障变体（默认 off 时不改变任何字节）：只改下行的展示投影，不落库。
	if MailboxVariantMode() == "senderfix" {
		mails = applySenderFixPresentation(mails)
	}
	normalized, err := normalizeMailboxAttachmentTypesForWire(mails, resolver)
	if err != nil {
		return nil, err
	}
	return buildMailboxListNotifications(normalized, notLoaded, now)
}

// BuildMailboxListNotificationPage 用生产 writer 构造一页 class0/0x61 列表体。
//
// 用途：诊断变体 preopen 在场景就绪时先把邮箱仓库预填好（同一份字段 writer、
// 同一份截断/类型规则），这样随后 op96 ACK 置脏时客户端能直接重建出列表。
// 默认生产路径不使用它（op96 仍走 handler 的完整应答序列）。
func BuildMailboxListNotificationPage(
	mails []dnfrepo.MailRecord,
	notLoaded int,
	now time.Time,
	resolver alignedcmd.MailboxItemResolver,
) ([]byte, error) {
	normalized, err := normalizeMailboxAttachmentTypesForWire(mails, resolver)
	if err != nil {
		return nil, err
	}
	return buildMailboxListNotification(normalized, notLoaded, now)
}

// applySenderFixPresentation 是排障变体 "senderfix" 的展示投影：
// sender_character_id 0/空 → 收件人编号，sender_name "系统" → 收件人名字，
// 未读 → 已读。每一次 op96 都按当前变体重新算，不写回邮箱聚合。
func applySenderFixPresentation(in []dnfrepo.MailRecord) []dnfrepo.MailRecord {
	if len(in) == 0 {
		return in
	}
	out := make([]dnfrepo.MailRecord, len(in))
	for index, mail := range in {
		mail = cloneMailboxMail(mail)
		if sender := strings.TrimSpace(mail.SenderCharacterID); sender == "" || sender == "0" {
			mail.SenderCharacterID = strings.TrimSpace(mail.RecipientCharacterID)
		}
		if strings.TrimSpace(mail.SenderName) == "系统" && strings.TrimSpace(mail.RecipientName) != "" {
			mail.SenderName = mail.RecipientName
		}
		mail.Read = true
		out[index] = mail
	}
	return out
}

// normalizeMailboxAttachmentTypesForWire returns deep copies for the wire
// projection. It never repairs or rewrites the durable mailbox. When a
// resolver is present, its Kind and EquipmentType replace mutable historical
// Extra values; a resolver failure aborts the list instead of emitting a row
// whose variable-width branch disagrees with the client.
func normalizeMailboxAttachmentTypesForWire(
	mails []dnfrepo.MailRecord,
	resolver alignedcmd.MailboxItemResolver,
) ([]dnfrepo.MailRecord, error) {
	if resolver == nil || len(mails) == 0 {
		return mails, nil
	}
	typeResolution := make(map[uint32]alignedcmd.MailboxItemResolution, len(mails))
	typeResolutionErr := make(map[uint32]error)
	out := make([]dnfrepo.MailRecord, len(mails))
	for index, mail := range mails {
		out[index] = cloneMailboxMail(mail)
		for attachmentIndex := range out[index].Attachments {
			attachment := &out[index].Attachments[attachmentIndex]
			if attachment.ItemID <= 0 || attachment.ItemID > int64(^uint32(0)) {
				return nil, fmt.Errorf("%w: attachment item=%d outside wire range", ErrMailboxInvalidRequest, attachment.ItemID)
			}
			itemID := uint32(attachment.ItemID)
			resolution, resolved := typeResolution[itemID]
			if !resolved {
				var resolveErr error
				resolution, resolveErr = resolver(itemID)
				if resolveErr != nil {
					typeResolutionErr[itemID] = resolveErr
				} else {
					typeResolution[itemID] = resolution
				}
				resolved = true
			}
			if resolveErr := typeResolutionErr[itemID]; resolveErr != nil {
				return nil, fmt.Errorf("mailbox attachment item=%d runtime PVF type: %w", itemID, resolveErr)
			}
			kind := strings.TrimSpace(resolution.Kind)
			typeToken := normalizeMailboxAttachmentTypeToken(resolution.EquipmentType)
			if kind == "" && typeToken == "" {
				continue
			}
			if attachment.Extra == nil {
				attachment.Extra = make(map[string]string, 2)
			}
			if kind != "" {
				attachment.Extra["mailbox_pvf_kind"] = kind
			}
			attachment.Extra["mailbox_equipment_type"] = typeToken
		}
	}
	return out, nil
}

func normalizeMailboxAttachmentTypeToken(value string) string {
	return strings.ToLower(strings.Trim(strings.TrimSpace(value), "[]` \t\r\n"))
}

func encodeMailboxListPacket(summaries []mailboxSummary, mails []dnfrepo.MailRecord, notLoaded int, now time.Time, appendPage bool) ([]byte, error) {
	writer := mailboxBodyWriter{}
	writer.u8(byte(len(summaries)))
	flag := byte(0)
	if appendPage {
		flag = 1
	}
	writer.u8(flag)
	for _, summary := range summaries {
		if err := writer.writeSummary(summary, now); err != nil {
			return nil, err
		}
	}
	writer.u16(clampMailboxU16(notLoaded))
	writer.u16(uint16(len(mails)))
	for _, m := range mails {
		if err := writer.writeDetail(mailboxPresentationMail(m)); err != nil {
			return nil, err
		}
	}
	return writer.bytes(), nil
}

// mailboxPresentationMail projects old full-inventory system mail with the
// current Chinese copy. Claimed mail is always projected as an empty, read
// receipt; this also protects the UI while an older durable row is being
// repaired by Owner.Open.
func mailboxPresentationMail(mail dnfrepo.MailRecord) dnfrepo.MailRecord {
	switch strings.TrimSpace(mail.Metadata["source"]) {
	case "magic_box_reward_inventory_full":
		mail.SenderName = "系统"
		mail.Title = "背包已满：礼盒奖励"
		mail.Body = "背包空间不足，礼盒奖励已通过邮件发送。请清理对应道具分页后领取。"
	case "dungeon_card_reward_inventory_full":
		mail.SenderName = "系统"
		mail.Title = "背包已满：通关奖励"
		mail.Body = "背包空间不足，通关奖励已通过邮件发送。请清理对应道具分页后领取。"
	}
	if mail.Claimed {
		mail.Gold = 0
		mail.Attachments = nil
	}
	return mail
}

func buildMailboxRemoveNotification(mailIDs []uint32) []byte {
	writer := mailboxBodyWriter{}
	writer.u32(uint32(len(mailIDs)))
	for _, mailID := range mailIDs {
		writer.u32(mailID)
	}
	return writer.bytes()
}

// buildMailboxAlarmNotification is the exact one-WORD class0/0x63 body. It
// is kept here for the session directory path, which may notify an online
// recipient independently from the sender's command response.
func buildMailboxAlarmNotification(count int) []byte {
	writer := mailboxBodyWriter{}
	// Native op99 sign-extends its WORD before checking count > 0.
	// Saturate here only; mailbox row/count fields retain their unsigned range.
	writer.u16(uint16(max(0, min(count, math.MaxInt16))))
	return writer.bytes()
}

// BuildAlarmNotification produces the current class0/0x63 one-WORD payload
// used when a recipient already has an active game session.
func BuildAlarmNotification(count int) []byte {
	return buildMailboxAlarmNotification(count)
}

type mailboxSummary struct {
	claimID     uint32
	mail        dnfrepo.MailRecord
	mailID      uint32
	attachment  *dnfrepo.MailAttachment
	includeGold bool
	seedOnly    bool
}

type mailboxBodyWriter struct{ data []byte }

func (w *mailboxBodyWriter) u8(value byte) { w.data = append(w.data, value) }

func (w *mailboxBodyWriter) u16(value uint16) {
	var encoded [2]byte
	binary.LittleEndian.PutUint16(encoded[:], value)
	w.data = append(w.data, encoded[:]...)
}

func (w *mailboxBodyWriter) u32(value uint32) {
	var encoded [4]byte
	binary.LittleEndian.PutUint32(encoded[:], value)
	w.data = append(w.data, encoded[:]...)
}

func (w *mailboxBodyWriter) raw(value []byte) { w.data = append(w.data, value...) }

func (w *mailboxBodyWriter) dstring(value string, maxBytes int) error {
	raw, err := encodeMailboxText(value, maxBytes)
	if err != nil {
		return err
	}
	w.u32(uint32(len(raw)))
	w.raw(raw)
	return nil
}

func (w *mailboxBodyWriter) writeSummary(summary mailboxSummary, now time.Time) error {
	senderID, err := mailboxSenderWireID(summary.mail.SenderCharacterID)
	if err != nil {
		return err
	}
	claimID := summary.claimID
	if claimID == 0 {
		claimID = summary.mailID
	}
	w.u32(claimID) // 附件领取对象编号；尾部 mailID 用于同封归组。
	w.u32(senderID)
	if err := w.dstring(mailboxWireText(summary.mail.SenderName, mailboxSafeRecipientBytes), maxMailboxRecipientBytes); err != nil {
		return fmt.Errorf("sender name: %w", err)
	}
	if summary.includeGold {
		if summary.mail.Gold < 0 || summary.mail.Gold > math.MaxUint32 {
			return fmt.Errorf("%w: mail=%d gold=%d", ErrMailboxInvalidRequest, summary.mailID, summary.mail.Gold)
		}
		w.u32(uint32(summary.mail.Gold))
	} else {
		w.u32(0)
	}

	if summary.attachment == nil {
		w.u32(0)
		w.u8(0)
		w.u32(0)
		w.u16(0)
		w.u8(0)
		w.u32(0)
		w.u8(0)
		w.u8(0)
		w.u16(0)
		w.raw(make([]byte, mailboxItemRawSize))
	} else {
		attachment := *summary.attachment
		if attachment.ItemID > math.MaxUint32 || attachment.Count > math.MaxUint32 {
			return fmt.Errorf("%w: attachment item/count outside wire range", ErrMailboxInvalidRequest)
		}
		raw := mailboxAttachmentRaw(attachment)
		w.u32(uint32(attachment.ItemID))
		// 当前EXE在2043ea7把此字节作为物品创建封装参数，
		// 不是“有附件”标志；附件存在由物品编号和金币判断。
		creationSeal := byte(0)
		if raw[0x0d] != 0 {
			creationSeal = 1
		}
		w.u8(creationSeal)
		w.u32(binary.LittleEndian.Uint32(raw[6:10]))
		w.u16(binary.LittleEndian.Uint16(raw[0x0b:0x0d]))
		w.u8(raw[0x0d])
		w.u32(binary.LittleEndian.Uint32(raw[0x0e:0x12]))
		w.u8(raw[0x12])
		w.u8(raw[0x13])
		w.u16(binary.LittleEndian.Uint16(raw[0x14:0x16]))
		if mailboxAttachmentRequiresClass26(attachment) {
			// The current type-26 branch consumes this DWORD and its detail flag
			// before the fixed item row. We have no durable creature-detail UOW,
			// so the explicit zero flag requests only the proven generic item
			// projection instead of fabricating the three detail dwords.
			w.u32(0)
			w.u8(0)
		}
		w.raw(raw)
		if mailboxAttachmentIsAvatar(attachment) {
			// Current 0x2043f0c and 0x251e328 read socket and colour
			// extensions after the item row. Omitting even an empty length makes the
			// client copy remaining-seconds bytes into its stack buffer.
			data, err := mailboxAvatarSocketData(attachment.Extra)
			if err != nil {
				return err
			}
			w.u32(uint32(len(data)))
			w.raw(data)
			color, err := mailboxAvatarColorData(attachment.Extra)
			if err != nil {
				return err
			}
			w.u32(uint32(len(color)))
			w.raw(color)
		}
	}
	w.u32(mailboxRemainingSeconds(summary.mail, now))
	if summary.seedOnly {
		w.u32(0)
	} else {
		w.u32(summary.mailID)
	}
	w.u8(mailboxMailType(summary.mail))
	return nil
}

func (w *mailboxBodyWriter) writeDetail(mail dnfrepo.MailRecord) error {
	mailID, err := mailboxWireID(mail.MailID)
	if err != nil {
		return err
	}
	senderID, err := mailboxSenderWireID(mail.SenderCharacterID)
	if err != nil {
		return err
	}
	w.u32(mailID)
	w.u32(senderID)
	if err := w.dstring(mailboxWireText(mail.SenderName, mailboxSafeRecipientBytes), maxMailboxRecipientBytes); err != nil {
		return fmt.Errorf("sender name: %w", err)
	}
	if err := w.dstring(mailboxWireText(mail.Body, mailboxSafeMessageBytes), maxMailboxMessageBytes); err != nil {
		return fmt.Errorf("body: %w", err)
	}
	w.u32(mailboxUnix(mail.CreatedAt))
	w.u16(mailboxLetterStat(mail))
	w.u8(mailboxMailType(mail))
	return nil
}

func (w mailboxBodyWriter) bytes() []byte { return append([]byte(nil), w.data...) }

func mailboxAttachmentRaw(attachment dnfrepo.MailAttachment) []byte {
	raw := make([]byte, mailboxItemRawSize)
	if len(attachment.RawEntry) == mailboxItemRawSize {
		copy(raw, attachment.RawEntry)
	}
	if !mailboxAttachmentIsAvatar(attachment) && !mailboxAttachmentRequiresClass26(attachment) {
		dnfequip.ProjectUpgradeFields(raw, attachment.Extra)
	}
	binary.LittleEndian.PutUint16(raw[0:2], 0)
	binary.LittleEndian.PutUint32(raw[2:6], uint32(attachment.ItemID))
	binary.LittleEndian.PutUint32(raw[6:10], mailboxAttachmentAmount(attachment))
	// 0x0B..0x0D 是客户端显示的耐久。GM 面板发的装备附件没有 0x77 行、也没有实例
	// 耐久（Extra 为空），客户端在邮箱里就把它显示成 0 耐久；这里按附件 Extra 的
	// 耐久证据（dnfbridge 按运行时 PVF [durability] 补的）写进去。
	if durability := mailboxAttachmentDurability(attachment); durability > 0 {
		binary.LittleEndian.PutUint16(raw[0x0b:0x0d], durability)
	}
	// 已解封的0必须覆盖旧行；绑定状态不能把已有解封实例重新画成封装。
	raw[0x0d] = mailboxAttachmentSealFlag(attachment)
	if !attachment.ExpireAt.IsZero() && attachment.ExpireAt.Unix() > 0 {
		binary.LittleEndian.PutUint32(raw[0x38:0x3c], mailboxUnix(attachment.ExpireAt))
	}
	return raw
}

func mailboxAttachmentSealFlag(attachment dnfrepo.MailAttachment) byte {
	extra := attachment.Extra
	for _, key := range []string{"seal_flag", "seal"} {
		if value, err := strconv.ParseUint(strings.TrimSpace(extra[key]), 10, 8); err == nil {
			return byte(value)
		}
	}
	for _, key := range []string{"seal_removed_by_first_equip", "trade_locked_by_first_equip"} {
		if value := strings.TrimSpace(extra[key]); value != "" && value != "0" && !strings.EqualFold(value, "false") {
			return 0
		}
	}
	if extra["source"] == "equipment_emancipate" {
		if value, err := strconv.ParseUint(strings.TrimSpace(extra["emancipate_seal_flag"]), 10, 8); err == nil {
			return byte(value)
		}
	}
	if len(attachment.RawEntry) == mailboxItemRawSize {
		return attachment.RawEntry[0x0d]
	}
	// 仅旧附件缺少实例证据时，保留原有绑定字段回落。
	for _, key := range []string{"bind_flag", "bind"} {
		if value, err := strconv.ParseUint(strings.TrimSpace(extra[key]), 10, 8); err == nil && value != 0 {
			return byte(value)
		}
	}
	if attachment.Bind {
		return 1
	}
	return 0
}

func mailboxAttachmentAmount(attachment dnfrepo.MailAttachment) uint32 {
	// 邮件摘要与0x77行的同一字段都要保留普通装备品级；件数仍保存为1。
	// 装扮、宠物沿用各自的字段语义，缺少已有品级证据时也不生成新值。
	extra := attachment.Extra
	kind := strings.TrimSpace(extra["item_kind"])
	if mailboxAttachmentIsAvatar(attachment) || mailboxAttachmentRequiresClass26(attachment) ||
		strings.EqualFold(kind, "avatar") || strings.EqualFold(kind, "pet") ||
		strings.Contains(strings.ToLower(extra["equipment_type"]), "avatar") {
		return uint32(attachment.Count)
	}
	if kind == "" && strings.EqualFold(strings.TrimSpace(extra["mailbox_pvf_kind"]), "equipment") {
		extra = cloneStringMap(extra)
		extra["item_kind"] = "equipment"
	}
	if seed := itemquality.FromStack(dnfrepo.ItemStack{ItemID: attachment.ItemID, Extra: extra, RawEntry: attachment.RawEntry}); seed != 0 {
		return seed
	}
	return uint32(attachment.Count)
}

// mailboxAttachmentRequiresClass26 判断附件行是否要走当前客户端的 type-26 分支
// （该分支在固定 0x77 行之前多读一个 dword 与一个 flag）。
//
// 判据是道具类型而不是发送端填的字符串：PVF 里的 [creature] 会带方括号、大小写也不固定，
// 而这里必须与 "creature" 等价才算命中——历史上只做 EqualFold 就漏掉了 [creature]，
// 于是 [creature] 附件（宠物更名卡等）少写 5 个字节，客户端按错误长度解析整封邮件列表。
func mailboxAttachmentRequiresClass26(attachment dnfrepo.MailAttachment) bool {
	token := strings.ToLower(strings.TrimSpace(attachment.Extra["mailbox_equipment_type"]))
	token = strings.ToLower(strings.Trim(token, "[]` "))
	return token == "creature"
}

func mailboxAttachmentIsAvatar(attachment dnfrepo.MailAttachment) bool {
	token := strings.ToLower(strings.Trim(attachment.Extra["mailbox_equipment_type"], "[]` \t\r\n"))
	switch token {
	case "hat avatar", "hair avatar", "face avatar", "coat avatar", "pants avatar", "shoes avatar", "breast avatar", "waist avatar", "skin avatar", "aurora avatar", "weapon avatar":
		return true
	default:
		return false
	}
}

func mailboxAvatarSocketData(extra map[string]string) ([]byte, error) {
	for _, key := range []string{"avatar_socket_data", "reserved2", "jewel_socket", "jewelSocket"} {
		value := strings.TrimSpace(extra[key])
		if value == "" {
			continue
		}
		value = strings.NewReplacer(" ", "", "\t", "", "\r", "", "\n", "", "0x", "", "0X", "").Replace(value)
		data, err := hex.DecodeString(value)
		if err != nil || len(data) != 30 {
			return nil, fmt.Errorf("%w: invalid avatar socket data in %s", ErrMailboxInvalidRequest, key)
		}
		return data, nil
	}
	return nil, nil
}

func mailboxAvatarColorData(extra map[string]string) ([]byte, error) {
	for _, key := range []string{"avatar_color_data", "color_data", "tail_data", "tailData"} {
		value := strings.TrimSpace(extra[key])
		if value == "" {
			continue
		}
		value = strings.NewReplacer(" ", "", "\t", "", "\r", "", "\n", "", "0x", "", "0X", "").Replace(value)
		data, err := hex.DecodeString(value)
		if err != nil {
			return nil, fmt.Errorf("%w: invalid avatar colour data in %s", ErrMailboxInvalidRequest, key)
		}
		return data, nil
	}
	return nil, nil
}

// mailboxLetterStat 是 0x61 详情行尾的 u16 信件状态（mail-re 2026-11-22：
// 客户端按 1/2/3 分支处理，1=未读未领、2=已读、3=终态/已领取（含保存回执））。
// 未读未领必须写 1；写 0 会被客户端当成未初始化状态。
func mailboxLetterStat(mail dnfrepo.MailRecord) uint16 {
	if mail.Claimed || mailboxMailSaved(mail) {
		// 3 = 已领取 / 已保存的终态回执：两者都不该再显示"可领取"。
		return 3
	}
	if mail.Read {
		return 2
	}
	return 1
}

// mailboxMailType 是 0x61 摘要行/详情行尾的 u8 邮件类型。Go 侧目前没有任何
// 写 durable mail_type 的路径（外部 sidecar/面板写入也可能缺这一列），缺省时
// 必须按"普通邮件"=1 下发；0 在客户端不是普通邮件的合法默认值。
func mailboxMailType(mail dnfrepo.MailRecord) byte {
	value, err := strconv.ParseUint(strings.TrimSpace(mail.Metadata["mail_type"]), 10, 8)
	if err != nil {
		return 1
	}
	return byte(value)
}

func mailboxRemainingSeconds(mail dnfrepo.MailRecord, now time.Time) uint32 {
	if mailboxMailSaved(mail) || now.IsZero() {
		return 0
	}
	expiresAt := mail.ExpireAt
	if expiresAt.IsZero() && !mail.CreatedAt.IsZero() {
		expiresAt = mail.CreatedAt.Add(mailboxNormalLifetime)
	}
	if expiresAt.IsZero() || !expiresAt.After(now) {
		return 0
	}
	remaining := int64(expiresAt.Sub(now) / time.Second)
	if remaining > math.MaxUint32 {
		return math.MaxUint32
	}
	return uint32(remaining)
}

func mailboxWireID(value string) (uint32, error) {
	parsed, err := strconv.ParseUint(strings.TrimSpace(value), 10, 32)
	if err != nil || parsed == 0 {
		return 0, fmt.Errorf("%w: invalid wire mail id %q", ErrMailboxInvalidRequest, value)
	}
	return uint32(parsed), nil
}

func mailboxSenderWireID(value string) (uint32, error) {
	if strings.TrimSpace(value) == "" {
		return 0, nil
	}
	parsed, err := strconv.ParseUint(strings.TrimSpace(value), 10, 32)
	if err != nil {
		return 0, fmt.Errorf("%w: invalid sender id %q", ErrMailboxInvalidRequest, value)
	}
	return uint32(parsed), nil
}

func mailboxUnix(value time.Time) uint32 {
	if value.IsZero() || value.Unix() <= 0 {
		return 0
	}
	if value.Unix() > math.MaxUint32 {
		return math.MaxUint32
	}
	return uint32(value.Unix())
}

func clampMailboxU16(value int) uint16 {
	if value <= 0 {
		return 0
	}
	if value >= math.MaxUint16 {
		return math.MaxUint16
	}
	return uint16(value)
}

func encodeMailboxText(value string, maxBytes int) ([]byte, error) {
	encoded, err := simplifiedchinese.GB18030.NewEncoder().Bytes([]byte(value))
	if err != nil {
		return nil, err
	}
	if len(encoded) > maxBytes {
		return nil, fmt.Errorf("length %d exceeds %d", len(encoded), maxBytes)
	}
	return encoded, nil
}

// mailboxWireText returns value truncated to at most maxBytes of GB18030 text
// without splitting a multi-byte character. The client treats a dstring length
// that reaches its own limit as a truncation branch that does not consume the
// length prefix, so the wire text must stay strictly below that limit even when
// durable data (GM panels, sidecar inserts) used the full width.
func mailboxWireText(value string, maxBytes int) string {
	if maxBytes <= 0 {
		return ""
	}
	raw, err := simplifiedchinese.GB18030.NewEncoder().Bytes([]byte(value))
	if err != nil || len(raw) <= maxBytes {
		return value
	}
	encoder := simplifiedchinese.GB18030.NewEncoder()
	used := 0
	end := 0
	for index, runeValue := range value {
		encoded, encodeErr := encoder.Bytes([]byte(string(runeValue)))
		if encodeErr != nil {
			continue
		}
		if used+len(encoded) > maxBytes {
			break
		}
		used += len(encoded)
		end = index + len(string(runeValue))
	}
	return value[:end]
}
