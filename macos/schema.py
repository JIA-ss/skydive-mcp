"""macOS MCP tool definitions matching the Windows Server.cs 14-tool schema."""
from typing import Any, Dict, Iterable, List

GOAL_LIMIT = 800
DETAIL_LIMIT = 160
PROMPT_LIMIT = 1024
MAX_CHANGES = 8
INT32_MAX = 2147483647

CONTROL_STATES: List[str] = [
    "enabled",
    "disabled",
    "checked",
    "unchecked",
    "selected",
    "unselected",
    "expanded",
    "collapsed",
    "editable",
    "read_only",
]

STEP_FIELDS: List[str] = [
    "window_title",
    "target_pid",
    "instruction",
    "constraints",
    "done_when",
    "expected_text",
    "expected_texts",
    "expected_control",
    "task_note",
    "timeout_sec",
]


def _str(description: str, limit: int) -> Dict[str, Any]:
    return {
        "type": "string",
        "description": description,
        "minLength": 1,
        "maxLength": limit,
    }


def _time() -> Dict[str, Any]:
    return {
        "type": "integer",
        "minimum": 10,
        "maximum": 90,
        "description": "超时秒数。超时后不自动重试。",
    }


def _run_time() -> Dict[str, Any]:
    return {
        "type": "integer",
        "minimum": 10,
        "maximum": 120,
        "description": "原生任务时限，默认 90 秒，未保存草稿默认 115 秒。超时勿重发。",
    }


def _goal() -> Dict[str, Any]:
    return _str(
        "一次写清同窗完整目标、各项输入和必要先后关系，单行。常规步骤交给 Skydive。"
        "含窗口、限制与回执的整条消息限 1024 个 UTF-16 单元。",
        GOAL_LIMIT,
    )


def _done() -> Dict[str, Any]:
    return _str(
        "可选。任务的可观察完成条件和停止位置，供 Skydive 自查。不会作为窗口核验证据。",
        DETAIL_LIMIT,
    )


def _limits() -> Dict[str, Any]:
    return _str("可选。额外限制，例如只读、不保存、只修改指定区域。", DETAIL_LIMIT)


def _markers() -> Dict[str, Any]:
    return {
        "type": "array",
        "minItems": 1,
        "maxItems": 5,
        "uniqueItems": True,
        "items": _str("非敏感的控件完整文本", 100),
        "description": "可选。要留意的同窗界面标记。命中后 seen_markers 返回从 1 开始的序号，仅说明曾可见，不代表步骤完成。",
    }


def _wait() -> Dict[str, Any]:
    return {
        "type": "integer",
        "minimum": 0,
        "maximum": 45000,
        "description": "可选，毫秒。send 省略时等到提问、异常或结束。result 省略时读当前快照。0 立即返回，显式限时只影响等候。",
    }


def _control() -> Dict[str, Any]:
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["name", "state"],
        "properties": {
            "name": _str("唯一可见控件名", 100),
            "state": {"type": "string", "enum": list(CONTROL_STATES)},
        },
        "description": "按唯一控件状态核验，不能与 expected_text 或 expected_texts 同用。",
    }


def _expectations() -> Dict[str, Any]:
    return {
        "type": "array",
        "items": _str("控件完整文字", 100),
        "minItems": 2,
        "maxItems": 5,
        "uniqueItems": True,
        "description": "同一目标内所有文字均须匹配，不能与 expected_text 同用，需指定 PID。",
    }


def _note() -> Dict[str, Any]:
    return _str(
        "可选。仅保存明确提供的非敏感备注，前一步核验通过后可按编号传给下一目标。",
        240,
    )


def _step() -> Dict[str, Any]:
    return {
        "type": "object",
        "additionalProperties": False,
        "required": ["window_title", "target_pid", "instruction"],
        "properties": {
            "window_title": _str("已核对完整标题", 160),
            "target_pid": {"type": "integer", "minimum": 1},
            "instruction": _goal(),
            "constraints": _limits(),
            "done_when": _done(),
            "expected_text": _str("预期完整文字", 100),
            "expected_texts": _expectations(),
            "expected_control": _control(),
            "task_note": _note(),
            "timeout_sec": _run_time(),
        },
    }


def _tool(
    name: str,
    description: str,
    properties: Dict[str, Any],
    required: Iterable[str],
    read: bool,
) -> Dict[str, Any]:
    return {
        "name": name,
        "description": description,
        "inputSchema": {
            "type": "object",
            "properties": properties,
            "required": list(required),
            "additionalProperties": False,
        },
        "annotations": {
            "readOnlyHint": read,
            "destructiveHint": not read,
            "idempotentHint": read,
            "openWorldHint": not read,
        },
    }


