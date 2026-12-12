# Sandbox E：虚拟机管理

这份文档说明 Sandbox E 从"只看宿主"到"真能管虚拟机"做了什么、边界在哪、哪些没做。

## 一句话

仙灵不自己写虚拟化：它用 VirtualBox 官方命令行 `VBoxManage` 管用户已经装好的 VirtualBox。不逆向、不修改二进制、不分发 Extension Pack、不静默安装任何东西。

## 代码在哪

| 文件 | 管什么 |
| --- | --- |
| `PC/Services/Sandbox/SandboxProbe.cs` | 宿主门：VBoxManage 是否存在、固件虚拟化、核心/内存/磁盘，以及每一条的补救说明。 |
| `PC/Services/Sandbox/WindowsSandboxHost.cs` | 真实 Windows 宿主的读取（只读，不改任何设置）。 |
| `PC/Services/Sandbox/VBoxManageRunner.cs` | 唯一的进程出口：参数逐条传给进程，不过 shell，不拼字符串。 |
| `PC/Services/Sandbox/SandboxMachineManager.cs` | 生命周期：创建、启动、正常关机/断电、暂停/继续、快照、恢复、重置、删除、共享目录、复制工作区。 |

## 规则怎么落实的

- **宿主不合格就原样返回理由**：创建方法第一步跑 `SandboxProbe.Inspect`，不通过时用户看到的是探针写的补救文字（去哪下载、BIOS 里找什么、为什么不改 Hyper-V），而不是一条 VBoxManage 报错。测试钉住"此时一条命令都没执行"。
- **权限只用基础包**：`--usb off --usbehci off --vrde off`，没有 USB 2/3 控制器就没有 Extension Pack 可依赖。
- **网络默认受限**：创建时用 `natnetwork`（`FairyAI-Isolated`，10.77.0.0/24）。没有创建 host-only 网卡，也没有桥接。
- **工作区默认是副本**：`ShareWorkspaceAsync` 默认共享调用方给的路径；`CopyWorkspace` 把工作区复制到 sandbox 目录并跳过大体积生成物。直接共享原目录是单独的 `shareOriginal: true` 调用，话术写明客体 root 能改宿主文件。
- **关机先说人话**：正常关机走 ACPI 等 30 秒，超时才断电，并在结果里说"虚拟机里没保存的内容会丢"。
- **删除是唯一删磁盘的动作**，结果里写明"这一步不能撤销"。

## 已验证

`PC/Tests/SandboxE`（100 项）：宿主门五种状态、每条补救文字、断言的"未就绪时零命令"、创建参数（cpus/memory/USB/VRDE/网络）、重名拒绝、镜像不可用拒绝、规格越界拒绝并报出真实上限、ACPI 优先、快照命名不撞、共享的读写与高风险标记、复制工作区、删除前先断电、真机探针。

## 没有做 / 没有验证

- **没有在装了 VirtualBox 的机器上端到端跑过。** 所有生命周期断言都用脚本化 runner 驱动；`--natnetwork` 的实际连通性、Guest Additions 挂载、Windows 11 的 TPM 要求都没有实测。
- **没有 VM 列表以外的管理界面。** `SandboxMachineManager` 是完整的服务对象，控制中心/看板还没有对应的面板。
- **没有镜像下载与校验**：只接受调用方给出的本地 ISO 路径，并要求带上来源、版本、大小、许可字符串；不会替用户下载 Ubuntu 或 Windows。
- **没有端口映射、剪贴板控制、网络白名单规则的具体实现**：网络模式只有"隔离 NAT / 无网络 / 允许宿主"三种枚举语义，细粒度授权规则没做。
- **客体 root 是否真的碰不到宿主其他文件**：没有实测（依赖共享目录只暴露一个路径，但未做渗透验证）。
- Linux 宿主没有实现（`SandboxProbe` 的 `ISandboxHost` 在 Windows 上有实现，Linux 侧仍是缺口）。
