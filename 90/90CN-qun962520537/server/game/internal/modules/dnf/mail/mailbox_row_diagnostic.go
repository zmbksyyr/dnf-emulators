package mail

// 邮箱列表第一行的字段级诊断（mail-re 2026-11-22：布局已逐字节核对一致，
// 剩下要查的是行内字段值）。每次 op96 打开邮箱 INFO 一次，方便把客户端
// 显示行为与 mail_id/item_id/gold/mailType/stat/name_len/body_len 对照。
//
// 只读：不修改任何邮件记录，也不影响下行字节。

import (
	"log/slog"
	"strings"

	"golang.org/x/text/encoding/simplifiedchinese"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// mailboxOpenRowDiagnostic 是 0x61 列表第一行（展示投影后）的关键字段。
type mailboxOpenRowDiagnostic struct {
	MailID   string
	ItemID   int64
	Gold     int64
	MailType byte
	Stat     uint16
	NameLen  int
	BodyLen  int
}

// firstMailboxRowDiagnostic 取第一封邮件的展示投影字段；空邮箱返回 false。
func firstMailboxRowDiagnostic(mails []dnfrepo.MailRecord) (mailboxOpenRowDiagnostic, bool) {
	if len(mails) == 0 {
		return mailboxOpenRowDiagnostic{}, false
	}
	mail := mailboxPresentationMail(mails[0])
	diagnostic := mailboxOpenRowDiagnostic{
		MailID:   strings.TrimSpace(mail.MailID),
		Gold:     mail.Gold,
		MailType: mailboxMailType(mail),
		Stat:     mailboxLetterStat(mail),
	}
	if len(mail.Attachments) > 0 {
		diagnostic.ItemID = mail.Attachments[0].ItemID
	}
	diagnostic.NameLen = mailboxWireTextByteLen(mail.SenderName, mailboxSafeRecipientBytes)
	diagnostic.BodyLen = mailboxWireTextByteLen(mail.Body, mailboxSafeMessageBytes)
	return diagnostic, true
}

// logMailboxOpenRowDiagnostic 每次打开邮箱打一条 INFO（空邮箱 rows=0）。
func logMailboxOpenRowDiagnostic(mails []dnfrepo.MailRecord) {
	diagnostic, ok := firstMailboxRowDiagnostic(mails)
	if !ok {
		slog.Info("mailbox-open-row-diagnostic", "rows", 0)
		return
	}
	slog.Info("mailbox-open-row-diagnostic",
		"rows", len(mails),
		"mail_id", diagnostic.MailID,
		"item_id", diagnostic.ItemID,
		"gold", diagnostic.Gold,
		"mailType", diagnostic.MailType,
		"stat", diagnostic.Stat,
		"name_len", diagnostic.NameLen,
		"body_len", diagnostic.BodyLen)
}

// mailboxWireTextByteLen 返回按 0x61 安全上限截断后真正上线时的 GB18030 字节数。
func mailboxWireTextByteLen(value string, maxBytes int) int {
	encoded, err := simplifiedchinese.GB18030.NewEncoder().Bytes([]byte(mailboxWireText(value, maxBytes)))
	if err != nil {
		return 0
	}
	return len(encoded)
}
