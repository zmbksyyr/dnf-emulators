# 背包设计图制作

`LocalPvfItemTemplates.PrepareDrawings` 启动时扫描本版原生 stackable 索引，以物品类型、材料、产物和技能要求分流。普通制作与原位继承共用 `LocalDrawingCraft`。购买时的 `[need material]` 不计入制作费用。旧商店档案只补充材料等物品定义，不把档案中的旧活动图纸添加到制作入口。

## 从配方到结算

1. 当前格式使用 `[input item]`、`[output item]`、`[fail output]` 的编号和数量对。旧格式 `[int data]` 依次给出材料、产物和技能的对数及数据。允许输入中的零数量占位，仍须至少一项有效原料。材料编号 0 表示金币。附魔、副职业、已禁用内容和过期活动不进入背包执行器。
2. 根据角色等级、职业和 `[minimum itemmaking level]` 校验制作资格。各品类的经验独立存入角色资料，按 `etc/itemmakingskill.etc` 的经验和角色等级双门槛取级。成功并且等级差小于表中上限才增长经验。只核实了服务端的经验变更和重登保存。
3. 同种费用先合并，按背包槽位稳定扣除，检查共享材料位、锁定、期限和金币。图纸的槽位必须与请求一致。C25 未发送供体槽位，相同模板有多件可混淆的装备时拒绝，避免选错。
4. 普通配方校验成功和失败两种结果的容量后才按万分比抽取。带 `[remodel random]` 的配方读取改造权重。继承类保留原 UID、槽位、打造与来源，按保孔标记保护已有徽章。概率失败保留原装备，按表返还其余道具。存档事务再次校验继承所用配方、原 UID、投点和完整变更。
5. 失败不扣和概率失败扣料分别提示。N86 按本次实际装备消耗、产物和广播标记选取。服务端不会因设计图编号直接发奖。

## 检查与边界

在项目根目录运行以下命令。脚本使用与服务端相同的配方目录，默认允许商店材料补全，`-Strict` 仅使用原生索引。Cost 和 Refund 列的每项表示物品编号乘数量，Rate 分母为 10000。Donor 列单列原位继承的供体。

```powershell
dotnet build Server/tests/Serve100.Tests/Serve100.Tests.csproj -c Release --no-restore -m:1
pwsh -NoProfile -File Tool/Measure-CraftRecipes.ps1 -Output Work/drawing-catalog.csv
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --evidence-root dist/Server/Data/Pvf --case 'C25 ' --case 'Lost Land chest actual PVF' --case 'Lost Land shops bind' --case 'Lost Land TCP Joann'
```

`ordinary` 与 `inherit` 分别表示普通和继承配方。其余状态用于定位未进入直接制作的原因。缺少原装备、缺少物品定义、需要特殊物品栏、装备堆叠数量异常时保留背包。带技能要求的配方被分流不代表所有旧技能现已开放。解放券使用另一种动作和材料结构，不以 C25 执行。对有制作等级要求的图纸，服务端验证未证明客户端会即时更新等级显示。
