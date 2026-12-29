package gamewire

import "encoding/binary"

// PersonalVaultSpace 是客户端物品列表/移动里的个人金库容器号。
//
// 取证(本机 CN DNF.exe 55.9.19.0,静态):NOTI13 处理器 0x14572d5c0 在
// 0x14572d62f 把读到的 u8 列表号与 2 比较,命中即金库容器。
const PersonalVaultSpace byte = 2

// PersonalVault 是个人金库(空间 2)在 NOTI13 里的列表体:
//
//	u8 空间号(2) + u16 容量 + u16 条数 + 每条记录
//
// 读序取证(本机 CN 55.9.19.0,静态):0x14572d5c0 命中空间 2 后
// 0x14572d63f 读一个 u16 交给 0x146d87c50 换算库存等级(表 0x14e58eff0,
// 首档 8 格 → 等级 1;等级 0 时 0x146d7d1f0 会索引到名字表之前),
// 0x14572d9b0 **无条件**再读一个 u16 作条数,0x14572db1e 起每条 212 字节。
//
// 行长度:0x14572db6e 的 `dec al / test al,0xfd` 只对列表号 1 与 3 成立
// (那两类行额外读一个 u32),所以空间 2 的行是**纯 212 字节**。
// 容量与存货都必须来自当前存档/配置,不在这里写死数字。
func PersonalVault(capacity uint16, rows []ItemRecord) []byte {
	b := []byte{PersonalVaultSpace}
	b = binary.LittleEndian.AppendUint16(b, capacity)
	b = binary.LittleEndian.AppendUint16(b, uint16(len(rows)))
	for _, r := range rows {
		b = append(b, r[:]...)
	}
	return b
}
