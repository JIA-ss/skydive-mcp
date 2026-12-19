# 构建、测试与验证记录

## 准备环境

项目使用 C# 和 Windows .NET Framework 4.x，目标为 x64。构建脚本从 Windows 自带的 Framework64 目录调用 C# 编译器，并引用 WinForms、UI Automation、WPF 和 System.Web.Extensions。使用对应组件齐备的 Windows 环境。在项目根目录的 PowerShell 会话中运行以下命令。

```powershell
.\build-setup.ps1 -Tests
.\dist\Tests.exe
.\dist\SetupTests.exe
```

`dist\Skydive-Codex-Setup-1.3.0.exe` 是图形安装器，`dist\SkydiveMCP.exe` 是标准输入输出服务。只构建服务可运行 `.\build.ps1`。安装器内嵌服务、规则、技能和许可文件。`-PackageOnly` 只接受 v1.3.0 发布时已校验过的服务文件，供维护者封装原始二进制。自行构建通常无需此参数。不同构建生成的 PE 文件哈希可能不同。

## 测试入口

| 命令 | 覆盖内容 |
| --- | --- |
| `.\dist\Tests.exe` | 工作流状态、取消、超时、既有草稿、任务边界 |
| `.\dist\SetupTests.exe` | 临时目录安装、只读检查、备份、冲突拒绝、失败回退和卸载 |
| `python qa\lifetime.py` | 隔离的本地替身进程与管道测试，不请求实际提权 |
| `python qa\window_checks.py` | 临时窗体、同名、最小化、输入合法性和拒绝路径 |
| `python qa\codex_turn.py` | 临时 Codex 目录和本机固定响应测试，默认只查询状态 |
| `python qa\codex_host.py` | 检查当前用户已注册的服务器、技能和状态 |

Python 脚本使用标准库，建议 Python 3.11 或更高。Codex 宿主测试需要 `codex` 在 PATH 中。部分检查依赖于本机已安装且可用的 Skydive，检查数量会随环境变化。运行带 `--live` 的脚本或主动执行 `skydive_self_test` 会操作真实桌面并可能消耗账号点数，须先获得使用者同意。勿在有敏感数据的屏幕上测试。

## 代码索引

- [Server.cs](../src/Server.cs) 处理 MCP 标准输入输出协议和工具定义。
- [QuickRun.cs](../src/QuickRun.cs) 处理前置检查、唯一目标定位和可选回执。
- [Runner.cs](../src/Runner.cs) 与 [Workflow.cs](../src/Workflow.cs) 负责执行、停止、前置条件和结果验证。
- [TaskHelper.cs](../src/TaskHelper.cs) 与 [TurnScope.cs](../src/TurnScope.cs) 管理助手生命周期。
- [Installation.cs](../installer/Installation.cs) 和 [Setup.cs](../installer/Setup.cs) 是安装器逻辑与界面。桌面操作规则和技能源文件位于 [installer/content](../installer/content)。

## v1.3.0 单机验证

在一台 Windows x64 电脑的本地练习窗口进行登记、四字段输入、切换复核对话框、返回和核对。独立对话只调用一次 `skydive_run`，窗口日志记录一次有效的最终点击。助手在操作完成后退出，系统确认一次。该次操作回执为 22.986 秒，完整对话回合为 34.432 秒。数值仅描述这一次样本，账号、网络、模型、窗口和确认等待都会影响用时。

本次发布前在同一台电脑使用隔离的 Codex 用户目录测试安装器。Codex 宿主识别了 5 个工具和配套技能，能返回桥接版本和状态，移除后原有配置按字节恢复。该测试未覆盖全部 Windows 版本、企业管控策略和账号类型。
