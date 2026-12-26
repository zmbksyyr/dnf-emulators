package main

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"fmt"
	"time"
)

// Local mail, sourced stackable attachments and gold; unsupported routes
// are refused before debit. Equipment/avatars require separate metadata.
func mailboxPackets(ctx context.Context, store *characters.Store, role characters.Role, id uint16, plain []byte, key string) ([]entryPacket, error) {
	switch id {
	case 324:
		name, e := gamewire.DecodeMailRecipient(plain)
		if e != nil {
			return nil, e
		}
		target, e := store.MailRecipient(ctx, name)
		if e != nil {
			return nil, e
		}
		body, e := gamewire.MailRecipient(target)
		if e != nil {
			return nil, e
		}
		return []entryPacket{{"mail_recipient_found", 1, id, body}}, nil
	case 94, 315:
		request, e := gamewire.DecodeMailSend(id, plain)
		if e != nil {
			return nil, e
		}
		assets, postage, e := mailAssets(request)
		if e != nil {
			return nil, e
		}
		// Validate the recipient presentation before committing postage.
		if _, e = gamewire.MailTextList([]characters.Mail{{ID: 1, SenderID: role.ID, Sender: role.Name, Body: request.Body, Created: 1, State: 1, Assets: assets}}); e != nil {
			return nil, e
		}
		// Exact55 ordinary composer1463e2b1b adds100 after attachment cost.
		_, e = store.SendAssetMail(ctx, role.ID, request.Recipient, request.Body, key, uint32(time.Now().Unix()), postage, assets)
		if e != nil {
			return nil, e
		}
		updated, e := mailInventory(ctx, store, role.ID)
		if e != nil {
			return nil, e
		}
		return []entryPacket{{"mail_sent", 1, id, []byte{1}}, updated}, nil
	case 96:
		if len(plain) < 1 || len(plain) > 16 {
			return nil, fmt.Errorf("mail open envelope")
		}
		for _, v := range plain {
			if v != 0 {
				return nil, fmt.Errorf("saved/other mailbox page not implemented")
			}
		}
		mails, e := store.Mails(ctx, role.ID)
		if e != nil {
			return nil, e
		}
		body, e := gamewire.MailTextList(mails)
		if e != nil {
			return nil, e
		}
		return []entryPacket{{"mailbox_opened", 1, id, gamewire.MailOpen(len(mails))}, {"mailbox_text_list", 0, 97, body}}, nil
	case 134:
		ids, status, e := gamewire.DecodeMailState(plain)
		if e != nil {
			return nil, e
		}
		if e = store.ChangeTextMailState(ctx, role.ID, ids, status); e != nil {
			return nil, e
		}
		return []entryPacket{{"mail_state_committed", 1, id, gamewire.MailStateAck(ids, status)}}, nil
	case 95:
		category, ids, e := gamewire.DecodeMailClaim(plain)
		if e != nil {
			return nil, e
		}
		if e = store.ClaimMailAssets(ctx, role.ID, ids); e != nil {
			return nil, e
		}
		updated, e := mailInventory(ctx, store, role.ID)
		if e != nil {
			return nil, e
		}
		mails, e := store.Mails(ctx, role.ID)
		if e != nil {
			return nil, e
		}
		list, e := gamewire.MailTextList(mails)
		if e != nil {
			return nil, e
		}
		items, e := store.Items(ctx, role.ID)
		if e != nil {
			return nil, e
		}
		avatarRows := spaceRowsFor(items, 1)
		return []entryPacket{{"mail_assets_claimed", 1, 95, gamewire.MailClaimAck(category, ids)}, updated, {"mail_avatar_inventory_restored", 0, 13, gamewire.AvatarInventoryList(0, avatarRows)}, {"mailbox_list_after_claim", 0, 97, list}}, nil
	}
	return nil, fmt.Errorf("unknown mail operation")
}
