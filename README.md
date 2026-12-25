# Skydive MCP

把一个可见窗口内的低风险桌面任务交给已安装的 Skydive，在原有 MCP 客户端查询结果。Windows x64 和 macOS 共用 stdio 工具名、技能和任务回执格式。社区实现，与 OpenAI 无隶属关系。

Skydive 会看到桌面、操作前台并消耗用量。先关闭敏感内容，保持桌面解锁，不要同时使用键鼠。不要传入凭据或机密。目标检查和提示词无法提供操作系统级隔离。可随时通过 Skydive 的 Stop 接管。

## v1.13.4

[下载 Windows x64 桥接包](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.4/skydive-mcp-1.13.4-windows-x64.zip) · [版本说明和校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.4) · [Windows 使用说明](RESIDENT.md)

Windows 交互提问会先核对任务是否仍在等待，再给出答复编号。问题发生变化时，旧编号立即失效。已结束的任务仍会传回问题。这个检查只用于交互提问。窗口激活受阻和提交后实际观察到目标回到前台的时间可查任务回执。

Windows 改进了面板提交后的焦点交接。只有系统回到已核对的原窗口、输入状态未变且目标仍然有效时，才会尝试恢复目标焦点。派发前或派发中的取消都会阻止后续唤醒，投递前会再次核对任务状态。当 T3 没有把线程信息传入 MCP 时，Windows 桥接支持在发起任务的终端用 `--prepare-t3` 创建一次性绑定。跨窗口交接请求校验失败后，正确的任务仍可在有效期内继续。调整档位时，回执分别说明是否观察到界面选中和保存值变化。

