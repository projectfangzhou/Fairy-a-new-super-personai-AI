# Linux 端

这份文档说明 Linux 客户端是什么、复用了什么、验证到哪一步、哪些没做。

## 一句话

Linux 端是独立外壳（Avalonia 11），与 Windows 共用同一套纸与墨、同一个更新签名公钥；它是同一产品的第三个平台，不是另一个程序。

## 为什么是独立外壳

Windows 客户端是 WPF 应用，业务层与 `Application`/`Window` 深度耦合，没有可复用的无界面核心。硬把 WPF 迁到 Avalonia 会在一个版本里同时改两个平台的界面，风险远大于收益。所以 Linux 端选择：

- **界面自己写**（Avalonia，代码搭建，颜色全部取自共用的 `ThemeCatalog`）；
- **规则共用一份**（`PC/Services/Theme/ThemeCatalog.cs` 直接链接进 Linux 工程）；
- **更新验证共用一份**（`SignedUpdateManifest.cs` / `SignedUpdateService.cs` / `PinnedUpdateKey.cs`）。

## 代码在哪

| 文件 | 管什么 |
| --- | --- |
| `Linux/Program.cs` | 启动顺序：先定平台事实并写日志，没有图形会话就说明原因并以 2 退出，然后才起窗口。 |
| `Linux/LinuxPlatform.cs` | 已验证发行版清单、`/etc/os-release`、X11/Wayland 判定、屏幕操作开放条件、XDG 路径。 |
| `Linux/LinuxConfig.cs` | 配置读写（与桌面端同名字段），API key 加密存储。 |
| `Linux/SecretBox.cs` | AES-256-GCM + 0600 密钥文件；`ProtectionNote` 直接写在设置页上。 |
| `Linux/ChatTransport.cs` | OpenAI 兼容流式对话 + 上下文裁剪（最多 20 条）。 |
| `Linux/LocalDashboard.cs` | 回环上的迷你 HTTP 服务：只认 GET、要令牌、只回状态。 |
| `Linux/MainWindow.cs` | 窗口：对话、设置、纸/墨切换、更新检查。 |

## 为什么不只用 HttpListener

`System.Net.HttpListener` 依赖 Windows 的 HTTP Server API，在这台 Windows 构建机上实测连回环都报"句柄无效"。Linux 端因此用原始 TCP 套接字自己写最小的 HTTP/1.1（只有 GET/HEAD、固定 8 KiB 请求上限、逐连接关闭）。这条是实测结论，不是偏好。

## 已验证

`PC/Tests/Linux`（56 项）：发行版识别与"社区兼容"措辞、Wayland 下屏幕操作被拒绝且说清原因、无图形会话的判定、配置往返与坏文件隔离、密钥静态加密与截断失败、上下文上限、控制台的要令牌/只读/不含会话内容、主题与桌面端同源。

Linux 工程本身在 Windows 上编译通过（Avalonia 跨平台）。

## 实验性预览包（v3.0.0-alpha.2，2026-12-27）

- 发布物：`FairyAI-Linux-3.0.0-alpha.2-linux-x64.tar.gz`（38.7 MB，40,581,991 B，SHA-256 `4b8c52547ab8ad22bc6528257c79f8bab81ad37be6261324702bb5070883774f`），在 Windows 上用 `dotnet publish Linux/Linux.csproj -c Release -r linux-x64 --self-contained true` 交叉发布；归档含 216 个文件（自包含 .NET 8 运行时，Avalonia/Skia 原生库，`fairyai` apphost 与 `fairyai.sh`）。
- 下载：<https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/download/v3.0.0-alpha.2/FairyAI-Linux-3.0.0-alpha.2-linux-x64.tar.gz>；产品站下载区与发布中心 `/release/` 标注为「实验性」。
- 启动：解压后 `./fairyai.sh`；无 `DISPLAY` / `WAYLAND_DISPLAY` 时以退出码 2 结束并说明原因；需要 X11/XWayland 与 fontconfig、ICU、OpenSSL 等系统库。
- 静态检查：ELF 均为 x86-64、glibc ≥ 2.17；归档与原发布目录逐文件哈希一致。**没有在 Ubuntu/Debian 真机启动过**；窗口、字体/中文、输入法、Wayland、TLS、托盘均未运行期验证。
- 更新检查没有接通：Linux 端没有传 `updates.json` 目录，`Update.ManifestUrl` 未被引用；服务只比较 `WindowsVersion`，且默认配置目录与 Linux 的配置路径不同。不要对外说 Linux 更新已启用。

## 没有做 / 没有验证

- **没有在 Ubuntu/Debian 真机上跑过。** 窗口渲染、字体、托盘、系统通知、Wayland 下的窗口行为都没实测。
- **没有 `.deb`、AppImage 与安装器**，没有 `.desktop`、自启动、托盘常驻；预览包是 tar.gz。
- **屏幕操作没有实现**：`LinuxPlatform.ScreenAutomationRefusal` 只回答"能不能开放"，X11 下的实际注入没有写。
- **配对、LocalSend、Home Assistant、Fairy Code、主题包导入、账号入口**在 Linux 端都还没有。
- **气泡/看板入口**：本地控制台服务已实现，窗口里还没有打开它的按钮；`MainWindow` 的 `_dashboard` 字段未使用（编译警告）。
- 只验证了 OpenAI 兼容的文本对话；没有视觉、语音、本地模型。
- 版本口径：`Linux.csproj` 的 `<Version>` 与归档名已统一为 `3.0.0-alpha.2`（2026-12-27）。
