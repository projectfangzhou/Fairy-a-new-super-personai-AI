# 仙灵设计系统：纸与墨（Paper & Ink）

替代掉改版前的「深色玻璃 + 天蓝/青/翠强调」。旧外观只作为反面参照，不再作为延续对象。

- **世界**：编辑感的暖纸上墨。信息靠层级、留白和发丝线建立，不靠发光。
- **模式**（impeccable）：Operate。用户是来办事的，不是来看设计的；野心表现为精度与克制。
- **为什么换**：旧外观里霓虹强调色 + 玻璃模糊 + 三层渐变底色在深色屏上是三重噪声，在浅色下几乎不可用；四套主题实际上是两套明暗 × 两种强调色，用户选择成本大于收益。
- **深浅两条路径**：浅色是主路径（白天、办公室），深色是独立设计路径（夜里、床头），不是反相。

## 1. 颜色角色

同一组键名两端必须一致：手机端 `Theme.*`（`Android/Resources/Styles/Themes/`），桌面端 `ThemePalette`（`PC/Services/Theme/ThemeCatalog.cs`）。

| 角色 | 纸 Paper（浅，默认） | 墨 Ink（深） | 用途 |
|---|---|---|---|
| Bg | `#F7F4EE` | `#191714` | 窗口/页面底 |
| BgMid | `#FFFDF8` | `#201D19` | 次级底（保留键，不用于渐变） |
| BgBottom | `#EFEAE0` | `#14120F` | 下沉底 |
| SurfaceCard | `#FFFFFF` | `#221F1B` | 卡片、面板、对话框 |
| SurfaceRaised | `#FFFDFA` | `#2A2621` | 浮起层、悬浮工具条 |
| SurfaceSunken | `#F0EBE1` | `#15130F` | 输入框、内嵌区 |
| SurfaceTile | `#F5F1E9` | `#1F1C18` | 列表项交替底、标签块 |
| TextPrimary | `#1C1A17` | `#EFE9DF` | 正文与标题 |
| TextSecondary | `#57524A` | `#B3ABA0` | 次级正文、说明 |
| TextMuted | `#706A59` | `#968F83` | 时间戳、占位符、图标默认色 |
| TextOnAccent | `#FFFFFF` | `#1A1714` | 强调填充上的字 |
| Accent | `#A94C34` | `#D97757` | 唯一强调色（陶土/clay） |
| AccentSoft | `#F6E9E3` | `#3A2018` | 强调的软填充（chip、选中底） |
| Success | `#2F7A52` | `#7FBF9B` | 成功 |
| Warning | `#8A5B12` | `#D9A557` | 警示 |
| Error | `#A83A2C` | `#E58F7E` | 错误 |
| ErrorSurface | `#FBEDE8` | `#33211C` | 错误块底 |
| Border | `#E4DED2` | `#35302A` | 发丝线（1px，一切分隔） |
| BorderStrong | `#CBC3B4` | `#48423A` | 需要更强的边界（输入框、次级按钮） |
| Divider | `#EDE8DE` | `#2A2621` | 列表行分隔 |

对比度（**全部由脚本实测**，正文要求 ≥4.5:1；hover 只是反馈，不承载信息时可以放宽）：

纸 Paper：`TextPrimary`/`Bg` 15.82、`TextSecondary`/`Bg` 7.06、`TextMuted`/`Bg` 4.91、`TextMuted`/`SurfaceCard` 5.39、`TextMuted`/`SurfaceSunken` 4.54、白字/`Accent` 5.57、`Accent`/`Bg` 5.07、`Accent`/`SurfaceSunken` 4.69、`Accent`/`AccentSoft` 4.69、`Error`/`ErrorSurface` 5.56、`Success`/卡片 5.22、`Warning`/卡片 5.86。
墨 Ink：`TextPrimary`/`Bg` 14.81、`TextSecondary`/`Bg` 7.88、`TextMuted`/`Bg` 5.58、`TextMuted`/`SurfaceCard` 5.12、`TextMuted`/`SurfaceRaised` 4.69、`TextOnAccent`/`Accent` 5.72、`Accent`/`Bg` 5.73、`Accent`/`SurfaceCard` 5.26、`Accent`/`AccentSoft` 4.81、`Error`/`ErrorSurface` 6.23、`Success`/卡片 7.68、`Warning`/卡片 7.40。

