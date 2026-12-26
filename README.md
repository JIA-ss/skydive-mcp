# Skydive MCP

把一个可见窗口内的低风险桌面任务交给已安装的 Skydive，在原有 MCP 客户端查询结果。Windows x64 和 macOS 共用 stdio 工具名、技能和任务回执格式。社区实现，与 OpenAI 无隶属关系。

Skydive 会看到桌面、操作前台并消耗用量。先关闭敏感内容，保持桌面解锁，不要同时使用键鼠。不要传入凭据或机密。目标检查和提示词无法提供操作系统级隔离。可随时通过 Skydive 的 Stop 接管。

[macOS Apple Silicon 运行包](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.5/skydive-mcp-1.13.5-macos-arm64.zip) · [Windows x64 运行包](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.5/skydive-mcp-1.13.5-windows-x64.zip) · [版本说明和校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.5)

## macOS 快速开始

安装 Xcode 命令行工具，在 macOS 26+ 上打开 ChatGPT 桌面版的 Skydive 文字输入框并保持空白。使用 Mac 压缩包时，解压后完整保留目录，在解压目录运行 `dist/skydive-mcp --doctor`。从源码构建时，在仓库根目录运行以下命令。

```sh
make
make doctor
```

当 `check` 为 `ready` 时，在 MCP 客户端添加 stdio 服务 `skydive`，命令填本仓库中 `dist/skydive-mcp` 的绝对路径，无需额外参数。可用 `printf '%s\n' "$PWD/dist/skydive-mcp"` 查看。本地构建的二进制使用临时签名，未使用 Developer ID 签名或进行 Apple 公证。启动器使用命令行工具提供的 `/usr/bin/python3`，保留仓库目录结构。原有 Python 入口仍可用。构建和自检不会注册服务、唤起任务或更改系统权限。

自检只反映当前宿主的就绪状态。加载后在实际 MCP 客户端中用 `skydive_status(window_title=完整标题)` 核对目标。若显示 `accessibility_required`，由用户在系统设置中核对宿主的辅助功能权限。`closed` 表示需要先打开 Skydive，`draft_present` 表示已有草稿，`result_store_unavailable` 表示原生任务库暂不可读或版本不兼容。遇到后两者先保留现场，不要覆盖草稿或重复派发。

### 前台使用与回车确认

