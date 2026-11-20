# S4 客户端对 op4 进城 6 个包的期望（解包文件实证）

调查日期：2026-11-20 晚。方法：S4 解包客户端 `DNF_unpacked.exe` 反汇编，
处理函数 RVA 来自运行中客户端的真实 handler 表
（`analysis/current-client-handlers.json`，2512 个 handler）。
只读，不改客户端/服务端任何文件。

## 1. Handler RVA（运行中客户端实测）

| 包 | 方向 | Handler RVA | 说明 |
|---|---|---|---|
| op2 USERINFO | S2C noti | 0x3363330 | subtype 分发器 |
| op2 subtype-0 行读取 | — | 0x336a3a0 | 每行一个角色 |
| op2 subtype-1 | — | 0x336391e | subtype==1 分支 |
| op2 subtype-2 | — | 0x3363530 | roster |
| op23 USER_AREA | S2C noti | 0x3094400 | TownEnter |
| op24 AREA_USERS | S2C noti | 0x3082380 | TownRoster |
| op124 ENTER_GAMEWORLD_COMPLETE | S2C noti | 0x30874e0 | 收到 op37 后的回复 |
| op1367 | S2C noti | 0x308e2a0 | TownPhase（CSV 里没有 1367，名字只来自反编译树）|
| op37 FINISH_LOADING | C2S cmd | 0x2fe2c50 | 客户端发送函数 |
| op29 START_MAP | S2C noti | 0x3044e50 | |
| op27 ENTER_SELECT_DUNGEON | S2C noti | 0x3088b20 | |

另：CSV 核实 op120=REQUEST_BLACKLIST（不是 scene-ready），op30=FINISH_LOADING（noti）。
Protocol.md 说 START_MAP=noti 34 是错的，CSV 说 29。

## 2. subtype-0 行读取（0x336a3a0，逐字节实证）

分发器（0x3363330）：读 subtype 字节；==0 时读 u16 count，循环每行读
group（1B）、channel（1B）进全局变量，然后调 0x336a3a0。
==2 走 0x3363530；==1 走 0x336391e。

行读取 0x336a3a0 按顺序从包里读：

1. **140 字节**（`0x4a05ae0`，edx=0x8c=140）→ 全局 rawProfile。内容不解析，
   只要求长度 140。
2. **u16**（`0x4a06620`）→ entity ID（serverId）。
3. 身份比对（group/channel/entity 是否为自己）——不消耗包字节。
4. **长度前缀字符串，最大 31 字节**（调 `0x4954440`，edx=0x1f=31）：
   先读 **u32 长度**（`0x4a05ac0`），若 0 < len < 31 再读 len 字节
   （`0x4a05ae0`），然后以 NUL 结尾，调 `0x49f7c20` 应用到 profile 对象。
   **这是角色名。**位置与 37.8 的 WriteDstr(名字) 完全一致。
5. **1 字节** B1 → [rbp-0x58]。
6. **1 字节** B2 → [rsp+0x60]；调 `0x3a77390` 把 B2 存进 [rsp+0x78]
   （该函数就是 `mov byte ptr [rcx], dl; ret`）。
   随后把 B2 拆开：低 4 位 → [rbp-0x54]，bit 4–6 → [rbp-0x50]。
   （B1、[rbp-0x54]、[rbp-0x50] 随后作为参数调 `0x414a080`。）
7. **1 字节** B3；调 `0x336dc40`（查表/校验，不读包）。
8. **1 字节** B4。
9. **1 字节** B5。
10. 调 `0x3365760`：先读 **1 字节外观行数**，行数>0 时循环读外观行。
11. **u32**；**1 字节**；**1 字节**；**1 字节**。
12. 调 `0x33662d0`：先读 **8 字节**（`0x4a05ae0`，edx=8），首 u32 存入对象 +0x114。
13. 继续（0x336a912 起）：u32、u32、1 字节、u32、u32、1 字节、1 字节、
    u32、u32、1 字节、1 字节、1 字节、1 字节+u32、u32……（函数未读完，
    尾部字段很多，均以 0 为安全默认值可解析）。

**一句话：entity ID 之后，客户端先读 [u32 长度][名字]，再读 job/转职/等级等字节。
重写版 SelfProfilePacket.cs 在这个位置没有写名字。**

## 3. subtype-1（Type1，0x336391e → 0x3368d40）

subtype==1：读 u16 count，循环每行读 group（1B）、channel（1B），调 0x3368d40 读记录。
记录读取 0x3368d40 开头：
- 读 **21 字节**（edx=0x15）→ 与 Type1Packet.cs 的 21 个 0 字节一致。
- 读 **u16** → serverId，与 [26:28] 一致。
之后继续读 u32/u16/字节（exp、stat89、装备、技能等），与 37.8 顺序一致；
零 count（无装备、无技能）按 count 循环 0 次，可解析。

## 4. op23 TownEnter（0x3094400）

