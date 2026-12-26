package adminweb

import (
	"dnflocal/internal/catalog"
	"strings"
)

// Computed from immutable PVF columns; the old catalog's mail_reason is only
// a historical restriction, not permanent authorization to reject equipment.
func mailEligibility(v *Item) {
	prior := v.MailReason
	v.MailReason = ""
	if v.Expires != "" || strings.Contains(prior, "限时") {
		v.MailReason = "PVF限定有效期：需要完整有效期实例支持"
		return
	}
	if v.Stackable {
		if _, _, ok := catalog.StackableSlotRange(v.Kind); !ok {
			v.MailReason = "特殊背包栏位未适配"
		}
		return
	}
	if strings.Contains(v.Kind, "avatar") {
		switch v.Kind {
		case "[hat avatar]", "[hair avatar]", "[face avatar]", "[coat avatar]", "[pants avatar]", "[shoes avatar]", "[breast avatar]", "[waist avatar]", "[skin avatar]", "[aurora avatar]", "[weapon avatar]", "[aura skin avatar]":
			return
		}
	}
	switch v.Kind {
	case "[weapon]", "[title name]", "[coat]", "[shoulder]", "[pants]", "[shoes]", "[waist]", "[amulet]", "[wrist]", "[ring]", "[support]", "[magic stone]", "[earring]":
		return
	}
	v.MailReason = "特殊容器物品的领取位置未适配"
}
func maxMailCount(v Item) uint32 {
	if !v.Stackable {
		return 100
	}
	if v.StackLimit > 0 {
		return v.StackLimit
	}
	return 2147483647
}