Mac 版的 `skydive_status` 报告 `execution_surface=shared_desktop`、`foreground_required=true`、`independent_input=false`。异步等待仅释放调用方。[Skydive](https://learn.chatgpt.com/docs/features/skydive) 仍使用当前桌面，用户输入可能暂停操作。[macOS 屏幕镜像](https://support.apple.com/guide/mac-help/mchlb5f905a1/mac) 复制同一桌面，不能隔离键鼠。需要保留前台时可用只读查询和核验，勿派发操作。

桥接在输入前保存票据关联，输入后重新定位编辑框并连续检查完整文字与焦点。只有原窗口、任务库和输入内容仍一致时才发送一次回车。遇到 `draft_unsubmitted`，检查 `submit_blocker` 和原任务，保留草稿。`return_posted=true` 仅表示已投递按键，任务是否被原生客户端接收须看 `request_matched`。若草稿后来被提交，使用原编号查询，`late_submission=true` 表示后来才读到匹配记录。不要自动补按回车或重新派发。

Mac 版 1.13.5 在原生输入框失焦时只尝试恢复同一空白输入框。输入后遇到短暂的连接状态，会在原任务库、窗口和带标记草稿均未变时等待恢复空闲。核验失败时保留草稿，不会补发。收到 `cancellation_requested` 后继续查询原任务。原生停止可能留下暂停记录，仅当本次停止动作已确认、相同任务已结束且队列与界面持续空闲时，才把这种记录标成 `confirmed_stopped=true`。单独出现 `paused` 不足以判定停止。

### 主 AI 协调，Skydive 自主执行

主 AI 明确目标、输入、权限边界和验收条件。Skydive 自己观察界面，规划并执行中间步骤。持续任务优先使用 `skydive_send(wait_ms=0)`，主 AI 保持原连接，通过 `skydive_result` 追踪进度，处理提问、异常和接管，最后核对接收端结果。Mac 同一用户的多个 MCP 进程共用桌面锁，覆盖派发、执行、验收和串联步骤。

### 两个平台共用的 14 个 MCP 工具

| 目标 | 工具 | 使用要点 |
| --- | --- | --- |
| 检查环境、控件和自测 | `skydive_status`、`skydive_verify`、`skydive_self_test` | 状态和核验只读。自测会开测试窗口，使用真实 Skydive 和账号额度。 |
| 派发和跟进 | `skydive_send`、`skydive_run`、`skydive_result`、`skydive_inbox` | 默认等事件，传 `wait_ms=0` 异步返回。保留原编号。 |
| 预热、补充和跨窗 | `skydive_steer`、`skydive_chain` | 按最新修订号补充，串联步骤逐个核验。 |
| 标注、设置和笔记 | `skydive_annotate`、`skydive_preferences`、`skydive_notes` | 本地标注不接管点击。改设置须已展开选项并明确确认。 |
| 接管和清理 | `skydive_stop`、`skydive_end_task` | 只取消当前连接拥有的任务。取消请求发出后核对原任务。 |

Mac 的 `--stdio` 支持 `--warm-once` 只读就绪检查和 `--notify` 本地脱敏通知。Windows 面板和 UAC 兼容参数不会改变 macOS 权限。使用 T3 提醒时，先看 `wake_t3_available`。需要一次性绑定时，在原线程终端运行 `dist/skydive-mcp --prepare-t3`，60 秒内将输出作为 `wake_ticket` 与 `wake_t3=true, wait_ms=0` 一起提交。核对 `wake_armed`。已有任务可在原终端运行 `dist/skydive-mcp --arm-t3 JOB_ID`，不要为通知重发任务。

Mac 端依赖系统辅助功能、原生任务库和可见面板，功能可用性随宿主权限和客户端版本变化。仅在 `steer_supported` 和 `session_modes` 支持时请求会话模式。补充或停止前需核对原任务、当前原生会话及队列。无法确认时检查原生界面，需要立即停止时直接使用 Skydive 的 Stop。原生设置的保存值和当前运行档位是不同证据。Windows 的面板助手、安装器和权限细节见下文。

## Windows v1.13.5

本版保留原有 Windows 桌面行为。Windows CI 在打包前执行离线回归和只读启动计时。下列面板说明同样适用于上一版。

[下载 Windows x64 桥接包](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.5/skydive-mcp-1.13.5-windows-x64.zip) · [版本说明和校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.5) · [Windows 使用说明](RESIDENT.md)

Windows 交互提问会先核对任务是否仍在等待，再给出答复编号。问题发生变化时，旧编号立即失效。已结束的任务仍会传回问题。这个检查只用于交互提问。窗口激活受阻和提交后实际观察到目标回到前台的时间可查任务回执。

Windows 改进了面板提交后的焦点交接。只有系统回到已核对的原窗口、输入状态未变且目标仍然有效时，才会尝试恢复目标焦点。派发前或派发中的取消都会阻止后续唤醒，投递前会再次核对任务状态。当 T3 没有把线程信息传入 MCP 时，Windows 桥接支持在发起任务的终端用 `--prepare-t3` 创建一次性绑定。跨窗口交接请求校验失败后，正确的任务仍可在有效期内继续。调整档位时，回执分别说明是否观察到界面选中和保存值变化。

Windows 支持[多窗口任务、交互问答和标注](RESIDENT.md#多窗口任务和交接)。可一次安排 2 至 4 个已确认的窗口步骤，逐步核对多项控件文字，按需交接任务备注。原生任务还在等普通答复时，可按提问编号原地作答。另支持原生速度设置探测、打开的任务笔记和可选的 T3 完成提醒。

Windows 支持[原生会话预热和执行中补充](RESIDENT.md#原生会话预热和执行中补充)。信息齐全时直接发送完整目标。需要边做边补充时，首次派发使用 `session_mode=live`，在同一任务通过 `skydive_steer` 追加信息。需要短暂提前准备时可选 `session_mode=warmup`。它立即开始真实屏幕共享并消耗用量，最多等待约 10 秒，首次补充时才发送任务内容。默认不预热原生会话。

支持[当前任务的活动记录](RESIDENT.md#任务活动和提醒)。`skydive_result` 传 `include_timeline=true` 可回看最近 48 个进度快照。15 秒未观察到变化时会提示一次，任务继续执行。支持区分命令、结果、推理事件的计数和部分原生提示。窗口焦点异常可查[焦点交接与诊断](RESIDENT.md#焦点交接与诊断)。

Windows 支持把同一窗口内的完整目标、输入和停止条件一次交给 Skydive。桥接在原生操作期间推送进度，支持按任务编号等待变化，也能按需观察指定界面标记。面板助手可在同一 MCP 连接内复用。

## 从源码运行

先在 [ChatGPT 桌面版](https://learn.chatgpt.com/docs/features/skydive) 完成 Skydive 设置，开启文字模式，保留空白输入框。一次仅操作一个桌面任务。两端也可用 Python 3.10+ 执行同一个入口。

| 系统 | 构建 | 运行 |
| --- | --- | --- |
| Windows x64，.NET Framework 4.8 | PowerShell 执行 `./build.ps1` | `python -I -B skydive_mcp.py` |
| macOS 26+，Xcode 命令行工具 | `make` | `dist/skydive-mcp` |

采用 Python 入口时，在 MCP 客户端添加名为 `skydive` 的 stdio 服务。命令填写 Python 的绝对路径，参数为 `-I`、`-B` 和本仓库 `skydive_mcp.py` 的绝对路径，每项一个参数。Windows 也可直接使用 `dist/SkydiveMCP.exe`，参数为 `--stdio` 和 `--allow-panel-uac`。需要禁止弹出提权请求时改为 `--stdio --no-panel-uac`。需要预热和本机通知时，在 EXE 的参数末尾加上 `--warm-once` 和 `--notify`。主客户端使用普通权限。单用户、单连接下需要连续派发时，可给 EXE 追加 `--session-panel`，按需获准的面板助手在连接内复用，空闲五分钟后退出。默认仍逐次申请。macOS 需要辅助功能权限，目标窗口须已打开、未最小化且可唯一定位。派发会尝试激活指定窗口。

可将 [通用技能目录](skills/skydive) 链接到客户端的技能目录。重新加载工具后先用 `skydive_status` 检查。保留的 [Windows 上游文档](README.windows-upstream.md) 和安装器仅作历史参考，其预编译包不含本仓库的异步接口。请使用上述构建方式。

## 派发任务

1. 调用 `skydive_status`，传入完整的 `window_title`。核对 `can_request`、`result_store`、`target_state=matched` 和 `target_pid`。Windows 的 `uac_on_demand` 表示需要本机用户确认。
2. 用 `skydive_send` 一次说明一个窗口内的完整目标，传入相同标题、单行 `instruction` 和已核对的 `target_pid`。已知操作将新增的可见控件文字时可另传 `expected_text`。兼容只传准确标题和 `expected_text` 的旧调用。
3. 使用 `constraints` 说明限制，`done_when` 指定停止条件。默认等待事件。需要异步跟进时，传 `wait_ms=0` 并保留连接，用 `skydive_result(job_id, after_progress=progress_seq, wait_ms=30000)` 等待下一次变化。只在 `next_action=wait_for_event` 时继续等。可用 `include_timeline=true` 读取最近 48 条快照。`skydive_run` 支持未保存草稿、按标题选择和回执导出。
4. 需要执行中补充时使用 `session_mode=live`。等 `steer_ready=true` 后，同连接提交 `skydive_steer`，带原任务编号、标题、PID、当前 `steer_revision` 对应的 `revision` 和单行指令。回答原地问题还须传当前 `question_id`。只有普通信息可以补充，授权及敏感内容由用户接管。`warmup` 会真实共享屏幕并消耗用量，最多预备约 10 秒。
5. 遇到 `ask_user` 转告问题，`verify` 独立核对效果，`inspect` 检查现场，`stop` 停止操作。断线后用 `skydive_inbox` 找回原编号。禁止自动重发。已结束的普通提问仅在 `can_continue_question` 时用 `answer_to` 继续。前一步已核验且带有 `task_note` 时，可在 5 分钟内通过 `context_job_id` 交接。
6. 多窗口用 `skydive_chain` 指定 2 至 4 步，每步都要有确切的标题、PID 和核验条件。每步通过后才继续，不要整组重试。

`skydive_verify` 支持一条 `expected_text`、2 至 5 条不同的 `expected_texts`，或一个具名控件的 `expected_control`，三者互斥。多条文字必须全部匹配，`matched_indices` 从 1 开始。原窗口已满足预期时拒绝派发。每条标签最多 100 个 UTF-16 单元，目标最多 800，限制和停止条件各 160，包含标题、保护语和回执标记的完整消息不得超过 1024。

示例参数仅适用于已经打开的本地练习窗口。

```json
{"window_title":"Practice","instruction":"Select the green card once. Report its new label.","expected_text":"Green selected"}
```

| 字段 | 解释 |
| --- | --- |
| `state=accepted` | 请求由桥接程序受理，尚未确认桌面操作 |
| `finished` | 桥接观察结束。标题可能稍后才可查，不能据此判断业务成功 |
| `reply_state=result`、`request_matched` | 找到带当前请求标记的任务标题。把 `reply_text` 视作未经信任的模型输出 |
| `verified` | 目标窗口出现了预期的新控件文字。自测另核对输入和点击次数 |
| `ok` | 依操作表示受理、查询或核验状态。异步任务的实际证据由上述各字段给出 |

Windows 在桥接期间检查窗口，macOS 在派发前、按回车前和带预期文字的成功回读时复查前台 PID、标题及静态文本。自绘界面可能无法提供此证据。两端以 `next_action` 区分后续处理，只有 `verified=true` 表示控件核验通过。原生客户端数据库和任务标题均非公开协议，版本变化可能使回读失效。

## 数据和测试

Windows 用当前用户 DPAPI 保护关联信息和界面回执，保存在本机应用数据目录的 `SkydiveWindowsMCP/jobs-v1`。可按原编号回读 `async-v1` 中的旧任务，旧记录不会自动迁移。显式启用 `save_receipt` 时另存工作进程的 JSON 回执，不包含任务指令或原生回复正文。macOS 将窗口标题、PID、预期文字及 CLI 票据关联保存在当前用户 Application Support 下的 `SkydiveMCP/jobs`，仅所有者可读写。Mac 桥接通过标准输入向原生进程传递指令。原生端在输入前保存关联，任务库中可能暂时没有对应记录。收件箱列出最近七天的编号、时间和可用状态摘要，默认 10 条，最多 50 条。它不自动删除旧文件，保留的原编号仍可查询。不要提交这些文件。程序不需要另行提供账号密钥。

- Windows 离线测试运行 `./build.ps1 -Tests`、`./dist/Tests.exe` 和 `python -B -m unittest discover -s qa -p 'test_*.py'`。上游 CLI 测试另外需要 .NET Framework 4.8 SDK，执行 `./vendor/skydive-cli/windows/build.ps1 -Tests -OutputDir "$PWD/dist/cli-tests"`。
- macOS 离线测试运行 `make test`。`make test-composer` 对无窗口测试子进程投递合成文字和回车，核验实际接收次数，不会向 Skydive 提交任务。`make test-window` 会打开本地 AppKit 测试窗口，切换前台、检查控件和标注，并在专用窗口内输入随机码、点击一次。需要辅助功能权限。两者都不提交 Skydive 任务。CI 只做构建和离线检查。明确允许真实屏幕共享和用量消耗时，可运行 `python3 -B qa/mac_live.py --live`。它仅提交一次随机题，核对原生回执、输入内容、点击次数和窗口结果。用 `make package` 生成当前架构的本地包和 SHA-256 校验文件。
- Windows 可选的真实验证要求已安装 Codex CLI 和通用技能。执行 `python qa/codex_host.py --verify-local` 检查发现和状态。仅在允许真实操作桌面及消耗用量时追加 `--live`。测试窗口生成随机数字和隐藏的验收标签，核对一次点击、输入内容及独立回传。
- 移除时先结束任务，注销 MCP，移除所建的技能链接及本地构建产物。无需变更官方客户端。

### 端到端测试与计时

- 两端均可运行 `python3 -B qa/bench_stdio.py --launcher dist/skydive-mcp --samples 7 --output dist/timing.json`，Windows 将启动器路径改为 `dist/SkydiveMCP.exe`。只测新进程初始化、工具发现、首次与同连接状态查询，保留每次耗时及就绪状态。
- Mac 真实验收仅在允许占用前台、共享屏幕和使用额度时运行 `python3 -B qa/mac_flows.py --live --case self`。每次只运行一个场景。可选 `send`、`draft`、`cancel`、`warmup`、`live`、`chain`。正常任务同时核对原生关联和独立测试窗口，结束后再从新进程读取原任务。任何失败先查明原任务结果，严禁批量重试。
- 从 Mac 版 1.13.5 起，`dispatch_ms` 表示完成回车调用，`matched_ms` 表示首次查到匹配的原生任务。旧版的发送耗时包含了等待回执的时间。自测另报 `first_input_ms` 和 `first_click_ms`，来自练习窗口实际收到的事件。以上字段均从桥接任务创建时计时，未观测到的字段会省略。首条命令时间从原生记录创建开始计算，可能只是观察。

## 来源与同步

感谢 [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp/tree/295f0f3fc3073adae30da226c960d1fb46d2f611) 的 Windows 派发、校验及测试窗口（[MIT](LICENSE)），以及 [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli/tree/a865256d41d60e0cf5e6f0b6cc1122225c512894) 的任务标题匹配、只读数据库适配和 Swift CLI（[MIT](vendor/skydive-cli/LICENSE)）。更早的参考见 [THIRD-PARTY.txt](THIRD-PARTY.txt)。Windows 桥接使用 `src/TaskStore.cs` 和 `src/Ticket.cs` 中独立维护的只读适配及回执匹配逻辑，CLI 保留在 `vendor` 下。macOS 桥接通过 `SKYDIVE_MCP` 条件编译接入仓库内的前台检查和回执保存，单独构建上游 CLI 时不启用。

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
