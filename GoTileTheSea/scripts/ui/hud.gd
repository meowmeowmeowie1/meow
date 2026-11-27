class_name Hud
extends CanvasLayer
## In-game UI: status readouts, toasts, and the overlay panels (sea intro,
## pause, supplier shop, contract summary, ending). Everything is built in
## code so it mirrors automatically for Arabic (RTL) layouts.

var world: GameWorld

var _root: Control
var _money_label: Label
var _tiles_label: Label
var _style_label: Label
var _lost_label: Label
var _breakwater_label: Label
var _contract_label: Label
var _client_label: Label
var _pattern_label: Label
var _progress: ProgressBar
var _progress_label: Label
var _wave_label: Label
var _wave_bar: ProgressBar
var _tide_label: Label
var _storm_label: Label
var _hint_label: Label
var _ocean_label: Label
var _toasts: VBoxContainer

var _overlay: Control
var _panel_box: VBoxContainer
var _current := ""
var _summary_data: Dictionary = {}
var _flash_text := ""
var _flash_time := 0.0
var _last_toast := ""
var _last_toast_at := 0.0

const KIND_COLORS := {
	"info": Color(0.1, 0.12, 0.16, 0.85),
	"warn": Color(0.55, 0.3, 0.05, 0.9),
	"event": Color(0.6, 0.1, 0.1, 0.9),
	"boss": Color(0.15, 0.3, 0.45, 0.95),
}

func _ready() -> void:
	process_mode = Node.PROCESS_MODE_ALWAYS
	layer = 10
	_build()
	Game.toast.connect(toast)
	Game.money_changed.connect(_on_money_changed)
	Loc.language_changed.connect(func(_l: String) -> void: _refresh_static())
	_on_money_changed(Game.money)
	_refresh_static()

# ------------------------------------------------------------------ build --
func _label(size: int = 18, bold: bool = false, color: Color = Color.WHITE) -> Label:
	var l := Label.new()
	l.add_theme_font_size_override("font_size", size)
	if bold:
		l.add_theme_font_override("font", Loc.title_font)
	l.add_theme_color_override("font_color", color)
	l.add_theme_color_override("font_shadow_color", Color(0, 0, 0, 0.6))
	l.add_theme_constant_override("shadow_offset_x", 1)
	l.add_theme_constant_override("shadow_offset_y", 1)
	l.mouse_filter = Control.MOUSE_FILTER_IGNORE
	return l

func _bar(width: float, color: Color) -> ProgressBar:
	var b := ProgressBar.new()
	b.min_value = 0.0
	b.max_value = 1.0
	b.show_percentage = false
	b.custom_minimum_size = Vector2(width, 14)
	var bg := StyleBoxFlat.new()
	bg.bg_color = Color(0, 0, 0, 0.45)
	bg.set_corner_radius_all(6)
	var fill := StyleBoxFlat.new()
	fill.bg_color = color
	fill.set_corner_radius_all(6)
	b.add_theme_stylebox_override("background", bg)
	b.add_theme_stylebox_override("fill", fill)
	b.mouse_filter = Control.MOUSE_FILTER_IGNORE
	return b

