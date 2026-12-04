extends Control
## TBA 启动器（Godot 导出，Windows）
##
## 功能与 C# 版对齐的核心链路：
##   - 读取/保存 launcher.json、state.json；
##   - 检查服务器 /api/v1/client/latest；
##   - follow 服务器：用 TBA_release.pem 验证中央签名 build/policy，
##     检查 security_min、build_seq、revoked_builds；
##   - 只下载 pck（exe 必须随完整客户端提供），多 URL 回退，SHA-256 校验；
##   - 启动本地游戏 exe，支持邀请参数 --invite-room / --server；
##   - tba:// 注册、启动器单实例、invite.pending 转发。
##
## 这是正式功能的 Godot 版实现；release 公钥内嵌在 TBA_release.pem。

const GAME_PREFIX := "TBA_demo_komeijiv_"
const ENGINE_DIR := "engine"
const ENGINE_EXE := "TBA_demo_komeijiv_4.7.exe"
const ENGINE_PCK := "TBA_demo_komeijiv_4.7.pck"
const ENGINE_VERSION := "version.txt"
const LAUNCHER_VERSION := "0.1.2"
const DEFAULT_SERVER := "https://tba-server.komeijiv.cn"
const DEFAULT_CENTRAL := "https://tba-hub.komeijiv.cn"
const INSTANCE_PORT := 39876
const SETTINGS_FILE := "launcher.json"
const STATE_FILE := "state.json"
const LOCAL_MANIFEST := "client_version.json"
const SELFTEST_ARG := "--selftest"
const AUTOCHECK_ARG := "--autocheck"
const AUTODOWNLOAD_ARG := "--autodownload"
const LOCKTEST_ARG := "--locktest"
const VERSIONTEST_ARG := "--versiontest"
const MIGRATETEST_ARG := "--migratetest"

const C_BG := Color("0b1017")
const C_CARD := Color("141b24")
const C_CARD2 := Color("0e151c")
const C_BORDER := Color("263240")
const C_TEXT := Color("e6edf3")
const C_MUTED := Color("8b98a5")
const C_ACCENT := Color("e7b35a")
const C_OK := Color("5dd39e")
const C_ERR := Color("ff6b6b")

var _server_edit: LineEdit
var _central_edit: LineEdit
var _safe_check: CheckBox
var _status: Label
var _cert_label: Label
var _invite_label: Label
var _log: RichTextLabel
var _progress: ProgressBar
var _check_btn: Button
var _play_btn: Button
var _register_btn: Button
var _unregister_btn: Button
var _save_btn: Button
var _open_btn: Button
var _exit_btn: Button
var _invite_top_label: Label
var _versions_btn: Button
var _versions_layer: ColorRect
var _versions_list: VBoxContainer
var _confirm_layer: ColorRect
var _confirm_title: Label
var _confirm_text: Label
var _confirm_ok: Button
var _confirm_cancel: Button
var _confirm_action := Callable()
var _invite_modal_layer: ColorRect
var _invite_modal_action := Callable()
var _current_version_value: Label
var _version_value: Label
var _server_value: Label
var _safety_value: Label
var _conn_label: Label
var _advanced_link: LinkButton
var _advanced_panel: VBoxContainer
var _progress_label: Label
var _invite_registered := false
var _active_build := ""
var _update_available := false
var _we_own_lock := false
var _last_lock_write := 0

var _release_key = null
var _settings: Dictionary = {}
var _state: Dictionary = {}
var _plan: Dictionary = {}
var _busy := false
var _loading_settings := false
var _pending_invite := ""
var _last_pending_poll := 0
var _instance_server: TCPServer
var _download_req: HTTPRequest = null


func _ready() -> void:
	_append_launcher_log("START")
	print("[TBA] START")
	_release_key = _load_release_key()
	_append_launcher_log("release key=" + str(_release_key != null))
	print("[TBA] key=", _release_key != null)
	_settings = _load_json_file(_launcher_dir().path_join(SETTINGS_FILE))
	_state = _load_json_file(_launcher_dir().path_join(STATE_FILE))

	var args := OS.get_cmdline_args()
	var user_args := OS.get_cmdline_user_args()
	_pending_invite = _find_invite_arg(args, user_args)
	_append_launcher_log("args=" + ",".join(args))
	if _has_arg(args, user_args, LOCKTEST_ARG):
		var first := _acquire_instance_lock()
		print("LOCKTEST_FIRST=", first)
		if first:
			_we_own_lock = true
			OS.delay_msec(1500)
			_release_instance_lock()
		get_tree().quit()
		return
	if _has_arg(args, user_args, SELFTEST_ARG):
		await _selftest()
		get_tree().quit()
		return

	# 编辑器里不抢端口，方便调试；导出的 Windows exe 才启用单实例。
	if not OS.has_feature("editor"):
		var port_alive := _instance_port_alive()
		_append_launcher_log("instance port alive=" + str(port_alive))
		if port_alive:
			_forward_to_first(_pending_invite)
			get_tree().quit()
			return
		if _other_launcher_running():
			_append_launcher_log("another launcher process exists, forward and quit")
			_forward_to_first(_pending_invite)
			get_tree().quit()
			return
		if not _acquire_instance_lock():
			_append_launcher_log("another instance holds lock, forward and quit")
			_forward_to_first(_pending_invite)
			get_tree().quit()
			return
		_we_own_lock = true
		_instance_server = TCPServer.new()
		var listen_err := _instance_server.listen(INSTANCE_PORT, "127.0.0.1")
		_append_launcher_log("instance listen=" + error_string(listen_err))
		if listen_err != OK:
			# TCP 只负责把邀请转给已有窗口；单实例本身由全局锁目录保证。
			_instance_server = null

	_build_ui()
	_load_settings_to_ui()
	_refresh_cert_ui()
	_invite_label.text = "tba:// 未检查（点“注册 tba://”）。"
	_append_launcher_log("ui built")
	print("[TBA] ui built")
	if not OS.has_feature("editor"):
		_migrate_layout()
	_active_build = _read_active_build()
	if _active_build == "":
		_active_build = _infer_active_build()
		if _active_build != "":
			_write_active_build(_active_build)
	_refresh_current_version_label()
	_update_play_enabled()
	if not FileAccess.file_exists(_engine_exe_path()):
		_log_line("警告：engine/ 缺少 " + ENGINE_EXE + "，开始游戏前请放入完整客户端。")
	if not FileAccess.file_exists(_engine_pck_path()):
		_log_line("警告：engine/ 缺少 " + ENGINE_PCK + "，请点“检查更新”或放入完整客户端。")
	if not OS.has_feature("editor"):
		call_deferred("_ensure_invite_registration")
	if _has_arg(args, user_args, MIGRATETEST_ARG):
		_migrate_layout()
		_active_build = _infer_active_build()
		if _active_build != "":
			_write_active_build(_active_build)
		print("MIGRATETEST exe=", FileAccess.file_exists(_engine_exe_path()),
			" pck=", FileAccess.file_exists(_engine_pck_path()),
			" active=", _active_build)
		get_tree().quit()
		return
	if _has_arg(args, user_args, VERSIONTEST_ARG):
		_open_versions_window()
		await get_tree().process_frame
		print("VERSIONTEST_OK=", _versions_list != null, " count=", _versions_list.get_child_count() if _versions_list != null else -1)
		_show_version_confirm("测试弹窗", "自绘确认框", Callable())
		print("VERSIONTEST_CONFIRM=", _confirm_layer.visible)
		_hide_version_confirm()
		get_tree().quit()
		return
	if _has_arg(args, user_args, AUTOCHECK_ARG):
		var ok := await _check_update()
		print("AUTOCHECK_OK=", ok, " build=", _s(_plan, "build"),
			" signed=", bool(_plan.get("signed", false)))
		get_tree().quit()
		return
	if _has_arg(args, user_args, AUTODOWNLOAD_ARG):
		var ok := await _check_update()
		if ok:
			var target := _pck_target(_s(_plan, "build"))
			var downloaded := await _download_pck(_as_dict(_plan.get("pck", {})), target)
			print("AUTODOWNLOAD_OK=", downloaded, " size=", _file_size(target))
		else:
			print("AUTODOWNLOAD_OK=false (check failed)")
		get_tree().quit()
		return
	_log_line("TBA 启动器（Godot）已就绪。")
	_log_line("游戏运行目录：engine/（" + ENGINE_EXE + " + " + ENGINE_PCK + "）")
	if not OS.has_feature("editor"):
		call_deferred("_startup_check_update")


func _build_ui() -> void:
	get_window().title = "TBA 启动器 " + LAUNCHER_VERSION
	get_window().size = Vector2i(860, 600)
	get_window().min_size = Vector2i(780, 540)

	var theme := Theme.new()
	var font := SystemFont.new()
	font.font_names = PackedStringArray([
		"Microsoft YaHei UI", "Microsoft YaHei", "SimHei",
		"Noto Sans CJK SC", "Noto Sans CJK", "sans-serif"])
	theme.default_font = font
	theme.default_font_size = 14
	self.theme = theme

	var bg := ColorRect.new()
	bg.color = C_BG
	bg.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	add_child(bg)

	var margin := MarginContainer.new()
	margin.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	margin.add_theme_constant_override("margin_left", 18)
	margin.add_theme_constant_override("margin_top", 12)
	margin.add_theme_constant_override("margin_right", 18)
	margin.add_theme_constant_override("margin_bottom", 10)
	add_child(margin)

	var root := VBoxContainer.new()
	root.add_theme_constant_override("separation", 10)
	margin.add_child(root)
	root.add_child(_build_header())

	var body := HBoxContainer.new()
	body.size_flags_vertical = Control.SIZE_EXPAND_FILL
	body.add_theme_constant_override("separation", 16)
	root.add_child(body)

	var left_scroll := ScrollContainer.new()
	left_scroll.custom_minimum_size = Vector2(360, 0)
	left_scroll.size_flags_vertical = Control.SIZE_EXPAND_FILL
	left_scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	body.add_child(left_scroll)
	var left_panel := PanelContainer.new()
	left_panel.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	left_panel.add_theme_stylebox_override("panel", _panel_style(C_CARD))
	left_scroll.add_child(left_panel)
	var lm := MarginContainer.new()
	lm.add_theme_constant_override("margin_left", 14)
	lm.add_theme_constant_override("margin_top", 12)
	lm.add_theme_constant_override("margin_right", 14)
	lm.add_theme_constant_override("margin_bottom", 12)
	left_panel.add_child(lm)
	var lv := VBoxContainer.new()
	lv.add_theme_constant_override("separation", 6)
	lm.add_child(lv)
	_build_left(lv)

	var right_panel := PanelContainer.new()
	right_panel.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	right_panel.size_flags_vertical = Control.SIZE_EXPAND_FILL
	right_panel.add_theme_stylebox_override("panel", _panel_style(C_CARD))
	body.add_child(right_panel)
	var rm := MarginContainer.new()
	rm.add_theme_constant_override("margin_left", 14)
	rm.add_theme_constant_override("margin_top", 12)
	rm.add_theme_constant_override("margin_right", 14)
	rm.add_theme_constant_override("margin_bottom", 12)
	right_panel.add_child(rm)
	var rv := VBoxContainer.new()
	rv.add_theme_constant_override("separation", 6)
	rm.add_child(rv)
	_build_right(rv)

	root.add_child(_build_footer())
	_log_line("填好服务器地址后，点“检查更新”。")


