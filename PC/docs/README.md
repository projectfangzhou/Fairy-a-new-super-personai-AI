# PC 端文档索引

每篇都是"为什么这么做、验证到哪一步、哪些没做"的记录，不是 API 手册。想改某个子系统之前先读对应的那篇，能省掉重新踩坑的时间。

| 文档 | 什么时候读 |
| --- | --- |
| [webchat-protocol.md](webchat-protocol.md) | 要写 WebChat 客户端（安卓端、脚本、第三方 UI），或改 WebSocket 服务的行为 |
| [system-notifications.md](system-notifications.md) | 动系统通知、免打扰、任务摘要同步、配对令牌 |
| [android-bridge.md](android-bridge.md) | 动手机端任务与待审批、PC 配对调用 |
| [screen-control.md](screen-control.md) | 动屏幕操作的暂停/继续/停止与平台门控 |
| [home-assistant.md](home-assistant.md) | 动 Home Assistant 客户端、授权与令牌存储 |
| [mcp-backend.md](mcp-backend.md) | 动 MCP 后端的启动、工具发布与审批 |
| [rendering-surface.md](rendering-surface.md) | 动 Vulkan/OpenGL 渲染面、DirectComposition 与透明合成 |
| [fairy-code-max.md](fairy-code-max.md) | 动 Fairy Code 的界面与交互约定；附图见 [fairy-code-ui-preview.png](fairy-code-ui-preview.png) |
| [account-sync.md](account-sync.md) | 动账号、邮箱验证门禁、端到端加密保险库、跨设备同步与会话控制 |
| [sandbox-e.md](sandbox-e.md) | 动 Sandbox E 的宿主门、虚拟机生命周期、共享目录与网络边界 |
| [wallpaper.md](wallpaper.md) | 动动态壁纸的档位、暂停规则、导入判定与播放窗口 |
| [review-admission.md](review-admission.md) | 动审核模型准入测试、自动放行开关与复测周期 |
| [linux-client.md](linux-client.md) | 动 Linux 客户端（Avalonia 外壳、平台判定、本地控制台、更新） |
| [auto-update.md](auto-update.md) | 动自动更新（清单验签、下载、暂存、退出/重启安装、更新窗口）或排查更新失败 |

约定：

- 每篇记录的是**实测结论**，与实测不符的地方以实测为准，并把文档改掉。
- "没做/没验证"要写在文档里，不要只留在提交信息里——提交信息会被埋掉。
- 新增文档后要加进本表：`PC/Tests/Docs` 会检查孤儿文档和失效链接，漏加会红。

## 怎么跑全套件

`PC/Tests/run-all.ps1` 是"全量套件"的定义：`PC/Tests` 下每个带 `*.Tests.csproj` 的目录都算一个套件，脚本逐个编译、运行、判定，任何一个没通过就以非 0 退出。DeskBench 不在里面——它是长期驻留的 bench，起一个看板端口等人或模拟器来驱动，本身没有通过/失败的概念。

```
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1
powershell -ExecutionPolicy Bypass -File PC\Tests\run-all.ps1 -Only LocalSend,Clipboard
```

不要再用"这次记得跑的那几个"来充当全量。2026-11 的一次盘点就发现 LocalSend 套件是红的，理由很朴素：它不在任何人例行执行的清单里，而里面有三条断言从写下那天起就不可能通过。