func _build() -> void:
	_root = Control.new()
	_root.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_root.mouse_filter = Control.MOUSE_FILTER_IGNORE
	add_child(_root)

	var margin := MarginContainer.new()
	margin.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	margin.mouse_filter = Control.MOUSE_FILTER_IGNORE
	for side in ["margin_left", "margin_top", "margin_right", "margin_bottom"]:
		margin.add_theme_constant_override(side, 16)
	_root.add_child(margin)

	var column := VBoxContainer.new()
	column.mouse_filter = Control.MOUSE_FILTER_IGNORE
	margin.add_child(column)

	var top := HBoxContainer.new()
	top.mouse_filter = Control.MOUSE_FILTER_IGNORE
	column.add_child(top)

	# Left: wallet and inventory.
	var left := VBoxContainer.new()
	left.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	left.mouse_filter = Control.MOUSE_FILTER_IGNORE
	top.add_child(left)
	_money_label = _label(26, true, Color(1.0, 0.9, 0.45))
	left.add_child(_money_label)
	_tiles_label = _label(18)
	left.add_child(_tiles_label)
	_style_label = _label(16, false, Color(0.85, 0.9, 1.0))
	left.add_child(_style_label)
	_breakwater_label = _label(16, false, Color(0.85, 0.9, 1.0))
	left.add_child(_breakwater_label)
	_lost_label = _label(16, false, Color(1.0, 0.7, 0.6))
	left.add_child(_lost_label)

	# Centre: the contract.
	var centre := VBoxContainer.new()
	centre.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	centre.alignment = BoxContainer.ALIGNMENT_BEGIN
	centre.mouse_filter = Control.MOUSE_FILTER_IGNORE
	top.add_child(centre)
	_contract_label = _label(22, true)
	_contract_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	centre.add_child(_contract_label)
	_client_label = _label(15, false, Color(0.85, 0.9, 1.0))
	_client_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	centre.add_child(_client_label)
	_pattern_label = _label(15, false, Color(0.85, 0.9, 1.0))
	_pattern_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	centre.add_child(_pattern_label)
	var pc := CenterContainer.new()
	pc.mouse_filter = Control.MOUSE_FILTER_IGNORE
	centre.add_child(pc)
	_progress = _bar(360, Color(0.3, 0.85, 0.5))
	pc.add_child(_progress)
	_progress_label = _label(15)
	_progress_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	centre.add_child(_progress_label)
	_ocean_label = _label(15, false, Color(0.85, 0.9, 1.0))
	_ocean_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	centre.add_child(_ocean_label)

	# Right: the sea.
	var right := VBoxContainer.new()
	right.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	right.alignment = BoxContainer.ALIGNMENT_BEGIN
	right.mouse_filter = Control.MOUSE_FILTER_IGNORE
	top.add_child(right)
	var right_inner := VBoxContainer.new()
	right_inner.size_flags_horizontal = Control.SIZE_SHRINK_END
	right_inner.mouse_filter = Control.MOUSE_FILTER_IGNORE
	right.add_child(right_inner)
	_wave_label = _label(18, true)
	_wave_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
	right_inner.add_child(_wave_label)
	_wave_bar = _bar(220, Color(0.35, 0.7, 1.0))
	right_inner.add_child(_wave_bar)
	_tide_label = _label(15, false, Color(0.85, 0.9, 1.0))
	_tide_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
	right_inner.add_child(_tide_label)
	_storm_label = _label(18, true, Color(1.0, 0.45, 0.4))
	_storm_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_RIGHT
	right_inner.add_child(_storm_label)

	var spacer := Control.new()
	spacer.size_flags_vertical = Control.SIZE_EXPAND_FILL
	spacer.mouse_filter = Control.MOUSE_FILTER_IGNORE
	column.add_child(spacer)

	_hint_label = _label(16, false, Color(0.95, 0.95, 0.95))
	_hint_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_hint_label.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	column.add_child(_hint_label)

	var cross := _label(26, true, Color(1, 1, 1, 0.85))
	cross.text = "+"
	cross.set_anchors_and_offsets_preset(Control.PRESET_CENTER)
	cross.grow_horizontal = Control.GROW_DIRECTION_BOTH
	cross.grow_vertical = Control.GROW_DIRECTION_BOTH
	_root.add_child(cross)

	_toasts = VBoxContainer.new()
	_toasts.set_anchors_and_offsets_preset(Control.PRESET_BOTTOM_RIGHT)
	_toasts.grow_horizontal = Control.GROW_DIRECTION_BEGIN
	_toasts.grow_vertical = Control.GROW_DIRECTION_BEGIN
	_toasts.offset_right = -16
	_toasts.offset_bottom = -64
	_toasts.alignment = BoxContainer.ALIGNMENT_END
	_toasts.mouse_filter = Control.MOUSE_FILTER_IGNORE
	_root.add_child(_toasts)

	# Overlay (dim + centred panel).
	_overlay = Control.new()
	_overlay.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_overlay.visible = false
	_root.add_child(_overlay)
	var dim := ColorRect.new()
	dim.color = Color(0.02, 0.05, 0.08, 0.6)
	dim.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_overlay.add_child(dim)
	var cc := CenterContainer.new()
	cc.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	_overlay.add_child(cc)
	var panel := PanelContainer.new()
	var sb := StyleBoxFlat.new()
	sb.bg_color = Color(0.08, 0.16, 0.22, 0.96)
	sb.set_corner_radius_all(14)
	sb.content_margin_left = 28
	sb.content_margin_right = 28
	sb.content_margin_top = 22
	sb.content_margin_bottom = 22
	panel.add_theme_stylebox_override("panel", sb)
	cc.add_child(panel)
	var scroll := ScrollContainer.new()
	scroll.custom_minimum_size = Vector2(560, 0)
	scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	panel.add_child(scroll)
	_panel_box = VBoxContainer.new()
	_panel_box.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_panel_box.add_theme_constant_override("separation", 10)
	scroll.add_child(_panel_box)