func _build_header() -> Control:
	var h := HBoxContainer.new()
	h.custom_minimum_size = Vector2(0, 62)
	var titles := VBoxContainer.new()
	titles.add_theme_constant_override("separation", 0)
	titles.add_child(_label("TBA 启动器", 26, C_TEXT))
	titles.add_child(_label("东方武斗祭 Plus 重制 · 启动游戏", 12, C_MUTED))
	h.add_child(titles)
	var spacer := Control.new()
	spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	h.add_child(spacer)
	_conn_label = _label("● 未连接", 12, C_MUTED)
	_conn_label.vertical_alignment = VERTICAL_ALIGNMENT_CENTER
	h.add_child(_conn_label)
	return h


func _build_left(parent: VBoxContainer) -> void:
	parent.add_child(_section("连接服务器"))
	parent.add_child(_caption("服务器地址"))
	_server_edit = _line_edit(DEFAULT_SERVER)
	parent.add_child(_server_edit)
	parent.add_child(_hint("填服主给你的地址，例如 https://tba.example.com:8891"))

	_safe_check = CheckBox.new()
	_safe_check.text = "只允许官方认证版本（更安全）"
	_safe_check.button_pressed = false
	_safe_check.add_theme_color_override("font_color", C_TEXT)
	_safe_check.toggled.connect(func(_pressed: bool) -> void: _on_settings_changed())
	parent.add_child(_safe_check)

	_cert_label = _label("", 12, C_MUTED)
	_cert_label.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	parent.add_child(_cert_label)

	_invite_top_label = _label("邀请链接：未检查；在“高级设置”里注册 tba://。", 12, C_MUTED)
	_invite_top_label.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	parent.add_child(_invite_top_label)

	_advanced_link = LinkButton.new()
	_advanced_link.text = "高级设置 ▸"
	_advanced_link.add_theme_color_override("font_color", C_MUTED)
	_advanced_link.pressed.connect(_toggle_advanced)
	parent.add_child(_advanced_link)

	_advanced_panel = VBoxContainer.new()
	_advanced_panel.visible = false
	_advanced_panel.add_theme_constant_override("separation", 4)
	parent.add_child(_advanced_panel)
	_advanced_panel.add_child(_caption("TBA-hub 地址（跨服邀请用）"))
	_central_edit = _line_edit("")
	_advanced_panel.add_child(_central_edit)
	_advanced_panel.add_child(_hint("留空时默认使用官方 hub；私服邀请请填对应 TBA-hub 地址。"))

	var invite_row := HBoxContainer.new()
	invite_row.add_theme_constant_override("separation", 8)
	invite_row.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_advanced_panel.add_child(invite_row)
	_register_btn = _button("注册 tba:// 邀请链接", false, 180)
	_register_btn.pressed.connect(_on_register_invite)
	invite_row.add_child(_register_btn)
	_unregister_btn = _button("删除注册", false, 100)
	_unregister_btn.pressed.connect(_on_unregister_invite)
	_unregister_btn.disabled = true
	invite_row.add_child(_unregister_btn)
	# 状态单独一行，避免和两个按钮挤在一起被截断
	_invite_label = _label("tba:// 未检查", 12, C_MUTED)
	_invite_label.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_advanced_panel.add_child(_invite_label)
	_advanced_panel.add_child(_hint("注册后把 tba://join?room=... 粘贴到 Chrome/Edge 地址栏打开；QQ/微信内置浏览器可能不识别 tba://。仅写入 HKCU，不需要管理员。"))

	_save_btn = _button("保存设置", false, 0)
	_save_btn.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_save_btn.pressed.connect(_on_save_settings)
	parent.add_child(_save_btn)

	_server_edit.text_changed.connect(func(_text: String) -> void: _on_settings_changed())
	_central_edit.text_changed.connect(func(_text: String) -> void: _on_settings_changed())


func _build_right(parent: VBoxContainer) -> void:
	parent.add_child(_section("游戏状态"))
	var grid := GridContainer.new()
	grid.columns = 2
	grid.add_theme_constant_override("h_separation", 10)
	grid.add_theme_constant_override("v_separation", 4)
	parent.add_child(grid)
	_current_version_value = _status_row(grid, "当前版本")
	_version_value = _status_row(grid, "版本")
	_server_value = _status_row(grid, "服务器")
	_safety_value = _status_row(grid, "安全检查")

	_progress = ProgressBar.new()
	_progress.show_percentage = false
	_progress.custom_minimum_size = Vector2(0, 10)
	_progress.visible = false
	_progress.add_theme_stylebox_override("background", _panel_style(C_CARD2))
	var fill := StyleBoxFlat.new()
	fill.bg_color = C_ACCENT
	fill.set_corner_radius_all(4)
	_progress.add_theme_stylebox_override("fill", fill)
	parent.add_child(_progress)

	_progress_label = _label("", 12, C_MUTED)
	_progress_label.visible = false
	parent.add_child(_progress_label)

	var actions := HBoxContainer.new()
	actions.add_theme_constant_override("separation", 8)
	parent.add_child(actions)
	_check_btn = _button("检查更新", false, 0)
	_check_btn.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_check_btn.pressed.connect(_on_check)
	actions.add_child(_check_btn)
	_play_btn = _button("开始游戏", true, 0)
	_play_btn.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_play_btn.disabled = true
	_play_btn.pressed.connect(_on_play)
	actions.add_child(_play_btn)

	parent.add_child(_hint("开始游戏会先检查更新；有新版本时只下载游戏数据（pck），请勿关闭窗口。"))
	_status = _label("就绪。", 12, C_MUTED)
	_status.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	parent.add_child(_status)

	parent.add_child(_caption("日志"))
	_log = RichTextLabel.new()
	_log.bbcode_enabled = false
	_log.scroll_following = true
	_log.size_flags_vertical = Control.SIZE_EXPAND_FILL
	_log.add_theme_color_override("default_color", C_TEXT)
	_log.add_theme_stylebox_override("normal", _panel_style(C_CARD2))
	parent.add_child(_log)


func _build_footer() -> Control:
	var f := HBoxContainer.new()
	f.custom_minimum_size = Vector2(0, 40)
	f.add_theme_constant_override("separation", 12)
	_open_btn = _button("打开游戏目录", false, 132)
	_open_btn.pressed.connect(_on_open_game_dir)
	f.add_child(_open_btn)
	_versions_btn = _button("版本管理", false, 110)
	_versions_btn.pressed.connect(_open_versions_window)
	f.add_child(_versions_btn)
	var spacer := Control.new()
	spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	f.add_child(spacer)
	var ver := _label("TBA 启动器 " + LAUNCHER_VERSION, 12, C_MUTED)
	ver.vertical_alignment = VERTICAL_ALIGNMENT_CENTER
	f.add_child(ver)
	_exit_btn = _button("退出", false, 78)
	_exit_btn.pressed.connect(func() -> void: get_tree().quit())
	f.add_child(_exit_btn)
	return f


func _label(text: String, size: int, color: Color) -> Label:
	var l := Label.new()
	l.text = text
	l.add_theme_font_size_override("font_size", size)
	l.add_theme_color_override("font_color", color)
	return l


func _section(text: String) -> Label:
	var l := _label(text, 18, C_ACCENT)
	l.add_theme_color_override("font_color", C_ACCENT)
	return l


func _caption(text: String) -> Label:
	return _label(text, 12, C_MUTED)


func _hint(text: String) -> Label:
	var l := _label(text, 12, C_MUTED)
	l.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	l.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	return l


func _line_edit(text: String) -> LineEdit:
	var e := LineEdit.new()
	e.text = text
	e.custom_minimum_size = Vector2(0, 32)
	e.add_theme_color_override("font_color", C_TEXT)
	e.add_theme_color_override("caret_color", C_TEXT)
	e.add_theme_stylebox_override("normal", _panel_style(C_CARD2))
	var focus := _panel_style(C_CARD2)
	focus.border_color = C_ACCENT
	e.add_theme_stylebox_override("focus", focus)
	return e


func _button(text: String, primary: bool, width: int) -> Button:
	var b := Button.new()
	b.text = text
	b.custom_minimum_size = Vector2(width, 36)
	b.focus_mode = Control.FOCUS_NONE
	_style_button(b, primary)
	return b


func _style_button(b: Button, primary: bool) -> void:
	var normal := StyleBoxFlat.new()
	normal.bg_color = C_ACCENT if primary else C_CARD2
	if not primary:
		normal.border_color = C_BORDER
		normal.set_border_width_all(1)
	normal.set_corner_radius_all(4)
	normal.set_content_margin_all(8)
	b.add_theme_stylebox_override("normal", normal)
	var hover := normal.duplicate()
	hover.bg_color = Color("f0c274") if primary else Color("1a2532")
	b.add_theme_stylebox_override("hover", hover)
	var pressed := normal.duplicate()
	pressed.bg_color = Color("c9953f") if primary else Color("111a24")
	b.add_theme_stylebox_override("pressed", pressed)
	var disabled := normal.duplicate()
	disabled.bg_color = Color("1a222c")
	b.add_theme_stylebox_override("disabled", disabled)
	b.add_theme_color_override("font_color", C_BG if primary else C_TEXT)
	b.add_theme_color_override("font_hover_color", C_BG if primary else C_TEXT)
	b.add_theme_color_override("font_pressed_color", C_BG if primary else C_TEXT)
	b.add_theme_color_override("font_disabled_color", C_MUTED)


func _panel_style(color: Color) -> StyleBoxFlat:
	var sb := StyleBoxFlat.new()
	sb.bg_color = color
	sb.border_color = C_BORDER
	sb.set_border_width_all(1)
	sb.set_corner_radius_all(5)
	sb.set_content_margin_all(8)
	return sb


