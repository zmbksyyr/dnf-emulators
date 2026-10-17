# 洞察之眼原生协议

当前代码实现有界包体读取和编码，资源准备在监听前执行；专属频道、组队、生命周期与周期奖励仍待接线。编码器不是已开放路由或游戏内验收证明，不能据此把复活圣殿列为完整支持。业务和资源范围见[副本模块](../Modules/Dungeon.md#洞察之眼资源与接入边界)。

## 目标与证据

匹配客户端SHA256为`AF04467894364A0224C6CB9ADC4C1A89663E6DCC9191C813A067B46A6CB4507E`，首选基址`0x140000000`。下列地址均为RVA；实现为[LocalOculusPackets](../../Server/src/Serve100.Protocol/LocalOculusPackets.cs)。它返回解码后的应用包体，帧、加密和CRC继续属于既有PacketCodec。

定向REA6.4.0／Ghidra12.1.4实际成功，使用保留原RVA和原始字节的小型合成PE切片；完整函数范围、输入摘要、切片映射、原始汇编与成功输出保存在仓库外研究目录。24处核心及8处补充机器码已回读原映像匹配。一次后续状态分析超时保留为失败材料，状态结论使用此前成功输出与原始汇编；没有把工具环境检查当成反编译结果。这些是静态证据，客户端UI为NOT_OBSERVED。

## 客户端请求

| class1/C2S | 完整包体 | 原生发送依据 |
|---|---|---|
| 12，创建队伍 | `U8 titleStyleRaw / U8 headerRaw / U32 N / titleBytes[N] / U8 modeDerivedRaw / U32 dungeonIndex / U8 difficulty / U16 detailRaw6 / U8 detailRaw8 / U8 semiRaidType / U16 semiRaidMode / U8 optionsRaw`，共19+N字节 | 专用窗口022B0A50；022B0DA8构造12，022B0E92发送 |
| 1735，失败请求 | 空体 | 007834F0～00783505；manager+8限制重复发送 |
| 1736，开始请求 | 空体 | 025D46A6～025D46BB；模式来自当前队伍，不在请求中重复发送 |

专用创建窗口观测为semiRaidType6、dungeonIndex0、difficulty5、两个detailRaw为0；modeDerivedRaw在mode2为1，其余分支为4。这些观测值由业务层核对，读取器保留全部raw字段和原始标题字节，严格拒绝截断、伪造长度或额外尾。标题文本转换不由Protocol猜测。C12标题的长度和字节不能直接复制为N9标题。

033CCE80经033CCFB1注册ACK12消费者033C2160；消费者成功标志非零时直接返回，失败交现有错误处理。通用ACK框架复用既有依据，ACK本身不建立Oculus模式或队伍状态。

## 专属通知

class0注册由025C9E10加载Oculus资源后安装，经03A40B60进入通知表。

| 通知 | 完整包体 | 消费与已证用途 |
|---|---|---|
| 1769 | 三组各7个有符号字节，再1个qualificationRaw，共22B | 025CADA0一次读取22B并复制至manager+3D0；前两组分别为按mode0～6索引的每日、每周已用入场数，第三组仍为raw |
| 1770 | 60格，按Y0～5、X0～9行序，每格`U8 stateRaw / U32 monsterIndex / U8 flagRaw`，共360B | 025CABF0；没有数组长度或可省略的空格 |
| 1771 | `U32 state / U32 resultSubtypeRaw / U8 prayerProgress / U8 totalReviveCoins / U8 usedReviveCoins / U32 resultValueRaw`，共15B | 025CAE70；byte8是仪式进度，非楼层；结果尾的单位仍待证 |

每日getter025CF920、每周getter025CF8E0按资源上限减去有符号已用数；第三组结构上与每周Boss奖励相邻，但直接业务语义仍未证实。不能把它改名为已确认的Boss奖励计数，也不能由奖励共享ID推导所有入场数组跨模式共享。

1771的state1触发开始动画，state2用于进行中；state3/subtype1为成功，state5/subtype2为失败，state4关闭或复位；不把未知子类型归并为成功。025D8590使用PVF50／70／90阈值显示仪式警告；025CF5E0按总币减已用币计算剩余。

## N9队伍与身份

0341DB33～0341DB41注册class0/9消费者03407020。当前编码器仅实现独立核对过的完整70B分支：一条kind0记录、同本地身份、slot0一个已知UID成员、无辅助成员／U16对／附加成员元数据。其他成员和外频道身份需要不同变长分支，不能填充假成员套用这个格式。

字段边界为：0处U16 recordCount、2处U16 headerWordRaw、4处U16 partyIndex、6／7处身份对、9处updateKind；16处U32 dungeonIndex、20处U8 difficulty、24处U8 semiRaidType、25处U16 semiRaidMode；40处U8 memberCount、41处U8 slot、42处U16 UID；54处辅助成员数、65处U32 pairCount、69处额外分支选择。其余raw均按实现显式输入，不赋予猜测业务名称或隐藏默认值。headerWord9999只被证明跳过匹配频道的一处修改，不称为自身队伍索引。

N1消费者033F47B0的033F533D／033F53A9将protobuf字段7／8写到全局0A235C60／0A235C70；解析器00158F40的00159278／001592DA确定字段号，对应GroupId／ChannelId。N9身份对须与其一致。现有本地N2投影使用0／0；后续接线保持N1／N2／N9同一身份政策，不能用频道类型63或账号UID替代。

N9写party+92为type6、party+94为mode后，03409FC1～03409FD2经007835A0在type63频道调025D3650／025CD010，建立Oculus资源模式。只发ACK12不足以触发这条链。

## 楼层及尚未确认的部分

025CEE80从当前房间坐标计算`floor = trunc(X/5) + 2*trunc(Y/3)`，对10×6非负坐标是四个5×3象限，随后025D2BB0更新楼层并触发下楼动画。1770使用同一坐标公式；1771没有单独楼层字段。实际过层还必须复验服务端当前run、资源warp和已提交战斗事实，解析出warp边本身不授予传送资格。

当前静态证据未确定cycle1奖励的周重置时刻、N1769第三数组的直接语义、N9多人／外身份完整投影，以及动态精英和奖励的完整运行链。原始PVF的每日入场、每周入场、每周Boss奖励和特殊翻牌上限属于不同规则，不能合并为一个普通每日计数或用1734替代专属通知。真实TCP、完整游戏内创建／入场／过层／失败／结算／领取仍需分别验证。
