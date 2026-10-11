# 测试与结果身份

## 公共检查

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat --suite basic
python .\Tool\Check-PublicSource.py --root .
```

basic本身不依赖真实客户端/PVF/profile/原始抓包；本次完整仓库已包含普通启动资源，basic仍不读取它们。basic使用独立合成协议向量、合成资源、动态回环TCP和临时SQLite。构建要求0warning/0error；合成结果不证明真实客户端UI。

任务修改前保存Check基线，完成后复用原基线：

```powershell
.\Tool\Commands\BUILD.bat -Mode Check -CaptureBaseline -TaskBaseline Work/CodeCheck/my-task.json
.\Tool\Commands\BUILD.bat -Mode Check -TaskBaseline Work/CodeCheck/my-task.json
```

本候选Check记录差异并运行公共边界扫描与完整basic，不依赖旧工程的检查工具。Python3用于这个边界扫描；普通BUILD/basic不需要Python。生成器重新生成样本另需cryptography。

## 外部兼容

普通启动资源已按Setup随仓库配齐；研究专项所需额外输入按Setup准备。原始证据以冻结33文件manifest验证，不随源码发布，也不回退合成样本。

```powershell
.\Tool\Commands\PRECHECK_INPUTS.bat --evidence-root '<实际原始证据目录>'
.\Tool\Commands\TEST.bat --suite full --evidence-root '<实际原始证据目录>'
```

full读取实际资源；只有显式提供--evidence-root才加入原始回放与冻结输入用例。完整原始兼容验收必须使用上面的完整命令，未提供证据不能声称原始回放已通过。预检是输入与资源检查，不启动Host或客户端，不证明UI。

## 用例影响

规则改动验证允许/拒绝和不变量；存储改动验证回滚、未知提交、发送失败恢复、升级和旧owner；跨模块改动验证共同事务；协议改动验证独立字节、真实TCP和消费者；涉及其他模块时补组合流程。

低影响文档修改使用链接/路径检查，不机械复制实现测试。实际执行报告位于Server/Next/artifacts/test-results，绑定当前提交、源码摘要、BuildId和程序集哈希，输出不提交。

## UI、平台与审阅

客户端实际版本、步骤、画面/数值和对应帧单独记录；NOT_OBSERVED不填PASS。Sent和模拟请求不能替代客户端观察。内部无UI功能说明NOT_APPLICABLE理由。

当前包的本机执行结果在外层交付收据。远端CI、Linux运行与自动AI审阅均未执行。平台文件只提供任务模板，AGENTS不等于自动审阅服务。

CHECK.bat编排公开文件/Markdown链接扫描、构建与basic，另需Python3。当前C#测试套件为basic/portable/full。交付收据应注明实际代码基线、文档变化、被测快照和命令；历史报告只证明其绑定身份，不自动覆盖后续改动。原包的 Checks 仅为历史交付清单，现已归档到本机忽略目录 Work/S9EntryCleanup/PreviousPackage；后续应生成绑定当前源码的构建身份和报告。