func _status_row(grid: GridContainer, key: String) -> Label:
	var k := _label(key, 12, C_MUTED)
	k.custom_minimum_size = Vector2(70, 0)
	grid.add_child(k)
	var v := _label("—", 14, C_TEXT)
	v.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	grid.add_child(v)
	return v


func _toggle_advanced() -> void:
	_advanced_panel.visible = not _advanced_panel.visible
	_advanced_link.text = "高级设置 ▾" if _advanced_panel.visible else "高级设置 ▸"
	if _advanced_panel.visible:
		_refresh_invite_ui()


func _on_save_settings() -> void:
	if _save_settings():
		_log_line("设置已保存。")
		_status.text = "设置已保存。"


func _set_connected(connected: bool, checking := false) -> void:
	if _conn_label == null:
		return
	if checking:
		_conn_label.text = "● 连接中…"
		_conn_label.add_theme_color_override("font_color", C_ACCENT)
	elif connected:
		_conn_label.text = "● 已连接"
		_conn_label.add_theme_color_override("font_color", C_OK)
	else:
		_conn_label.text = "● 未连接"
		_conn_label.add_theme_color_override("font_color", C_MUTED)


func _load_settings_to_ui() -> void:
	_loading_settings = true
	var server := _s(_settings, "server_url")
	if server == "":
		server = DEFAULT_SERVER
	_server_edit.text = server.trim_suffix("/")
	_central_edit.text = _s(_settings, "central_url").trim_suffix("/")
	var strict := _b(_settings, "strict", false)
	var allow := _b(_settings, "allow_custom", true)
	_safe_check.button_pressed = strict or not allow
	_loading_settings = false


func _save_settings() -> bool:
	_settings["server_url"] = _server_edit.text.strip_edges().trim_suffix("/")
	_settings["central_url"] = _central_edit.text.strip_edges().trim_suffix("/")
	_settings["strict"] = _safe_check.button_pressed
	_settings["allow_custom"] = not _safe_check.button_pressed
	if not _write_json_file(_launcher_dir().path_join(SETTINGS_FILE), _settings):
		_log_line("保存 launcher.json 失败，请检查启动器目录权限。")
		return false
	return true


func _on_settings_changed() -> void:
	if _loading_settings or _busy:
		return
	if _plan.is_empty():
		return
	_plan = {}
	_version_value.text = "—"
	_version_value.add_theme_color_override("font_color", C_TEXT)
	_server_value.text = "—"
	_safety_value.text = "—"
	_set_connected(false)
	_status.text = "设置已改变，请重新检查更新。"
	_log_line("设置已改变，请重新检查更新。")
	_update_play_enabled()


func _refresh_cert_ui() -> void:
	if _release_key != null:
		_cert_label.text = "安全检查文件已加载。"
		_cert_label.add_theme_color_override("font_color", C_OK)
	else:
		_cert_label.text = "缺少安全检查文件，无法验证官方版本。请重新下载完整客户端。"
		_cert_label.add_theme_color_override("font_color", C_ERR)


func _refresh_invite_ui() -> void:
	if OS.get_name() != "Windows":
		_invite_registered = false
		_invite_label.text = "tba:// 邀请链接仅 Windows 支持。"
		_invite_label.add_theme_color_override("font_color", C_MUTED)
		if _invite_top_label != null:
			_invite_top_label.text = "邀请链接：仅 Windows 支持。"
		_unregister_btn.disabled = true
		return
	var out := []
	var code := OS.execute("reg.exe", PackedStringArray([
		"query", "HKCU\\Software\\Classes\\tba\\shell\\open\\command", "/ve"]), out, true)
	var text := ""
	for line in out:
		text += str(line)
	var out_proto := []
	var code_proto := OS.execute("reg.exe", PackedStringArray([
		"query", "HKCU\\Software\\Classes\\tba", "/v", "URL Protocol"]), out_proto, true)
	var text_norm := text.to_lower().replace("\\", "/")
	var exe_norm := OS.get_executable_path().to_lower().replace("\\", "/")
	var command_ok := code == 0 and text_norm.contains(exe_norm)
	var proto_ok := code_proto == 0
	_invite_registered = command_ok and proto_ok
	if _invite_registered:
		_invite_label.text = "tba:// 已注册"
		_invite_label.add_theme_color_override("font_color", C_OK)
		if _invite_top_label != null:
			_invite_top_label.text = "邀请链接：已注册。"
			_invite_top_label.add_theme_color_override("font_color", C_OK)
	elif command_ok or proto_ok:
		_invite_label.text = "tba:// 注册不完整，请重新注册"
		_invite_label.add_theme_color_override("font_color", C_ERR)
		if _invite_top_label != null:
			_invite_top_label.text = "邀请链接：注册不完整，请重新注册。"
			_invite_top_label.add_theme_color_override("font_color", C_ERR)
	else:
		_invite_label.text = "tba:// 未注册"
		_invite_label.add_theme_color_override("font_color", C_MUTED)
		if _invite_top_label != null:
			_invite_top_label.text = "邀请链接：未注册；在“高级设置”里注册 tba://。"
			_invite_top_label.add_theme_color_override("font_color", C_MUTED)
	_unregister_btn.disabled = not _invite_registered


func _build_invite_reg() -> String:
	var win_path := OS.get_executable_path().replace("\\", "/").replace("/", "\\")
	var exe_reg := win_path.replace("\\", "\\\\")
	# .reg 文件里的引号要写成 \"；路径的反斜杠要写成 \\。
	var command_reg := "\\\"" + exe_reg + "\\\" \\\"%1\\\""
	var text := "Windows Registry Editor Version 5.00\r\n\r\n"
	text += "[HKEY_CURRENT_USER\\Software\\Classes\\tba]\r\n"
	text += "@=\"URL:TBA 邀请链接\"\r\n"
	text += "\"URL Protocol\"=\"\"\r\n\r\n"
	text += "[HKEY_CURRENT_USER\\Software\\Classes\\tba\\shell]\r\n"
	text += "[HKEY_CURRENT_USER\\Software\\Classes\\tba\\shell\\open]\r\n"
	text += "[HKEY_CURRENT_USER\\Software\\Classes\\tba\\shell\\open\\command]\r\n"
	text += "@=\"" + command_reg + "\"\r\n"
	return text


func _import_invite_reg() -> bool:
	var tmp := OS.get_temp_dir().path_join("TBA_tba_protocol.reg")
	var f := FileAccess.open(tmp, FileAccess.WRITE)
	if f == null:
		return false
	# reg.exe import 最稳的是 UTF-16LE + BOM。
	var bytes := PackedByteArray([0xFF, 0xFE])
	bytes.append_array(_build_invite_reg().to_utf16_buffer())
	f.store_buffer(bytes)
	f.close()
	var out := []
	var tmp_arg := tmp.replace("/", "\\")
	var code := OS.execute("reg.exe", PackedStringArray(["import", tmp_arg]), out, true)
	DirAccess.remove_absolute(tmp)
	return code == 0


func _on_register_invite() -> void:
	if OS.get_name() != "Windows":
		_fail("tba:// 注册只支持 Windows。")
		return
	var ok := _import_invite_reg()
	_refresh_invite_ui()
	if ok and _invite_registered:
		_log_line("已注册 tba:// 邀请链接。")
		_status.text = "tba:// 已注册。"
	else:
		_fail("注册 tba:// 失败或不完整，请检查注册表权限。")
		return


func _ensure_invite_registration() -> void:
	if OS.get_name() != "Windows":
		return
	_refresh_invite_ui()
	if _invite_registered:
		return
	_append_launcher_log("auto register tba:// path=" + OS.get_executable_path())
	_on_register_invite()


func _on_unregister_invite() -> void:
	if OS.get_name() != "Windows":
		_fail("tba:// 注册只支持 Windows。")
		return
	var out := []
	var code := OS.execute("reg.exe", PackedStringArray([
		"delete", "HKCU\\Software\\Classes\\tba", "/f"]), out, true)
	_refresh_invite_ui()
	if code == 0:
		_log_line("已删除 tba:// 注册。")
		_status.text = "已删除 tba:// 注册。"
	else:
		_fail("删除 tba:// 注册失败。")


func _engine_dir() -> String:
	return _launcher_dir().path_join(ENGINE_DIR)


func _engine_exe_path() -> String:
	return _engine_dir().path_join(ENGINE_EXE)


func _engine_pck_path() -> String:
	return _engine_dir().path_join(ENGINE_PCK)


func _versions_dir() -> String:
	return _launcher_dir().path_join("versions")


func _read_active_build() -> String:
	var path := _engine_dir().path_join(ENGINE_VERSION)
	if not FileAccess.file_exists(path):
		return ""
	return FileAccess.get_file_as_string(path).strip_edges()


func _write_active_build(build: String) -> void:
	_active_build = build
	DirAccess.make_dir_recursive_absolute(_engine_dir())
	var f := FileAccess.open(_engine_dir().path_join(ENGINE_VERSION), FileAccess.WRITE)
	if f != null:
		f.store_string(build)
		f.close()
	_refresh_current_version_label()


func _refresh_current_version_label() -> void:
	if _current_version_value == null:
		return
	_current_version_value.text = _active_build if _active_build != "" else "未知"


func _update_play_enabled() -> void:
	if _play_btn == null:
		return
	var ready := FileAccess.file_exists(_engine_exe_path()) and FileAccess.file_exists(_engine_pck_path())
	_play_btn.disabled = _busy or not ready


func _copy_if_missing(src: String, dst: String) -> bool:
	if not FileAccess.file_exists(src):
		return false
	if FileAccess.file_exists(dst):
		return true
	DirAccess.make_dir_recursive_absolute(dst.get_base_dir())
	return DirAccess.copy_absolute(src, dst) == OK


func _local_manifest_build() -> String:
	var local := _load_json_file(_launcher_dir().path_join(LOCAL_MANIFEST))
	return _s(local, "build")


