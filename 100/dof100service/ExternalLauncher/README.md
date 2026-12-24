# 外网服登录器（源码）

这是外网服独立登录器的界面与源码副本，方便在 Gitee 维护登录器样式。

已从源码中移除本机环境信息：

- 服务器地址默认值已留空，运行前请在登录器设置中填写自己的服务器。
- 客户端目录默认值已留空。
- 更新检查与界面配置地址使用 `example.invalid` 占位，请在自行部署前改成自己的地址。
- 更新工具使用的本地配置目录改名为 `%USERPROFILE%\.dnf100-updater`；签名私钥、七牛密钥、玩家配置、截图、日志和编译产物均不在仓库里。

## 编译

```powershell
dotnet build DnfLoginCore/DnfLoginCore.csproj -c Release
```

`Publisher` 只负责把配置发布到更新服务器；需要在本机 `%USERPROFILE%\.dnf100-updater` 放置 `qiniu.json` 和 `update_key.xml`，然后：

```powershell
dotnet run --project Publisher -c Release -- ui ui.json
```

请勿把这两个凭据文件提交到仓库。