func _refresh_static() -> void:
	_wave_label.text = tr("NEXT_WAVE")
	if _current != "":
		_rebuild_current()

# ---------------------------------------------------------------- updates --
func _on_money_changed(value: int) -> void:
	_money_label.text = "%s: %d" % [tr("MONEY"), value]

func _process(delta: float) -> void:
	if world == null or not is_instance_valid(world) or world.grid == null:
		return
	var s := world.hud_state()
	_tiles_label.text = tr("TILES") % [int(s["tiles"]), int(s["capacity"])]
	_style_label.text = "%s: %s  (1-4)" % [tr("STYLE"), tr("STYLE_%d" % int(s["style"]))]
	var bw := int(s["breakwaters"])
	_breakwater_label.visible = bw > 0
	if bw > 0:
		_breakwater_label.text = tr("HINT_BREAKWATER") % bw
	var lost := int(s["lost"])
	_lost_label.visible = lost > 0
	_lost_label.text = tr("LOST_TILES") % lost
	_contract_label.text = str(s["contract_name"])
	_client_label.text = "%s: %s" % [tr("CLIENT"), str(s["client"])]
	_pattern_label.text = tr("REQUESTED_PATTERN") % tr("STYLE_%d" % int(s["requested_style"]))
	var total := int(s["total"])
	var prog := int(s["progress"])
	_progress.max_value = maxf(1.0, float(total))
	_progress.value = float(prog)
	_progress_label.text = tr("PROGRESS") % [prog, total]
	_ocean_label.visible = bool(s["endless"])
	if bool(s["endless"]):
		_ocean_label.text = tr("OCEAN_SCORE") % int(s["ocean_done"])
	_wave_bar.value = float(s["wave_fraction"])
	_wave_bar.modulate = Color(1.0, 0.6, 0.6) if bool(s["wave_active"]) else Color.WHITE
	_tide_label.text = str(s["tide_text"])
	_tide_label.visible = str(s["tide_text"]) != ""
	_storm_label.visible = bool(s["storm"])
	_storm_label.text = tr("STORM").split(".")[0] if bool(s["storm"]) else ""

	_flash_time = maxf(0.0, _flash_time - delta)
	if _flash_time > 0.0:
		_hint_label.text = _flash_text
	elif bool(s["near_pallet"]):
		_hint_label.text = tr("HINT_REFILL")
	elif bool(s["swimming"]):
		_hint_label.text = tr("HINT_SWIM")
	else:
		var parts := PackedStringArray([tr("HINT_PLACE"), tr("HINT_CEMENT"), tr("HINT_SHOP")])
		if Game.has_upgrade("lifter"):
			parts.append(tr("HINT_ROW"))
		_hint_label.text = "   ·   ".join(parts)

func flash_hint(text: String) -> void:
	_flash_text = text
	_flash_time = 2.0

func hint_sea_contract() -> void:
	var s := world.hud_state()
	toast("%s — %s" % [str(s["contract_name"]), str(s["client"])], "info")

# ----------------------------------------------------------------- toasts --
func toast(text: String, kind: String = "info") -> void:
	var now := Time.get_ticks_msec() / 1000.0
	if text == _last_toast and now - _last_toast_at < 2.0:
		return
	_last_toast = text
	_last_toast_at = now
	var panel := PanelContainer.new()
	var sb := StyleBoxFlat.new()
	sb.bg_color = KIND_COLORS.get(kind, KIND_COLORS["info"])
	sb.set_corner_radius_all(8)
	sb.content_margin_left = 14
	sb.content_margin_right = 14
	sb.content_margin_top = 8
	sb.content_margin_bottom = 8
	panel.add_theme_stylebox_override("panel", sb)
	panel.mouse_filter = Control.MOUSE_FILTER_IGNORE
	var l := _label(16, kind == "boss")
	l.text = text
	l.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	l.custom_minimum_size = Vector2(380, 0)
	panel.add_child(l)
	_toasts.add_child(panel)
	while _toasts.get_child_count() > 5:
		_toasts.get_child(0).queue_free()
		_toasts.remove_child(_toasts.get_child(0))
	var duration := 7.5 if kind == "boss" else 4.5
	var timer := get_tree().create_timer(duration, true)
	timer.timeout.connect(func() -> void:
		if not is_instance_valid(panel):
			return
		var tw := panel.create_tween()
		tw.tween_property(panel, "modulate:a", 0.0, 0.5)
		tw.tween_callback(panel.queue_free)
	)

