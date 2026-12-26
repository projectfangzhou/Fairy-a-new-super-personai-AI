# 仙灵（FairyAI）

一个本地优先的 AI 助手，两端在同一个仓库里：

| 目录 | 是什么 | 技术栈 |
|---|---|---|
| `PC/` | Windows 桌面端（药丸 + 对话面板 / 全屏；面板里可直接处理待审批） | .NET 10 WPF，Inno Setup 打包 |
| `Android/` | 手机端 | .NET MAUI（net10.0-android） |

产品站：<https://projectark-fairy.de5.net/>；文档中心：<https://projectark-fairy.de5.net/docs/>（含[隐私说明](https://projectark-fairy.de5.net/docs/privacy.html)）；发布中心：<https://projectark-fairy.de5.net/release/>；登录页：<https://projectark-fairy.de5.net/login/>。Windows 安装包、Android APK 与 Linux 实验预览包在下载区，文件托管在 GitHub Releases。

> 鸿蒙端不在这个仓库里。

两端通过**配对 + 局域网**协作：电脑下发一次性邀请码与每设备令牌，之后手机可以读任务摘要、回答待审批、与电脑互相同步笔记；手机还能用 Shizuku 做本机屏幕操作（点击/滑动/输入/读屏/截屏），每一步都要逐项授权并逐次审批。屏幕操作、Fairy Code 写入、MCP、Home Assistant 与外部传输等入口会经过审批门；**主对话栏仍有一批内置工具（如删除笔记、截图并送视觉分析）尚未接入同一个审批门与审计**，工具名、参数与结果前 200 字符会写入本机 `fairy.log`。这是 alpha 已知缺口，详见隐私说明与 `site/DEPLOYMENT.md`。

## 构建

**桌面端**

```
cd PC
dotnet build MyAiAssistant.csproj -c Release
```

安装包用 `PC/Installer/` 下的 Inno Setup 脚本打包。

**手机端**

```
cd Android
$env:JAVA_HOME='<JDK 21>'
dotnet build -f net10.0-android -p:AndroidSdkDirectory=<Android SDK>
```

Release 签名需要环境变量 `ANDROID_KEYSTORE_PATH` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_ALIAS` / `ANDROID_KEY_PASSWORD`，或直接跑 `Android/build-release.ps1`（它从仓库外的 `~/.fairyai-keys` 读取）。**签名材料不进仓库。**

## 测试

```
# 手机端（控制台断言程序）
dotnet run --project Android/Tests/Tools
dotnet run --project Android/Tests/Notes
dotnet run --project Android/Tests/Vision
dotnet run --project Android/Tests/Screen
dotnet run --project Android/Tests/SignedUpdates

# 桌面端
dotnet run --project PC/Tests/NoteSync
dotnet run --project PC/Tests/PairedDesk
dotnet run --project PC/Tests/SummarySync
dotnet run --project PC/Tests/Dashboard
```

手机端另有 `Android/Tools/check_xaml.py`（XAML 结构与代码后置一致性）和 `Tools/find_mojibake.py`（双重编码中文扫描）。

> 跑桌面端测试前把 `TEMP`/`TMP` 指向一个可写目录（本机默认为 `D:\cache\temp`，沙箱里不可写）。

## 许可

MIT，见 `LICENSE`。第三方组件清单在各端的 `THIRD-PARTY-NOTICES.md`。
