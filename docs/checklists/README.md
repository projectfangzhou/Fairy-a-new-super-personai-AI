# 需求清单（带进度）

两份原始清单放在这里，保持原章节与条目顺序，只把 `- [ ]` 改成 `- [x]` 表示"服务层代码与离线测试都到位"；**服务层通过不等于用户可用**——同步就是反例（引擎与测试通过，但无生产调用方、无界面入口、`SyncWanted` 无赋值，相关条目已改回 `[ ]`）。端到端验收单独记在 `PC/docs/*.md` 的「没有做 / 没有验证」与 `.tmp/sync-verify/REPORT.md`，不用勾选来暗示。

| 文件 | 状态 | 已完成 / 未完成 |
| --- | --- | --- |
| [new-version-checklist.md](new-version-checklist.md) | `仙灵  alpha 3`（内部 3.0.0-alpha.3）已发布；正式版前仍缺同步入口/数据桥、真机验收与签名；三端自动更新与配对修复已进入本版包，真实自动更新全链路/Android/Linux 真机/手机-PC 真机配对未验收 | 59 / 40 |
| [v2.0-checklist.md](v2.0-checklist.md) | 实施中；alpha 3 已发布，手机-PC 配对修复进入本版包但真机验收待补；自动更新已发布但真实链路待验收 | 50 / 74 |
| [formal-release-plan.md](formal-release-plan.md) | 正式版阻断项、验收标准与顺序（2027-01-01 基线；§1.5 自动更新验收门槛：功能已发布、真实链路未验收） | — |

重新统计：

```powershell
Get-ChildItem docs\checklists\*.md | ForEach-Object {
    $c = Get-Content $_.FullName -Raw -Encoding UTF8
    "{0}: {1} 完成, {2} 未完成" -f $_.Name,
        ([regex]::Matches($c, '- \[x\]')).Count,
        ([regex]::Matches($c, '- \[ \]')).Count
}
```

## 一句话读法

- 客户端已有大量服务层代码与离线测试（Windows/Android 既有能力、Fairy Code 普通版、配对/LocalSend/WebRTC、通知、Home Assistant、主题校验器、签名更新、账号会话、同步引擎、Sandbox E 生命周期、动态壁纸、Linux 外壳、审核模型准入）；但**服务层有代码 ≠ 用户可用**。
- 2027-01-01 `仙灵  alpha 3`（内部 `3.0.0-alpha.3`）已发布并启用三端自动更新；离线测试、构建、清单 sequence 6 与站点自检通过。**alpha.2 只提示、不会自动下载**，从 alpha.2 升级需手动下载；**本版之后的真实自动更新全链路、Android 真机安装器、Linux 真机、手机-PC 真机配对未验收**（见 `formal-release-plan.md` §1.5 与 `PC/docs/auto-update.md`）。
- 同步（无 UI/数据桥/自动同步/新设备加入/真实 WebDAV）、主题包（无导入 UI）、Sandbox E（无管理界面/未接 App）、动态壁纸（未真实播放）、Linux/Android 真机与签名均未通过，相关条目保持未勾选，产品站呈现为"实验中"；同步与 Sandbox E 的“已能工作/已完成”表述已按审计改回实际。
- 网站中转（Worker + R2）明确不做，本轮把它的残留代码与假容量一起清掉了。
