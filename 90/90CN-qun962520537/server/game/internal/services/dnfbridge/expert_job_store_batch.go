package dnfbridge

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// Companion transports an explicit, finite selection from native 2C38840.
// Original five-byte requests remain unchanged. No time-based coalescing.
//
// 现场客户端补丁（测试客户端 ijl15.dll）的"全部分解(A)"
// 实际使用的是 BDP1 信封，而不是下面这段历史上实验用的 B23 信封：
//
//	"BDP1" | u16 ownerID | u16 count | count × { u16 slot, u8 list, u32 itemID }
//
// 现场证据（44.114，2026-11-26 11:47:54 / 11:48:17，char 12 自己的 Lv1 分解机）：
//
//	RECV type=235 body_len=64
//	body = 42 44 50 31 0c00 0800 (1d00 00 a7280000)(2000 00 0a393306)…
//	     = "BDP1" owner=12 count=8 槽 29/32/35/37/19/24/25/34
//	旧实现判 invalid player disjoint batch header ⇒ 回失败码 0x13(19)
//	⇒ 客户端原生提示"目前无法分解"；单件 5 字节 op235 不受影响。
//
// BDP1 与 B23 并存：B23 是更早的实验信封（可能仍有旧客户端在用），5 字节单件
// 路径完全不变。两条批量路径最终都归一到同一组 currentExpertJobStoreDisjointRequest
// 上，由同一个单事务逐件结算，因此校验/扣费/耐久/发奖口径一致。
func parseCurrentExpertJobStoreDisjointBatch(body []byte) ([]currentExpertJobStoreDisjointRequest, error) {
	if len(body) == 5 {
		request, err := parseCurrentExpertJobStoreDisjointRequest(body)
		if err != nil {
			return nil, err
		}
		return []currentExpertJobStoreDisjointRequest{request}, nil
	}
	if len(body) >= currentExpertJobStoreBatchBDP1HeaderSize && bytes.Equal(body[:4], []byte(currentExpertJobStoreBatchBDP1Marker)) {
		return parseCurrentExpertJobStoreDisjointBDP1Batch(body)
	}
	if len(body) < 12 || binary.LittleEndian.Uint16(body[2:4]) != math.MaxUint16 || !bytes.Equal(body[5:9], []byte{'B', '2', '3', 1}) {
		return nil, fmt.Errorf("invalid player disjoint batch header")
	}
	count := int(body[9])
	if count == 0 || count > currentDisjointBatchMaxItems || len(body) != 10+2*count {
		return nil, fmt.Errorf("invalid player disjoint batch count")
	}
	requests := make([]currentExpertJobStoreDisjointRequest, 0, count)
	seen := make(map[int16]bool, count)
	for i := 0; i < count; i++ {
		single := append([]byte(nil), body[:5]...)
		copy(single[2:4], body[10+2*i:12+2*i])
		request, err := parseCurrentExpertJobStoreDisjointRequest(single)
		if err != nil || seen[request.TargetSlot] {
			return nil, fmt.Errorf("invalid or duplicate player disjoint batch slot")
		}
		seen[request.TargetSlot] = true
		requests = append(requests, request)
	}
	return requests, nil
}

const (
	// currentExpertJobStoreBatchBDP1Marker 是现场客户端 op235 "全部分解"批量信封的
	// 4 字节标记（"BDP1"）。BDS1（"BDS1"）是同族补丁里的另一个标记，当前观测到的
	// 个人商店分解机请求恒为 BDP1，故只登记这一个。
	currentExpertJobStoreBatchBDP1Marker     = "BDP1"
	currentExpertJobStoreBatchBDP1HeaderSize = 8 // marker(4) + ownerID(2) + count(2)
	currentExpertJobStoreBatchBDP1EntrySize  = 7 // slot(2) + list(1) + itemID(4)
	// currentExpertJobStoreBatchMaxItems 是 op235 批量路径的件数上限。客户端补丁的
	// 选择上限是 127（与旧 StoreDisjointBatch 的 kBatchMaxItems 一致），主背包实际
	// 槽位数远小于此；B23 信封的 u8 件数仍受原 currentDisjointBatchMaxItems 约束。
	currentExpertJobStoreBatchMaxItems = 127
)

// parseCurrentExpertJobStoreDisjointBDP1Batch 严格解码 BDP1 批量体：
//
//	[0:4]   "BDP1"
//	[4:6]   u16 ownerID（门店主人 character id）
//	[6:8]   u16 count（1..127）
//	[8:]    count × { u16 slot, u8 list, u32 itemID }
//
// 长度必须精确等于 8+7×count；槽位必须为正、互不重复、list=主背包（0）、itemID 非 0。
// itemID 是客户端对"该槽位当时是什么物品"的断言，结算时会再与仓库实际物品比对
// （见 commitCurrentExpertJobStoreDisjointBatch 的 ExpectedItemID 校验），防止客户端
// 视图过期或伪造选择造成"扣错物品"。
func parseCurrentExpertJobStoreDisjointBDP1Batch(body []byte) ([]currentExpertJobStoreDisjointRequest, error) {
	if len(body) < currentExpertJobStoreBatchBDP1HeaderSize {
		return nil, fmt.Errorf("invalid player disjoint BDP1 header body=%d", len(body))
	}
	ownerID := binary.LittleEndian.Uint16(body[4:6])
	count := int(binary.LittleEndian.Uint16(body[6:8]))
	if ownerID == 0 || count < currentDisjointBatchMinItems || count > currentExpertJobStoreBatchMaxItems ||
		len(body) != currentExpertJobStoreBatchBDP1HeaderSize+count*currentExpertJobStoreBatchBDP1EntrySize {
		return nil, fmt.Errorf("invalid player disjoint BDP1 count owner=%d count=%d body=%d", ownerID, count, len(body))
	}
	requests := make([]currentExpertJobStoreDisjointRequest, 0, count)
	seen := make(map[int16]bool, count)
	for index := 0; index < count; index++ {
		offset := currentExpertJobStoreBatchBDP1HeaderSize + index*currentExpertJobStoreBatchBDP1EntrySize
		slot := int16(binary.LittleEndian.Uint16(body[offset : offset+2]))
		list := body[offset+2]
		itemID := binary.LittleEndian.Uint32(body[offset+3 : offset+7])
		if slot <= 0 || list != dnfrepo.MainInventoryListType || itemID == 0 || seen[slot] {
			return nil, fmt.Errorf("invalid or duplicate player disjoint BDP1 entry index=%d slot=%d list=%d item=%d", index, slot, list, itemID)
		}
		seen[slot] = true
		requests = append(requests, currentExpertJobStoreDisjointRequest{
			OwnerID: ownerID, TargetSlot: slot, TargetList: list, ExpectedItemID: itemID,
		})
	}
	return requests, nil
}

func mergeCurrentExpertJobBatchMaterial(materials *[]currentExpertJobExtractionMaterial, material currentExpertJobExtractionMaterial) error {
	for i := range *materials {
		entry := &(*materials)[i]
		if entry.Slot == material.Slot && entry.ItemID == material.ItemID {
			if uint64(entry.Count)+uint64(material.Count) > math.MaxUint32 {
				return fmt.Errorf("disjoint batch material overflow")
			}
			entry.Count += material.Count
			return nil
		}
	}
	if len(*materials) >= math.MaxUint8 {
		return fmt.Errorf("disjoint batch material rows overflow")
	}
	*materials = append(*materials, material)
	return nil
}