func _migrate_layout() -> void:
	DirAccess.make_dir_recursive_absolute(_engine_dir())
	DirAccess.make_dir_recursive_absolute(_versions_dir())
	_append_launcher_log("migrate: engine=" + _engine_dir())

	# 旧目录布局：exe / sidecar pck 在根目录。
	var migrated_exe := ""
	var migrated_pck := ""
	var exe := _engine_exe_path()
	if not FileAccess.file_exists(exe):
		for candidate in [
			_launcher_dir().path_join(ENGINE_EXE),
			_launcher_dir().path_join("engines").path_join("4.7").path_join(ENGINE_EXE),
		]:
			if _copy_if_missing(candidate, exe):
				migrated_exe = candidate
				_append_launcher_log("migrate exe <- " + candidate)
				break

	var source_pck := ""
	var sidecar := _launcher_dir().path_join(ENGINE_PCK)
	if FileAccess.file_exists(sidecar):
		source_pck = sidecar
	if source_pck == "" and _local_manifest_build() != "":
		var candidate := _versions_dir().path_join(_local_manifest_build() + ".pck")
		if FileAccess.file_exists(candidate):
			source_pck = candidate
	if source_pck == "":
		var entries: Array = []
		_collect_versions(entries, _versions_dir(), "versions/")
		if not entries.is_empty():
			source_pck = str(entries[0].get("path", ""))
	if source_pck == "":
		var root_da := DirAccess.open(_launcher_dir())
		if root_da != null:
			root_da.list_dir_begin()
			while true:
				var n := root_da.get_next()
				if n == "":
					break
				if root_da.current_is_dir():
					continue
				if n.to_lower().ends_with(".pck"):
					source_pck = _launcher_dir().path_join(n)
					break
			root_da.list_dir_end()

	var engine_pck := _engine_pck_path()
	if not FileAccess.file_exists(engine_pck) and source_pck != "":
		if _copy_if_missing(source_pck, engine_pck):
			migrated_pck = source_pck
			_append_launcher_log("migrate pck <- " + source_pck)

	var entries: Array = []
	_collect_versions(entries, _versions_dir(), "versions/")
	if entries.is_empty() and FileAccess.file_exists(engine_pck):
		var build := _local_manifest_build()
		if build == "":
			build = "legacy"
		var dst := _versions_dir().path_join(build + ".pck")
		if _copy_if_missing(engine_pck, dst):
			_append_launcher_log("migrate versions/" + build + ".pck <- engine")

	# 迁移成功后清掉根目录旧 exe/pck，避免同时存在两套。
	entries = []
	_collect_versions(entries, _versions_dir(), "versions/")
	var version_builds := {}
	for e in entries:
		version_builds[str(e.get("build", ""))] = true
	var root_exe := _launcher_dir().path_join(ENGINE_EXE)
	if FileAccess.file_exists(exe) and FileAccess.file_exists(root_exe):
		if DirAccess.remove_absolute(root_exe) == OK:
			_append_launcher_log("remove old root exe")
	if FileAccess.file_exists(engine_pck) and not entries.is_empty():
		var root_sidecar := _launcher_dir().path_join(ENGINE_PCK)
		if FileAccess.file_exists(root_sidecar):
			if DirAccess.remove_absolute(root_sidecar) == OK:
				_append_launcher_log("remove old root sidecar pck")
		if migrated_pck != "" and migrated_pck != engine_pck and FileAccess.file_exists(migrated_pck):
			if DirAccess.remove_absolute(migrated_pck) == OK:
				_append_launcher_log("remove old root pck")
		var root_da := DirAccess.open(_launcher_dir())
		if root_da != null:
			root_da.list_dir_begin()
			while true:
				var n := root_da.get_next()
				if n == "":
					break
				if root_da.current_is_dir() or not n.to_lower().ends_with(".pck"):
					continue
				var stem := n.substr(0, n.length() - 4)
				var b := stem.trim_prefix(GAME_PREFIX) if stem.begins_with(GAME_PREFIX) else stem
				if version_builds.has(b):
					var p := _launcher_dir().path_join(n)
					if DirAccess.remove_absolute(p) == OK:
						_append_launcher_log("remove old root pck: " + n)
			root_da.list_dir_end()
	_append_launcher_log("migrate done")


func _infer_active_build() -> String:
	var local := _local_manifest_build()
	if local != "":
		return local
	var entries: Array = []
	_collect_versions(entries, _versions_dir(), "versions/")
	if entries.size() == 1:
		return str(entries[0].get("build", ""))
	var engine_pck := _engine_pck_path()
	if FileAccess.file_exists(engine_pck):
		var engine_size := _file_size(engine_pck)
		var engine_sha := FileAccess.get_sha256(engine_pck)
		for e in entries:
			var p := str(e.get("path", ""))
			if _file_size(p) == engine_size and FileAccess.get_sha256(p) == engine_sha:
				return str(e.get("build", ""))
	return ""


func _current_build() -> String:
	if _active_build != "":
		return _active_build
	return _read_active_build()


func _format_size(n: int) -> String:
	if n < 0:
		return "—"
	if n >= 1024 * 1024:
		return "%.1f MB" % (float(n) / 1048576.0)
	if n >= 1024:
		return "%d KB" % int(n / 1024)
	return "%d B" % n


func _open_versions_window() -> void:
	if _versions_layer == null or not is_instance_valid(_versions_layer):
		_build_versions_overlay()
	_hide_version_confirm()
	_refresh_versions_window()
	_versions_layer.visible = true


func _build_versions_overlay() -> void:
	# 主窗口内的覆盖层，不是独立 Window / 系统弹窗；主窗口仍可正常关闭。
	_versions_layer = ColorRect.new()
	_versions_layer.color = Color(0, 0, 0, 0.65)
	_versions_layer.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_versions_layer.mouse_filter = Control.MOUSE_FILTER_STOP
	add_child(_versions_layer)

	var center := CenterContainer.new()
	center.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_versions_layer.add_child(center)
	var panel := PanelContainer.new()
	panel.custom_minimum_size = Vector2(660, 500)
	panel.add_theme_stylebox_override("panel", _panel_style(C_CARD))
	center.add_child(panel)
	var margin := MarginContainer.new()
	margin.add_theme_constant_override("margin_left", 16)
	margin.add_theme_constant_override("margin_top", 12)
	margin.add_theme_constant_override("margin_right", 16)
	margin.add_theme_constant_override("margin_bottom", 12)
	panel.add_child(margin)
	var v := VBoxContainer.new()
	v.add_theme_constant_override("separation", 8)
	margin.add_child(v)

	var title_row := HBoxContainer.new()
	title_row.add_theme_constant_override("separation", 8)
	v.add_child(title_row)
	title_row.add_child(_section("版本管理"))
	var spacer := Control.new()
	spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	title_row.add_child(spacer)
	var refresh := _button("刷新", false, 76)
	refresh.pressed.connect(_refresh_versions_window)
	title_row.add_child(refresh)

	var dir_label := _hint("版本目录：" + _versions_dir())
	dir_label.add_theme_color_override("font_color", C_MUTED)
	v.add_child(dir_label)
	v.add_child(_hint("版本列表只读取 versions/；选择“使用”会复制到 engine/ 并立即显示为当前版本。"))

	var scroll := ScrollContainer.new()
	scroll.size_flags_vertical = Control.SIZE_EXPAND_FILL
	scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	v.add_child(scroll)
	_versions_list = VBoxContainer.new()
	_versions_list.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_versions_list.add_theme_constant_override("separation", 6)
	scroll.add_child(_versions_list)

	var close_row := HBoxContainer.new()
	close_row.add_theme_constant_override("separation", 8)
	var close_spacer := Control.new()
	close_spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	close_row.add_child(close_spacer)
	var close := _button("关闭", false, 90)
	close.pressed.connect(_close_versions_window)
	close_row.add_child(close)
	v.add_child(close_row)

	# 删除确认也画在主窗口里，不再使用 ConfirmationDialog / 独立 Window。
	_confirm_layer = ColorRect.new()
	_confirm_layer.color = Color(0, 0, 0, 0.55)
	_confirm_layer.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_confirm_layer.mouse_filter = Control.MOUSE_FILTER_STOP
	_confirm_layer.visible = false
	_versions_layer.add_child(_confirm_layer)
	var confirm_center := CenterContainer.new()
	confirm_center.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_confirm_layer.add_child(confirm_center)
	var card := PanelContainer.new()
	card.custom_minimum_size = Vector2(440, 0)
	card.add_theme_stylebox_override("panel", _panel_style(C_CARD))
	confirm_center.add_child(card)
	var cm := MarginContainer.new()
	cm.add_theme_constant_override("margin_left", 16)
	cm.add_theme_constant_override("margin_top", 14)
	cm.add_theme_constant_override("margin_right", 16)
	cm.add_theme_constant_override("margin_bottom", 14)
	card.add_child(cm)
	var cv := VBoxContainer.new()
	cv.add_theme_constant_override("separation", 10)
	cm.add_child(cv)
	_confirm_title = _label("", 18, C_TEXT)
	cv.add_child(_confirm_title)
	_confirm_text = _label("", 13, C_TEXT)
	_confirm_text.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	_confirm_text.custom_minimum_size = Vector2(400, 0)
	cv.add_child(_confirm_text)
	var confirm_row := HBoxContainer.new()
	confirm_row.add_theme_constant_override("separation", 8)
	var confirm_spacer := Control.new()
	confirm_spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	confirm_row.add_child(confirm_spacer)
	_confirm_cancel = _button("取消", false, 90)
	_confirm_cancel.pressed.connect(_hide_version_confirm)
	confirm_row.add_child(_confirm_cancel)
	_confirm_ok = _button("删除", true, 90)
	_confirm_ok.pressed.connect(_on_version_confirm)
	confirm_row.add_child(_confirm_ok)
	cv.add_child(confirm_row)

	_versions_layer.visible = false


func _close_versions_window() -> void:
	_hide_version_confirm()
	if _versions_layer != null:
		_versions_layer.visible = false


func _refresh_versions_window() -> void:
	if _versions_list == null or not is_instance_valid(_versions_list):
		return
	for child in _versions_list.get_children():
		child.queue_free()

	var entries: Array = []
	_collect_versions(entries, _versions_dir(), "versions/")
	entries.sort_custom(func(a, b): return str(a.get("build", "")) > str(b.get("build", "")))
	var current := _current_build()
	if current == "" and not entries.is_empty():
		current = str(entries[0].get("build", ""))
	if entries.is_empty():
		_versions_list.add_child(_label(
			"versions/ 里没有 pck。点“检查更新”下载的版本会出现在这里，" +
			"然后复制到 engine/ 作为当前版本。", 13, C_MUTED))
		return

	for e in entries:
		var build := str(e.get("build", ""))
		var path := str(e.get("path", ""))
		var row := HBoxContainer.new()
		row.add_theme_constant_override("separation", 8)
		var info := VBoxContainer.new()
		info.size_flags_horizontal = Control.SIZE_EXPAND_FILL
		info.add_theme_constant_override("separation", 2)
		row.add_child(info)
		info.add_child(_label(build, 14, C_TEXT))
		var size := _format_size(_file_size(path))
		var ts := int(FileAccess.get_modified_time(path))
		var date := "—"
		if ts > 0:
			date = Time.get_datetime_string_from_unix_time(ts, true)
		var is_current := build == current and current != ""
		var detail := "versions/　%s　%s" % [size, date]
		if is_current:
			detail += "　当前版本"
		info.add_child(_label(detail, 12, C_OK if is_current else C_MUTED))
		var use := _button("使用", false, 72)
		use.disabled = is_current
		use.pressed.connect(_use_version.bind(path, build))
		row.add_child(use)
		var del := _button("删除", false, 72)
		del.disabled = is_current
		del.pressed.connect(_confirm_delete_version.bind(path, build))
		row.add_child(del)
		_versions_list.add_child(row)


