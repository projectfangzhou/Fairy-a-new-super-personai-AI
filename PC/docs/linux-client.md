# Linux 端

这份文档说明 Linux 客户端是什么、复用了什么、验证到哪一步、哪些没做。

## 一句话

Linux 端是独立外壳（Avalonia 11），与 Windows 共用同一套纸与墨、同一个更新签名公钥；它是同一产品的第三个平台，不是另一个程序。

## 为什么是独立外壳

Windows 客户端是 WPF 应用，业务层与 `Application`/`Window` 深度耦合，没有可复用的无界面核心。硬把 WPF 迁到 Avalonia 会在一个版本里同时改两个平台的界面，风险远大于收益。所以 Linux 端选择：

- **界面自己写**（Avalonia，代码搭建，颜色全部取自共用的 `ThemeCatalog`）；
- **规则共用一份**（`PC/Services/Theme/ThemeCatalog.cs` 直接链接进 Linux 工程）；
- **更新验证共用一份**（`SignedUpdateManifest.cs` / `SignedUpdateService.cs` / `UpdateDownloader.cs` / `UpdatePreferences.cs` / `PinnedUpdateKey.cs`）。

`SignedUpdateService` 的默认构造参数引用了 `UpdateInstaller.cs` 里的 `UpdateInstaller.TryLaunch` / `UpdateInstallPlan`，所以 Linux 工程也把它作为**编译依赖**链接进来。Linux 上 `TryStartInstall` 在非 Windows 分支直接拒绝，窗口也从不调用 `TryStartInstall` / `TryStartInstallOnExit`，因此那个启动 PowerShell 安装助手的代码在 Linux 包里不可达，不是 Linux 的安装路径。

## 代码在哪

| 文件 | 管什么 |
| --- | --- |
| `Linux/Program.cs` | 启动顺序：先定平台事实并写日志，没有图形会话就说明原因并以 2 退出，然后才起窗口。 |
| `Linux/LinuxPlatform.cs` | 已验证发行版清单、`/etc/os-release`、X11/Wayland 判定、屏幕操作开放条件、XDG 路径。 |
| `Linux/LinuxConfig.cs` | 配置读写（与桌面端同名字段），API key 加密存储。 |
| `Linux/SecretBox.cs` | AES-256-GCM + 0600 密钥文件；`ProtectionNote` 直接写在设置页上。 |
| `Linux/ChatTransport.cs` | OpenAI 兼容流式对话 + 上下文裁剪（最多 20 条）。 |
| `Linux/LocalDashboard.cs` | 回环上的迷你 HTTP 服务：只认 GET、要令牌、只回状态。 |
| `Linux/LinuxUpdate.cs` | 更新版本口径（技术 SemVer `ProductVersion.Technical`，显示名映射为“仙灵  alpha 3”）、XDG 目录、状态文案；不自己验签、不下载、不安装。 |
| `Linux/MainWindow.cs` | 窗口：对话、设置（含更新卡片）、纸/墨切换、自动/手动检查与下载暂存。 |
| `Linux/updates.json` | 与 `PC/Installer/updates.json` 逐字节相同（manifest_url + 公钥），构建/发布时复制到输出目录。 |

## 为什么不只用 HttpListener

`System.Net.HttpListener` 依赖 Windows 的 HTTP Server API，在这台 Windows 构建机上实测连回环都报"句柄无效"。Linux 端因此用原始 TCP 套接字自己写最小的 HTTP/1.1（只有 GET/HEAD、固定 8 KiB 请求上限、逐连接关闭）。这条是实测结论，不是偏好。

## 更新：检查 + 自动下载暂存，不自动安装

更新走共享的 `SignedUpdateService`：验签、清单防回滚、选择 `ubuntu` 发布条目、下载并核对 SHA-256 都在共享代码里；Linux 只补 XDG 路径、版本口径和界面。