第一版这四格是凭眼估的，实测不合格，因此改过：纸 `TextMuted` 原 `#7A7367` 只有 4.27（改成 `#706A59`）、纸 `Accent` 原 `#B0533A` 压在 `AccentSoft` 上只有 4.27（改成 `#A94C34` + 更浅的 soft `#F6E9E3`）、墨 `AccentSoft` 原 `#4A2E24` 只有 3.94（改成 `#3A2018`）、墨 `TextMuted` 原 `#8C8478` 压在卡片上只有 4.44（改成 `#968F83`）。**改动任何一格都必须重算对比度**，不能凭眼看。

玻璃层（`GlassTint` / `GlassTintStrong` / `GlassHighlight` / `GlassBorder` / `GlassShadow` / `GlassSheen`）只为「压在桌面之上的窗口」保留（桌面端悬浮球、灵动岛、桌面停靠条）：那里透出的是真实桌面，玻璃是功能而不是装饰。**应用内部的卡片、标签栏、对话框一律禁止模糊/半透明底。**

## 2. 尺寸

- **圆角**：卡片/面板 12，控件（按钮、输入框）10，小块 8，对话框/底部弹层 16，胶囊 999。只有这一套，不再出现 6/14/20 混用。
- **间距**：4 / 8 / 12 / 16 / 24 / 32。页面左右边距 16（手机）、20（桌面窗口）；区块之间 24；标题距其内容 8，距上一区块 24（上大下小）。
- **触摸目标**：≥48dp（手机），行高 ≥56dp；桌面控件高度 ≥34px。相邻目标间距 ≥8dp。
- **线**：一律 1px。**不允许 2px 以上的边框、不允许彩色左边框。**

## 3. 字体

手机端用系统无衬线（Roboto / 系统中文字体），桌面端 `Microsoft YaHei UI, Segoe UI`。字号走角色，不逐屏手挑：

| 角色 | 手机 dp | 桌面 px | 字重 | 行高 |
|---|---|---|---|---|
| Display | 30 | 24 | 600 | 1.25 |
| Headline | 24 | 20 | 600 | 1.3 |
| Title | 20 | 17 | 600 | 1.35 |
| Body | 15 | 13 | 400 | 1.5 |
| BodySmall | 13 | 12 | 400 | 1.45 |
| Label | 12 | 12 | 500 | 1.2 |
| Caption | 11 | 11 | 400 | 1.3 |

- 数字（计数、时间、令牌用量、行号）用**等宽数字**（tabular），避免刷新时抖动。
- 中文不使用字距拉开做大标题；`letter-spacing` 只在 Label 上 +0.02em。
- 不用渐变文字。强调靠字重和字号。

## 4. 组件契约（两端同构）