func _use_version(path: String, build: String) -> void:
	if _is_any_game_running():
		_fail("游戏正在运行，请先关闭游戏再切换版本。")
		return
	if _install_version_to_engine(path, build):
		_status.text = "已切换当前版本：" + build
		_log_line("已切换当前版本：" + build)
		_refresh_versions_window()


func _collect_versions(entries: Array, dir: String, source: String) -> void:
	var da := DirAccess.open(dir)
	if da == null:
		return
	da.list_dir_begin()
	while true:
		var n := da.get_next()
		if n == "":
			break
		if da.current_is_dir():
			continue
		# C# 版存在 versions/<build>.pck；Godot 版可能是
		# TBA_demo_komeijiv_<build>.pck。两种都要认，不能按前缀过滤。
		if not n.to_lower().ends_with(".pck"):
			continue
		var stem := n.substr(0, n.length() - 4)
		var build := stem
		if stem.begins_with(GAME_PREFIX):
			build = stem.trim_prefix(GAME_PREFIX)
		entries.append({"path": dir.path_join(n), "build": build, "source": source})
	da.list_dir_end()


func _current_build_from_sidecar(entries: Array) -> String:
	var sidecar := _launcher_dir().path_join(GAME_PREFIX + "4.7.pck")
	if not FileAccess.file_exists(sidecar):
		return ""
	var side_size := _file_size(sidecar)
	var side_sha := FileAccess.get_sha256(sidecar)
	for e in entries:
		var p := str(e.get("path", ""))
		if _file_size(p) == side_size and FileAccess.get_sha256(p) == side_sha:
			return str(e.get("build", ""))
	return ""


func _confirm_delete_version(path: String, build: String) -> void:
	_show_version_confirm("删除旧版本",
		"删除本地版本 %s？\n只删除本地 pck，不会影响游戏 exe。" % build,
		func() -> void: _delete_version(path, build))


func _delete_version(path: String, build: String) -> void:
	var err := DirAccess.remove_absolute(path)
	if err == OK:
		_log_line("已删除本地版本：" + build)
		_refresh_versions_window()
	else:
		_fail("删除版本失败：" + error_string(err))


func _show_version_confirm(title: String, text: String, action: Callable) -> void:
	if _confirm_layer == null:
		return
	_confirm_title.text = title
	_confirm_text.text = text
	_confirm_action = action
	_confirm_layer.visible = true


func _hide_version_confirm() -> void:
	if _confirm_layer != null:
		_confirm_layer.visible = false
	_confirm_action = Callable()


func _on_version_confirm() -> void:
	var action := _confirm_action
	_hide_version_confirm()
	if action.is_valid():
		action.call()


func _on_open_game_dir() -> void:
	var err := OS.shell_open(_launcher_dir())
	if err != OK:
		_fail("打开游戏目录失败：" + error_string(err))


func _on_check() -> void:
	if _busy:
		return
	if _check_btn.text == "下载更新" and not _plan.is_empty():
		await _download_update()
	else:
		await _check_update(false)


func _download_update() -> void:
	if _busy:
		return
	if _plan.is_empty():
		await _check_update(false)
		if _plan.is_empty():
			return
	_set_busy(true)
	_status.text = "下载更新…"
	var applied := await _apply_plan_version()
	if not applied:
		return
	_save_state_after_play()
	var build := _s(_plan, "build")
	_update_available = false
	_set_version_status(build, false)
	_set_update_button(false)
	_current_version_value.text = _read_active_build() if _read_active_build() != "" else build
	_set_busy(false)
	_status.text = "更新完成：" + build
	_log_line("更新完成：" + build)


func _set_update_button(has_update: bool) -> void:
	if _check_btn == null:
		return
	_check_btn.text = "下载更新" if has_update else "检查更新"
	_style_button(_check_btn, has_update)


func _build_is_newer(build: String, current: String) -> bool:
	if build == "":
		return false
	if current == "":
		return true
	return build > current


func _set_version_status(build: String, has_update: bool) -> void:
	_version_value.text = build + ("    有更新" if has_update else "")
	_version_value.add_theme_color_override("font_color", C_ACCENT if has_update else C_TEXT)


func _startup_check_update() -> void:
	if _busy:
		return
	await _check_update(false)


func _on_play() -> void:
	if _busy:
		return
	await _play("", "")


func _check_update(apply: bool = true) -> bool:
	_plan = {}
	_play_btn.disabled = true
	_set_update_button(false)
	_save_settings()
	_set_busy(true)
	_set_connected(false, true)
	_version_value.text = "—"
	_server_value.text = "—"
	_safety_value.text = "—"
	_status.text = "检查中…"
	_log_line("开始检查更新…")

	var server := _server_edit.text.strip_edges().trim_suffix("/")
	if server == "":
		return _fail_bool("请先填写服务器地址。")

	var info := await _get_json(server + "/")
	if info.is_empty():
		return _fail_bool("连接不上服务器，请检查地址和网络。")
	var client := _as_dict(info.get("client", {}))
	var build := _s(client, "build")
	var engine := _s(client, "engine")
	var channel := _s(client, "channel")
	if channel == "pin":
		channel = "follow"
	if channel != "follow":
		channel = "self"
	var hub := _s(info, "hub_url").trim_suffix("/")
	if hub == "":
		hub = _central_edit.text.strip_edges().trim_suffix("/")
	if hub == "":
		hub = DEFAULT_CENTRAL

	_log_line("GET " + server + "/api/v1/client/latest")
	var server_manifest := await _get_json(server + "/api/v1/client/latest")
	if not server_manifest.is_empty():
		var mb := _s(server_manifest, "build")
		if mb != "" and build != "" and mb != build:
			return _fail_bool("服务器版本信息不一致，请联系服主。")
		if build == "":
			build = mb
		if engine == "":
			engine = _s(server_manifest, "engine")

	var manifest: Dictionary = {}
	var signed := false
	var local_only := false
	var policy_min := ""
	var policy_revoked: Array = []

	if channel == "follow":
		if hub == "":
			return _fail_bool("服务器没有提供更新地址，请联系服主。")
		if _release_key == null:
			return _fail_bool("缺少安全检查文件，无法验证官方版本。")
		if build == "":
			return _fail_bool("服务器没有返回游戏版本，请联系服主。")
		_log_line("GET " + hub + "/api/v1/client/builds/" + build)
		var build_doc := await _get_json(hub + "/api/v1/client/builds/" + build.uri_encode())
		if build_doc.is_empty():
			return _fail_bool("服务器没有提供这个版本，请联系服主。")
		if _b(build_doc, "revoked"):
			return _fail_bool("这个版本已被停用，请检查更新。")
		var payload := _verify_envelope(_as_dict(build_doc.get("envelope", {})))
		if (payload.is_empty()
				or _s(payload, "kind") != "client-build"
				or _s(payload, "build") != build):
			return _fail_bool("安全检查未通过，请不要继续；请联系服主。")
		manifest = payload
		signed = true

		_log_line("GET " + hub + "/api/v1/client/policy")
		var policy_doc := await _get_json(hub + "/api/v1/client/policy")
		if not policy_doc.is_empty():
			var pp := _verify_envelope(_as_dict(policy_doc.get("envelope", {})))
			if pp.is_empty() or _s(pp, "kind") != "security-policy":
				return _fail_bool("安全检查未通过，请联系服主。")
			policy_min = _s(pp, "security_min")
			policy_revoked = _as_array(pp.get("revoked_builds", []))
	else:
		if _safe_check.button_pressed:
			return _fail_bool("你开启了“只允许官方认证版本”，自建服务器无法进入。")
		if server_manifest.is_empty():
			var local := _load_json_file(_launcher_dir().path_join(LOCAL_MANIFEST))
			if local.is_empty():
				return _fail_bool("服务器没有提供游戏文件，请联系服主。")
			manifest = local
			local_only = true
			if build == "":
				build = _s(local, "build")
			if engine == "":
				engine = _s(local, "engine")
		else:
			manifest = server_manifest

	var mbuild := _s(manifest, "build")
	if mbuild != "" and build != "" and mbuild != build:
		return _fail_bool("服务器版本信息不一致，请联系服主。")
	if build == "":
		build = mbuild
	if build == "":
		return _fail_bool("无法确定游戏版本，请联系服主。")
	if engine == "":
		engine = _s(manifest, "engine")
	if engine == "":
		engine = "4.7"

	var revoked: Array = _as_array(_state.get("revoked_builds", [])).duplicate()
	for b in policy_revoked:
		if not revoked.has(b):
			revoked.append(b)
	if revoked.has(build):
		return _fail_bool("这个版本已被停用，请检查更新。")

	var floor := ""
	if signed:
		floor = _max_build([
			_s(_state, "security_min"),
			_s(manifest, "security_min"),
			policy_min,
		])
		if floor != "" and build < floor:
			return _fail_bool("这个版本太旧，请检查更新。")

	var seq := 0
	if signed:
		seq = int(manifest.get("build_seq", 0))
		if seq > 0:
			var prev := _find_server_state(server)
			if not prev.is_empty() and int(prev.get("build_seq", 0)) > seq:
				return _fail_bool("服务器版本比本地旧，已停止；请联系服主。")

	var exe_meta: Dictionary = {}
	var pck_meta: Dictionary = {}
	if signed:
		var files := _as_dict(manifest.get("files", {}))
		if files.is_empty():
			return _fail_bool("服务器上的游戏文件不完整，请联系服主。")
		exe_meta = _parse_file(files.get("exe"), true, hub)
		pck_meta = _parse_file(files.get("pck"), true, hub)
	else:
		exe_meta = _parse_file(manifest.get("exe"), false, server)
		pck_meta = _parse_file(manifest.get("pck"), false, server)
	if pck_meta.is_empty() or _as_array(pck_meta.get("urls", [])).is_empty():
		return _fail_bool("服务器上的游戏数据不完整，请联系服主。")

	_plan = {
		"server": server,
		"hub": hub,
		"build": build,
		"engine": engine,
		"channel": channel,
		"signed": signed,
		"local_only": local_only,
		"bundle": _s(manifest, "bundle"),
		"security_min": floor,
		"build_seq": seq,
		"revoked": revoked,
		"exe": exe_meta,
		"pck": pck_meta,
	}
	var current_build := _current_build()
	var has_update := _build_is_newer(build, current_build)
	if apply:
		var applied := await _apply_plan_version()
		if not applied:
			return false
		_save_state_after_play()
		has_update = false
	_update_available = has_update
	_set_version_status(build, has_update)
	_set_update_button(has_update)
	_current_version_value.text = _read_active_build() if _read_active_build() != "" else "未知"
	_server_value.text = "官方认证" if signed else "自建服务器"
	_server_value.add_theme_color_override("font_color", C_OK if signed else C_ACCENT)
	_safety_value.text = "已通过" if signed else "未验证"
	_safety_value.add_theme_color_override("font_color", C_OK if signed else C_ACCENT)
	_set_connected(true)
	_set_busy(false)
	if has_update:
		_status.text = "发现新版本 %s，点“下载更新”下载。" % build
		_log_line("发现新版本：" + build + "（当前 " + _current_build() + "）")
	elif apply:
		if signed:
			_status.text = "可以开始游戏（官方认证）：" + build
			_log_line("安全检查通过，可以开始游戏。")
		else:
			_status.text = "可以开始游戏（未认证）：" + build
			_log_line("检查完成。这是自建服务器，版本未认证，请确认你信任服主。")
	else:
		if build == current_build:
			_status.text = "当前已是最新版本：" + build
			_log_line("自动检查完成：当前已是最新版本。")
		else:
			_status.text = "服务器版本 %s 低于本地版本 %s，没有可下载更新。" % [build, current_build]
			_log_line("自动检查完成：服务器版本低于本地版本，无更新。")
	if local_only:
		_log_line("正在使用本地游戏文件。")
	return true


