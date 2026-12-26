# CMD20 整理（ENUM_CMDPACKET_SORT_ITEM）只读反汇编与协议结论

时间：2026-12-25（阶段4 C）
样本：`[workspace]\work\go-migrate-20261224\launcher\client-copy\DNF.exe`
大小：302,080,000 B
SHA256：`229A74B833CA033111E4941C5D884A1B710B93733DDB7A8DF77D6CA7CFACE1DA`
PE 基址 `0x140000000`；该文件 `.text` 的 raw offset 与 RVA 相同（file offset = RVA；VA = 0x140000000 + RVA）。

## 1. 注册与入站处理器

来源：`[workspace]\DNF台改逆向资源\太初之路客户端逆向\完成型收口-20261220\全量_命令与通知处理注册表_按ID去重.tsv`

```
CMD 20 0x14 1 cmd_reg_group1 sub_1450A7620 0x50a7620 handler_candidate 0 0x50b23b0
```

- CMD20 入站处理器：`sub_1450A7620`，RVA `0x50a7620`，注册在 `cmd_reg_group1`。
- 反编译/汇编证据：
  - `完成型收口-20261220\原始续读证据\全量反编译\cmd_sort_handler__50a7620.c`
  - 同目录 `cmd_sort_handler__50a7620.asm.txt`

## 2. 处理器实际行为（静态）

`cmd_sort_handler__50a7620.c`：

1. L74-104：初始化日志/异常框架，并构造 CodedInputStream，调用 `sub_14906ABD0(v61, v65)` 解析入站 protobuf 消息。
2. L105-148：解析结果不论成功与否，均只把 `ENUM_CMDPACKET_SORT_ITEM`（L109/L125）写入日志（`sub_1476AF4C0(..., 9030, ...)`，L148）。
3. L159-228：从解析结果取字段并格式化一条字符串日志（记录号 9039，L200）。
4. L229-254：按 `v14`（解析时取出的字段值，反编译尚未还原其结构字段名）的值分支，只额外写日志：
   - `2` → 日志记录 9068（L236）
   - `0x12` → 日志记录 9073（L243）
   - `0x13` → 日志记录 9079（L250）
   - 其它值 → 无动作
5. L149-157、L255-260：仅异常/清理路径与返回。

**结论：**

- 入站 CMD20 在客户端只解析并记日志，**没有**背包重排、内存槽位更新、保存或刷新 UI 的逻辑。
- 该处理器**没有**回发任何包的分支（不是“回同号 CMD20 应答”的命令处理器），所以服务端不需要回 CMD20 应答。
- 服务端在真正重排并持久化后，应主动推送 **NOTI13（主背包快照）** 让客户端画面收敛到数据库真相；这对应实现中的 `send(0, 13, gamewire.MainInventorySnapshot(items, gold))`。

## 3. 明文结构与 `a` 字段

从阶段3两次真实抓包解出（`fixtures-module02\04-券移动整理\`）：

- `request-49-id-20.bin.decrypted`：768 B = 384 × u16
  - `u16[0] = 768`（0x0300）
  - `u16[1] = 380`
  - `u16[2..381] = p[oldSlot] -> newSlot`，`p[122]=131, p[131]=122`，其余恒等
  - `u16[382]=u16[383]=0`
- `request-124-id-20.bin.decrypted`：768 B = 384 × u16
  - `u16[0] = 512`（0x0200）
  - `u16[1] = 380`
  - `p[66]=83, p[67]=71, p[68]=66, p[69]=67, p[70]=68, p[71]=69, p[83]=70`，其余恒等（含 65 不变）
  - `u16[382]=u16[383]=0`

`a` 字段含义：

- 两次样本的取值分别为 `768 = 0x0300`、`512 = 0x0200`，只差 bit8/bit9 两个标志位；推测与整理方式/排序模式位有关。
- 在 DNF.exe 已收口的反汇编资料中**未定位到发送侧构造该字段的分支**，因此不能证实具体位含义，不能假称已还原。
- 本阶段服务端实现按“客户端排序模式/保留字段”接收：`DecodeBagSort` 不限制 `a` 的取值，但严格校验 `count==380`、`p` 为 `0..379` 的双射、尾部两个 u16 为 0；排序结果只依赖 `p`，不依赖 `a`。若后续找到发送侧，再把 `a` 映射成具体模式名。

## 4. 服务端实现对应关系（阶段4 C）

- `internal/gamewire/bag_sort.go`
  - `BagSortSlots = 380`、`BagSortPlainBytes = 768`
  - `DecodeBagSort(plain []byte)`：长度 768、`u16[1]==380`、置换双射、`u16[382]==0 && u16[383]==0`
- `internal/characters/bag_sort.go`
  - `SortStackableByPermutation(ctx, role, p [380]uint16)`：单事务，按 `p[oldSlot]=newSlot` 只改 `stackable_items.slot`，保留 `template/quantity`；使用负临时槽避免 `(character_id,slot)` 唯一键冲突；校验目标槽不被未移动的 `stackable_items` 或背包 `items(space=0)` 占用；同步 `stackable_pickups.slot`。
- `cmd/channelprobe/main.go`
  - `frame.ID == 20` 分支：解码 → 调用排序事务 → 重新读取 `Items/Gold` → `NOTI13` 推送主背包快照 → 记录 `bag_sort_ok` 事件（含 `a/count/rows_moved/moved/refresh=noti13-main-inventory`）。
  - 解码或事务失败记录 `bag_sort_rejected`，不改库。

## 5. 测试与限制

- 单测覆盖两份真实明文（`internal/gamewire/testdata/cmd20-request-49.decrypted.bin`、`cmd20-request-124.decrypted.bin`）以及短包、count 错、重复、缺槽、尾部非 0 等非法输入；字符事务单测覆盖 122↔131、request-124 cycle 且 65:1286 不动、空库/仅 65 不动、非法置换拒绝且 DB 不变。
- 静态仅证明客户端收到 CMD20 不做重排；实机点击整理后画面是否随 NOTI13 立即刷新，以阶段4实机记录为准。
- 2C 破坏/降级流程不在本阶段范围，未验。