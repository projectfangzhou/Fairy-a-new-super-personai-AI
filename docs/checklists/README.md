# 需求清单（带进度）

两份原始清单放在这里，保持原章节与条目顺序，只把 `- [ ]` 改成 `- [x]` 表示"代码与离线测试都到位"。端到端验收单独记在 `PC/docs/*.md` 的「没有做 / 没有验证」一节，不用勾选来暗示。

| 文件 | 状态 | 已完成 / 未完成 |
| --- | --- | --- |
| [new-version-checklist.md](new-version-checklist.md) | 实施中 | 64 / 29 |
| [v2.0-checklist.md](v2.0-checklist.md) | 实施中 | 51 / 73 |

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

- 客户端能交付的部分（Windows/Android 既有能力、Fairy Code 普通版、配对/LocalSend/WebRTC、通知、Home Assistant、主题包、签名更新、账号与加密同步、Sandbox E 生命周期、动态壁纸、Linux 外壳、审核模型准入）都有代码与测试。
- 账号的公共服务和 Sandbox E/动态壁纸/Linux 的真机验收没有完成，所以相关条目保持未勾选，产品站上也呈现为"实验中"。
- 网站中转（Worker + R2）明确不做，本轮把它的残留代码与假容量一起清掉了。
