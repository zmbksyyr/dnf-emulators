package gamewire

import (
	"encoding/binary"
	"golang.org/x/text/encoding/simplifiedchinese"
)

// CeraPurchaseAck 是 CMD64(ENUM_CMDPACKET_BUY_CERASHOP_ITEM)的成功应答体。
//
// 读取序来自本机隔离客户端 DNF.exe 55.9.19.0 的处理器 0x1456B6B20
// (fn-cmd64-recv.asm):下列读取全部位于 DL!=0 的成功分支入口,无条件执行。
//
//	u8              外层成功标志  ← 类 1 分发器先消费它,再作为 DL 传进处理器
//	u8              购买模式      ← 参考实现的普通购买固定发 0
//	u32 × 5         分类 / 商品号 / 三个计数字段
//	u16             奖励行数      ← 普通商品为 0
//	每行 u32 + u32  "商城购物奖励"赠品行
//	u32 × 3         尾部 ①②③(③ = 本次成交数量,见下)
//	u8              额外标志
//
// 三个关键结论(2026-09-17 定案):
//
//  1. 尾部 3 个 u32 + 1 个 u8 是**无条件读取**的,所以整包至少 37 字节
//     (1 分发 + 1 模式 + 20 + 2 + 0 行 + 12 + 1)。少 1 字节就让读包器下溢并触发 CMD217,
//     客户端于是停在"正在购买,请稍候"。
//  2. 尾部第 ③ 个 u32 是**本次成交数量**:处理器入口把它传给 0x140AC95E0(ctx, 商品号, -1, 数量),
//     由它按数量扣减/删除客户端购物车表项。数量对不上时表项留着,成功处理器末尾的
//     `cmp qword ptr [ctx+0x1420], 0`(表项数)判定"还有未结清项",直接跳过 E7C 等待窗的关闭
//     与 E77 结果窗的创建。这就是"回包收到了、弹窗却不消失"的成因。
//  3. 头部第 4/5 个字段与奖励行数保持 0:把本次数量写进头部计数字段(90CN 的记录)会让结果
//     对话框卡住;把购买物本身塞进"购物奖励"行也不是普通商品的真实形状 —— 普通商品由商品号
//     自己查商城目录显示,实际到账由随后的背包更新完成。
//
// 第 2 个字段是**分类下标**,不是商品号(2026-09-16 反汇编定案):
//
//   - `0x144F9A930(商城对象, 分区向量, 分类, 商品号)` 里,分类为 0..34 时按 `分类*3` 直接
//     寻址 24 字节步长的分区向量,为负值时退化成**全表扫描**(`test r8d,r8d; jns` 两条分支)。
//   - 分区向量就是商城对象里 35 个分类(`obj+0x5DE8`,元素 0x120 字节,比较 `[entry+0x10]`)。
//   - 之前把商品号填进这个字段,客户端拿 6 位数当下标寻址 -> 读到向量外 -> 0xC0000005 闪退
//     (2026-09-16 用户实测"购买完闪退了"的根因)。
//
// 所以这里显式传分类:`CeraCategoryAll`(-1)= 全表扫描,是 90CN 也用的安全值;拿到确切分类
// 下标时可以传真值(0..34),效果是只查那一个分区。
// 0x1456B7465 起的 u8 + 5×u32 属于 DL==0 的失败分支,成功购买不会读取,不得追加。
func CeraPurchaseAck(category int32, commodity, quantity uint32, rows []CeraRewardRow) []byte {
	// 外层成功标志(分发器消费)+ 购买模式(普通购买为 0)。
	b := []byte{1, 0}
	b = binary.LittleEndian.AppendUint32(b, uint32(category))
	b = binary.LittleEndian.AppendUint32(b, commodity)
	for i := 0; i < 3; i++ {
		b = binary.LittleEndian.AppendUint32(b, 0)
	}
	b = binary.LittleEndian.AppendUint16(b, uint16(len(rows)))
	for _, row := range rows {
		b = binary.LittleEndian.AppendUint32(b, row.ItemID)
		b = binary.LittleEndian.AppendUint32(b, row.Count)
	}
	// 尾部①②:未定位,保持 0;③:成交数量,客户端靠它结清购物车表项。
	b = binary.LittleEndian.AppendUint32(b, 0)
	b = binary.LittleEndian.AppendUint32(b, 0)
	b = binary.LittleEndian.AppendUint32(b, quantity)
	// 末位标志:客户端读不到该字段时默认 0xff(`mov byte ptr [rsp+0x48], 0xff`),
	// 显式给同一个值,免得"字段缺失"和"字段为 0"两种语义混在一起。
	b = append(b, 0xff)
	return b
}

// CeraCategoryAll 是应答里的"分类"取值:负数 = 客户端在 35 个分区里全表扫描。
// 见 CeraPurchaseAck 的取证注释。
const CeraCategoryAll int32 = -1

// CeraRewardRow 是购买结果里的一条奖励。
type CeraRewardRow struct {
	ItemID uint32
	Count  uint32
}

// CeraPurchaseWaitNotice 是 NOTI64(id 64 的通知处理器 0x14575FBB0)的正文:它读
// u8,u8,u8,u8,字符串,u32,u8,并把字符串写进公告控件。它曾用于排查购买等待窗;
// v79 已确认真正根因是 CMD64 成功正文漏了业务成功字节,正常购买流程不发送本通知。
//
// 两种文本编码都给出(GBK / UTF-16LE),客户端读宽字符串(`0x1471163F0`,wstr,cap=0x20),
// 发两份看哪份能让弹窗显示成我们的文字即可定案。
func CeraPurchaseWaitNotice(fields [4]byte, text string, wide bool) ([]byte, error) {
	payload := []byte(text)
	if wide {
		payload = payload[:0]
		for _, r := range text {
			if r > 0xFFFF {
				r = '?'
			}
			payload = binary.LittleEndian.AppendUint16(payload, uint16(r))
		}
	} else if gbk, err := simplifiedchinese.GBK.NewEncoder().Bytes([]byte(text)); err == nil {
		payload = gbk
	}
	b := append([]byte(nil), fields[0], fields[1], fields[2], fields[3])
	b = binary.LittleEndian.AppendUint32(b, uint32(len(payload)))
	b = append(b, payload...)
	b = binary.LittleEndian.AppendUint32(b, 0)
	return append(b, 0), nil
}

// CeraPurchaseFailure 是购买失败应答:首字节 0(90CN 的失败体同样以 0 开头),
// 后面按其形状给错误码与占位,保证客户端不会一直等。
func CeraPurchaseFailure() []byte {
	b := []byte{0, 4}
	b = binary.LittleEndian.AppendUint32(b, 0xffffffff)
	b = binary.LittleEndian.AppendUint32(b, 0xffffffff)
	for i := 0; i < 3; i++ {
		b = binary.LittleEndian.AppendUint32(b, 0)
	}
	return b
}