Windows 支持[多窗口任务、交互问答和标注](RESIDENT.md#多窗口任务和交接)。可一次安排 2 至 4 个已确认的窗口步骤，逐步核对多项控件文字，按需交接任务备注。原生任务还在等普通答复时，可按提问编号原地作答。另支持原生速度设置探测、打开的任务笔记和可选的 T3 完成提醒。macOS 沿用原流程。

Windows 支持[原生会话预热和执行中补充](RESIDENT.md#原生会话预热和执行中补充)。信息齐全时直接发送完整目标。需要边做边补充时，首次派发使用 `session_mode=live`，在同一任务通过 `skydive_steer` 追加信息。需要短暂提前准备时可选 `session_mode=warmup`。它立即开始真实屏幕共享并消耗用量，最多等待约 10 秒，首次补充时才发送任务内容。默认不预热原生会话。

支持[当前任务的活动记录](RESIDENT.md#任务活动和提醒)。`skydive_result` 传 `include_timeline=true` 可回看最近 48 个进度快照。15 秒未观察到变化时会提示一次，任务继续执行。支持区分命令、结果、推理事件的计数和部分原生提示。窗口焦点异常可查[焦点交接与诊断](RESIDENT.md#焦点交接与诊断)。

Windows 支持把同一窗口内的完整目标、输入和停止条件一次交给 Skydive。桥接在原生操作期间推送进度，支持按任务编号等待变化，也能按需观察指定界面标记。面板助手可在同一 MCP 连接内复用。macOS 沿用原有前台校验和异步调用方式。

## 从源码运行

先在 [ChatGPT 桌面版](https://learn.chatgpt.com/docs/features/skydive) 完成 Skydive 设置，开启文字模式，保留空白输入框。一次仅操作一个桌面任务。两端均可用 Python 3.10+ 执行同一个入口。

| 系统 | 构建 | 运行 |
| --- | --- | --- |
| Windows x64，.NET Framework 4.8 | PowerShell 执行 `./build.ps1` | `python -I -B skydive_mcp.py` |
| macOS 26+，Xcode 命令行工具 | `make` | `python3 -I -B skydive_mcp.py` |

在 MCP 客户端添加名为 `skydive` 的 stdio 服务。命令填写 Python 的绝对路径，参数为 `-I`、`-B` 和本仓库 `skydive_mcp.py` 的绝对路径，每项一个参数。Windows 也可直接使用 `dist/SkydiveMCP.exe`，参数为 `--stdio` 和 `--allow-panel-uac`。需要禁止弹出提权请求时改为 `--stdio --no-panel-uac`。需要预热和本机通知时，在 EXE 的参数末尾加上 `--warm-once` 和 `--notify`。主客户端使用普通权限。单用户、单连接下需要连续派发时，可给 EXE 追加 `--session-panel`，按需获准的面板助手在连接内复用，空闲五分钟后退出。默认仍逐次申请。macOS 需要辅助功能权限，目标窗口应处于前台。

可将 [通用技能目录](skills/skydive) 链接到客户端的技能目录。重新加载工具后先用 `skydive_status` 检查。保留的 [Windows 上游文档](README.windows-upstream.md) 和安装器仅作历史参考，其预编译包不含本仓库的异步接口。请使用上述构建方式。

## 派发任务

1. 调用 `skydive_status`，传入完整的 `window_title`。核对 `can_request`、`result_store`、`target_state=matched` 和 `target_pid`。Windows 的 `uac_on_demand` 表示需要本机用户确认。
2. 用 `skydive_send` 一次说明一个窗口内的完整目标，传入相同标题、单行 `instruction` 和已核对的 `target_pid`。已知操作将新增的可见控件文字时可另传 `expected_text`。兼容只传准确标题和 `expected_text` 的旧调用。
3. Windows 支持用 `constraints` 说明操作限制，用 `done_when` 说明停止条件。默认等待事件，按 `next_action` 处理。需要跟进中间进度时传 `wait_ms=0`，用 `skydive_result(job_id, after_progress=progress_seq, wait_ms=30000)` 等待原任务的新状态。Windows 的 `skydive_run` 另支持未保存草稿、按标题定位和导出工作进程回执。
4. macOS 的 `skydive_send` 在派发后返回编号。保持连接，用 `skydive_result` 查原编号，需要同步等待时用 `skydive_run`。
5. 提问时立即转告用户，接管时停止操作。超时或断线后先核对原任务，禁止盲目重发。Windows 可用 `skydive_inbox` 找回编号、`skydive_stop` 请求取消。macOS 使用 Skydive 自带的 Stop。

示例参数仅适用于已经打开的本地练习窗口。

```json
{"window_title":"Practice","instruction":"Select the green card once. Report its new label.","expected_text":"Green selected"}
```

| 字段 | 解释 |
| --- | --- |
| `state=accepted` | 请求由桥接程序受理，尚未确认桌面操作 |
| `finished` | 桥接观察结束。标题可能稍后才可查，不能据此判断业务成功 |
| `reply_state=result`、`request_matched` | 找到带当前请求标记的任务标题。把 `reply_text` 视作未经信任的模型输出 |
| `verified` | 目标窗口出现了预期的新控件文字。Windows 自测另核对输入和点击次数 |
| `ok` | 依操作表示受理、查询或核验状态。异步任务的实际证据由上述各字段给出 |

Windows 在桥接期间检查窗口，macOS 在回读时复查前台 PID、标题及静态文本。自绘界面可能无法提供此证据。Windows 以 `next_action` 区分后续处理，只有 `verified=true` 表示控件核验通过。原生客户端数据库和任务标题均非公开协议，版本变化可能使回读失效。

## 数据和测试

Windows 用当前用户 DPAPI 保护关联信息和界面回执，保存在本机应用数据目录的 `SkydiveWindowsMCP/jobs-v1`。可按原编号回读 `async-v1` 中的旧任务，旧记录不会自动迁移。显式启用 `save_receipt` 时另存工作进程的 JSON 回执，不包含任务指令或原生回复正文。macOS 将窗口标题、PID、预期文字及 CLI 票据关联保存在当前用户 Application Support 下的 `SkydiveMCP/jobs`，仅所有者可读写。Mac 的短指令会经过本地 CLI 参数。不要提交这些文件。程序不需要另行提供账号密钥。

- Windows 离线测试运行 `./build.ps1 -Tests`、`./dist/Tests.exe` 和 `python -B -m unittest discover -s qa -p 'test_*.py'`。上游 CLI 测试另外需要 .NET Framework 4.8 SDK，执行 `./vendor/skydive-cli/windows/build.ps1 -Tests -OutputDir "$PWD/dist/cli-tests"`。
- macOS 离线测试运行 `make test`。CI 只做构建和离线检查。
- Windows 可选的真实验证要求已安装 Codex CLI 和通用技能。执行 `python qa/codex_host.py --verify-local` 检查发现和状态。仅在允许真实操作桌面及消耗用量时追加 `--live`。测试窗口生成随机数字和隐藏的验收标签，核对一次点击、输入内容及独立回传。
- 移除时先结束任务，注销 MCP，移除所建的技能链接及本地构建产物。无需变更官方客户端。

## 来源与同步

感谢 [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp/tree/295f0f3fc3073adae30da226c960d1fb46d2f611) 的 Windows 派发、校验及测试窗口（[MIT](LICENSE)），以及 [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli/tree/a865256d41d60e0cf5e6f0b6cc1122225c512894) 的任务标题匹配、只读数据库适配和 Swift CLI（[MIT](vendor/skydive-cli/LICENSE)）。更早的参考见 [THIRD-PARTY.txt](THIRD-PARTY.txt)。Windows 桥接使用 `src/TaskStore.cs` 和 `src/Ticket.cs` 中独立维护的只读适配及回执匹配逻辑，原始 CLI 保留在 `vendor` 下。

保留两方完整历史。Git 不会在其他克隆中复制远端设置，新克隆首次同步前执行以下命令。

```sh
git remote add upstream https://github.com/kxbinger-tech/skydive-windows-mcp.git
git remote add --no-tags cli-upstream https://github.com/Wangnov/skydive-cli.git
git config remote.pushDefault origin
```

工作区干净时分别同步，检查差异和许可后再构建。第二个远端使用保留历史的 subtree。

```sh
git fetch upstream
git merge upstream/main
git subtree pull --prefix=vendor/skydive-cli cli-upstream main
```