按顺序读 13 字节：u16、u32、u8、u16、u16、u8、u8。
对应 TownEnter 16B：[0:2]=1（u16）、[2:6]=townId（u32）、[6]=area（u8）、
[7:9]=X（u16）、[9:11]=Y（u16）、[11]=1（u8）、[12]=0（u8）。**格式一致。**
之后把 townId 与 `0x22735e0` 返回值、area 与 `0x48f6750` 返回值比较，
不等走另一条分支（仍建对象，但可能是换场景路径）；最后把字段存入全局，
调 `0x397fa70`（r8d=0x12）建玩家对象。
值验证：`tutorialflow.etc`（客户端 PVF）写明新手流程 [go town] town=38、
area=0、startPos=(1677,222)——与服务端发的 38/0、1677、222 一致。

## 5. op24 TownRoster（0x3082380）

先过状态门（`0x3601800` 返回值==5 或 `0x3ac2980` 非零则跳过），
然后读 **u32**（townId）+ **1 字节**（count），再循环读每人行。
TownRoster 的头（townId u16 + 2 个 0 + count u8 + 1）读出来 u32=38、
count 正确。**头格式一致。**每人 9 字节行的内部读法未逐字节核对，
但单人场景下风险低。

## 6. op1367 TownPhase（0x308e2a0）

函数只有约 0x38 字节：读 **一个 u32**（`0x4a05ac0`），取单例调 `0x49021e0`，
其余不管。TownPhase 16B（u32 townId=40 + 12 个 0）**格式一致**，
40 这个值沿用 HF/11-16。

## 7. ACK4（SelectCharacterReply.cs）

已与 Codex 的 5 份样本逐字节对过布局，一致（229B 体，30 条记录后 20 字节 0，
townId [222:226]，area [226]，tutorialComplete [227]，31/0 [228]）。
本次未在客户端里重复核对，视为已验证。

## 8. 逐项对照（重写版 4 个 builder）

| 包 | 对照结果 |
|---|---|
| ACK4（SelectCharacterReply.cs） | ✅ 与 5 份样本逐字节一致 |
| subtype-0（SelfProfilePacket.cs） | ❌ **缺 [u32 长度][角色名]**：entity ID 后客户端读长度前缀字符串（最大 31），重写版直接写 job/转职/等级。`characterName` 参数是死代码，从未写入。 |
| subtype-0 140 字节字段块 | ✅ 长度 140，客户端原样复制不解析 |
| subtype-0 尾部 140 字节 | ⚠️ 客户端在外观行后读大量尾部字段（u32/字节/8 字节……），140 字节长度足够覆盖，但各字段取值未逐一核对；多为 0，安全 |
| subtype-1（Type1Packet.cs） | ✅ 开头 21 字节 + u16 serverId 一致；零装备/零技能按 count 解析 |
| TownPhase op1367 | ✅ 读一个 u32，值 40 沿用 HF/11-16 |
| op23 TownEnter | ✅ 13 字节读法与 16B 体一致；值 38/0、1677、222 与 tutorialflow.etc 一致 |
| op24 TownRoster | ✅ 头（u32 townId + count）一致；每人 9B 行未逐字节核对 |

## 9. 最可能的原因（卡在选角界面）

**subtype-0 缺角色名字段。**以角色 "test" 为例，重写版在 entity ID 后写
job=0、grow=5、level=1、0、0，客户端却先读 u32 名字长度：
`00 05 01 00`（LE）= 67328 ≥ 31，字符串被跳过，只消耗 4 字节。
之后 B1/B2/等级/外观行数/尾部字段全部错位 4 字节：
B1 读到第 2 个 0，B2 读到外观行数 0，等级相关字段读到尾部 0。
客户端拿到的 job/转职/等级是垃圾值（等级 0），无法构造出有效的玩家对象，
城镇场景永远加载不完 → 客户端永远不发 op37（FINISH_LOADING）
→ 画面停在选角界面。网络层仍能继续（op15/op16 发地下城）是因为那是
tutorialComplete=false 触发的另一条流程，与画面切换无关。

**修复方向（只汇报，不改代码）：**
SelfProfilePacket.cs 在 `w.Write(serverId)` 之后、写 job 之前，
补写 `[u32 长度][GBK 角色名]`（与 37.8 WriteDstr 相同写法），
用掉已有的 `characterName` 参数。文件头注释
"There is no length-prefixed character name between entity ID and job" 是错的，
与反汇编矛盾，应一并修正。

## 10. 对之前 worker 结论的纠正

worker 称"客户端在固定字段和角色标识后直接读职业、转职，组包插入
'名字长度＋名字' 导致错位"——**方向反了**。反汇编证明客户端在 entity ID 后
确实读长度前缀字符串（0x4954440，u32 长度 + 最大 31 字节），
是重写版**漏写**了名字，不是多写了名字。
该结论适用于 37.8 系编码器（UserInfoSubtype0Builder.cs 的 WriteDstr），
不适用于重写版 SelfProfilePacket.cs（它根本没写名字）。
另：PC 服务端未重启（仍是 PID 43832，23:08 的构建），worker 的改动
即使存在也没有部署生效。