func _play(invite_room: String, invite_server: String) -> void:
	if _busy:
		return
	_set_busy(true)
	_save_settings()
	if _is_any_game_running():
		_fail("游戏已经在运行，请先关闭当前游戏窗口。")
		return
	var exe_path := _engine_exe_path()
	var pck_path := _engine_pck_path()
	if not FileAccess.file_exists(exe_path) or not FileAccess.file_exists(pck_path):
		_fail("engine/ 里缺少游戏程序或 pck。请先点“检查更新”，或放入完整客户端。")
		return
	var args := PackedStringArray()
	if invite_room != "":
		args.append("--")
		args.append("--invite-room=" + invite_room)
		args.append("--server=" + invite_server)
	var pid := OS.create_process(exe_path, args)
	if pid <= 0:
		_fail("游戏启动失败。")
		return
	_set_busy(false)
	_status.text = "游戏已启动。"
	_log_line("游戏已启动：pid=" + str(pid))


func _apply_plan_version() -> bool:
	var build := _s(_plan, "build")
	var meta := _as_dict(_plan.get("pck", {}))
	var target := _pck_target(build)
	var sha := _s(meta, "sha256")
	var available := FileAccess.file_exists(target) and FileAccess.get_sha256(target) == sha
	if not available:
		_status.text = "下载游戏数据…"
		available = await _download_pck(meta, target)
		if not available:
			return false
	return _install_version_to_engine(target, build)


func _install_version_to_engine(src: String, build: String) -> bool:
	if not FileAccess.file_exists(src):
		_fail("版本文件不存在：" + src)
		return false
	DirAccess.make_dir_recursive_absolute(_engine_dir())
	var dst := _engine_pck_path()
	if FileAccess.file_exists(dst):
		if FileAccess.get_sha256(dst) == FileAccess.get_sha256(src):
			_write_active_build(build)
			_refresh_versions_window()
			return true
		DirAccess.remove_absolute(dst)
	var err := DirAccess.copy_absolute(src, dst)
	if err != OK:
		_fail("复制版本到 engine/ 失败：" + error_string(err))
		return false
	_write_active_build(build)
	_refresh_versions_window()
	_log_line("当前版本已切换：" + build)
	return true


func _download_pck(meta: Dictionary, target: String) -> bool:
	var urls := _as_array(meta.get("urls", []))
	var sha := _s(meta, "sha256")
	var size := int(meta.get("size", 0))
	if urls.is_empty() or sha.length() != 64:
		_fail("游戏数据下载地址不完整。")
		return false
	DirAccess.make_dir_recursive_absolute(target.get_base_dir())
	var part := target + ".part"
	for url in urls:
		if FileAccess.file_exists(part):
			DirAccess.remove_absolute(part)
		_log_line("GET " + str(url))
		_status.text = "下载游戏数据…"
		_progress.visible = true
		_progress.value = 0
		var req := HTTPRequest.new()
		req.timeout = 600.0
		req.download_file = part
		add_child(req)
		_download_req = req
		var err := req.request(str(url))
		if err != OK:
			_download_req = null
			req.queue_free()
			continue
		var res = await req.request_completed
		_download_req = null
		req.queue_free()
		if int(res[0]) != HTTPRequest.RESULT_SUCCESS or int(res[1]) != 200:
			_log_line("下载失败，尝试下一个地址…")
			if FileAccess.file_exists(part):
				DirAccess.remove_absolute(part)
			continue
		if not FileAccess.file_exists(part):
			continue
		if FileAccess.get_sha256(part) != sha:
			_log_line("校验失败，尝试下一个地址…")
			DirAccess.remove_absolute(part)
			continue
		if size > 0 and _file_size(part) != size:
			_log_line("文件大小不匹配，尝试下一个地址…")
			DirAccess.remove_absolute(part)
			continue
		if FileAccess.file_exists(target):
			DirAccess.remove_absolute(target)
		var move_err := DirAccess.rename_absolute(part, target)
		if move_err != OK:
			_fail("保存游戏数据失败：" + error_string(move_err))
			return false
		_progress.value = 100
		_progress.visible = false
		_log_line("游戏数据校验通过：" + target)
		return true
	_progress.visible = false
	_fail("游戏数据下载失败，请检查网络后重试。")
	return false


func _install_and_launch(pck_path: String, exe_path: String, invite_room: String,
		invite_server: String) -> void:
	var sidecar := exe_path.get_basename() + ".pck"
	if FileAccess.file_exists(sidecar):
		DirAccess.remove_absolute(sidecar)
	var err := DirAccess.copy_absolute(pck_path, sidecar)
	if err != OK:
		_fail("复制游戏数据失败：" + error_string(err))
		return
	var args := PackedStringArray()
	if invite_room != "":
		args.append("--")
		args.append("--invite-room=" + invite_room)
		args.append("--server=" + invite_server)
	var pid := OS.create_process(exe_path, args)
	if pid <= 0:
		_fail("游戏启动失败。")
		return
	_set_busy(false)
	_progress.visible = false
	_status.text = "游戏已启动。"
	_log_line("游戏已启动：pid=" + str(pid))


func _find_local_exe(engine: String, want_hash: String) -> String:
	var exe_name := GAME_PREFIX + engine + ".exe"
	var candidates := [
		_launcher_dir().path_join(exe_name),
		_launcher_dir().path_join("engines").path_join(engine).path_join(exe_name),
	]
	for path in candidates:
		if not FileAccess.file_exists(path):
			continue
		if want_hash.length() == 64 and FileAccess.get_sha256(path) != want_hash:
			continue
		return path
	return ""


func _pck_target(build: String) -> String:
	return _launcher_dir().path_join("versions").path_join(build + ".pck")


func _save_state_after_play() -> void:
	var servers: Array = _as_array(_state.get("servers", [])).duplicate()
	var entry: Dictionary = {}
	for item in servers:
		var d := _as_dict(item)
		if _s(d, "url") == _s(_plan, "server"):
			entry = d
			break
	if entry.is_empty():
		entry = {}
		servers.append(entry)
	entry["url"] = _s(_plan, "server")
	entry["build"] = _s(_plan, "build")
	entry["build_seq"] = int(_plan.get("build_seq", 0))
	entry["updated_at"] = int(Time.get_unix_time_from_system())
	_state["servers"] = servers
	if bool(_plan.get("signed", false)):
		var current := _s(_state, "security_min")
		var plan_floor := _s(_plan, "security_min")
		if plan_floor != "" and (current == "" or plan_floor > current):
			_state["security_min"] = plan_floor
		_state["revoked_builds"] = _plan.get("revoked", [])
	if not _write_json_file(_launcher_dir().path_join(STATE_FILE), _state):
		_log_line("保存 state.json 失败。")


func _find_server_state(url: String) -> Dictionary:
	for item in _as_array(_state.get("servers", [])):
		var d := _as_dict(item)
		if _s(d, "url") == url:
			return d
	return {}


func _is_any_game_running() -> bool:
	if OS.get_name() != "Windows":
		return false
	var out := []
	var code := OS.execute("tasklist.exe", PackedStringArray(["/NH"]), out)
	if code != 0:
		return false
	var text := ""
	for line in out:
		text += str(line) + "\n"
	return text.to_lower().contains("tba_demo_komeijiv_")


func _other_launcher_running() -> bool:
	if OS.get_name() != "Windows":
		return false
	var name := OS.get_executable_path().get_file()
	var out := []
	var code := OS.execute("tasklist.exe", PackedStringArray([
		"/FI", "IMAGENAME eq " + name, "/FO", "CSV", "/NH"]), out, true)
	_append_launcher_log("launcher process check name=" + name + " code=" + str(code))
	if code != 0:
		return false
	var self_pid := OS.get_process_id()
	for line in out:
		var sline := str(line)
		if not sline.to_lower().contains(name.to_lower()):
			continue
		var parts := sline.split("\",\"")
		if parts.size() >= 2:
			var pid := int(str(parts[1]).trim_prefix("\"").trim_suffix("\""))
			if pid > 0 and pid != self_pid:
				return true
	return false