- **版本口径**：更新比较用技术 SemVer `ProductVersion.Technical`（`3.0.0-alpha.3`），不是 `AssemblyVersion`（`3.0.0.0`，会把 alpha 清单当成比稳定 `3.0.0.0` 更旧），也不是对外显示名“仙灵  alpha 3”（无法比较）。`Linux.csproj` 的 `<Version>` 是 `3.0.0-alpha.3`，`<InformationalVersion>` 是显示名 `仙灵  alpha 3`（关闭 `+commit` 追加）；界面经 `ProductVersion.DisplayFor` 映射显示。
- **配置**：随包的 `updates.json` 与 `PC/Installer/updates.json` 逐字节相同（`manifest_url = https://projectark-fairy.de5.net/update-manifest.json` + 公钥），构建输出与 publish 目录都会带上；`~/.config/fairyai/updates.json` 可覆盖（可选）。配置里的公钥仍必须等于编译进程序的 `PinnedUpdateKey`。回滚状态写到 `~/.config/fairyai/updates-state.json`。旧配置里的 `Update.ManifestUrl`（曾指向不存在的 `/updates/linux.json`）保留字段仅兼容，**不参与检查**；默认值已改为真实清单地址。
- **开关**：`Update.CheckAutomatically`（默认开）控制自动检查并下载：启动检查一次，之后每 6 小时一次；发现新版本自动调用 `DownloadAsync()`。关闭后停止后续自动检查、取消正在进行的自动下载（未校验完的 `.part` 会被清掉），之后仍可在设置里手动「检查更新」「下载更新」；已就绪的归档不会被删除。自动更新偏好同时同步到共享服务的 `update-settings.json`。
- **暂存位置**：`~/.local/share/fairyai/updates/FairyAI-Linux-<版本>-linux-x64.tar.gz`；只有 SHA-256 与签名清单一致的归档才会被标记就绪，旧归档按 `FairyAI-Linux-*.tar.gz` 清理。
- **不自动安装**：不调用安装器、不解压、不覆盖、不运行下载的归档；`SignedUpdateService.TryStartInstall` 在 Linux 上直接拒绝并返回说明。就绪后状态栏与设置页显示归档路径，并写明「Linux 预览版不自动安装；退出后解压替换（或到发布中心手动下载）」。
- **界面**：主窗口状态栏显示 检查中 / 已是最新 / 发现新版本 / 下载中（百分比）/ 已就绪（路径）/ 下载失败 / 检查失败；设置页新增「更新」卡片（当前版本、自动检查并下载开关、检查更新、下载更新/重试下载、状态文案），并补了「返回对话」按钮（此前设置页替换整页后回不到对话）。失败会写 `fairy.log`，状态文案给出重试入口。

### 本版 alpha 3 包已包含这些改动

上面是当前源码状态。`FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz` 已随带 `updates.json` 并使用新的技术版本比较；更早的 alpha.2 归档没有 `updates.json`，不会自动检查。打包方式：`dotnet publish Linux/Linux.csproj -c Release -r linux-x64 --self-contained true` 后由现有 `pack.py` 把 publish 目录（含 `updates.json`）与启动脚本/README 一起放入 tar。

### 未在 Linux 上运行期验证

- 没有在 Ubuntu/Debian 真机启动过；更新检查的真实网络请求、TLS/证书、GitHub 302 重定向下载、`~/.local/share/fairyai/updates` 写入、状态栏/设置页更新 UI 渲染、退出后手动解压替换均**未实测**。
- 本机是 Windows 测试宿主，`SignedUpdateService` 的 Linux 分支（`OperatingSystem.IsLinux()` 选择 `ubuntu` 条目、暂存 `FairyAI-Linux-*.tar.gz`、`TryStartInstall` 拒绝文案）**无法在这里运行**；`PC/Tests/Linux` 覆盖的是版本选择、配置、目录、服务构造/偏好持久化与状态文案，共享服务其余逻辑由 `PC/Tests/SignedUpdates` 覆盖。
- 当前线上清单的 `ubuntu` 条目版本是 `3.0.0-alpha.3`，与本版相同，所以健康检查结果应是「已是最新版本（仙灵  alpha 3）。」，不会触发下载；要等清单发布更高版本后才会实际下载，该路径未在真机验证。

## 已验证

`PC/Tests/Linux`（121 项）：

- 原有 56 项：发行版识别与"社区兼容"措辞、Wayland 下屏幕操作被拒绝且说清原因、无图形会话的判定、配置往返与坏文件隔离、密钥静态加密与截断失败、上下文上限、控制台的要令牌/只读/不含会话内容、主题与桌面端同源。
- 更新检查：`3.0.0-alpha.1 < alpha.2 < alpha.3 < alpha.10 < beta.1 < stable` 比较、无法解析 fail closed、旧 `3.0.0.0` 口径确实发现不了更新；`Linux/updates.json` 与 `PC/Installer/updates.json` 逐字节一致且清单 URL/公钥与 `PinnedUpdateKey` 一致；仓库里 `site/update-manifest.json` 用固定公钥离线验签通过、含 `ubuntu` 条目、资产名与暂存名 `FairyAI-Linux-<版本>-linux-x64.tar.gz` 一致（不访问线上 HTTPS 端点，用 `issuedAt` 时刻验签以免清单轮换后测试过期）；`Linux.csproj` 的版本与复制/链接项；`MainWindow.cs` 传技术版本、不调用安装器、不读旧的 `Update.ManifestUrl`；旧配置字段兼容；XDG 配置/更新目录；用 Linux 目录构造共享服务、自动更新偏好的读写、无就绪归档时拒绝安装；设置/状态栏各状态（含就绪文案必须包含路径、「Linux 预览版不自动安装」「退出后解压替换」、失败重试提示）。2027-01-01 新增/调整：公开显示名 `仙灵  alpha 3`（两个空格）与技术版本 `3.0.0-alpha.3` 分离、`ProductVersion.DisplayFor` 映射、`Describe` 文案改用显示名。

