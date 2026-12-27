<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/readme/hero-light.svg" />
  <img alt="Skydive MCP — 独立社区桌面桥接，支持单窗受控派发与本地独立核验" src="docs/readme/hero-light.svg" width="100%" />
</picture>

<p>
  <a href="https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.9/skydive-mcp-1.13.9-macos-arm64.zip"><img src="docs/readme/badge-macos.svg" alt="macOS 26+ Apple Silicon" height="26" /></a>
  <a href="https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.9/skydive-mcp-1.13.9-windows-x64.zip"><img src="docs/readme/badge-windows.svg" alt="Windows x64 .NET 4.8" height="26" /></a>
  <a href="https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.9"><img src="docs/readme/badge-release.svg" alt="Release v1.13.9" height="26" /></a>
  <a href="LICENSE"><img src="docs/readme/badge-community.svg" alt="独立社区项目 MIT" height="26" /></a>
</p>

<p>在 Claude Code、Codex、Gemini 等 MCP 客户端里，把桌面任务交给本机的 <a href="https://learn.chatgpt.com/docs/features/skydive">Skydive</a>。<br/>
主 AI 给出目标，Skydive 观察并操作窗口。你可以跟进进度、补充信息、核对结果。</p>

**[下载 macOS (Apple Silicon)](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.9/skydive-mcp-1.13.9-macos-arm64.zip)** · **[下载 Windows (x64)](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.9/skydive-mcp-1.13.9-windows-x64.zip)** · [发布说明与校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.9)