# --------------------------------------------------------------- overlays --
func is_overlay_open() -> bool:
	return _current != ""

func _input(event: InputEvent) -> void:
	if event.is_action_pressed("pause"):
		if _current in ["intro", "summary", "ending"]:
			return
		if _current != "":
			_close()
		else:
			_open("pause")
		get_viewport().set_input_as_handled()
	elif event.is_action_pressed("shop"):
		if _current == "shop":
			_close()
		elif _current == "" or _current == "pause":
			_open("shop")
		get_viewport().set_input_as_handled()

func _open(kind: String) -> void:
	_current = kind
	_rebuild_current()
	_overlay.visible = true
	get_tree().paused = true
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE

func _close() -> void:
	var was := _current
	_current = ""
	_overlay.visible = false
	get_tree().paused = false
	Input.mouse_mode = Input.MOUSE_MODE_CAPTURED
	Game.save_game()
	if was == "intro":
		_after_intro()
	elif was == "summary":
		world.on_summary_closed(_summary_data)
	elif was == "ending":
		world.on_ending_closed()

func _rebuild_current() -> void:
	_clear_panel()
	match _current:
		"pause": _build_pause()
		"shop": _build_shop()
		"intro": _build_intro()
		"summary": _build_summary()
		"ending": _build_ending()

func _clear_panel() -> void:
	for c in _panel_box.get_children():
		_panel_box.remove_child(c)
		c.queue_free()

func _button(text: String, cb: Callable) -> Button:
	var b := Button.new()
	b.text = text
	b.custom_minimum_size = Vector2(220, 40)
	b.pressed.connect(func() -> void:
		Sfx.play("ui_click", -6.0, 0.0)
		cb.call()
	)
	return b

func _title(text: String) -> Label:
	var l := _label(30, true, Color(1.0, 0.92, 0.6))
	l.text = text
	l.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	return l

func _para(text: String, size: int = 17) -> Label:
	var l := _label(size)
	l.text = text
	l.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	l.custom_minimum_size = Vector2(520, 0)
	return l

func show_intro() -> void:
	_open("intro")

func show_summary(data: Dictionary) -> void:
	_summary_data = data
	_open("summary")

func show_ending() -> void:
	_open("ending")

func _after_intro() -> void:
	if Game.sea_index == 0 and not Game.intro_seen:
		Game.intro_seen = true
		Game.save_game()
		toast(tr("BOSS_0"), "boss")
	hint_sea_contract()

func _build_intro() -> void:
	var sea: Dictionary = world.sea
	_panel_box.add_child(_title(tr("WELCOME_SEA") % tr(str(sea["name"]))))
	_panel_box.add_child(_para(tr(str(sea["desc"]))))
	var s := world.hud_state()
	_panel_box.add_child(_para("%s: %s\n%s: %s\n%s" % [tr("CONTRACT"), str(s["contract_name"]), tr("CLIENT"), str(s["client"]), tr("REQUESTED_PATTERN") % tr("STYLE_%d" % int(s["requested_style"]))]))
	_panel_box.add_child(_para("%s\n%s\n%s\n%s" % [tr("HINT_PLACE"), tr("HINT_CEMENT"), tr("HINT_REFILL"), tr("HINT_SHOP")], 15))
	var row := HBoxContainer.new()
	row.alignment = BoxContainer.ALIGNMENT_CENTER
	row.add_child(_button(tr("PLAY"), _close))
	_panel_box.add_child(row)