`dotnet publish Linux/Linux.csproj -c Release -r linux-x64 --self-contained true` 在 Windows 上通过（0 错误）；publish 输出 215 个文件、含 `updates.json`，`fairyai.dll` 的 ProductVersion 为 `仙灵  alpha 3`（`LinuxUpdate.CurrentVersion()` 返回技术版本 `3.0.0-alpha.3`）。打包后归档 217 个文件、40,604,649 B、SHA-256 `0d427690135fad0f07753501269321bfd4c34d63dc8271294303ff37bd12724c`。Linux 工程本身在 Windows 上编译通过（Avalonia 跨平台）。

界面重建（设置 → 返回对话、纸/墨切换）在 Avalonia 11.2.3 下有一个原先未验证的坑：`Window.Content` 整页替换后再把仍挂在旧树里的 `_status`/`_input`/`_transcript` 放进新布局，会抛 `InvalidOperationException: … already has a visual parent`。`BuildLayout()` 现在先 `Detach` 复用控件再挂载；用独立的小程序（`.tmp/linux-update/reparent-check`）在本机 Avalonia 11.2.3 上验证了「直接复用会抛、先 Detach 后重建通过」。这仍是控件层验证，不是真机窗口验收。

## 实验性预览包（仙灵  alpha 3，2027-01-01；内部更新号 3.0.0-alpha.3）

- 发布物：`FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz`（38.7 MB，40,604,649 B，SHA-256 `0d427690135fad0f07753501269321bfd4c34d63dc8271294303ff37bd12724c`），在 Windows 上用 `dotnet publish Linux/Linux.csproj -c Release -r linux-x64 --self-contained true` 交叉发布；归档含 217 个文件（自包含 .NET 8 运行时，Avalonia/Skia 原生库，`fairyai` apphost、`fairyai.sh`、`README-Linux.txt` 与 `updates.json`）。
- 下载：<https://github.com/projectfangzhou/Fairy-a-new-super-personai-AI/releases/download/v3.0.0-alpha.3/FairyAI-Linux-3.0.0-alpha.3-linux-x64.tar.gz>；产品站下载区与发布中心 `/release/` 标注为「实验性」。
- 启动：解压后 `./fairyai.sh`；无 `DISPLAY` / `WAYLAND_DISPLAY` 时以退出码 2 结束并说明原因；需要 X11/XWayland 与 fontconfig、ICU、OpenSSL 等系统库。
- 静态检查：ELF 均为 x86-64、glibc ≥ 2.17；归档与原发布目录逐文件哈希一致。**没有在 Ubuntu/Debian 真机启动过**；窗口、字体/中文、输入法、Wayland、TLS、托盘均未运行期验证。
- **更新**：本版归档已包含 `updates.json` 与自动检查/下载暂存接线（不自动安装）；Linux 真机下载与手动解压替换未验收。已发布的 alpha.2 归档不含 `updates.json`，不会自动检查。

## 没有做 / 没有验证

- **没有在 Ubuntu/Debian 真机上跑过。** 窗口渲染、字体、托盘、系统通知、Wayland 下的窗口行为、更新网络与解压替换流程都没实测。
- **没有 `.deb`、AppImage 与安装器**，没有 `.desktop`、自启动、托盘常驻；预览包是 tar.gz，所以更新只能下载暂存，安装是手动步骤。
- **屏幕操作没有实现**：`LinuxPlatform.ScreenAutomationRefusal` 只回答"能不能开放"，X11 下的实际注入没有写。
- **配对、LocalSend、Home Assistant、Fairy Code、主题包导入、账号入口**在 Linux 端都还没有。
- **气泡/看板入口**：本地控制台服务已实现，窗口里还没有打开它的按钮；`MainWindow` 的 `_dashboard` 字段未使用（编译警告）。
- 只验证了 OpenAI 兼容的文本对话；没有视觉、语音、本地模型。
- 版本口径：`Linux.csproj` 的 `<Version>` 与归档名统一为 `3.0.0-alpha.3`；`<InformationalVersion>`（及文件 ProductVersion）为对外显示名 `仙灵  alpha 3`；更新比较使用 `ProductVersion.Technical`（2027-01-01）。
