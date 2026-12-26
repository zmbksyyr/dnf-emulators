package main

import (
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/json"
	"os"
)

func main() {
	b, e := gamewire.MailTextList([]characters.Mail{{ID: 1, SenderID: 9, Sender: "Sender", Body: "测试邮件", Created: 1700000000, State: 1}, {ID: 1 << 40, SenderID: 10, Sender: "ca666", Body: "Second", Created: 1700000001, State: 2}})
	if e != nil {
		panic(e)
	}
	q, e := gamewire.MailRecipient(characters.Role{Name: "Receiver", Profession: 11, Growth: 5, Level: 16})
	if e != nil {
		panic(e)
	}
	asset, e := gamewire.MailTextList([]characters.Mail{{ID: 9, SenderID: 10, Sender: "Sender", Body: "Gold and stack", Created: 1700000000, State: 1, Assets: characters.MailAssets{Gold: 500, Items: []characters.MailAttachment{{Template: 3037, Count: 2, Kind: "[material]"}}}}})
	if e != nil {
		panic(e)
	}
	gear, e := gamewire.MailTextList([]characters.Mail{{ID: 11, SenderID: 10, Sender: "测试管理员", Body: "装备附件", Created: 1700000000, State: 1, Assets: characters.MailAssets{Items: []characters.MailAttachment{{Template: 101010373, Count: 2, Equipment: true, Durability: 45, Kind: "[weapon]"}}}}})
	if e != nil {
		panic(e)
	}
	avatar, e := gamewire.MailTextList([]characters.Mail{{ID: 12, SenderID: 10, Sender: "测试管理员", Body: "装扮附件", Created: 1700000000, State: 1, Assets: characters.MailAssets{Items: []characters.MailAttachment{{Template: 412600242, Count: 2, Equipment: true, Avatar: true, Kind: "[weapon avatar]"}}}}})
	if e != nil {
		panic(e)
	}
	if e = json.NewEncoder(os.Stdout).Encode(map[string][]byte{"list": b, "assets": asset, "gear": gear, "avatar": avatar, "claim": gamewire.MailClaimAck(0, []uint64{9, 1 << 40}), "query": q, "open": gamewire.MailOpen(2), "state": gamewire.MailStateAck([]uint64{1, 1 << 40}, 0)}); e != nil {
		panic(e)
	}
}