func _build_pause() -> void:
	_panel_box.add_child(_title(tr("PAUSED")))
	var col := VBoxContainer.new()
	col.alignment = BoxContainer.ALIGNMENT_CENTER
	col.add_theme_constant_override("separation", 8)
	col.add_child(_button(tr("RESUME"), _close))
	col.add_child(_button(tr("SHOP"), func() -> void: _open("shop")))
	col.add_child(_button(tr("LANGUAGE"), func() -> void: Loc.toggle_language()))
	var sl := _label(15)
	sl.text = tr("SENSITIVITY")
	col.add_child(sl)
	var slider := HSlider.new()
	slider.min_value = 0.0008
	slider.max_value = 0.006
	slider.step = 0.0001
	slider.value = Game.mouse_sensitivity
	slider.custom_minimum_size = Vector2(220, 20)
	slider.value_changed.connect(func(v: float) -> void: Game.mouse_sensitivity = v)
	col.add_child(slider)
	col.add_child(_button(tr("MAIN_MENU"), func() -> void:
		_current = ""
		_overlay.visible = false
		Game.save_game()
		Game.go_to_menu()
	))
	col.add_child(_button(tr("QUIT"), func() -> void:
		Game.save_game()
		get_tree().quit()
	))
	var cc := CenterContainer.new()
	cc.add_child(col)
	_panel_box.add_child(cc)

func _build_shop() -> void:
	_panel_box.add_child(_title(tr("SHOP")))
	var money := _label(18, true, Color(1.0, 0.9, 0.45))
	money.text = "%s: %d" % [tr("MONEY"), Game.money]
	money.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_panel_box.add_child(money)
	for u in UpgradeData.LIST:
		var id: String = u["id"]
		var level := Game.upgrade_level(id)
		var maxl := int(u["max"])
		var row := HBoxContainer.new()
		row.add_theme_constant_override("separation", 14)
		var info := VBoxContainer.new()
		info.size_flags_horizontal = Control.SIZE_EXPAND_FILL
		var title_l := _label(18, true)
		title_l.text = tr(u["name"]) if maxl == 1 else "%s (%d/%d)" % [tr(u["name"]), level, maxl]
		info.add_child(title_l)
		var desc := _label(14, false, Color(0.85, 0.9, 1.0))
		desc.text = tr(u["desc"])
		desc.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
		desc.custom_minimum_size = Vector2(340, 0)
		info.add_child(desc)
		row.add_child(info)
		var btn: Button
		if level >= maxl:
			btn = _button(tr("OWNED"), func() -> void: pass)
			btn.disabled = true
		else:
			var cost := UpgradeData.cost_for(id, level)
			btn = _button("%s  %d" % [tr("BUY"), cost], func() -> void:
				if Game.try_buy(id):
					_rebuild_current()
			)
			btn.disabled = Game.money < cost
		btn.custom_minimum_size = Vector2(140, 40)
		btn.size_flags_vertical = Control.SIZE_SHRINK_CENTER
		row.add_child(btn)
		_panel_box.add_child(row)
	var footer := HBoxContainer.new()
	footer.alignment = BoxContainer.ALIGNMENT_CENTER
	footer.add_child(_button(tr("CLOSE"), _close))
	_panel_box.add_child(footer)

func _build_summary() -> void:
	var d := _summary_data
	_panel_box.add_child(_title(tr("SEA_COMPLETE") if bool(d["sea_done"]) else tr("CONTRACT_COMPLETE")))
	var name_l := _label(20, true)
	name_l.text = str(d["name"])
	name_l.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_panel_box.add_child(name_l)
	var lines: Array = [tr("PAYOUT") % int(d["payout"])]
	if int(d["bonus"]) > 0:
		lines.append(tr("BONUS_PATTERN") % int(d["bonus"]))
	if int(d["fine"]) > 0:
		lines.append(tr("FINE") % int(d["fine"]))
	var totals := _label(18)
	totals.text = "\n".join(lines)
	totals.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_panel_box.add_child(totals)
	if str(d["boss"]) != "":
		var boss := _para(str(d["boss"]), 16)
		boss.add_theme_color_override("font_color", Color(1.0, 0.92, 0.6))
		_panel_box.add_child(boss)
	var btn_text := tr("NEXT_CONTRACT")
	if bool(d["is_ending"]):
		btn_text = tr("CONTINUE")
	elif bool(d["sea_done"]):
		btn_text = tr("NEXT_SEA")
	var row := HBoxContainer.new()
	row.alignment = BoxContainer.ALIGNMENT_CENTER
	row.add_child(_button(btn_text, _close))
	_panel_box.add_child(row)

func _build_ending() -> void:
	_panel_box.add_child(_title(tr("ENDING_TITLE")))
	_panel_box.add_child(_para(tr("ENDING_BODY")))
	var row := HBoxContainer.new()
	row.alignment = BoxContainer.ALIGNMENT_CENTER
	row.add_child(_button(tr("ENDING_CONTINUE"), _close))
	_panel_box.add_child(row)
