package database

import (
	"context"
	"dfolan/internal/crystal"
	"dfolan/internal/inventory"
	"encoding/json"
	"fmt"
)

// systemMailSenderNameLimit 是 character_mail.sender_name 的 CHECK 上限，
// 建表语句里写死 29 字节；与玩家间邮件、荣誉邮件、矿区邮件同一口径。
const systemMailSenderNameLimit = 29

// SystemMailAssets 把「模板 + 件数」编成系统邮件附件。行构造走邮寄线唯一的
// inventory.MailItem.Row()，期限按服务端发放的统一哨兵 inventory.GrantExpireTime 打
// （写 0 会让声明过期限的物品一进背包就显示「剩余期限已过」，见 GrantExpireTime 注释）。
//
// space 是容器字节：0 普通背包，1 时装栏；其它值 MailItem.Row() 直接拒绝。
func SystemMailAssets(space byte, grants []GrantItem) ([]MailAsset, error) {
	var out []MailAsset
	for _, g := range grants {
		if g.Template < 2 || g.Amount == 0 {
			return nil, fmt.Errorf("系统邮件附件模板或数量无效")
		}
		item := inventory.MailItem{
			Stack: &inventory.BagItem{Template: g.Template, Amount: g.Amount, ExpireTime: inventory.GrantExpireTime},
			Space: space,
		}
		if _, e := item.Row(); e != nil {
			return nil, e
		}
		encoded, e := json.Marshal(item)
		if e != nil {
			return nil, e
		}
		out = append(out, MailAsset{Item: encoded})
	}
	return out, nil
}

// SystemMailAssetFor 把发放侧**已经造好实例**的附件（装备实例或堆叠行）编成一封系统邮件
// 的附件行。与 SystemMailAssets 的分工：那条按「模板 + 件数」现场生成堆叠行，这条原样带走
// 调用方已经算好的耐久、封存等字段 —— 拾取满包转邮寄要用它，才不会把一件装备重新生成一遍。
func SystemMailAssetFor(item inventory.MailItem) (MailAsset, error) {
	if _, e := item.Row(); e != nil {
		return MailAsset{}, e
	}
	encoded, e := json.Marshal(item)
	if e != nil {
		return MailAsset{}, e
	}
	return MailAsset{Item: encoded}, nil
}

// SendCrystalOverflowMail 把晶体溢出补发邮件落到角色邮箱，实现 crystal.OverflowMailer。
// 每份附件由调用方按单槽上限拆好，这里只做「模板 + 件数」编码；重放同 key 由
// CommitSystemMail 的事件回执保证只入箱一次。
func (s *Store) SendCrystalOverflowMail(ctx context.Context, account, role int64, version, key string, grants []crystal.MailGrant) (int64, bool, error) {
	if account <= 0 || role <= 0 || version == "" || key == "" || len(grants) == 0 {
		return 0, false, fmt.Errorf("晶体溢出邮件参数无效")
	}
	items := make([]GrantItem, 0, len(grants))
	for _, grant := range grants {
		items = append(items, GrantItem{Template: grant.Template, Amount: grant.Amount})
	}
	assets, err := SystemMailAssets(0, items)
	if err != nil {
		return 0, false, err
	}
	return s.CommitSystemMail(ctx, account, role, version, key, "crystal-overflow-mail-v1",
		crystal.OverflowMailSender, crystal.OverflowMailBody, assets)
}

// SendSystemMailWithCharacterUpdate 把「改角色状态」和「发系统邮件」压进同一事务：
// mutate 在角色行 FOR UPDATE 之后执行，邮件与状态一起提交。邮件编号写进事件回执，
// 事后可从 character_events.outcome 审计这一封到底是哪一封。
//
// 与 CommitSystemMail 的分工：那个只发邮件、不动状态（model 由调用方给）；
// 这个要同时改状态，model 固定 "system-mail-v1"，重放时按同一事件键读回既有邮件编号。
func (s *Store) SendSystemMailWithCharacterUpdate(ctx context.Context, account, id int64, version, key, sender, body string,
	assets []MailAsset, mutate func(Character) (json.RawMessage, error)) (int64, bool, error) {
	if mutate == nil {
		return 0, false, fmt.Errorf("系统邮件缺少状态更新函数")
	}
	if id <= 0 || len(sender) == 0 || len(sender) > systemMailSenderNameLimit || len(body) > 512 {
		return 0, false, fmt.Errorf("系统邮件发件人署名或正文无效")
	}
	var mailID int64
	_, applied, err := s.CommitCharacterEventTx(ctx, account, id, version, key, "system-mail-v1",
		func(tx *Tx, role Character) (json.RawMessage, json.RawMessage, error) {
			state, e := mutate(role)
			if e != nil {
				return nil, nil, e
			}
			if mailID, e = insertSystemMailTx(ctx, tx.queries, id, sender, body, assets); e != nil {
				return nil, nil, e
			}
			receipt, e := json.Marshal(map[string]any{"mail_id": mailID})
			return state, receipt, e
		})
	if !applied && err == nil {
		// 重放：邮件早已入箱，编号从既有回执里读回来。
		var prior struct {
			MailID int64 `json:"mail_id"`
		}
		if raw, e := s.CharacterEventReceipt(ctx, account, id, key); e == nil {
			if json.Unmarshal(raw, &prior) == nil {
				mailID = prior.MailID
			}
		}
	}
	return mailID, applied, err
}
