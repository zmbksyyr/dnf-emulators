# 墨客 GM 控制台第三方说明

## 工作台来源

网页由 PurpleMagic 项目的 `gm-console` 改编，沿用 2026 年 12 月 23 日工作树的导航、玻璃主题、操作确认和同源管理接口。上游项目的 GNU GPL 第三版全文见 [LICENSE](./LICENSE)。本次改动包括墨客标识、本机 GMService 配置、深渊掉落和团本配置的 React 表单。发行时请保留对应源码、版权声明和适用许可。

## 页面资源

- [origin.css](./src/origin.css) 中的颜色、间距与悬浮布局参考 dforigin.online 的 90 版本页面，原样式资源名为 `experience-5d6569f05c04.css`。项目采用本地样式和资源。
- [背景图](./public/assets/dnf90-origin.webp) 来自上游工作台的本地资源。上游注明原图为 `dnf90-origin-a1f02622c24e-original.png`，游戏美术版权归 NEOPLE。由上游等比缩放并转换为 WebP。
- [墨客标识](./public/brand/moke-avatar.png) 来自项目随附的品牌素材。游戏美术、名称和标识的权利归各自权利人，发布方需确认相关素材的分发权限。

## 工程依赖

依赖版本、传递依赖和完整性值见 [package-lock.json](./package-lock.json)。本目录保留直接依赖随附的许可文本。

| 组件 | 许可文件 |
| --- | --- |
| React 与 React DOM | [React](./licenses/react.txt)、[React DOM](./licenses/react-dom.txt) |
| Lucide React 图标及其 Feather 部分 | [Lucide React](./licenses/lucide-react.txt) |
| Markdown 与 GFM | [react-markdown](./licenses/react-markdown.txt)、[remark-gfm](./licenses/remark-gfm.txt) |
| Vite 与 React 插件 | [Vite](./licenses/vite.txt)、[React 插件](./licenses/vitejs-plugin-react.txt) |
| TypeScript 与 React 类型声明 | [TypeScript](./licenses/typescript.txt)、[React 类型](./licenses/types-react.txt)、[React DOM 类型](./licenses/types-react-dom.txt) |

Windows 桌面程序的 WebView2 许可见[桌面端说明](../desktop/README.md)。