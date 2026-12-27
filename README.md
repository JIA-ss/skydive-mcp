<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/readme/hero-light.svg" />
  <img alt="Skydive MCP 独立社区桌面桥接" src="docs/readme/hero-light.svg" width="100%" />
</picture>

<p>
  <a href="https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.7/skydive-mcp-1.13.7-macos-arm64.zip"><img src="docs/readme/badge-macos.svg" alt="macOS 26+ Apple Silicon" height="26" /></a>
  <a href="https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.7/skydive-mcp-1.13.7-windows-x64.zip"><img src="docs/readme/badge-windows.svg" alt="Windows x64 .NET 4.8" height="26" /></a>
  <a href="https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.7"><img src="docs/readme/badge-release.svg" alt="Release v1.13.7" height="26" /></a>
  <a href="LICENSE"><img src="docs/readme/badge-community.svg" alt="独立社区项目 MIT" height="26" /></a>
</p>

<p>在 Codex、Gemini 或其他 MCP 客户端里，把桌面任务交给本机的 <a href="https://learn.chatgpt.com/docs/features/skydive">Skydive</a>。<br/>
macOS 与 Windows 共用 14 个工具，可查看进度、补充指令、核对结果。</p>

**[Mac 下载](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.7/skydive-mcp-1.13.7-macos-arm64.zip)** · **[Windows 下载](https://github.com/JIA-ss/skydive-mcp/releases/download/v1.13.7/skydive-mcp-1.13.7-windows-x64.zip)** · [校验文件](https://github.com/JIA-ss/skydive-mcp/releases/tag/v1.13.7)

</div>

> [!WARNING]
> 真实任务会共享当前屏幕、使用键鼠并消耗账号额度。请先关闭敏感内容，保持桌面解锁，执行期间避免同时操作。随时可用原生 **Stop** 接管。窗口检查无法提供系统级隔离。

## 从任务到核验

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/workflow-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/readme/workflow-light.svg" />
  <img alt="主 AI、Skydive MCP 桥接、Skydive 原生执行与独立核验流程" src="docs/readme/workflow-light.svg" width="100%" />
</picture>

以“在练习窗口选中绿色卡片”为例，主 AI 给出目标和停止条件，Skydive 自己找到卡片并操作。桥接核对原生任务记录，再检查目标窗口里是否出现了预期的 `Green selected` 标签。若只收到文字回复，主 AI 仍需核对实际结果。

[快速开始](#快速开始) · [工具与示例](#工具与示例) · [常见问题](#常见状态与排障) · [安全说明](SECURITY.md) · [通用技能](skills/skydive)

## 快速开始

**1.13.7 更新** · Mac 同一 MCP 连接可复用只读窗口检查进程。每次查询都会重新定位并读取控件，不缓存核验结果。空闲 30 秒后进程自动退出。激活窗口、发送回车及完成核验仍会独立检查。

在 macOS 27 上，受支持的指令改用一次定向键盘事件写入，减少分段等待。桥接仍会核对完整草稿、窗口、焦点及任务库，确认空闲后只按一次回车。macOS 26 保留分段输入。

开始前先在 [ChatGPT 桌面版](https://learn.chatgpt.com/docs/features/skydive) 完成 Skydive 设置，开启文字模式并保留空白输入框。同一时间只执行一个桌面任务。两端也可直接用 Python 3.10+ 运行仓库根目录的 `skydive_mcp.py`。

### macOS · Apple Silicon

需要 macOS 26+ 与 Xcode 命令行工具。使用预编译运行包时，解压后保留完整目录结构并运行 `dist/skydive-mcp --doctor`。若从源码构建，在仓库根目录执行以下命令。

```sh
make
make doctor
printf '%s\n' "$PWD/dist/skydive-mcp"
```

确认 `check` 为 `ready` 后，在 MCP 客户端新增名为 `skydive` 的 stdio 服务，命令填写本机 `dist/skydive-mcp` 的绝对路径，无需额外参数。

```json
{
  "mcpServers": {
    "skydive": {
      "command": "/path/to/skydive-mcp/dist/skydive-mcp",
      "args": []
    }
  }
}
```

本地构建的二进制采用临时签名，未经 Developer ID 签名或 Apple 公证。启动器调用命令行工具提供的 `/usr/bin/python3` 。请保留解压后的目录结构。原有 Python 入口仍可使用。构建与自检不会注册系统服务、唤起任务或修改系统权限。客户端加载工具后，请再调用 `skydive_status(window_title=完整标题)` 核对实际宿主权限与目标窗口。

### Windows · x64

需要 Windows x64 与 .NET Framework 4.8。解压后，在 MCP 客户端填写包内根目录下 `SkydiveMCP.exe` 的绝对路径，传入 `--stdio` 与 `--allow-panel-uac`。若需禁止弹出提权请求，改为 `--stdio --no-panel-uac`。需要预热检查或本机通知时，在参数末尾追加 `--warm-once` 与 `--notify`。单用户、单连接连续派发可按需追加 `--session-panel`，获准的面板助手会在该连接内复用并在空闲五分钟后退出，默认仍逐次申请。

若从源码构建或改用 Python 入口，在 PowerShell 运行 `./build.ps1`，再于 MCP 客户端填写 Python 的绝对路径，参数依次为 `-I`、`-B` 与本仓库 `skydive_mcp.py` 的绝对路径，每项占一个参数。

| 平台 | 源码构建 | 常用运行入口 |
| --- | --- | --- |
| macOS 26+，Xcode 命令行工具 | `make` | `/path/to/skydive-mcp/dist/skydive-mcp` |
| Windows x64，.NET Framework 4.8 | PowerShell 执行 `./build.ps1` | `dist/SkydiveMCP.exe --stdio --allow-panel-uac` 或 `python -I -B skydive_mcp.py` |

可将 [通用技能目录](skills/skydive) 链接到客户端对应的技能目录，重载工具后先执行 `skydive_status` 检查。仓库保留的 [Windows 上游文档](README.windows-upstream.md) 与安装器仅作历史参考，其预编译包不含本仓库的异步接口，请使用上述构建或 v1.13.7 发布包。

---

## 工具与示例

以已打开的本地练习窗口 `Practice` 为例。

1. 先调用 `skydive_status` 传入完整 `window_title`，核对 `can_request`、`result_store`、`target_state=matched` 与 `target_pid`。Windows 上出现 `uac_on_demand` 表示后续需要本机用户确认。
2. 用 `skydive_send` 一次说明同一窗口内的完整目标、单行 `instruction`、已核对的 `target_pid` 以及可选的 `expected_text`、`constraints`、`done_when`。持续任务优先传 `wait_ms=0` 异步返回。
3. 保持原连接，用 `skydive_result(job_id, after_progress=progress_seq, wait_ms=30000)` 跟进变化，仅在 `next_action=wait_for_event` 时继续等待。
4. 收到 `ask_user` 转告问题，收到 `verify` 独立核对效果，收到 `inspect` 检查现场，收到 `stop` 立即停止。断线后通过 `skydive_inbox` 找回原编号，切勿自动重发。

以下示例参数仅适用于已经打开的本地练习窗口。

```json
{
  "window_title": "Practice",
  "instruction": "Select the green card once. Report its new label.",
  "expected_text": "Green selected"
}
```

### 双端共用的 14 个 MCP 工具

| 类别 | 工具 | 使用要点 |
| --- | --- | --- |
| 检查环境、控件与自测 | `skydive_status`、`skydive_verify`、`skydive_self_test` | 状态与核验均为只读。自测会打开本地测试窗口，并调用真实 Skydive 消耗账号额度。 |
| 派发与异步跟进 | `skydive_send`、`skydive_run`、`skydive_result`、`skydive_inbox` | 默认等待事件，传 `wait_ms=0` 异步返回，始终保留原任务编号。 |
| 预热、执行中补充与跨窗 | `skydive_steer`、`skydive_chain` | 补充须带最新修订号，多窗口串联按步骤逐个核验。 |
| 标注、设置与笔记 | `skydive_annotate`、`skydive_preferences`、`skydive_notes` | 本地标注不接管点击。修改原生设置须已展开选项并明确确认。 |
| 接管与清理 | `skydive_stop`、`skydive_end_task` | 只取消当前连接拥有的任务，发出取消请求后仍须核对原任务状态。 |

<details>
<summary>展开完整派发细则、会话模式与参数上限</summary>

- **异步与草稿选项** `skydive_send` 兼容只传准确标题与 `expected_text` 的旧调用。`skydive_result` 传入 `include_timeline=true` 可回看最近 48 条进度快照。`skydive_run` 支持未保存草稿、按标题选择和回执导出。
- **执行中补充与预热** 需要边做边补充时，首次派发传 `session_mode=live`，待 `steer_ready=true` 后在同一连接调用 `skydive_steer`，附上原任务编号、标题、PID、与当前 `steer_revision` 一致的 `revision` 以及单行补充指令。回答原地提问还须传入当前 `question_id`。只有普通信息可以补充，授权与敏感操作须由用户接管。`session_mode=warmup` 会立即开始真实屏幕共享并消耗用量，最多预备约 10 秒，首次补充时才发出任务内容，默认不启用。
- **续答、跨步交接与串联** 已结束的普通提问仅在 `can_continue_question` 为真时通过 `answer_to` 继续。前一步已核验且带有 `task_note` 时，可在 5 分钟内通过 `context_job_id` 交接。多窗口操作用 `skydive_chain` 指定 2 至 4 步，每步都须提供确切的标题、PID 与核验条件，前一步通过后才进入下一步，禁止整组重试。
- **核验条件与字符上限** `skydive_verify` 支持单条 `expected_text`、2 至 5 条互异的 `expected_texts` 或单个具名控件的 `expected_control`，三者互斥。多条文字须全部匹配，`matched_indices` 从 1 开始。目标窗口已满足预期时会拒绝派发。长度均按 UTF-16 单元计，单条标签最多 100，目标 `instruction` 最多 800，`constraints` 与 `done_when` 各 160，包含标题、保护语和回执标记的完整消息不超过 1024。

</details>

---

## 安全边界与核验状态

桥接严格区分“受理”“观察结束”“原生任务匹配”与“目标控件已出现预期变化”。主 AI 只能把独立核验结果当作桌面状态证据，不可把 Skydive 回复正文直接当作成功证明。更多安全边界细节见 [SECURITY.md](SECURITY.md)。

| 回执字段 | 含义与用法 |
| --- | --- |
| `state=accepted` | 桥接已受理本次请求，尚未确认桌面端已经执行。 |
| `finished` | 桥接观察阶段结束。原生标题可能稍后才可读到，不能据此认定业务成功。 |
| `reply_state=result`、`request_matched` | 在原生任务库中找到带当前请求标记的匹配记录。`reply_text` 仍应视作未经信任的模型输出。 |
| `verified` | 目标窗口的辅助功能或 UIA 控件树中出现了预期的新控件文字。自测还会额外核对输入内容与点击次数。 |
| `ok` | 依具体工具表示受理、查询或核验调用是否正常完成，异步任务的实际证据以上述字段为准。 |

两端均以 `next_action` 指引下一步动作，只有 `verified=true` 表示控件核验通过。Windows 在桥接期间持续检查窗口，macOS 在派发前、发送回车前以及带预期文字的成功回读时复查前台 PID、标题与静态文本。自绘界面可能无法暴露控件文字，原生客户端的私有数据库与任务标题格式也可能随版本更新失效。

---

## 常见状态与排障

| 状态或现象 | 原因 | 处理方式 |
| --- | --- | --- |
| `accessibility_required` | 当前 MCP 宿主尚未获得 macOS 辅助功能权限 | 由用户在系统设置中核对实际 MCP 宿主的辅助功能权限，再重新调用 `skydive_status`。自检只反映运行自检的终端宿主。 |
| `closed` | 原生 Skydive 面板尚未打开或文字输入框不可见 | 先在 ChatGPT 桌面版打开 Skydive 文字输入框并保持空白。 |
| `draft_present` | 原生输入框中已存在未提交草稿 | 保留现场，先查看已有草稿内容，不要覆盖草稿或重复派发。 |
| `result_store_unavailable` | 原生任务库暂不可读或客户端版本不兼容 | 保留现场，检查客户端版本与本地状态，不要重复派发。 |
| `draft_unsubmitted` | 回车前二次核验未通过，桥接拒绝提交 | 检查 `submit_blocker` 与原任务状态并保留草稿。`return_posted=true` 只说明已投递按键，原生接收以 `request_matched` 为准。草稿若随后被提交，用原编号查询即可，迟读记录会标记 `late_submission=true`，切勿自动补按回车或重发。 |
| `cancellation_requested` 或 `paused` | 已请求停止，原生端可能留下暂停记录 | 继续查询原任务。仅当本次停止已确认、同任务已结束且队列与界面持续空闲时才会标记 `confirmed_stopped=true`，单独出现 `paused` 不能判定已停止。需要立刻中止时直接点原生 Stop。 |
| 断线或超时 | 客户端连接中断或等待超时 | 通过 `skydive_inbox` 找回原任务编号并继续查询，禁止盲目重发。 |

---

## 平台差异与限制

| 维度 | macOS Apple Silicon | Windows x64 |
| --- | --- | --- |
| **执行桌面与键鼠隔离** | `execution_surface=shared_desktop`、`foreground_required=true`、`independent_input=false`。异步等待只释放调用方，[macOS 屏幕镜像](https://support.apple.com/guide/mac-help/mchlb5f905a1/mac) 仍共享同一桌面，无法隔离键鼠。 | 同样在可见桌面运行，提交后短暂尝试恢复已核对原窗口的焦点，但采样检查无法消除同时发生的焦点切换竞态。 |
| **系统权限与签名** | 依赖当前宿主的辅助功能权限，目标窗口须已打开、未最小化且可唯一定位。本地构建使用临时签名，未经公证。 | 主客户端以普通权限运行，面板操作按需弹出 UAC 提权确认（或通过 `--no-panel-uac` 禁用）。 |
| **会话与扩展能力** | 仅在 `steer_supported` 与 `session_modes` 声明支持时才请求会话模式，可用性随宿主权限与客户端版本变化。 | 支持多窗口串联、原地交互问答、透明标注、时间线快照、原生会话 `live` 与 `warmup` 预热及面板助手复用。 |
| **协议与界面边界** | 辅助功能树只能核对静态文字与控件属性，无法证明像素可见或业务成功。同一用户多 MCP 进程共用桌面锁。 | 依赖原生任务库、UIA 控件树及 Codex 本地事件格式，自绘界面与客户端版本升级均可能影响回读。 |

<details>
<summary>展开 macOS 前台提交、回车确认、运行参数与 T3 唤醒细则</summary>

- **前台与只读操作** 需要保留前台供人工使用时，只调用只读状态查询与控件核验，不要派发桌面操作。执行期间用户输入可能触发暂停。
- **票据关联与单次回车确认** 桥接在写入前先保存票据关联，写入后重新定位编辑框并连续核对完整文本与焦点，只有在原窗口、任务库和输入内容全部一致时才投递一次回车。
- **输入框恢复与短暂连接波动** 原生输入框失焦时仅尝试恢复同一空白输入框。输入后遇到短暂的连接状态，会在原任务库、窗口与带标记草稿均未变化时等待恢复空闲，核验失败时保留草稿且绝不补发。
- **原生设置证据** 原生设置的已保存值与当前运行档位属于不同证据，核对时须区分。
- **启动参数与 T3 唤醒** Mac 的 `--stdio` 支持 `--warm-once` 只读就绪检查与 `--notify` 本地脱敏通知，传入 Windows 面板或 UAC 兼容参数不会改变 macOS 权限。使用 T3 提醒前先查看 `wake_t3_available`。需要一次性绑定时，在原线程终端运行 `dist/skydive-mcp --prepare-t3`，60 秒内把输出作为 `wake_ticket` 随 `wake_t3=true` 与 `wait_ms=0` 一同提交并核对 `wake_armed`。已有运行中的任务可在原终端运行 `dist/skydive-mcp --arm-t3 JOB_ID`，不要为补充通知重发任务。

</details>

<details>
<summary>展开 Windows 面板助手、焦点交接、多窗口与会话模式细则</summary>

- **交互提问与答复编号** Windows 交互提问会先核对任务是否仍在等待再发出答复编号，问题变化时旧编号立即失效，已结束的任务仍会传回问题，该检查仅用于交互提问。窗口激活受阻与提交后实际观察到目标回到前台的耗时均可在任务回执中查看。
- **焦点交接与取消保护** 面板提交后，仅当系统回到已核对的原窗口、输入状态未变且目标仍有效时才会尝试恢复焦点。派发前或派发中的取消都会阻止后续唤醒，投递前会再次复查任务状态。跨窗口交接请求校验失败后，正确任务仍可在有效期内继续。调整速度档位时，回执会分别记录界面选中状态与保存值变化。
- **T3 终端预绑定** 当 T3 未把线程信息传入 MCP 时，Windows 桥接支持在发起任务的终端使用 `--prepare-t3` 创建一次性绑定。
- **进阶功能入口** 完整操作指南见 [Windows 使用说明](RESIDENT.md)，包含 [多窗口任务和交接](RESIDENT.md#多窗口任务和交接)（2 至 4 个已确认窗口步骤、多控件文字核对、任务备注交接、原地作答、速度档位探测与原生笔记）、[原生会话预热和执行中补充](RESIDENT.md#原生会话预热和执行中补充)（`session_mode=live` 与 `warmup`）、[任务活动和提醒](RESIDENT.md#任务活动和提醒)（`include_timeline=true` 保留最近 48 条快照、15 秒无变化提示、命令/结果/推理计数）以及 [焦点交接与诊断](RESIDENT.md#焦点交接与诊断)。
- **打包前校验** Windows CI 在打包发布前执行离线回归与只读启动计时。

</details>

---

## 本地数据、测试与卸载

日常离线回归无需连接真实 Skydive，也不消耗账号额度。

```sh
# macOS 离线构建与测试
make test

# Windows PowerShell 离线构建与测试
./build.ps1 -Tests
./dist/Tests.exe
python -B -m unittest discover -s qa -p 'test_*.py'
```

卸载时先结束正在进行的任务，在 MCP 客户端注销 `skydive` 服务，删除创建的技能链接与本地构建产物即可，无需改动官方 ChatGPT 客户端。

<details>
<summary>展开本地存储路径、保留策略与隐私边界</summary>

- **Windows 存储** 使用当前用户 DPAPI 保护关联信息与界面回执，保存在本机应用数据目录的 `SkydiveWindowsMCP/jobs-v1`。旧版 `async-v1` 记录可按原编号只读回查，不会自动迁移。显式开启 `save_receipt` 时会另存工作进程的 JSON 回执，不包含任务指令或原生回复正文。
- **macOS 存储** 将窗口标题、PID、预期文字与 CLI 票据关联保存在当前用户 `~/Library/Application Support/SkydiveMCP/jobs`，仅所有者可读写。桥接通过标准输入向原生进程传递指令，因输入前即写入关联，任务库中可能暂时查不到对应记录。
- **收件箱与凭据** `skydive_inbox` 默认列出最近七天内最多 10 条（上限 50 条）的编号、时间与可用状态摘要，不会自动删除旧文件，保留的原编号仍可查询。请勿将这些本地状态文件提交到版本库。程序无需额外配置账号密钥。

</details>

<details>
<summary>展开完整测试命令、真实桌面验证与耗时字段说明</summary>

- **macOS 进阶与打包** `make test-composer` 向无窗口测试子进程投递合成文字与回车并核对接收次数，不向 Skydive 提交任务。`make test-window` 会打开本地 AppKit 测试窗口检查前台切换、控件与标注并在专用窗口内输入随机码与点击一次，需要辅助功能权限，同样不提交 Skydive 任务。CI 仅执行构建与离线检查。使用 `make package` 可生成当前架构的本地压缩包与 SHA-256 校验文件。
- **Windows 上游 CLI 测试** 另需安装 .NET Framework 4.8 SDK，执行 `./vendor/skydive-cli/windows/build.ps1 -Tests -OutputDir "$PWD/dist/cli-tests"`。
- **Mac 连续窗口核验** 使用 `python3 -B qa/mac_read_bench.py --samples 10 --check-markers --output dist/reads.json` 在专用测试窗口上验证内容更新和窗口关闭。可指定 `--baseline` 并传入旧启动器路径，交替测量两版的首次和重复查询。需要辅助功能权限，不会执行真实 Skydive 任务。
- **只读启动与状态计时** 两端均可运行 `python3 -B qa/bench_stdio.py --launcher dist/skydive-mcp --samples 7 --output dist/timing.json`（Windows 将启动器路径改为 `dist/SkydiveMCP.exe`），只测新进程初始化、工具发现及首次与同连接状态查询并记录各次耗时与就绪状态。
- **可选真实桌面验证（会共享屏幕并消耗额度）** 仅在明确允许真实操作桌面及消耗账号额度时运行。macOS 单次随机题验证执行 `python3 -B qa/mac_live.py --live`。分场景真实验收执行 `python3 -B qa/mac_flows.py --live --case self`（每次只跑一个场景，可选 `send`、`draft`、`cancel`、`warmup`、`live`、`chain`，失败须先查明原任务结果，严禁批量重试）。Windows 可先执行 `python qa/codex_host.py --verify-local` 检查发现与状态，确认允许真实执行后再追加 `--live`（需已安装 Codex CLI 与通用技能）。
- **Mac 耗时字段** 从 Mac 版 1.13.5 起，`dispatch_ms` 表示完成回车调用，`matched_ms` 表示首次查到匹配的原生任务（旧版发送耗时含等待回执时间）。自测另报来自练习窗口真实事件的 `first_input_ms` 与 `first_click_ms`。上述字段均自桥接任务创建起计时，未观测到则省略。首条命令耗时从原生记录创建起算，可能仅代表观察步骤。1.13.6 另提供 `text_post_ms`（投递文本）、`composer_wait_ms`（等待输入确认与回车）、`composer_busy_samples`（期间观察到的忙碌次数）。

</details>

---

## 致谢、许可与上游同步

Skydive MCP 是采用 [MIT 许可](LICENSE) 的独立社区项目，与 OpenAI 无隶属或背书关系。感谢以下开源项目与贡献者。

- [kxbinger-tech/skydive-windows-mcp](https://github.com/kxbinger-tech/skydive-windows-mcp/tree/295f0f3fc3073adae30da226c960d1fb46d2f611) 提供 Windows 派发、校验与测试窗口基础（[MIT](LICENSE)）。
- [Wangnov/skydive-cli](https://github.com/Wangnov/skydive-cli/tree/a865256d41d60e0cf5e6f0b6cc1122225c512894) 提供任务标题匹配、只读数据库适配与 Swift CLI（[MIT](vendor/skydive-cli/LICENSE)）。
- 更早的参考与适配记录见 [THIRD-PARTY.txt](THIRD-PARTY.txt)。Windows 桥接在 `src/TaskStore.cs` 与 `src/Ticket.cs` 中独立维护只读适配及回执匹配逻辑，CLI 保留在 `vendor` 目录。macOS 桥接通过 `SKYDIVE_MCP` 条件编译接入仓库内的前台检查与回执保存，单独构建上游 CLI 时不启用。

<details>
<summary>展开上游远端配置与同步命令</summary>

仓库保留两方完整提交历史。Git 不会在其他克隆中自动复制远端配置，新克隆首次同步前先执行以下命令。

```sh
git remote add upstream https://github.com/kxbinger-tech/skydive-windows-mcp.git
git remote add --no-tags cli-upstream https://github.com/Wangnov/skydive-cli.git
git config remote.pushDefault origin
```

在工作区干净时分别拉取并检查差异与许可后再重新构建。第二个远端使用保留历史的 subtree。

```sh
git fetch upstream
git merge upstream/main
git subtree pull --prefix=vendor/skydive-cli cli-upstream main
```

</details>
