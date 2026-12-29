package adminweb

import "testing"

func TestExpandedMailEligibilityDoesNotEraseLifetimeRules(t *testing.T) {
	for _, v := range []Item{{Kind: "[weapon]", MailReason: "装备/时装附件领取协议尚未开放"}, {Kind: "[weapon avatar]", MailReason: "装备/时装附件领取协议尚未开放"}, {Kind: "[material]", Stackable: true, MailReason: "PVF未给出堆叠上限"}} {
		mailEligibility(&v)
		if v.MailReason != "" {
			t.Fatal(v)
		}
	}
	for _, v := range []Item{{Kind: "[weapon]", Expires: "2026-09-10 06:00:00"}, {Kind: "[etc]", Stackable: true, MailReason: "限时道具：实例有效期尚未适配"}, {Kind: "[creature]"}} {
		mailEligibility(&v)
		if v.MailReason == "" {
			t.Fatal("unsafe route silently opened", v)
		}
	}
}
