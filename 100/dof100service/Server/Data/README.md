# 配套服务端资源

Git 提供频道脚本、sk.dat、资源解码配置、智能队友地图映射和配套 PVF 指纹。首次运行前，将与客户端一致的 PVF 放到 `Server/Data/Pvf/Script.pvf`。服务端只读这些输入，支持自行修改 PVF。

| 文件 | 用途 | Git提供 |
| --- | --- | --- |
| channel_info.etc | 频道请求使用的匹配脚本 | 是 |
| Pvf/Script.pvf | 与客户端一致的职业模板、区域等定义 | 否，本地只读输入 |
| Pvf/sk.dat | 此封装PVF的配套文件 | 是 |
| Pvf/Client100Profile.json | 此封装 PVF 的读取配置 | 是 |
| Pvf/CompanionMaps.json | 智能队友的地图别名和首个空闲 AIC 槽位 | 是 |
| Pvf/CompanionMaps.json.sha256 | 生成映射时使用的 Script.pvf 的 SHA256 | 是 |
| resource-manifest.json | 六个输入的大小、SHA256 和 IncludedInGit 标记 | 是 |

从仓库根运行 [CHECK_RESOURCES.bat](../../Tool/Commands/CHECK_RESOURCES.bat) 可核对必需资源和智能队友指纹。预检默认允许本地 PVF 与参考版本不同。若配置了 `Resources:PvfSha256` 或客户端目录，还会检查指定指纹或客户端文件是否与服务端一致。配置路径见 [Setup](../../Docs/Setup.md)。

城镇假人、邀请、随行使用原有 PVF 即可。队友副本出战需要客户端和服务端使用含队友资源的同版 PVF。两份 `CompanionMaps` 文件应放在启用的 PVF 旁边。缺少文件或指纹不符时，预检会发出警告，基础服务仍可启动。自建资源要一起部署生成的 PVF、映射和指纹，不能只改指纹。更换后重启服务端和客户端。

Git 仅跟踪清单中 `IncludedInGit=true` 的五个运行资源。禁止强制加入 Script.pvf、客户端 EXE/DLL、NPK、其他密钥、抓包、转储、玩家库或本机配置。自建资源请使用独立的配置路径，保留仓库里的默认文件及清单。

资源来源和许可状态见[配套资源说明](../../Docs/BundledResources.md)与[第三方通知](../../THIRD_PARTY_NOTICES.md)。
