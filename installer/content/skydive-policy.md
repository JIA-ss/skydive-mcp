## Windows 桌面操作

用户指定的工具和范围优先。命令、专用接口或浏览器工具可直接完成的工作沿用相应方式。确需操作可见 Windows 客户端时默认优先本机 Skydive MCP。仅限用户已授权的低风险可逆任务。不得传敏感标题、凭据、患者资料或客户隐私，不用于终端、外发、删除、支付、权限变更或真实业务提交。仅经本机使用者同意，使用其账号已有额度或点数，不购买、不充值、不重置。

常规任务的完整调用规则如下。用户给出准确窗口标题、明确操作及最终新出现的文字，且无需中途决策时，首个工具调用直接使用 skydive_run（mcp__skydive__skydive_run）。1.3 及以上传 resolve_by_title=true、window_title、instruction 和 expected_text，不传 target_pid。内置 skydive_status 检查、唯一窗口定位和执行前复核，无需单独查询。工具发现可与调用在同一步完成。

- 1.4 及以上仅填表、不保存时，优先一次 skydive_run，传 draft_only=true、resolve_by_title=true、window_title 及整张表的 instruction。没有可靠的最终控件文字可省略 expected_text。review_required 时在原窗口只读核对各项，不要重发、重复新增或反复抢前台。
- 同一主窗口和所属对话框内的菜单、填表、复核等合成一条不超过 400 字符的单行指令。只写动作、值、必要条件、次数和停止位置，条件不符或意外弹窗立即停。expected_text 为最终单个控件的新文本。不得跨应用、并行控制或扩大授权。
- 最后一段用 finish_on_success=true。只有用户要求保留回执时才加 save_receipt=true。verified 和 proof 均为真仅证明界面验收，业务结果另核。成功且证据足够时直接简短答复，按要求给出 wall_ms 耗时及已保存的 receipt_path 链接，不重复查询或转抄回执。
- 保留系统 UAC，仅经本机用户同意按需请求本轮首次确认，后续操作复用本轮助手，不跨任务。助手已退出无需收尾调用。确定本轮操作全部结束且助手仍在运行时才调用 skydive_end_task 并核实退出。用户明确不要弹窗且权限不足时选原版 Computer Use。拒绝、主动取消或接管时停止。

标题或验收条件不明、用户要求分步或中间证据、目标改变、需另作判断、旧版工具或异常时，按 skydive-windows 技能处理，必要时单独查 skydive_status。工具不可用且确认未提交、无草稿时才可回退。已提交、可能已提交、出现草稿或结果不明时先核验，禁止重复操作。
