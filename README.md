# Skydive Windows MCP

让 Codex 在需要操作 Windows 桌面应用时优先调用 Skydive。把打开菜单、填写表头和明细、核对数值等连续操作合并到一次请求中，减少窗口来回切换。

**[下载 v1.4.0 单文件安装器 · Windows x64](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/Skydive-Codex-Setup-1.4.0.exe)**　·　[下载 ZIP 包](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/Skydive-Codex-Windows-x64-1.4.0.zip)　·　[版本说明与校验文件](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/tag/v1.4.0)

> 这是第三方开源桥接工具。你需要有可用的 Windows 版 Codex 和 Skydive，并使用自己的账号。工具不包含账号、API Key 或 Skydive 服务，也不会解锁账号未开放的功能。实际操作可能使用账号额度或点数。

**已安装 1.3.0？** 先看[升级步骤](#升级与回退)。第一次使用，直接下载上面的安装器即可，无需下载源码、安装 Python 或配置 API Key。

## 1.4.0 更新

- **减少窗口切换。** 优先复用已打开的 Skydive 面板。操作结束后让已折叠的面板保持原状，避免重新展开再按 Esc。
- **整张表只填不保存。** 用 `draft_only=true` 把表头、明细和核对条件放进一次请求，默认等待 115 秒，最长 120 秒。只适用于允许操作、不会自动提交的测试窗口。
- **完成后先核对。** `review_required` 表示指令已发送且面板已恢复空闲。请核对实际内容和未保存状态，避免重复新增。该模式通过指令约束操作，无法阻止应用自身自动保存。
- **可查看焦点变化。** `focus_trace` 按窗口类别统计前台切换，不记录标题或填表内容。首次唤起仍可能切换窗口。

在一台 Windows 测试机上，从已打开的空白单开始，Skydive 用一次调用填完表头和一行明细。用时 60.367 秒，采样期间没有切回 ChatGPT。此前从历史单开始的尝试打开了批次明细，未完成填单。两次起点不同，结果仅供参考。[查看实测记录](docs/development.md)

## 三步接入

1. 在 **Windows x64** 上打开 Codex，确认你的账号可以正常启动并使用 Skydive。保存手头的工作，退出 Codex，避免安装期间其他进程改写配置。
2. 用普通用户双击 **Skydive-Codex-Setup-1.4.0.exe**。核对目标目录，确认同意使用桌面和本人的已有额度后，点击 **安装并启用**。请保留这个 EXE，后续移除接入也用它。
3. 重启 Codex，**新开对话**，粘贴下方检查指令。安装器上的“复制检查指令”也可以直接使用。

> 只用 skydive_status 检查 Skydive 桌面桥接状态，告诉我版本和可用性。不要操作桌面，也不要执行自测。

看到 `bridge_version=1.4.0`，说明当前对话已加载新版。出现 `uac_on_demand` 且 `can_request=true` 时，表示操作时可按需请求系统确认。状态检查不会操作桌面。

<details>
<summary>查看安装界面</summary>

![安装器预览，使用示例用户路径](docs/setup.png)

</details>

## 升级与回退

1. 先保存工作并完全退出 Codex。用原来安装时的 Windows 账号和 Codex 目录打开 [1.3.0 安装器](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.3.0/Skydive-Codex-Setup-1.3.0.exe)，选择 **移除接入**。
2. 双击 [1.4.0 安装器](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/Skydive-Codex-Setup-1.4.0.exe)，选择 **安装并启用**。重启 Codex，在新对话里检查版本。
3. 如需回退，先用 1.4.0 安装器移除接入，再用 1.3.0 安装器重新安装。

安装器会拒绝直接覆盖既有配置。手动接入过、修改过托管段或使用 `AGENTS.override.md` 的用户，请按[手动配置说明](docs/manual.md)核对差异，保留自己的设置。

## 下载哪个文件

| 文件 | 适用情况 |
| --- | --- |
| [Skydive-Codex-Setup-1.4.0.exe](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/Skydive-Codex-Setup-1.4.0.exe) | 推荐。双击即可配置，无需另外安装开发工具 |
| [Skydive-Codex-Windows-x64-1.4.0.zip](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/Skydive-Codex-Windows-x64-1.4.0.zip) | 解压后使用，内含同一安装器、中文快速指南和许可文件 |
| [SkydiveMCP.exe](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/SkydiveMCP.exe) | 手动配置用的 MCP 服务，双击不会显示安装界面 |
| [SHA256SUMS.txt](https://github.com/kxbinger-tech/skydive-windows-mcp/releases/download/v1.4.0/SHA256SUMS.txt) | 核对三个下载文件的 SHA-256 |

安装器未使用商业代码签名证书。请核对仓库、版本和校验值。公司设备如有软件管控，请按组织要求安装。需要核对文件时，在下载目录运行以下 PowerShell 命令。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\Skydive-Codex-Setup-1.4.0.exe
```

v1.4.0 安装器的 SHA-256 为 `8ad98e8a8c7966db4971841212d9fea9d0fbbd2bfdd53193d7046a3b8bf029bc`。

## 平时怎么用

接入后可以直接描述窗口、操作、必须满足的条件和停止位置。常规任务无需每次点名工具。命令、专用接口或浏览器工具可以直接处理的工作继续使用对应工具。

**第一次想实测**，可以使用内置临时窗口。执行前请确认有可用额度并收起含敏感信息的窗口。

> 我同意本次使用 Skydive 和已有额度。请运行一次 skydive_self_test，在临时窗口验证随机码和单次点击。保留系统 UAC，结束后报告验证结果，不要重试。

**试试只填不保存**。以下示例使用虚构的本地练习窗口。请先打开自己的测试程序，确认不会自动提交，再替换窗口名和字段。

> 在“物料登记练习”窗口，确认是空白新单后选择练习库。只填一行，物料 A12，数量 1，单价 5.00。核对金额 5.00，停在编辑页，不保存、不提交。已有内容或出现意外提示时停下。

**只用 Skydive**。希望定位、填表和复核都使用同一工具时，先把目标窗口放到前台，提供完整的非敏感窗口标题，并在任务中加上这段话。

> 本次桌面操作只用 Skydive MCP，不调用 Computer Use，也不用其他工具操作界面。请一次完成填写和横向滚动核对，最后停在数量和单价列。无法确认的字段请列出来，不要重填或切换工具。

Skydive 的面板也可能显示 “Control computer”。仅凭这行字无法判断是否调用了其他工具。复杂表格可能无法提供可读取的控件文字，届时应保留现场并说明哪些值还需核对。

**需要切换对话框时**，可以把前置条件、操作顺序和停止位置写在一起。

> 在“样品工作台”里打开业务菜单，进入样品登记。确认是空表后填写样品编号 315018、批号 260718、数量 24。打开库位复核，输入 607，勾选信息一致并返回。仅在显示“库位已复核”后点一次完成核对。看到“本地核对通过”就停，保存操作回执。遇到意外弹窗或结果不明立即停止。

- **连续操作**　明确完整标题及最终新增文字时，`skydive_run` 可先检查状态和唯一窗口，再在一次请求中完成同一应用的连续步骤。需要中途判断、分段取证或重新授权时仍会停下。
- **权限确认**　保留 Windows UAC。Skydive 权限较高时，可由你确认一次本轮辅助程序。在支持任务识别和结束监测的环境下，同一轮多次操作可复用。最后一个成功步骤可直接释放助手。新任务重新授权。
- **结果核验**　`verified=true` 和 `proof=true` 表示目标界面出现了预期的新文字。实际业务结果仍需独立核对。结果不明时先检查当前状态，避免重复提交。
- **回执**　明确要求保留时才会保存到 `%LOCALAPPDATA%\SkydiveWindowsMCP\receipts`。回执包含任务状态、计时、进程号和本机路径等信息。公开反馈前请先脱敏。

## 安装会改什么

默认用户目录为 `%USERPROFILE%\.codex`。如果已定义 `CODEX_HOME`，安装器采用该本机目录。安装前会备份已有的配置和全局规则，遇到已存在的同名注册、技能或程序会停止。

| 相对路径 | 作用 |
| --- | --- |
| `config.toml` | 添加 `mcp_servers.skydive`，使用标准输入输出通信 |
| `AGENTS.md` | 添加一段有起止标记的桌面操作规则 |
| `skills/skydive-windows/SKILL.md` | 分步操作、版本兼容和异常处理说明 |
| `tools/skydive-windows/1.4.0/` | 桥接程序、许可和安装记录 |
| `backups/` | 本地配置备份，可能含私人设置，请勿上传 |

**移除接入**　退出 Codex，用同一 Windows 账号和同一 Codex 目录再次打开安装器，点击“移除接入”，确认后重启 Codex。保留后续添加的其他配置、备份和回执。若受管理的内容被手工改过，安装器会停止并提示核对。

## 常见问题

| 现象 | 怎么处理 |
| --- | --- |
| 找不到 Skydive 或提示 `not_installed` | 先在 Windows 版 Codex 中确认账号有该功能并且能打开它。只有 CLI 或没有该功能的账号无法使用 |
| 旧对话找不到工具 | 完全退出并重启 Codex，另开对话。确认安装器显示的目录和 Codex 所用目录一致 |
| 提示重复配置 | 旧版安装器用户先看[升级步骤](#升级与回退)。其他用户按[手动配置说明](docs/manual.md)比对已有的 MCP、技能和桌面规则 |
| 操作期间切回聊天窗口 | 先检查任务是否已执行。下次操作前让目标窗口保持可见，尽量从空白表单开始，合并连续步骤。不要在两个窗口间反复抢焦点 |
| 同时看到 “Control computer” 和任务名 | 这是 Skydive 可能显示的面板和任务提示。Codex 还可能在操作前后调用 Computer Use 定位窗口、核对字段。两种工具都显示为可用时，可查看调用时间确认有无重叠。不要让两套工具同时操作桌面 |
| `target_not_unique_or_hidden` | 打开目标窗口并取消最小化，确保完整标题唯一 |
| 出现权限确认 | 确认任务由自己发起，并核对程序路径。拒绝后应停止。不要为此关闭 UAC |
| 同任务多次确认 | 查看 `turn_identified` 和 `task_monitor_available`。宿主未提供可识别的任务边界时按次确认 |
| 结果未验证或有草稿 | 先看目标界面和 Skydive 面板，确认是否仍在执行，不要盲目重试 |

## 安全、开发与许可

桌面操作会涉及屏幕内容、鼠标、键盘和账号额度。仅在自己授权的低风险环境使用。不要用于密码、令牌、患者信息、敏感客户资料、付款、删除、外发、权限更改或真实业务提交。窗口匹配和提示词不能构成系统级隔离。详见 [安全边界](SECURITY.md)。

[手动配置和 MCP 参数](docs/manual.md) · [构建、测试与验证记录](docs/development.md) · [提交问题](https://github.com/kxbinger-tech/skydive-windows-mcp/issues)

项目采用 [MIT 许可](LICENSE)。实现参考了 [Skydive Bridge for Codex](https://github.com/1510207073/skydive-bridge) 的工作流程和测试设计，保留[原作者许可和来源](THIRD-PARTY.txt)。本项目由社区独立维护，与 OpenAI 及参考项目维护者没有官方隶属关系。