func _build_invite_modal() -> void:
	_invite_modal_layer = ColorRect.new()
	_invite_modal_layer.color = Color(0, 0, 0, 0.65)
	_invite_modal_layer.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_invite_modal_layer.mouse_filter = Control.MOUSE_FILTER_STOP
	_invite_modal_layer.visible = false
	add_child(_invite_modal_layer)
	var center := CenterContainer.new()
	center.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_invite_modal_layer.add_child(center)
	var card := PanelContainer.new()
	card.custom_minimum_size = Vector2(460, 0)
	card.add_theme_stylebox_override("panel", _panel_style(C_CARD))
	center.add_child(card)
	var margin := MarginContainer.new()
	margin.add_theme_constant_override("margin_left", 16)
	margin.add_theme_constant_override("margin_top", 14)
	margin.add_theme_constant_override("margin_right", 16)
	margin.add_theme_constant_override("margin_bottom", 14)
	card.add_child(margin)
	var v := VBoxContainer.new()
	v.add_theme_constant_override("separation", 10)
	margin.add_child(v)
	v.add_child(_label("游戏正在运行", 18, C_TEXT))
	var text := _label("加入邀请需要先关闭当前游戏并重新启动。\n当前对局不会保留，是否继续？", 13, C_TEXT)
	text.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	text.custom_minimum_size = Vector2(420, 0)
	v.add_child(text)
	var row := HBoxContainer.new()
	row.add_theme_constant_override("separation", 8)
	var spacer := Control.new()
	spacer.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	row.add_child(spacer)
	var cancel := _button("取消", false, 90)
	cancel.pressed.connect(_hide_invite_modal)
	row.add_child(cancel)
	var ok := _button("关闭并加入", true, 120)
	ok.pressed.connect(_on_invite_modal_confirm)
	row.add_child(ok)
	v.add_child(row)


func _ask_restart_for_invite(room: String, server: String) -> void:
	_show_launcher()
	if _invite_modal_layer == null:
		_build_invite_modal()
	_invite_modal_action = func() -> void: _restart_game_for_invite(room, server)
	_invite_modal_layer.visible = true


func _hide_invite_modal() -> void:
	if _invite_modal_layer != null:
		_invite_modal_layer.visible = false
	_invite_modal_action = Callable()


func _on_invite_modal_confirm() -> void:
	var action := _invite_modal_action
	_hide_invite_modal()
	if action.is_valid():
		action.call()


func _restart_game_for_invite(room: String, server: String) -> void:
	_set_busy(true)
	var out := []
	OS.execute("taskkill.exe", PackedStringArray(["/F", "/IM", ENGINE_EXE]), out, true)
	for _i in 10:
		if not _is_any_game_running():
			break
		OS.delay_msec(300)
	_set_busy(false)
	if _is_any_game_running():
		_fail("关闭当前游戏失败，请手动关闭后再点邀请链接。")
		return
	_log_line("已关闭当前游戏，准备通过邀请重新启动。")
	await _play(room, server)


func _auto_invite(raw_url: String) -> void:
	if _busy:
		return
	_show_launcher()
	_append_launcher_log("invite raw=" + raw_url)
	var inv := _parse_invite(raw_url)
	var room := _s(inv, "room")
	if room == "" or not _safe_token(room):
		_append_launcher_log("invite parse failed: " + raw_url)
		_fail("邀请链接缺少房间或格式不对。")
		return
	_busy = true
	_set_busy(true)
	_status.text = "处理邀请…"
	_log_line("收到邀请链接：房间 " + room)

	var server := _server_edit.text.strip_edges().trim_suffix("/")
	var server_id := _s(inv, "server")
	_append_launcher_log("invite room=" + room + " server_id=" + server_id + " server=" + server)
	if server_id != "":
		var central := _central_edit.text.strip_edges().trim_suffix("/")
		if central == "":
			central = DEFAULT_CENTRAL
		_append_launcher_log("invite central=" + central)
		var srv := await _get_json(central + "/api/v1/servers/" + server_id.uri_encode())
		if srv.is_empty():
			_fail("邀请服务器不在默认 TBA-hub 上；请在高级设置填对应 TBA-hub 地址。")
			return
		var public_url := _s(srv, "public_url").trim_suffix("/")
		if not _is_safe_server_url(public_url):
			_fail("中央返回的服务器地址不是 HTTPS（或本机 HTTP），拒绝自动切换。")
			return
		var info := await _get_json(public_url + "/")
		if info.is_empty():
			_fail("邀请服务器不可达。")
			return
		var client := _as_dict(info.get("client", {}))
		var channel := _s(client, "channel")
		if channel == "pin":
			channel = "follow"
		if channel != "follow":
			_fail("邀请只允许打开已认证（follow）服务器。")
			return
		var hub := _s(info, "hub_url").trim_suffix("/")
		if hub != "" and hub != central:
			_fail("邀请服务器的中央与启动器不一致，拒绝切换。")
			return
		var room_doc := await _get_json(public_url + "/api/v1/rooms/" + room.uri_encode())
		if room_doc.is_empty() or _s(room_doc, "address") == "":
			_fail("房间不存在或服务器不可达。")
			return
		_server_edit.text = public_url
		if not _save_settings():
			_fail("保存服务器地址失败。")
			return
		server = public_url
	else:
		var room_doc := await _get_json(server + "/api/v1/rooms/" + room.uri_encode())
		if room_doc.is_empty() or _s(room_doc, "address") == "":
			_fail("房间不存在或服务器不可达。")
			return

	if not _is_safe_arg(server):
		_fail("服务器地址不合法，无法传给游戏。")
		return
	_set_busy(false)
	if _is_any_game_running():
		_append_launcher_log("invite waiting restart: game running, room=" + room)
		_ask_restart_for_invite(room, server)
		return
	await _play(room, server)


func _parse_invite(raw: String) -> Dictionary:
	var u := raw.strip_edges().trim_prefix("\"").trim_suffix("\"")
	var lower := u.to_lower()
	var prefix := ""
	if lower.begins_with("tba://join/?"):
		prefix = "tba://join/?"
	elif lower.begins_with("tba://join?"):
		prefix = "tba://join?"
	else:
		return {}
	var out := {}
	var query := u.substr(prefix.length())
	for pair in query.split("&"):
		var kv := pair.split("=", true, 1)
		if kv.size() != 2:
			continue
		var key := kv[0]
		if key != "room" and key != "server":
			continue
		var value := kv[1].uri_decode().strip_edges()
		if _safe_token(value):
			out[key] = value
	return out


func _safe_token(value: String) -> bool:
	if value == "" or value.length() > 80:
		return false
	var re := RegEx.new()
	re.compile("^[A-Za-z0-9_-]+$")
	return re.search(value) != null


func _is_safe_server_url(raw: String) -> bool:
	var s := raw.strip_edges()
	if s == "" or s.contains(" ") or s.contains("\"") or s.contains("\t"):
		return false
	if s.begins_with("https://"):
		return true
	if s.begins_with("http://"):
		var rest := s.substr(7)
		var host := rest.split("/")[0].split(":")[0].to_lower()
		return host == "localhost" or host == "127.0.0.1"
	return false


func _is_safe_arg(raw: String) -> bool:
	var s := raw.strip_edges()
	if s == "" or s.contains(" ") or s.contains("\"") or s.contains("\t"):
		return false
	return s.begins_with("http://") or s.begins_with("https://")


func _parse_file(d, has_urls: bool, base_url: String) -> Dictionary:
	var data := _as_dict(d)
	if data.is_empty():
		return {}
	var sha := _s(data, "sha256").to_lower()
	if sha.length() != 64:
		return {}
	var urls: Array = []
	if has_urls:
		for u in _as_array(data.get("urls", [])):
			var resolved := _resolve_url(base_url, str(u))
			if resolved != "":
				urls.append(resolved)
	else:
		var resolved := _resolve_url(base_url, _s(data, "url"))
		if resolved != "":
			urls.append(resolved)
	return {
		"sha256": sha,
		"size": int(data.get("size", 0)),
		"urls": urls,
	}


func _resolve_url(base_url: String, url: String) -> String:
	var u := url.strip_edges()
	if u == "":
		return ""
	if u.begins_with("http://") or u.begins_with("https://"):
		return u
	if base_url == "":
		return ""
	return base_url.trim_suffix("/") + "/" + u.trim_prefix("/")


func _max_build(values: Array) -> String:
	var result := ""
	for value in values:
		var s := str(value).strip_edges()
		if s != "" and (result == "" or s > result):
			result = s
	return result


func _verify_envelope(env: Dictionary) -> Dictionary:
	if _release_key == null or env.is_empty():
		return {}
	var payload_b64 := str(env.get("payload", ""))
	var sig_b64 := str(env.get("sig", ""))
	if payload_b64 == "" or sig_b64 == "":
		return {}
	var payload := Marshalls.base64_to_raw(payload_b64)
	var sig := Marshalls.base64_to_raw(sig_b64)
	var ctx := HashingContext.new()
	ctx.start(HashingContext.HASH_SHA256)
	ctx.update(payload)
	var digest := ctx.finish()
	var crypto := Crypto.new()
	if not crypto.verify(HashingContext.HASH_SHA256, digest, sig, _release_key):
		_log_line("签名校验失败。")
		return {}
	var parsed = JSON.parse_string(payload.get_string_from_utf8())
	if typeof(parsed) != TYPE_DICTIONARY:
		return {}
	return parsed


func _load_release_key():
	var pem := FileAccess.get_file_as_string("res://TBA_release.pem")
	if pem == "":
		return null
	var key := CryptoKey.new()
	if key.load_from_string(pem, true) != OK:
		return null
	return key


func _get_json(url: String) -> Dictionary:
	var req := HTTPRequest.new()
	req.timeout = 30.0
	add_child(req)
	var err := req.request(url)
	if err != OK:
		req.queue_free()
		return {}
	var res = await req.request_completed
	req.queue_free()
	if int(res[0]) != HTTPRequest.RESULT_SUCCESS or int(res[1]) != 200:
		_log_line("HTTP " + str(int(res[1])) + "：" + url)
		return {}
	var body: PackedByteArray = res[3]
	var parsed = JSON.parse_string(body.get_string_from_utf8())
	if typeof(parsed) != TYPE_DICTIONARY:
		return {}
	return parsed


func _selftest() -> void:
	print("SELFTEST_KEY=", _release_key != null)
	var doc := await _get_json("https://tba-hub.komeijiv.cn/api/v1/client/policy")
	print("SELFTEST_POLICY_DOC=", not doc.is_empty())
	var payload := _verify_envelope(_as_dict(doc.get("envelope", {})))
	print("SELFTEST_POLICY_VERIFY=", _s(payload, "kind"),
		" security_min=", _s(payload, "security_min"))


