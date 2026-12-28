# Windows 常驻桥接 1.14.3

这个 Windows 桥接基于 [Skydive Windows MCP](https://github.com/kxbinger-tech/skydive-windows-mcp/tree/295f0f3fc3073adae30da226c960d1fb46d2f611)，任务库读取和匹配参考 [Skydive CLI](https://github.com/Wangnov/skydive-cli/tree/a865256d41d60e0cf5e6f0b6cc1122225c512894)。本包仅包含 Windows x64 桥接，不包含原生 Skydive 应用。

## Windows 1.14.3

- 如果前台是空闲的 Skydive 输入面板，面板助手会先核对窗口、进程、输入状态和编辑器，再尝试切到已经指定的目标。无需预先点击桌面。空闲不足、草稿、语音、阻塞提示、目标变化或其他活动任务都会阻止交接。
- 双窗口交接仅接受已验证的上一步窗口。普通提问的续答在写入前和提交前分别核对任务、队列和原问题。展开面板后、写入前中断时，只有仍能确认空编辑器、原任务和目标，才尝试归还焦点。
- 如果测试客户端发现连接关闭，会立即结束等待。看到 `worker_unconfirmed` 时，按原编号核对任务和实际结果，不要重新派发。

## Windows 1.14.2

- 状态新增 `native_task_active`。即使当前连接空闲，只要最新可见原生任务仍在运行或排队，桥接就拒绝下一次派发。读取时跳过隐藏的补充记录。请查看原任务，勿用重连重发。
- 本连接已请求取消但未操作原生停止按钮时，仍可核对未完成的普通提问。只有原回执明确记录 `stop_attempted=false` 才允许断线停止。缺少记录、已尝试停止或已确认停止时拒绝再次操作。
- Windows 可用 `skydive_stop(job_id=...)` 指明要取消的本连接任务。断线后只支持一种恢复场景。最近 15 分钟内的普通 live 提问在写入答复前中断，原始加密回执、任务、会话、最新记录和空队列必须再次匹配。仅在已授权结束该任务时调用，当前面板有草稿或语音时无法执行。发出前保存一次性标记，回执不明不得重发。此操作不回答问题，也不重新执行目标。
- 自测使用与普通目标相同的前台核对和交接逻辑。仅在测试输入框确实获得焦点时提供直接键入提示。查看 `activation_method`、`focus_trace` 和 `focus_handoff` 区分窗口可见、目标激活和面板提交后的焦点返回。

- 状态、核验、只读设置、补充和回执查询独立处理。最多六个并发短查询，饱和时返回 `reader_busy`。停止请求无需等待这些查询。收到 `cancellation_requested` 后回读原任务。桥接在操作停止按钮前核实原生任务归属，只有面板连续空闲且同一任务留下暂停或停止证据才返回 `confirmed_stopped=true` 和 `stop_evidence`。任务结束但证据不足时，先检查原生界面。
- 面板最终核对未通过时，`submit_blocker` 给出原因。若 `submitted=false` 且 `draft_possible=true`，保留草稿，不补发。已调用提交按钮或回车后发生异常时，仍按可能已经送达处理。
- 多项文字核验及进度标记按批次读取。每个观察器复用独立只读连接，每次采样结束即释放快照。任务库布局变化时重新检查。
- 串联步骤遇到上一任务收尾时，最多等待约 2.5 秒检查队列及原窗口。若需通过面板助手确认，另有最多约 2.5 秒等待面板空闲。后续提交前再次检查上一步回执，任务变更或等待超时会停止交接。查看 `handoff_wait_ms`、`handoff_changed` 和 `handoff_not_ready`。
- `skydive_self_test` 观察到首次非空输入和首次触发验证按钮时，分别给出 `first_input_ms`、`first_click_ms`，均从桥接任务开始计时。仅限测试窗口，不记录其他应用的输入。

## 使用

在 T3 中将 MCP 服务器命名为 `skydive`，启用 `eager`，命令为解压后目录内的 `SkydiveMCP.exe`，参数为 `--stdio --allow-panel-uac --warm-once --notify`。

- `--warm-once` 在首个 MCP 连接初始化后检查桌面及系统权限。若条件满足而 Skydive 尚未运行，调用 Windows 注册的 Skydive 应用入口一次。这可能显示原生面板。只在有 MCP 连接时保留预热标记，所有连接关闭后下次可再预热。不会循环重启或派发桌面任务。去掉参数可取消预热。
- `--allow-panel-uac` 允许按需请求面板权限。只有用户本人可以确认 Windows 的授权提示。禁止提权时改用 `--no-panel-uac`，同时去掉任何助手复用参数。
- 对可信的单用户客户端，可在上述参数末尾加 `--session-panel`。首个需要权限的操作启动助手，后续任务在同一条 stdio 连接内复用它。预热及状态检查本身不会提权。不要和 `--task-uac` 一起使用。不同连接之间不复用助手。
- 助手只通过既有父进程的管道接收已验证的任务，每个任务另建独立管道。取消、检测到用户接管、锁屏、Skydive 进程结束、客户端断线或空闲 300 秒都会释放助手。可在空闲时用 `skydive_end_task` 主动释放。退出助手后，Skydive 本体仍可常驻。
- `--notify` 通过 Windows 通知区域提示问题、失败、任务结束或持续等待。仅显示编号前缀和通用状态。系统勿扰、通知设置或 MCP 进程退出可能阻止显示。去掉该参数可关闭通知。停用 T3 的该 MCP 即可停用桥接，原生客户端由用户自行退出。

先用 `skydive_status` 核对版本、`ui_access`、`result_store` 和 `can_request`。若状态为 `restart_required`，等待用户重启 Windows。若为 `result_store_unavailable`，先检查官方客户端是否完成设置、唯一活动任务库是否采用受支持的 schema 4。无法确认时暂停派发。授权和用户接管始终优先。

## 派发和回读

1. 先用 `skydive_status(window_title)` 核对完整标题、唯一可见窗口、`target_pid` 和可用性。`goal_supported=true`、`send_wait=event` 表示支持下述流程。面板已就绪时保留现有会话。
2. 一次 `skydive_send` 传入 `window_title`、已核对的 `target_pid` 和 `instruction`。目标写在一行内，最多 800 个 UTF-16 代码单元。可选的 `constraints` 和 `done_when` 各限 160 个单元，分别描述限制和完成条件。连同标题、安全要求和回执标记，最终指令上限 1024 个 UTF-16 代码单元。超限在派发前拒绝。仅填未保存的表单时用 `skydive_run` 和 `draft_only=true`。
3. 默认省略 `wait_ms`。Skydive 在同一窗口连续操作，桥接跟踪同一个任务，提问、接管、失败、持续连接错误、超时或结束时返回。已匹配任务仍在运行时，面板暂时空闲不会结束等待。原生执行时限 `timeout_sec` 默认为 90 秒，未保存草稿为 115 秒，可设 10 到 120 秒。权限、准备和收尾时间另计。
4. 需要中途获得进度或并行做其他工作时用 `wait_ms=0` 立即拿编号，之后只查同一 `job_id`。用 `skydive_result(job_id, wait_ms=30000)` 等待事件，省略等待参数则读快照。显式等待范围为 0 到 45000 毫秒，不改变任务时限。用 `skydive_stop` 请求取消本连接的活动任务，再核实结果。工具调用中断时先查 `skydive_inbox` 和原任务，不重复派发。

例如，在已核对的练习窗口内查找项目，可以把 `instruction` 写成“查找 A12 并查看详情”，`constraints` 写成“只读，不修改任何字段”，`done_when` 写成“详情页显示 A12 后停在该页”。Skydive 自行判断中间步骤。若预先知道目标窗口会新出现的完整控件文字，可另传 `expected_text` 做独立核验。

### 多窗口任务和交接

先用 `skydive_status` 分别确认每个窗口完整标题和 PID。适合窗口均已打开、目标明确且每步都有可验证结果的任务。单次 `skydive_chain` 接收 `steps` 数组，按顺序执行 2 至 4 步。每一步都要有 `window_title`、`target_pid`、`instruction` 和预期控件文字或状态，可选 `constraints`、`done_when`、`task_note` 和 `timeout_sec`。不支持未打开的窗口或在执行中扩大目标范围。

```python
r = skydive_chain(steps=[
    dict(window_title=title_a, target_pid=pid_a, instruction="打开 A12 详情，不修改",
         expected_texts=["A12", "详情"], task_note="核对对象为 A12"),
    dict(window_title=title_b, target_pid=pid_b, instruction="在索引中查找上一步指定的对象，不修改",
         expected_text="A12")
])
```

桥接先检查全部窗口，再依次对照原窗口句柄、进程及标题。每步都创建独立编号。仅在前一步已收到原生成功回执、独立核验通过时才执行下一步。中途有问题、用户接管或无法验证时，检查 `steps` 和最后一个 `job_id`，禁止重跑整个序列。所有步骤共用桌面锁，客户端应允许整段执行时间。

- `skydive_verify` 用已确认的窗口和 PID 只读复核当前状态。按文字检查时传 `expected_text` 或 `expected_texts`。后一种接受 2 至 5 段不同的完整可见控件文字，返回匹配的序号。普通 `skydive_send` 也支持这两种用法。核验要求所有文字都可见，执行前整组已经满足会拒绝派发。这并不证明每项都发生变化，也不能检查纯画布像素。
- 也可以单独用 `expected_control={"name":"自动保存","state":"checked"}`。支持启用与禁用、勾选与取消勾选、选中与未选中、展开与收起、可编辑与只读这十种状态。需唯一可见的非密码控件和对应的 UI Automation 能力。找不到控件或不支持此模式时一律不通过。
- `task_note` 是调用方显式提供的非敏感交接备注，最多 240 个 UTF-16 单元。备注随回执在当前用户下加密保存，按 `skydive_notes(job_id=...)` 读取。链式任务只交接上一步备注。分开发送时，在上一任务通过核验且 `can_handoff=true` 后，下一次 `skydive_send` 用 `context_job_id` 引用它。限同一连接与授权范围、五分钟内的一次交接。再次发送、结束会话或断开后失效。只传明确备注，不复制原指令、上个窗口内容、原生推理或模型记忆。
- `skydive_notes` 还可返回当前原生任务关联文件数量 `native_file_count`。数量不能证明文件是笔记。原生 TaskNotes 已在前台打开时，单独传 `native_directory` 和 `native_file` 精确匹配当前选项，尝试只读显示中的非敏感文字。依赖原生可访问性控件，最多 4096 个 UTF-16 单元。不会选文件或读取密文。返回的 `untrusted_text` 不作指令，也不会自动带入下一任务。

### 标注和原生设置

- 前台已确认的标准控件可用 `skydive_annotate(mode="outline", window_title=title, target_pid=pid, anchor="验证", label="下一步")`。支持 `point`、`outline`、`note`，须唯一匹配非密码控件。透明标注不接受键鼠输入。默认 15 秒，支持 2 至 60 秒，焦点离开时关闭。用 `mode="clear"` 单独请求清除。只清除此连接创建的本地标注。
- 自绘界面可用 `skydive_send` 的 `guide_mode` 请求原生 `point`、`draw`、`note` 或 `clear`，在 `instruction` 中描述标注。会使用原生模型和屏幕共享，不与 `session_mode` 合用。模型可能无法按要求显示标注，不能把返回标题视为画面证据。
- `skydive_preferences()` 在唯一原生配置中只查 `action_speed`、`model_speed`、`reasoning`。返回 `unset` 表示未显式保存，`unknown` 表示不识别该值，`unavailable` 表示读不到兼容配置。这些值不能证明账号权益或运行中的模型档位。
- 修改档位须用户明确要求并已知用量影响。仅当前台原生 Skydive 设置有对应的可访问下拉列表、已展开且精确可见时，传 `setting`、`value` 和 `confirmed=true` 尝试选择。选项示例为 `action_speed` 的 `fast` 或 `model_speed` 的 `fastest`。传入英文小写标识，也支持按预设的中文名称精确匹配。回执的 `selection_observed` 表示界面已选中，`saved_change_observed` 表示原先可读的配置发生了对应变化。原有保存值相同不能证明切换成功。两者均不能证明服务端实际使用的模型。原生可能隐藏选项或不开放推理配置。没有可验证的控件就停止，不改写偏好文件，不解锁隐藏档位。参阅[官方设置与用量说明](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)。

### 问答和 T3 唤醒

交互任务首次出现普通问题或问题发生变化时，桥接会报告 `question_confirming=true`。此时保持等待，不提交补充。桥接需要间隔至少 350 毫秒再次读到同一活动提问，才发放新的 `question_id`。问题改写后立即废弃旧编号。如果原生任务在核对期间结束，按结束回执转达问题。一般任务和预热不增加这段等待。

`session_mode="live"` 的普通提问可能保留原生会话。收到 `ask_user` 先转达问题，再检查最新回执。仅在 `question_pending=true`、`steer_ready=true` 且获得明确答复时，调用 `skydive_steer`，除原目标、编号、版本和答复外加上最新 `question_id`。提问变化或结束后旧编号失效。等待答复不会延长原生时限。授权、凭据、安全、付费问题由用户在原生界面处理。

原生已结束并且 `finished=true`、`can_continue_question=true` 时，先核实原窗口执行到哪一步。仅在同一前台窗口和同一连接内，可在五分钟内使用一次 `skydive_send(answer_to=job_id, window_title=title, target_pid=pid, instruction=remaining)`。它会新建关联任务，继承限制和原核验条件，调用方只写答复和未完成步骤。不自动重放原目标。

在 T3 中，如需异步任务在回合结束后提醒模型，先核对目标，再根据状态选择绑定方式。

1. 若 `wake_t3_available=true`，可直接使用 `skydive_send(wait_ms=0, wake_t3=true, ...)`。
2. 若 MCP 没有线程环境，但 `wake_ticket_supported=true`，在原 T3 回合的终端调用正在使用的同一路径下的 `SkydiveMCP.exe --prepare-t3`。仅在本次任务内将输出作为 `wake_ticket` 传给 `skydive_send(wait_ms=0, wake_t3=true, wake_ticket=..., ...)`。绑定限时 60 秒，限本人、同一桌面会话、同一程序路径和同一回合使用一次。不要记录绑定值或手动指定线程。绑定失败时不会派发。
3. 检查回执的 `wake_armed`。已有任务在收件箱中且尚未启用提醒时，可在发起任务的终端用 `--arm-t3 JOB_ID`。只用原编号，不为提醒重新发送目标。
4. 仅诊断时可运行 `--check-t3` 验证终端环境，或用 `--check-ticket-t3 TICKET` 消耗测试绑定。退出码 0 表示成功。两种检查均不会发送消息或操作桌面。

观察进程最多等待 180 秒，在任务已提问、失败或完成后，检查原回合已空闲、没有待答请求或新回合，再向原线程发送一次只含编号和固定回读说明的消息。它可能启动一次模型调用。收到停止请求后，最终回执会记录 `cancellation_requested`。派发前取消、派发中取消和用户接管的任务均不再发起唤醒或接受补挂。已投递的消息无法撤回。断开后宿主清理进程、CLI 不兼容、线程状态变化或超时都可能导致提醒跳过。该机制依赖本地 T3 CLI，状态检查和发送为分开的操作，无法保证必达。用户仍在操作或需授权时，不得以提醒作为继续执行的许可。

### 原生会话预热和执行中补充

仅适用于 Windows。先看 `skydive_status` 的 `session_modes` 和工具列表。已有完整目标时沿用普通派发。仅在已确认目标窗口、允许屏幕共享且确实需要补充时选下面的模式。两者都必须显式传入原窗口标题和 PID，省略等待参数会立即返回任务编号。

- `session_mode=live` 立即执行完整目标。适合任务已经可以开始，后续可能需要补充信息的情况。Skydive 可能在补充前完成。
- `session_mode=warmup` 启动一次真实原生文字任务，只发送指定窗口的观察和等待请求。桥接暂存目标及限制，收到第一次补充才将两者合在一起提交。原生可能提前结束。确认原任务后约 10 秒内没有补充，桥接会关闭补充入口，并在仍能核对会话归属且可安全停止时请求取消。查看 `warmup_expired`、`confirmed_stopped` 和最终回执。会话建立和清理另计，任务总时限不延长。预热会共享屏幕、占用前台、消耗用量，不打开麦克风。常驻选项 `--warm-once` 只启动应用，不自动创建这类会话。

例如，练习窗口中查找哪一行还在由调用方本地确定，可先预热。下列伪代码假设已验证唯一目标和操作授权。

```python
r = skydive_send(window_title=title, target_pid=pid, instruction="只查看指定行的详情",
                 constraints="只读", session_mode="warmup", wait_ms=0)
job = r["job_id"]
sent = False
while r["next_action"] == "wait_for_event":
    if r.get("steer_ready") and not sent:
        sent = True
        ack = skydive_steer(job_id=job, window_title=title, target_pid=pid,
                             revision=r["steer_revision"], instruction="查看 A12 行，找到后停止")
        if not ack.get("steer_accepted"):
            break  # 检查拒绝原因和原任务，禁止重发
    r = skydive_result(job_id=job, after_progress=r["progress_seq"], wait_ms=30000)
```

始终遵守原任务的 `next_action`。原生会话确认后还要核对目标前台状态。`steer_blocked=target_not_ready` 表示当前不可补充，等待原任务事件，不要抢回焦点。保留同一 MCP 连接及授权范围。仅在最新回执 `steer_ready=true` 时使用返回的 `steer_revision`，单条补充上限 400 个 UTF-16 代码单元，合并后仍须满足 1024 上限。每次只允许一条在途补充，每任务最多 8 条。不能用它更换窗口、扩大授权、抢回接管、回答已结束的提问或恢复断开的会话。已结束的普通提问参照上方关联新任务流程。失败或状态不明时只查原编号，切勿自动重发。

`steer_state` 依次可出现 `ready`、`accepted`（桥接接收）、`submitted`（面板提交）、`linked`（精确匹配原任务的输入记录）、`merged`（原生合并了补充）。快照可能跳过中间阶段。`unconfirmed` 表示无法确认，检查 `steer_error` 和任务回执。合并也不能证明模型遵循了指令。仍须核验目标，用紧急停止处理需要立刻中断的情况。补充通过原生文字面板提交，可能短暂切换焦点和排队。只读进度回传不操作面板。

`session_ready_ms` 和最近一次 `steer_linked_ms` 都相对于桥接接收最初任务的时间。两者之差包含调用方等待。它们不测量第一次键鼠操作。历史时间线中的就绪状态只供诊断。

### 不中断操作的进度反馈

当 `skydive_status` 返回 `progress_supported=true` 时，选择以下方式之一。两者都只派发一次。进度消息不要求 Skydive 暂停操作，也不会续期或改变原生任务时限。

- 常规任务直接等待。若 MCP 宿主提供 `_meta.progressToken`，桥接在调用期间通过 `notifications/progress` 推送阶段和计数。宿主可能仅在界面显示这些消息。
- 需要模型中途获知状态时，用 `skydive_send(..., wait_ms=0)` 取得 `job_id` 和 `progress_seq`。保持同一连接，用 `skydive_result(job_id, after_progress=progress_seq, wait_ms=30000)` 等新进度。已有变化时立即返回当前快照，多个变化可合并。没有变化时等待至限时，序号不变。每次只在 `next_action=wait_for_event` 时继续等待，并使用最新的序号。只关心结束、提问或接管时省略 `after_progress`。断线后先按编号核实，未确认的执行不能重发。

`progress_state` 和 `progress_message` 描述派发、运行、核验或终态。`progress_ms` 是桥接观察到本次进度变化时距任务创建的毫秒数。支持本机历史元数据时，`native_commands` 和 `native_results` 是当前任务观察到的命令记录数和结果记录数。两类记录不一定一一对应，也不能换算成完成百分比。缺少对应表、SQLite JSON 支持或可读记录时，阶段反馈、提问和最终回执仍可用。

若已知中间界面会显示哪些非敏感控件，可给 `skydive_send` 或 `skydive_run` 传 `progress_markers=["查询结果","项目详情"]`。最多 5 项，每项为不重复的完整控件文字，最多 100 个 UTF-16 代码单元。普通权限进程在匹配到运行中的任务后，约每 500 毫秒只读检查原目标窗口，命中后只返回 `seen_markers` 序号，第一项为 1。序号按观察顺序累计，控件可能原本就存在，瞬时变化或自绘控件也可能漏检。该选项不改变发送的指令，不参与完成判定。最终核验仍使用 `expected_text`。

### 任务活动和提醒

`skydive_status` 返回 `activity_supported=true` 时，同一任务已有的进度等待会收到以下额外信息。任务库和面板提供的信息随客户端版本、显示语言和任务而异。桥接不会打开麦克风或建立第二个模型会话。

- `native_reasoning_events` 统计与本任务关联的推理事件数。`last_native_event` 包含 `command`、`command_result`、`reasoning` 或时间相同的 `multiple`。这些记录不能确定操作对象、思考内容或完成度。
- `first_command_after_creation_ms` 和 `first_result_after_creation_ms` 从原生任务创建时刻算起，分别记录已观察到的最早命令、最早结果的相对时间。与从 MCP 任务开始计时的 `dispatch_ms`、`matched_ms` 分开使用。首条命令可能是观察，首次输入须通过目标窗口独立计时。
- `activity_hint` 将可识别的任务标题或面板提示归为 `search`、`check`、`type`、`paused`、`connection`、`safety_check` 等固定类别。`native_notice` 和 `last_panel_notice` 可辅助判断结束原因。缺少信号时省略，提示可能延迟、过期或与实际步骤不一致。遇到用量或授权提示，交由用户处理。
- 对已匹配的运行中任务，`no_progress_ms` 表示距上次观测到变化的时间。超过 `quiet_notice_ms`（默认 15000 毫秒）时更新进度并标记 `quiet=true`。检测到新进度会清除此标记。启用 `--notify` 时，每个任务最多弹一次静默提醒，暂停等需关注的提示每类最多提醒一次。任务可能仍在运行，不因此暂停、续期、重发或代替用户确认。
- 需要回看时调用 `skydive_result(job_id, include_timeline=true)`。`timeline` 按序保留最近 48 个状态快照，`timeline_truncated=true` 表示早期记录已移除。可与 `after_progress` 同用，返回保留范围内的全部快照。断线后用同一编号回读已保存的记录，仍以最新 `next_action` 处理。旧回执可能没有时间线。

活动统计参考 [Agent Speed](https://github.com/zoefix/agent-speed/blob/7c3a6373a0f688965d553614e3e44c872e9bafeb/windows/src/AgentSpeed.Core/Monitoring/SkydiveTimeline.cs) 和 [Skydive Tracker](https://github.com/Mint-Security/open-kitchen/tree/fc56f1f9ee583a6329a9fc50bec4f5b6b694597d/tools/skydive-tracker)。静默提醒借鉴 [ChatGPT Skydive Status](https://github.com/virtualvisionlabs/chatgpt-skydive-status/tree/d4815b6782a94a1fe59e3d28c2dc77004d1a597c)。本实现只使用匹配的任务元数据、原窗口标记和原生提示，独立实现，不需要额外常驻工具。

### 焦点交接与诊断

- `activation_method=panel_handoff` 表示已从空面板切到指定窗口。被阻止时查看 `panel_release_guard`。`uia_handoff` 表示已从经过核验的上一步窗口交接。`uia_desktop` 表示从已确认解锁且没有前台窗口的桌面激活目标。
- UI 自动化激活窗口时，Windows 可能更新最后输入时间。桥接只接受紧邻已核对的焦点切换、目标完全匹配且随后保持稳定的变化。正式提问前有原生命令及结果时，还允许指针准确回到任务开始时的位置。坐标只在任务内存中比较，不写入日志。短时间内发生在相同位置、未留下其他状态变化的人工输入可能无法区分。执行期间请留出键鼠。
- `reply_focus_settled` 表示展开时输入时间发生变化且通过了检查。中断时可查看 `reply_focus_guard` 和 `reply_focus_return`。后者为 `target` 才表示写入前中断时已观察到目标恢复前台。焦点恢复不代表答案提交或任务完成。

Skydive 提交后收起面板时，Windows 可能把焦点交给桌面或任务栏。桥接在观察到原生任务开始时检查前台。若目标已经在前台，桥接不再激活它。若前台仍是原面板或系统桌面、任务栏，桥接通常只在提交后 450 毫秒内尝试一次交还焦点。已提交补充、原任务仍在执行、存在唯一停止按钮、输入区为空且前台为原面板或暂时为空时，允许延长至 850 毫秒。发现新输入、其他应用在前台、目标变化、取消或接管时跳过。文件资源管理器窗口不属于桌面或任务栏。

- `desktop_state=no_foreground` 表示 Windows 没有前台窗口，且已确认当前桌面接收输入、会话连接并已解锁。此时允许激活已匹配目标。面板收起后若仍满足目标和输入核对条件，`focus_handoff=foreground_return` 表示系统接受了交还焦点的请求。保护桌面、断线、锁屏或状态不明时禁止操作。
- `input_state` 区分近期输入（recent）、按键或鼠标按钮按住（held）、时钟变化（clock_changed）、无法读取（unavailable）和空闲（idle）。不返回具体按键。
- 状态中的 `input_idle` 表示 Windows 已超过 1.5 秒未记录输入，且检查的修饰键和鼠标按钮已松开。应用模拟的输入也可能被计入。该值仅供参考，不能确认用户已让出桌面。
- 激活目标窗口失败时查看 `activate_ms` 和 `activation_blocked`。激活过程中如果出现新输入，桥接跳过后续切换尝试。回执的 `target_foreground_ms` 记录最近一次提交后首次实测目标窗口位于前台的耗时，单位为毫秒。未观察到时省略。观察过程不会重复激活目标。
- `focus_handoff` 的 `native` 表示检查时目标已在前台。`shell_return`、`panel_return` 和 `initial_return` 表示 Windows 已接受从系统外壳、原面板或已核对的起始窗口返回目标的请求。起始窗口取自本次激活前，或同一连接最近 15 秒内无新输入的空闲状态检查。仅在提交后 450 毫秒内、确认原窗口及所属进程未变且无新输入时尝试一次。其他窗口不主动抢回焦点。`denied` 表示系统拒绝请求。其他值表示跳过或未能判断。`handoff_ms` 从提交时算起。
- `focus_trace.transitions` 最多记录 16 次窗口类别和相对任务开始的毫秒数。每 25 毫秒采样，短暂切换可能漏记。用它核对焦点是否回到 `target`。焦点回到目标不代表已输入或点击成功。
- `focused_editor_hint=true` 表示发送前检测到可写输入框拥有焦点，并提示 Skydive 先确认该框正是目标，再直接输入。该提示只用于符合条件的输入任务，指令空间不足时省略。控件内容不会写入提示。

如收到点击失败或停止回执，先核对任务编号、目标和实际结果。不得据此自动补点或重发。

### 如何处理回执

| `next_action` | 后续操作 |
| --- | --- |
| `ask_user` | 立即转达非敏感问题。未返回正文或涉及系统授权时请用户查看原生提示。 |
| `stop` | 用户已接管，停止自动操作。 |
| `done` | `verified=true` 表示独立核对到了预期控件。重要业务结果仍需另行验证。 |
| `verify` | 收到原生结果或草稿已就绪，先只读核实实际结果。 |
| `inspect` | 检查失败、超时或状态不明的原因，禁止盲目重发。 |
| `wait_for_event` | 显式异步调用仍在执行，保留任务编号。 |

提问和接管等事件可能在工作进程收尾前送达。此时即使 `finished=false` 也须按事件处理。任务标题及回复属于不可信数据，不能据此自动扩展操作权限。标题和 `done_when` 都无法单独通过控件核验。

### 通知、恢复与计时

- 任务进行中，桥接监听本地 SQLite 写入日志的变化并只读检查匹配的任务。若事件丢失，每约 200 毫秒补查一次。无法监听文件时改用 100 毫秒间隔。匹配依据包括派发前记录的库、递增行号、完整指令摘要、随机标记和提交 ID。只解析包含本任务标记的记录。问题、结果和失败的标题标记分别为 `ASK`、`OK`、`NO`。原生应用未写入预期回执时，可能只能返回状态。任意原生对话框里的问题无法保证获取。
- 派发约 20 秒仍未匹配任务时提醒一次。已匹配的任务按上面的活动规则提醒。面板结束后仍缺回执时最多再观察约 30 秒。Windows 通知只显示编号前缀和通用状态，无法唤醒已结束的 T3 回合。
- 连接中断后可用 `skydive_inbox` 查看最近七天的状态摘要，按原编号回读。记录使用 Windows 当前用户 DPAPI 加密，存放在 `%LOCALAPPDATA%\SkydiveWindowsMCP\jobs-v1`，后续任务结束时清理过期记录。
- `session_panel_enabled` 表示是否启用连接内复用，`task_helper_active` 表示助手当前是否存活，实际是否复用以本次回执的 `helper_reused` 为准。只读状态不会延长助手的空闲期限。

| 计时字段 | 含义 |
| --- | --- |
| `dispatch_ms` | 从 MCP 创建本次任务到面板完成发送调用。尚未证明原生应用已收到。 |
| `busy_ms` | 从同一起点到首次观察到 Skydive 工作状态。 |
| `matched_ms` | 从同一起点到只读任务库中匹配到指令。 |
| `reply_ms` | 从同一起点到首次匹配到问题或终态回复。 |
| `wall_ms` | 从同一起点到桥接完成。问题可能先于收尾返回。 |
| `helper_ready_ms`、`prepare_ms`、`stage_ms` | 助手连接、面板准备和写入核对各自的耗时。 |
| `worker_submit_ms`、`worker_busy_ms` | 保留的工作进程内部计时，起点可能晚于主进程。 |

所有时长以毫秒为单位。未观测到的阶段可能没有对应字段。上述时长不含外层模型思考和调用前的目标检查。要测量第一次输入，可在隔离的测试窗口查看 `first_input_ms`，其起点是测试窗口报告就绪的时刻。

## 版本兼容

从 1.5 升级时可按原任务编号回读历史回执。旧任务不出现在新收件箱。需要保持异步派发的客户端应显式设置 `wait_ms=0`。完整源码仓库另含 macOS 入口，Windows 专用源码包可独立编译本页所述桥接。

## 构建与离线验证

在 Windows x64 和 PowerShell 7 中运行以下命令。离线检查使用临时 SQLite WAL 数据，不操作真实桌面，不占用 Skydive 额度。

```powershell
.\build.ps1 -Tests
.\dist\Tests.exe
python qa\resident_test.py
python qa\goal_test.py
python qa\lifetime.py
python qa\wake_test.py
python qa\feature_checks.py
.\dist\SkydiveMCP.exe --status --allow-panel-uac
```

唤醒回归使用临时模拟 CLI，验证同回合、跨进程、断开连接和去重。默认的 `feature_checks.py` 只检查正式程序的工具入口、读取与拒绝分支。用户允许占用前台、屏幕共享和消耗用量后，可另行运行 `python qa\feature_checks.py --live`。它会先核实桌面状态，再启动两个临时窗口，通过 MCP 检查标注和控件，逐窗执行并独立核对输入和点击次数。第二个窗口的测试数字只通过第一步备注交接。另可在相同授权下为此命令追加 `--session live` 或 `--session warmup`，用一个新窗口演练原会话问答或短预热。只有预设测试问题、当前提问编号和目标都一致时才补充随机数字。任务提前结束、接管或失焦时检查会停止，不会重发。不会修改速度或推理档位。

断线停止实机检查也会共享屏幕、占用输入和消耗用量。仅在同样授权下运行以下命令。测试构建在写入答复前返回不可用，随后关闭连接。另一个正式桥接进程核对任务和回执，按编号停止。只有面板和原生记录均确认时才通过。若检查未通过，不要重发任务。

~~~powershell
.\build.ps1 -Tests
python -B qa\feature_checks.py --live --from-panel
python -B qa\feature_checks.py --live --session live --click-first
python -B qa\feature_checks.py --live --session live --interrupt-exe .\dist\InterruptedReplyFixture.exe
~~~

`--from-panel` 在需要时用测试构建 `PanelSetupFixture.exe` 打开空面板，在写入前退出，然后由正式桥接接手。`--click-first` 加测原生点击输入框后再提问的场景。`--interrupt-exe` 在面板展开后、写入前中断，并由单独的正式桥接连接核对停止回执。三个命令都会使用真实桌面，只在用户授权的独立测试时段运行。

测试构建的 `ResidentFixture.exe` 和 `GoalFixture.exe` 只用于临时模拟库。部署时只使用 `SkydiveMCP.exe` 和随附许可。Windows 重启后应先只读确认 `bridge_version=1.14.3`、`ui_access=true` 和 `result_store=true`。之后在用户允许的临时窗口验证真实任务、问题回读和本地通知。单次离线延迟不能代表桌面执行速度。