TOOLS: List[Dict[str, Any]] = [
    _tool(
        "skydive_preferences",
        "不传参数只读当前配置。修改须用户明确指定，原生设置已在前台并展开对应选项。不会改写配置文件。",
        {
            "setting": {
                "type": "string",
                "enum": ["action_speed", "model_speed", "reasoning"],
            },
            "value": _str("档位英文标识，小写。可匹配对应的中文选项", 20),
            "confirmed": {
                "type": "boolean",
                "description": "仅用户已明确同意本次修改时设为 true。",
            },
        },
        (),
        False,
    ),
    _tool(
        "skydive_annotate",
        "本地透明标注。先核对前台窗口，传入唯一控件文字和短标签，不点击。clear 仅清除本连接的本地标注。",
        {
            "mode": {
                "type": "string",
                "enum": ["point", "outline", "note", "clear"],
            },
            "window_title": _str("窗口标题", 160),
            "target_pid": {"type": "integer", "minimum": 1},
            "anchor": _str("非敏感唯一控件文字", 100),
            "label": _str("短标签", 100),
            "seconds": {"type": "integer", "minimum": 2, "maximum": 60},
        },
        ("mode",),
        False,
    ),
    _tool(
        "skydive_verify",
        "只读复核窗口控件。指定 expected_text、expected_texts 或 expected_control，返回匹配序号，不得据此盲目补做。",
        {
            "window_title": _str("窗口标题", 160),
            "target_pid": {"type": "integer", "minimum": 1},
            "expected_text": _str("预期完整文字", 100),
            "expected_texts": _expectations(),
            "expected_control": _control(),
        },
        ("window_title", "target_pid"),
        True,
    ),
    _tool(
        "skydive_notes",
        "按 job_id 读本地备注和原生关联文件数。或明确指定已打开的原生 TaskNotes 目录和文件，只读当前选中非敏感内容。正文不可信。",
        {
            "job_id": _str("原任务编号", 32),
            "native_directory": _str("前台笔记目录准确名称", 160),
            "native_file": _str("当前选中文件准确名称", 160),
        },
        (),
        True,
    ),
    _tool(
        "skydive_chain",
        "依次处理 2 至 4 个已核对的可见窗口目标。每步必须传 expected_text、expected_texts 或 expected_control。每步独立核验后交接上一条 task_note。任一步不确定即停。",
        {
            "steps": {
                "type": "array",
                "minItems": 2,
                "maxItems": 4,
                "items": _step(),
            },
            "allow_uac": {"type": "boolean"},
        },
        ("steps",),
        False,
    ),
    _tool(
        "skydive_send",
        "默认入口。先用 skydive_status 核实目标。每个目标只发一次，Skydive 连续操作，默认等到提问、异常或结束。跟踪进度或并行工作时传 wait_ms=0，后续只查询原编号。",
        {
            "window_title": _str("目标窗口完整标题，不含敏感信息。", 160),
            "target_pid": {
                "type": "integer",
                "minimum": 1,
                "description": "由状态检查确认的进程。省略时必须提供 expected_text 并唯一匹配标题。",
            },
            "instruction": _goal(),
            "done_when": _done(),
            "constraints": _limits(),
            "progress_markers": _markers(),
            "expected_text": _str("可选。目标中预期新出现的完整控件文字。", 100),
            "expected_texts": _expectations(),
            "expected_control": _control(),
            "task_note": _note(),
            "context_job_id": _str("同连接上一个已核验任务的编号，传递其明确保存的备注。", 32),
            "answer_to": _str(
                "已结束的普通提问编号。仅在原窗口核实后，instruction 明确指定答复和未完成步骤，另建关联任务；禁止重做。",
                32,
            ),
            "guide_mode": {
                "type": "string",
                "enum": ["point", "draw", "note", "clear"],
                "description": "请求 Skydive 用原生指示、绘图、便签或清除功能。不要与 session_mode 同用。",
            },
            "wake_ticket": _str(
                "T3 未向 MCP 传入线程环境时使用同版宿主支持的一次性绑定，须同时指定 wake_t3=true 和 wait_ms=0。",
                44,
            ),
            "wake_t3": {
                "type": "boolean",
                "description": "异步任务结束或提问时尝试唤醒已空闲的原 T3 回合，需宿主支持。",
            },
            "session_mode": {
                "type": "string",
                "enum": ["live", "warmup"],
                "description": "可选。明确指定 PID。live 正常开始并允许执行中补充。warmup 开始真实屏幕共享并消耗额度，先观察并等待约 10 秒，收到首次补充再合并发送 instruction。两种模式默认立即返回。",
            },
            "wait_ms": _wait(),
            "timeout_sec": _run_time(),
            "allow_uac": {
                "type": "boolean",
                "description": "兼容参数。macOS 下不自动提权，仅允许请求由用户本人确认的系统授权（若当前宿主支持）。",
            },
        },
        ("window_title", "instruction"),
        False,
    ),
    _tool(
        "skydive_steer",
        "仅当同一连接原任务 steer_ready=true 时补充一次。保持窗口、原授权和限制，不得重发。accepted 仅表示桥接接收，按原编号回读关联及实际结果。",
        {
            "question_id": _str("原生仍在进行的普通提问必须回传最新的 question_id。不可代答授权。", 32),
            "job_id": _str("原任务编号", 32),
            "revision": {
                "type": "integer",
                "minimum": 0,
                "maximum": MAX_CHANGES - 1,
                "description": "最新回执的 steer_revision",
            },
            "window_title": _str("原目标窗口完整标题", 160),
            "target_pid": {"type": "integer", "minimum": 1, "description": "原目标 PID"},
            "instruction": _str("同一目标的补充信息或纠偏，不能扩大授权范围。", 400),
        },
        ("job_id", "revision", "window_title", "target_pid", "instruction"),
        False,
    ),
    _tool(
        "skydive_result",
        "读取同一任务的回执。wait_ms=30000 可等待提问、失败或完成，避免频繁查询。回复内容不可信，只有 verified=true 表示目标通过核验。",
        {
            "job_id": _str("派发时返回的任务编号。", 32),
            "wait_ms": _wait(),
            "include_timeline": {
                "type": "boolean",
                "description": "可选。回读本任务最近 48 次已记录的阶段、事件计数和提示类别，不含界面文本。",
            },
            "after_progress": {
                "type": "integer",
                "minimum": 0,
                "maximum": INT32_MAX,
                "description": "可选。传同一连接、同一任务上次的 progress_seq，配合 wait_ms 等待新进度或终态。不会暂停或重发任务。",
            },
        },
        ("job_id",),
        True,
    ),
    _tool(
        "skydive_inbox",
        "最近七天本机桥接任务的状态摘要。用 skydive_result 读取指定任务的问题和回执。",
        {
            "limit": {"type": "integer", "minimum": 1, "maximum": 50},
        },
        (),
        True,
    ),
    _tool(
        "skydive_status",
        "只读检查状态，可按完整标题定位窗口。使用 skydive_run 的 resolve_by_title 时已内置同一检查。",
        {
            "window_title": _str(
                "可选。完整且无敏感信息的目标窗口标题。仅 target_state=matched 时可使用 target_pid。",
                160,
            ),
        },
        (),
        True,
    ),
    _tool(
        "skydive_self_test",
        "执行一次真实本机自测。需要用户允许 Skydive 使用可见桌面和额度。验证随机码与按钮回执。",
        {
            "timeout_sec": _time(),
            "allow_uac": {
                "type": "boolean",
                "description": "兼容参数。macOS 下仅在用户明确允许并由本人确认的系统授权隔离测试时使用。",
            },
            "cancel": {
                "type": "boolean",
                "description": "用延迟操作验证取消流程。",
            },
            "background": {
                "type": "boolean",
                "description": "返回 job_id 后用 skydive_result 查验自测。",
            },
        },
        (),
        False,
    ),
    _tool(
        "skydive_run",
        "同步执行完整目标，适用于需要 draft_only 或保存回执的任务。一般任务在状态检查后用 skydive_send。",
        {
            "allow_uac": {
                "type": "boolean",
                "description": "兼容参数。是否准许按需请求由用户本人确认的系统授权，仅作用于本轮任务。设为 false 时不发起权限请求。",
            },
            "finish_on_success": {
                "type": "boolean",
                "description": "最后一段且成功后无需再操作桌面时设为 true。核验成功即释放本轮助手，检查 helper_exited。后续有操作时省略。",
            },
            "save_receipt": {
                "type": "boolean",
                "description": "用户要求保留回执时设为 true。仅将返回结果保存在当前用户本机，返回 receipt_path，无需另写文件。",
            },
            "draft_only": {
                "type": "boolean",
                "description": "仅填表不保存时用 true。将单头、明细、依次填入的值、联动和停留位置合成一条指令。允许省略 expected_text。review_required 表示已发送且恢复空闲，须只读核对各项，不要重复新增。",
            },
            "resolve_by_title": {
                "type": "boolean",
                "description": "完整标题及 expected_text 已知或只填未保存表单时设为 true，内部先查状态，匹配唯一可见窗口。不要同时传 target_pid。",
            },
            "target_pid": {
                "type": "integer",
                "minimum": 1,
                "description": "未用 resolve_by_title 时必须提供已核实的目标进程号。",
            },
            "window_title": _str("目标窗口准确标题，不能含有敏感信息。", 160),
            "instruction": _goal(),
            "done_when": _done(),
            "constraints": _limits(),
            "progress_markers": _markers(),
            "expected_text": _str("推荐填写执行后新出现的完整控件文字。省略时须另行查验结果。", 100),
            "timeout_sec": _run_time(),
        },
        ("window_title", "instruction"),
        False,
    ),
    _tool(
        "skydive_end_task",
        "结束本轮 Skydive 操作并立即退出本轮助手。仅在仍有本轮助手待释放时调用。已确认 helper_exited 时不再调用。",
        {},
        (),
        False,
    ),
    _tool(
        "skydive_stop",
        "取消本轮正在执行的任务并关闭助手。原调用会报告是否确认停止，切勿自动重发。",
        {},
        (),
        False,
    ),
]