func _process(_delta: float) -> void:
	_poll_instance()
	var now := Time.get_ticks_msec()
	if _we_own_lock and now - _last_lock_write >= 2000:
		_last_lock_write = now
		_write_lock_owner()
	if now - _last_pending_poll >= 1000:
		_last_pending_poll = now
		_poll_pending_file()
	if _pending_invite != "" and not _busy:
		var url := _pending_invite
		_pending_invite = ""
		_auto_invite(url)
	if _download_req != null and _progress.visible:
		var total := _download_req.get_body_size()
		if total > 0:
			_progress.value = clampf(
				float(_download_req.get_downloaded_bytes()) / float(total) * 100.0,
				0.0, 100.0)


func _poll_instance() -> void:
	if _instance_server == null:
		return
	while _instance_server.is_connection_available():
		var peer := _instance_server.take_connection()
		var n := peer.get_available_bytes()
		if n > 0:
			var packet := peer.get_data(n)
			if int(packet[0]) == OK:
				_handle_message(packet[1].get_string_from_utf8().strip_edges())
		peer.disconnect_from_host()


func _poll_pending_file() -> void:
	if _busy:
		return
	for path in _pending_paths():
		if not FileAccess.file_exists(path):
			continue
		var raw := FileAccess.get_file_as_string(path).strip_edges()
		DirAccess.remove_absolute(path)
		if raw != "":
			_handle_message(raw)
			return


func _handle_message(msg: String) -> void:
	if msg == "":
		return
	if msg == "SHOW":
		_show_launcher()
		return
	if msg.begins_with("tba://"):
		_pending_invite = msg
		_log_line("收到邀请链接。")


func _show_launcher() -> void:
	var w := get_window()
	if w.mode == Window.MODE_MINIMIZED:
		w.mode = Window.MODE_WINDOWED
	w.show()
	# Windows 前台锁会拒绝 SetForegroundWindow；结合置顶闪烁和任务栏提醒。
	DisplayServer.window_move_to_foreground()
	DisplayServer.window_request_attention()
	w.grab_focus()
	w.always_on_top = true
	get_tree().create_timer(0.2).timeout.connect(func() -> void:
		if is_instance_valid(w):
			w.always_on_top = false)


func _instance_root() -> String:
	var temp := OS.get_environment("TEMP")
	if temp == "":
		temp = OS.get_environment("TMP")
	if temp == "":
		temp = OS.get_environment("TMPDIR")
	if temp == "":
		temp = _launcher_dir()
	return temp


func _instance_lock_dir() -> String:
	return _instance_root().path_join("TBA_Launcher_godot.instance")


func _local_lock_dir() -> String:
	# 浏览器启动和手动启动的 TEMP 可能不同；启动器目录内的锁作为第二判据。
	return _launcher_dir().path_join(".TBA_Launcher_godot.instance")


func _lock_dirs() -> Array:
	var dirs: Array = [_instance_lock_dir()]
	var local := _local_lock_dir()
	if local != dirs[0]:
		dirs.append(local)
	return dirs


func _pending_paths() -> Array:
	var paths: Array = [_instance_root().path_join("TBA_Launcher_godot.pending")]
	var local := _launcher_dir().path_join(".TBA_Launcher_godot.pending")
	if local != paths[0]:
		paths.append(local)
	return paths


func _acquire_instance_lock() -> bool:
	var acquired: Array = []
	for dir in _lock_dirs():
		var err := DirAccess.make_dir_absolute(dir)
		if err == OK:
			acquired.append(dir)
			continue
		if err == ERR_ALREADY_EXISTS:
			OS.delay_msec(100)
			if not _lock_dir_is_stale(dir):
				for a in acquired:
					_remove_lock_dir(a)
				return false
			_remove_lock_dir(dir)
			err = DirAccess.make_dir_absolute(dir)
			if err == OK:
				acquired.append(dir)
		else:
			_append_launcher_log("lock create failed: " + dir + " " + error_string(err))
	if acquired.is_empty():
		return true
	_write_lock_owner()
	return true


func _write_lock_owner() -> void:
	for dir in _lock_dirs():
		if not DirAccess.dir_exists_absolute(dir):
			continue
		var f := FileAccess.open(dir.path_join("owner"), FileAccess.WRITE)
		if f != null:
			f.store_string("%d\n%.3f" % [OS.get_process_id(), Time.get_unix_time_from_system()])
			f.close()
	_last_lock_write = Time.get_ticks_msec()


func _lock_dir_is_stale(dir: String) -> bool:
	var path := dir.path_join("owner")
	if not FileAccess.file_exists(path):
		return true
	var lines := FileAccess.get_file_as_string(path).split("\n")
	if lines.size() < 2:
		return true
	var ts := float(lines[1])
	if ts <= 0.0:
		return true
	# 第一实例每 2 秒刷新一次；超过 8 秒没刷新就认为锁已失效。
	return Time.get_unix_time_from_system() - ts > 8.0


func _lock_is_stale() -> bool:
	return _lock_dir_is_stale(_instance_lock_dir())


func _remove_lock_dir(dir: String) -> void:
	var owner := dir.path_join("owner")
	if FileAccess.file_exists(owner):
		DirAccess.remove_absolute(owner)
	if DirAccess.dir_exists_absolute(dir):
		DirAccess.remove_absolute(dir)


func _release_instance_lock_dir() -> void:
	for dir in _lock_dirs():
		_remove_lock_dir(dir)


func _release_instance_lock() -> void:
	if not _we_own_lock:
		return
	_we_own_lock = false
	_release_instance_lock_dir()


func _exit_tree() -> void:
	_release_instance_lock()


func _server_hub_url(server: String) -> String:
	if server == "":
		return ""
	var info := await _get_json(server + "/")
	return _s(info, "hub_url").trim_suffix("/")


func _instance_port_alive() -> bool:
	var peer := StreamPeerTCP.new()
	if peer.connect_to_host("127.0.0.1", INSTANCE_PORT) != OK:
		return false
	for _i in 10:
		peer.poll()
		var st := peer.get_status()
		if st == StreamPeerTCP.STATUS_CONNECTED:
			peer.disconnect_from_host()
			return true
		if st == StreamPeerTCP.STATUS_ERROR:
			break
		OS.delay_msec(20)
	peer.disconnect_from_host()
	return false


func _forward_to_first(url: String) -> bool:
	var msg := url if url != "" else "SHOW"
	# 先写 pending，第一实例每秒轮询；TCP 只作为立即唤醒的补充。
	if _write_pending(msg):
		return true
	var peer := StreamPeerTCP.new()
	if peer.connect_to_host("127.0.0.1", INSTANCE_PORT) != OK:
		return false
	var connected := false
	for _i in 50:
		peer.poll()
		var st := peer.get_status()
		if st == StreamPeerTCP.STATUS_CONNECTED:
			connected = true
			break
		if st == StreamPeerTCP.STATUS_ERROR:
			break
		OS.delay_msec(20)
	if connected:
		peer.put_data(msg.to_utf8_buffer())
		peer.disconnect_from_host()
		return true
	return false


func _write_pending(msg: String) -> bool:
	var wrote := false
	for path in _pending_paths():
		var tmp: String = str(path) + ".tmp"
		var f := FileAccess.open(tmp, FileAccess.WRITE)
		if f == null:
			continue
		f.store_string(msg)
		f.close()
		if FileAccess.file_exists(path):
			DirAccess.remove_absolute(path)
		if DirAccess.rename_absolute(tmp, path) == OK:
			wrote = true
	return wrote


func _find_invite_arg(args: PackedStringArray, user_args: PackedStringArray) -> String:
	for arg in args:
		var a := str(arg).strip_edges().trim_prefix("\"").trim_suffix("\"")
		if a.to_lower().begins_with("tba://"):
			return a
	for arg in user_args:
		var a := str(arg).strip_edges().trim_prefix("\"").trim_suffix("\"")
		if a.to_lower().begins_with("tba://"):
			return a
	return ""


func _has_arg(args: PackedStringArray, user_args: PackedStringArray, name: String) -> bool:
	return args.has(name) or user_args.has(name)


func _set_busy(value: bool) -> void:
	_busy = value
	if _check_btn != null:
		_check_btn.disabled = value
	if _play_btn != null:
		_play_btn.disabled = value
	if _server_edit != null:
		_server_edit.editable = not value
	if _central_edit != null:
		_central_edit.editable = not value
	if _safe_check != null:
		_safe_check.disabled = value
	if _save_btn != null:
		_save_btn.disabled = value
	if _register_btn != null:
		_register_btn.disabled = value
	if _unregister_btn != null:
		_unregister_btn.disabled = value or not _invite_registered
	_update_play_enabled()


func _fail(message: String) -> void:
	_plan = {}
	_update_available = false
	_set_update_button(false)
	_set_busy(false)
	_set_connected(false)
	if _progress != null:
		_progress.visible = false
	if _status != null:
		_status.text = message
	_log_line("错误：" + message)


func _fail_bool(message: String) -> bool:
	_fail(message)
	return false


func _append_launcher_log(text: String) -> void:
	var path := _launcher_dir().path_join("launcher.log")
	var f: FileAccess = null
	if FileAccess.file_exists(path):
		f = FileAccess.open(path, FileAccess.READ_WRITE)
		if f != null:
			f.seek_end()
	else:
		f = FileAccess.open(path, FileAccess.WRITE)
	if f == null:
		return
	f.store_line("%s %s" % [Time.get_datetime_string_from_system(), text])
	f.close()


func _log_line(text: String) -> void:
	if _log != null:
		_log.append_text(Time.get_time_string_from_system() + " " + text + "\n")


func _launcher_dir() -> String:
	if OS.has_feature("editor"):
		return ProjectSettings.globalize_path("res://")
	return OS.get_executable_path().get_base_dir()


func _file_size(path: String) -> int:
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		return -1
	var n := f.get_length()
	f.close()
	return n


func _load_json_file(path: String) -> Dictionary:
	if not FileAccess.file_exists(path):
		return {}
	var parsed = JSON.parse_string(FileAccess.get_file_as_string(path))
	if typeof(parsed) != TYPE_DICTIONARY:
		return {}
	return parsed


func _write_json_file(path: String, data: Dictionary) -> bool:
	var f := FileAccess.open(path, FileAccess.WRITE)
	if f == null:
		return false
	f.store_string(JSON.stringify(data, "\t"))
	f.close()
	return true


func _as_dict(value) -> Dictionary:
	return value if typeof(value) == TYPE_DICTIONARY else {}


func _as_array(value) -> Array:
	return value if typeof(value) == TYPE_ARRAY else []


func _s(data: Dictionary, key: String, default := "") -> String:
	return str(data.get(key, default)).strip_edges()


func _b(data: Dictionary, key: String, default := false) -> bool:
	return bool(data.get(key, default))