[快速开始](#快速开始) · [验证首个任务](#验证首个任务) · [工具一览](#工具一览) · [常见排障](#常见排障) · [安全说明](SECURITY.md) · [通用技能](skills/skydive)

</div>

> [!WARNING]
> 真实任务会共享当前屏幕、使用键鼠并消耗账号额度。请先隐藏敏感内容，执行时避免同时操作。如需接管，点击原生 **Stop**。窗口检查无法提供系统级隔离。

## 一次任务如何完成

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/workflow-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/readme/workflow-light.svg" />
  <img alt="主 AI 定目标、Skydive MCP 本地桥接锁定窗口与焦点、Skydive 可见桌面执行与独立只读核验闭环" src="docs/readme/workflow-light.svg" width="100%" />
</picture>

例如，在练习窗口选中绿色卡片。主 AI 指定窗口和目标，Skydive 自己找到卡片并操作。桥接先匹配本次原生任务，再检查原窗口是否出现新的 `Green selected` 标签。如果只有文字回复，就需要另行核对。

## 快速开始

在 [ChatGPT 桌面版](https://learn.chatgpt.com/docs/features/skydive) 完成 Skydive 设置，切到文字模式并确认输入框为空。桌面保持解锁，每次只运行一个任务。

### macOS · Apple Silicon

需要 macOS 26+ 与 Xcode 命令行工具。解压后保留整个目录，在包的根目录运行 `dist/skydive-mcp --doctor`。从源码构建时运行以下命令。

```sh
make && make doctor
printf '%s\n' "$PWD/dist/skydive-mcp"
```

确认 `check` 为 `ready` 后，把启动器的绝对路径填入 MCP 客户端。当前包使用本地临时签名，未经公证。启动器调用 `/usr/bin/python3`，构建与自检不会注册系统服务或修改权限。

```json
{
  "mcpServers": {
    "skydive": {
      "command": "/path/to/skydive-mcp/dist/skydive-mcp",
      "args": ["--stdio"]
    }
  }
}
```

加载后调用 `skydive_status(window_title=完整标题)`，核对实际宿主的辅助功能权限与目标窗口。

### Windows · x64

需要 Windows x64 与 .NET Framework 4.8。解压后，将以下配置中的路径换成包内 `SkydiveMCP.exe` 的绝对路径。

```json
{
  "mcpServers": {
    "skydive": {
      "command": "C:\\path\\to\\skydive-mcp\\SkydiveMCP.exe",
      "args": ["--stdio", "--allow-panel-uac"]
    }
  }
}
```

- 按需调整参数：禁止提权弹窗改用 `--no-panel-uac`；预热检查或本机通知追加 `--warm-once`、`--notify`；单用户单连接连续派发可追加 `--session-panel`（获准面板助手空闲 5 分钟退出，默认逐次申请）。
- 源码构建或 Python 入口：PowerShell 运行 `./build.ps1`，或在 MCP 客户端填写 Python 绝对路径，参数依次为 `"-I"`、`"-B"` 与 `skydive_mcp.py` 绝对路径。
- 进阶能力见 [Windows 使用说明](RESIDENT.md)。历史参考的 [Windows 上游文档](README.windows-upstream.md) 预编译包不含本仓库异步接口，请使用上述构建或 v1.13.9 发布包。

可将 [通用技能目录](skills/skydive) 链接到客户端技能目录，让主 AI 自动遵循单窗派发与核验约束。

### 接入 Claude Code

在包的根目录运行以下命令，为当前用户注册服务并链接技能，然后新开会话。Windows 请改用上文的程序路径与参数。

```sh
claude mcp add --scope user skydive -- "$PWD/dist/skydive-mcp" --stdio
mkdir -p "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/skills"
ln -s "$PWD/skills/skydive" "${CLAUDE_CONFIG_DIR:-$HOME/.claude}/skills/skydive"
claude mcp get skydive
```

- 使用独立 `CLAUDE_CONFIG_DIR` 的宿主不会读取 `~/.claude/skills`，需在各自的配置目录建立链接。两端服务都会在握手时下发精简流程，未装技能时仍可按流程派发。
- Claude Code 默认按需加载工具。持续任务用 `wait_ms=0` 派发，再用 `skydive_result(wait_ms=30000)` 跟进。超过两分钟的单次调用默认转入后台，`claude -p` 会丢失其结果。
- 免去逐次确认可在权限设置中允许 `mcp__skydive__*`。这会同时放行桌面操作，请按需选择，或只允许 `mcp__skydive__skydive_status` 等只读工具。
- 检查脚本只在源码仓库中提供，发布包不含 `qa` 目录。在仓库根目录运行 `python3 -B qa/claude_host.py`，用一次真实 Claude 回合检查发现与状态，会消耗 Claude 用量。追加 `--live` 会操作本地练习窗口，并消耗 Skydive 额度。

---

## 验证首个任务

**快速自测**　先运行 `skydive_status()`，确认面板空闲且没有草稿。允许共享屏幕并使用额度时，调用 `skydive_self_test`。它会打开临时练习窗口，核对随机码和点击次数。

**接入自己的窗口**　下面用已打开的示例窗口 `Practice` 演示。把标题、目标和预期结果换成你实际看到的内容。

1. 调用 `status = skydive_status(window_title="Practice")`，确认 `can_request=true`、`result_store=true`、`target_state=matched`，并核对返回的进程。Windows 若提示 `uac_on_demand`，提交时需要在本机确认。
2. 把刚核对的进程传给 `skydive_send`，只派发一次。以下为伪代码。

   ```python
   job = skydive_send(
       window_title="Practice",
       target_pid=status.target_pid,
       instruction="Select the green card once. Report its new label.",
       expected_text="Green selected",
       wait_ms=0,
   )
   ```

3. 在原连接上，只要 `next_action=wait_for_event`，就用最新进度读取下一条变化。遇到 `ask_user` 转告提问，`verify` 核对实际结果，`inspect` 检查现场，`stop` 立即停下。断线后用 `skydive_inbox` 找回原任务，切勿重发。

   ```python
   while job.next_action == "wait_for_event":
       job = skydive_result(
           job_id=job.job_id,
           after_progress=job.progress_seq,
           wait_ms=30000,
       )
   ```

4. 核对 `request_matched=true` 与 `verified=true`。前者说明原生任务匹配，后者说明原窗口出现预期控件状态。需要验证业务结果时，还要检查对应的业务记录。

---

## 工具一览

macOS 与 Windows 共用以下 14 个 MCP 工具。

| 类别 | 工具 | 使用要点 |
| --- | --- | --- |
| 检查与自测 | `skydive_status`、`skydive_verify`、`skydive_self_test` | 状态与核验均为只读；自测会打开本地练习窗口并调用真实 Skydive 消耗额度。 |
| 派发与跟进 | `skydive_send`、`skydive_run`、`skydive_result`、`skydive_inbox` | 持续任务优先传 `wait_ms=0` 异步返回；始终保留原任务编号。 |
| 补充与串联 | `skydive_steer`、`skydive_chain` | 执行中补充须带最新修订号；多窗口串联按步骤逐个核验。 |
| 标注与设置 | `skydive_annotate`、`skydive_preferences`、`skydive_notes` | 本地标注不接管点击；修改原生设置须已展开选项并明确确认。 |
| 接管与清理 | `skydive_stop`、`skydive_end_task` | 只取消当前连接拥有的任务；请求停止后仍须核对原任务状态。 |

<details>
<summary>展开派发细则、会话模式（live / warmup）、多窗串联与参数上限</summary>

- **异步与草稿选项**：`skydive_send` 兼容只传准确标题与 `expected_text` 的旧调用。`skydive_result` 传入 `include_timeline=true` 可回看最近 48 条进度快照。`skydive_run` 支持未保存草稿、按标题选择和回执导出。
- **执行中补充与预热**：需要边做边补充时，首次派发传 `session_mode=live`，待 `steer_ready=true` 后在同一连接调用 `skydive_steer`，附上原任务编号、标题、PID、与当前 `steer_revision` 一致的 `revision` 及单行补充指令；回答原地提问还须传 `question_id`。仅普通信息可补充，授权与敏感操作须由用户接管。`session_mode=warmup` 会立即开始真实屏幕共享并消耗用量（最多预备约 10 秒），首次补充时才发出任务内容，默认不启用。
- **续答、交接与多窗串联**：已结束的普通提问仅在 `can_continue_question=true` 时通过 `answer_to` 继续。前一步已核验且带有 `task_note` 时，可在 5 分钟内通过 `context_job_id` 交接。多窗口操作用 `skydive_chain` 指定 2 至 4 步，每步须提供确切标题、PID 与核验条件，前一步通过后才进入下一步，禁止整组重试。
- **核验条件与字符上限**：`skydive_verify` 支持单条 `expected_text`、2 至 5 条互异的 `expected_texts` 或单个具名控件的 `expected_control`（三者互斥，多条须全部匹配，`matched_indices` 从 1 开始）。目标窗口已满足预期时会拒绝派发。长度均按 UTF-16 单元计：单条标签最多 100，`instruction` 最多 800，`constraints` 与 `done_when` 各 160，完整消息不超过 1024。

</details>

---

## 安全边界与回执证据

桥接严格区分“受理”“观察结束”“原生任务匹配”与“目标控件已出现预期变化”。完整边界与反馈说明见 [SECURITY.md](SECURITY.md)。

| 回执字段 | 含义与判定原则 |
| --- | --- |
| `state=accepted` | 桥接已受理请求，尚未确认桌面端开始执行。 |
| `finished` | 观察阶段结束；原生标题可能稍后才可读到，不能单独据此认定业务成功。 |
| `reply_state=result`、`request_matched` | 在原生任务库匹配到带本次请求标记的记录；`reply_text` 仍视为未经信任的模型输出。 |
| `verified` | 目标窗口的辅助功能或 UIA 控件树中出现了预期文字（自测还会核对输入与点击次数）。 |
| `ok` | 仅表示本次工具调用本身是否正常完成，异步结果一律以上述证据字段与 `next_action` 为准。 |

Windows 在桥接期间持续检查窗口，macOS 在派发前、发送回车前及带预期文字的成功回读时复查前台 PID、标题与静态文本。自绘界面可能无法暴露控件文字，原生客户端的私有库与标题格式也可能随更新变化。

---

## 常见排障

| 状态或现象 | 原因 | 处理方式 |
| --- | --- | --- |
| `accessibility_required` | 当前 MCP 宿主尚未获得 macOS 辅助功能权限 | 在系统设置中为实际 MCP 宿主授权后重查 `skydive_status`（`--doctor` 仅反映终端宿主）。 |
| `closed` | 原生 Skydive 面板未打开或输入框不可见 | 在 ChatGPT 桌面版打开 Skydive 文字输入框并保持空白。 |
| `draft_present` | 原生输入框存在未提交草稿 | 保留现场并先查看已有草稿，不要覆盖或重复派发。 |
| `result_store_unavailable` | 原生任务库暂不可读或客户端版本不兼容 | 保留现场，检查客户端版本与本地状态，不要重复派发。 |
| `draft_unsubmitted` | 回车前二次核验未通过，桥接拒绝提交 | 检查 `submit_blocker` 与原任务状态并保留草稿；`return_posted=true` 只说明投递了按键，接收以 `request_matched` 为准，迟读会标 `late_submission=true`，切勿补按回车或重发。 |
| `cancellation_requested` / `paused` | 已请求停止，原生端可能留下暂停记录 | 继续查询原任务；仅在确认停止且队列与界面持续空闲时标记 `confirmed_stopped=true`。需要立刻中止请直接点击原生 **Stop**。 |
| 断线或超时 | 客户端连接中断或等待超时 | 调用 `skydive_inbox` 找回原任务编号继续查询，禁止盲目重发。 |

---

## 进阶参考与离线测试

**macOS v1.13.9**　状态、核验、补充或设置读取卡住时，仍会立即受理 `skydive_stop`。等待首次匹配或重连查询时，任务库写入可提前唤醒读取。通知只触发复查。跟进同一任务时复用读取进程，每次重新打开只读任务库，核对请求与提交记录。面板忙碌、焦点改变或输入被修改时都不会强按回车。原生服务启动和执行时间仍会波动。

日常离线回归不连接真实 Skydive，也不消耗账号额度：

```sh
# macOS 离线构建与测试
make test

# Windows PowerShell 离线构建与测试
./build.ps1 -Tests
./dist/Tests.exe
python -B -m unittest discover -s qa -p 'test_*.py'
```

卸载时先结束进行中的任务，在 MCP 客户端注销 `skydive` 服务，删除技能链接与本地构建目录即可，无需改动官方 ChatGPT 客户端。

<details>
<summary>展开平台差异、macOS / Windows 运行细则与 T3 唤醒说明</summary>

| 维度 | macOS Apple Silicon | Windows x64 |
| --- | --- | --- |
| **执行桌面与隔离** | `execution_surface=shared_desktop`、`foreground_required=true`、`independent_input=false`。异步等待只释放调用方，[macOS 屏幕镜像](https://support.apple.com/guide/mac-help/mchlb5f905a1/mac) 仍共享同一桌面，无法隔离键鼠。 | 同样在可见桌面运行，提交后短暂尝试恢复已核对原窗口的焦点，但采样检查无法消除同时发生的焦点切换竞态。 |
| **系统权限与签名** | 依赖当前宿主辅助功能权限，目标窗口须已打开、未最小化且可唯一定位；本地构建为临时签名、未经公证。 | 主客户端以普通权限运行，面板操作按需弹出 UAC 提权确认（或通过 `--no-panel-uac` 禁用）。 |
| **会话与扩展能力** | 仅在 `steer_supported` 与 `session_modes` 声明支持时请求会话模式，可用性随宿主权限与客户端版本变化。 | 支持多窗口串联、原地交互问答、透明标注、时间线快照、原生会话 `live` / `warmup` 预热及面板助手复用。 |
| **协议与界面边界** | 辅助功能树只能核对静态文字与控件属性，无法证明像素可见或业务成功；同一用户多 MCP 进程共用桌面锁。 | 依赖原生任务库、UIA 控件树及 Codex 本地事件格式，自绘界面与客户端升级均可能影响回读。 |

- **macOS 前台、回车确认与 T3 唤醒**：需要保留前台供人工使用时，只调用只读状态与核验，不要派发桌面操作；执行期间用户输入可能触发暂停。桥接在写入前保存票据关联，写入后重新定位编辑框并连续核对完整文本与焦点，一致时才投递一次回车；输入框失焦时仅尝试恢复同一空白输入框，遇到短暂连接波动会在状态未变时等待恢复空闲，核验失败保留草稿且绝不补发。原生设置的已保存值与当前运行档位属于不同证据，核对时须区分。`--stdio` 支持 `--warm-once` 与 `--notify`（传入 Windows 面板或 UAC 兼容参数不会改变 macOS 权限）。使用 T3 提醒前先查看 `wake_t3_available`：在原线程终端运行 `dist/skydive-mcp --prepare-t3`，60 秒内把输出作为 `wake_ticket` 随 `wake_t3=true` 与 `wait_ms=0` 提交并核对 `wake_armed`；运行中任务可在原终端运行 `dist/skydive-mcp --arm-t3 JOB_ID`，不要为补通知重发任务。
- **Windows 面板助手、焦点交接与进阶入口**：交互提问会先核对任务是否仍在等待再发出答复编号，问题变化时旧编号立即失效，已结束任务仍会传回问题；窗口激活受阻与回到前台耗时可在回执查看。面板提交后仅在回到已核对原窗口、输入状态未变且目标仍有效时尝试恢复焦点；取消会阻止后续唤醒且投递前复查状态；调整速度档位分别记录界面选中状态与保存值变化。T3 未传线程信息时也支持在发起终端用 `--prepare-t3` 创建一次性绑定。Windows CI 打包前执行离线回归与只读启动计时。详见 [Windows 使用说明](RESIDENT.md)：[多窗口任务和交接](RESIDENT.md#多窗口任务和交接)、[原生会话预热和执行中补充](RESIDENT.md#原生会话预热和执行中补充)、[任务活动和提醒](RESIDENT.md#任务活动和提醒)、[焦点交接与诊断](RESIDENT.md#焦点交接与诊断)。

</details>

<details>
<summary>展开本地存储、进阶测试命令、真实桌面验收与耗时字段</summary>

- **本地数据与隐私**：Windows 使用当前用户 DPAPI 保护关联与界面回执，存于应用数据目录 `SkydiveWindowsMCP/jobs-v1`（旧版 `async-v1` 可按原编号只读回查，不自动迁移；显式 `save_receipt` 另存 JSON 回执，不含指令或回复正文）。macOS 将窗口标题、PID、预期文字与 CLI 票据关联存于 `~/Library/Application Support/SkydiveMCP/jobs`（仅所有者可读写；输入前即写入关联，任务库可能暂时查不到对应记录）。`skydive_inbox` 默认列出最近 7 天内最多 10 条（上限 50 条）摘要，不自动删除旧文件。请勿将本地状态文件提交到版本库；程序无需额外配置账号密钥。
- **进阶离线测试与打包**：macOS 可执行 `make test-composer`（向无窗口测试子进程投递合成文字与回车）、`make test-window`（本地 AppKit 测试窗口，需辅助功能权限，不提交 Skydive 任务）与 `make package`（生成本地压缩包与 SHA-256 校验文件）；CI 仅执行构建与离线检查。Windows 上游 CLI 测试另需 .NET Framework 4.8 SDK，执行 `./vendor/skydive-cli/windows/build.ps1 -Tests -OutputDir "$PWD/dist/cli-tests"`。
- **只读计时与连续核验**：两端均可运行 `python3 -B qa/bench_stdio.py --launcher dist/skydive-mcp --samples 7 --output dist/timing.json`（Windows 改为 `dist/SkydiveMCP.exe`）测只读初始化与状态耗时。macOS 可运行 `python3 -B qa/mac_read_bench.py --samples 10 --check-markers --output dist/reads.json`（支持 `--baseline` 交替对比旧启动器；需辅助功能权限，不执行真实 Skydive 任务）。
- **可选真实桌面验证（会共享屏幕并消耗额度）**：仅在明确授权真实操作与额度消耗时运行。macOS 单次随机题执行 `python3 -B qa/mac_live.py --live`；分场景验收执行 `python3 -B qa/mac_flows.py --live --case self`（每次仅跑一个场景，可选 `send`、`draft`、`cancel`、`warmup`、`live`、`chain`，失败先查原任务结果，严禁批量重试）。Windows 先执行 `python qa/codex_host.py --verify-local`，确认后再追加 `--live`（需 Codex CLI 与通用技能）。
- **Mac 耗时字段**：自 1.13.5 起，`dispatch_ms` 表示完成回车调用，`matched_ms` 表示首次查到匹配原生任务，自测另报 `first_input_ms` 与 `first_click_ms`（均自桥接任务创建起计时，未观测到则省略；首条命令耗时自原生记录创建起算，可能仅代表观察步骤）。自 1.13.6 起另提供 `text_post_ms`、`composer_wait_ms` 与 `composer_busy_samples`。

</details>

---

## 致谢与许可

Skydive MCP 是采用 [MIT 许可](LICENSE) 的独立社区项目，与 OpenAI 无隶属或背书关系。感谢以下开源项目与贡献者：

- [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp/tree/295f0f3fc3073adae30da226c960d1fb46d2f611) — Windows 派发、校验与测试窗口基础（[MIT](LICENSE)）。
- [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli/tree/a865256d41d60e0cf5e6f0b6cc1122225c512894) — 任务标题匹配、只读数据库适配与 Swift CLI（[MIT](vendor/skydive-cli/LICENSE)）。
- 更早的参考与适配记录见 [THIRD-PARTY.txt](THIRD-PARTY.txt)。Windows 桥接在 `src/TaskStore.cs` 与 `src/Ticket.cs` 独立维护只读适配与回执匹配，CLI 保留在 `vendor` 目录；macOS 桥接通过 `SKYDIVE_MCP` 条件编译接入仓库前台检查与回执保存，单独构建上游 CLI 时不启用。

<details>
<summary>展开上游远端配置与同步命令</summary>

仓库保留两方完整提交历史。新克隆首次同步前先配置远端：

```sh
git remote add upstream https://github.com/kxbinger-tech/skydive-windows-mcp.git
git remote add --no-tags cli-upstream https://github.com/Wangnov/skydive-cli.git
git config remote.pushDefault origin
```

在工作区干净时分别拉取、检查差异与许可后再重新构建（第二个远端使用保留历史的 subtree）：

```sh
git fetch upstream
git merge upstream/main
git subtree pull --prefix=vendor/skydive-cli cli-upstream main
```

</details>