1. **卡片/面板**：`SurfaceCard` + 1px `Border` + 圆角 12 + 内边距 16，**无投影**。卡片不嵌套卡片。
2. **主按钮**：`Accent` 填充 + `TextOnAccent` 字 + 圆角 10 + 高 48dp/34px + 左右 20 内距。按下 = 亮度降 6% + 缩放 0.97；悬停（桌面）= 亮度升 4%。
3. **次按钮**：透明填充 + 1px `BorderStrong` + `TextPrimary`。
4. **文字按钮**：无填充无边框，`Accent` 字。
5. **输入框**：`SurfaceSunken` + 1px `Border` + 圆角 10 + 高 48dp/34px；聚焦时边框换 `Accent`（手机不再加外圈，避免布局跳动；桌面加 2px 18% `Accent` 环，因为桌面有空间）。
6. **顶部栏**：透明底 + 1px 底 `Divider` + Title 左对齐。**没有副标题小标签（kicker）**，标题自己承担信息。
7. **底部标签栏**：`Bg` + 1px 顶 `Divider`；选中 = `Accent` 图标与文字 + 顶部 2px 指示条；未选中 = `TextMuted`。不用浮动胶囊、不用半透明模糊。
8. **列表行**：高 ≥56dp，行之间用 `Divider` 一条线（不是每行四周描边）；前置图标 20dp 单色；后置箭头 `TextMuted`。
9. **状态 chip**：`AccentSoft` 填充 + `Accent` 字 + 圆角 999 + 高 24 + Label 字号。颜色只表达状态，不做装饰。
10. **空状态**：居中的窄列（≤280dp）：一个 32dp 单色线性图标 → Title 一句话说明**为什么空** → BodySmall `TextSecondary` 说明**下一步做什么** → 一个按钮做那个下一步。禁止只写「暂无数据」。
11. **对话框/底部弹层**：`SurfaceCard` + 圆角 16 + 1px `Border`；遮罩 `#661C1A17`；只有在必须打断或必须保护焦点时才用。
12. **Toast/Snackbar**：`SurfaceRaised` + 1px `Border` + 圆角 10，BodySmall，3 秒自动消失，可撤销的错误必须给「撤销」。
13. **图标**：单色线性图标，1.5px 描边，20/24dp。**禁止用 emoji 当图标**，禁止多色填充图标。状态色只改变图标颜色，不改变图标族。
14. **桌面停靠条**（桌面悬浮层，见第 1 节玻璃例外）：屏幕右缘、垂直居中，展开 44×261、收起只剩 3×44 的陶土把手；只圆左侧两角，1px `BorderStrong` 边 + 墨色投影，底色用 `GlassTintStrong`（纸下暖白、墨下暖黑），**不再固定纯黑**。图标 20dp、24 网格同一缩放（不许按各自包围盒缩放，否则仪表弧会看着比气泡小）；悬停 = `AccentSoft` 圆角块 + `Accent` 图标 + 左侧自绘标签；禁用 = 38% 图标 + 标签里写明理由，**不允许出现系统按钮灰底**。设置钉在底部，与上方功能之间一条 `Border` 发丝线。

## 5. 动效

- 时长：按下 120ms，状态切换 180ms，进出场/转场 240ms。
- 缓动：标准 `cubic-bezier(0.2, 0.8, 0.2, 1)`（MAUI `Easing.CubicOut`），退出用 `CubicIn`。
- 每个界面**只有一个**作者性的动作（例如首次进入时内容整体上浮 8dp 淡入），其余都是状态反馈；不允许每个区块都做同一种入场。
- 不做滚动视差、不做呼吸发光、不做无限旋转 loading（用静态骨架屏）。
- 尊重系统「移除动画」设置：关闭时只做淡入淡出或直接切换。

## 6. 明令禁止

- 渐变文字、霓虹色（青/天蓝/紫）、彩色发光阴影、正面朝上的彩色光晕。
- 装饰性的玻璃模糊（见第 1 节唯一的例外）。
- 卡片投影（高度只用 1px 线和层级亮度表达）。
- emoji 当图标；多色填充图标混用。
- 彩色左边框（>1px）当强调。
- 「大数字 + 小标签 + 三个辅助统计」的仪表盘模板。
- 每个区块一样的入场动画；随滚动触发的淡入。
- 编造数据、编造评价、编造用户在截图里的名字。

## 7. 验收（必须真跑，不能只看代码）

- **手机端**：`dotnet build -f net10.0-android` 0 错误 → 装进模拟器 → `adb exec-out screencap` 截图 → **看**每张截图；再切深色（`adb shell cmd uimode night yes`）截一轮；再 `adb shell settings put system font_scale 1.3` 截一轮，确认没有截断（截图后把设置还原）。
- **桌面端**：`dotnet build` 0 错误 → 启动真实窗口 → 截屏；浅深两套各截一轮。
- **两端一致性**：同一角色在两端是同一个 hex（脚本比对 palette 文件）。
- **对比度**：改过的每一对前景/背景重新算比值并记录。
- **回归**：`powershell -File PC/Tests/run-all.ps1` 全量通过。
