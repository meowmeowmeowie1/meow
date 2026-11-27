extends Control
## Title screen. The English version explains the proverb up front because
## the joke does not land without it.

var _title: Label
var _subtitle: Label
var _explain: Label
var _continue_btn: Button
var _new_btn: Button
var _lang_btn: Button
var _quit_btn: Button
var _credits: Label
var _confirm: ConfirmationDialog

func _ready() -> void:
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	get_tree().paused = false
	_build()
	_refresh()
	Loc.language_changed.connect(func(_l: String) -> void: _refresh())

func _build() -> void:
	var sky := ColorRect.new()
	sky.color = Color(0.09, 0.36, 0.45)
	sky.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	add_child(sky)
	var sea := ColorRect.new()
	sea.color = Color(0.11, 0.56, 0.69)
	sea.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	sea.anchor_top = 0.62
	sea.offset_top = 0.0
	add_child(sea)

	# A strip of tiles marching into the water.
	var pal: Array = TileGrid.STYLE_COLORS[0]
	for i in 14:
		var t := ColorRect.new()
		t.color = pal[i % 2]
		t.anchor_left = 0.0
		t.anchor_right = 0.0
		t.anchor_top = 0.62
		t.anchor_bottom = 0.62
		t.offset_left = 20 + i * 54
		t.offset_right = 20 + i * 54 + 48
		t.offset_top = -8 + (i * 7) % 11
		t.offset_bottom = t.offset_top + 44
		add_child(t)

	var cc := CenterContainer.new()
	cc.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	add_child(cc)
	var box := VBoxContainer.new()
	box.add_theme_constant_override("separation", 12)
	box.alignment = BoxContainer.ALIGNMENT_CENTER
	cc.add_child(box)

	_title = Label.new()
	_title.add_theme_font_override("font", Loc.title_font)
	_title.add_theme_font_size_override("font_size", 64)
	_title.add_theme_color_override("font_color", Color(1.0, 0.93, 0.7))
	_title.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	box.add_child(_title)

	_subtitle = Label.new()
	_subtitle.add_theme_font_size_override("font_size", 22)
	_subtitle.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	box.add_child(_subtitle)

	var panel := PanelContainer.new()
	var sb := StyleBoxFlat.new()
	sb.bg_color = Color(0.0, 0.0, 0.0, 0.35)
	sb.set_corner_radius_all(12)
	sb.content_margin_left = 20
	sb.content_margin_right = 20
	sb.content_margin_top = 14
	sb.content_margin_bottom = 14
	panel.add_theme_stylebox_override("panel", sb)
	box.add_child(panel)
	_explain = Label.new()
	_explain.add_theme_font_size_override("font_size", 17)
	_explain.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	_explain.custom_minimum_size = Vector2(560, 0)
	_explain.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	panel.add_child(_explain)

	var buttons := VBoxContainer.new()
	buttons.add_theme_constant_override("separation", 8)
	buttons.alignment = BoxContainer.ALIGNMENT_CENTER
	box.add_child(buttons)
	_continue_btn = _button(func() -> void: Game.start_game())
	buttons.add_child(_continue_btn)
	_new_btn = _button(func() -> void:
		if Game.has_save:
			_confirm.popup_centered()
		else:
			Game.new_game()
			Game.start_game()
	)
	buttons.add_child(_new_btn)
	_lang_btn = _button(func() -> void: Loc.toggle_language())
	buttons.add_child(_lang_btn)
	_quit_btn = _button(func() -> void: get_tree().quit())
	buttons.add_child(_quit_btn)

	_credits = Label.new()
	_credits.add_theme_font_size_override("font_size", 13)
	_credits.add_theme_color_override("font_color", Color(1, 1, 1, 0.7))
	_credits.set_anchors_and_offsets_preset(Control.PRESET_BOTTOM_WIDE)
	_credits.offset_top = -40
	_credits.offset_bottom = -12
	_credits.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	add_child(_credits)

	_confirm = ConfirmationDialog.new()
	_confirm.confirmed.connect(func() -> void:
		Game.new_game()
		Game.start_game()
	)
	add_child(_confirm)

func _button(cb: Callable) -> Button:
	var b := Button.new()
	b.custom_minimum_size = Vector2(260, 44)
	b.pressed.connect(func() -> void:
		Sfx.play("ui_click", -6.0, 0.0)
		cb.call()
	)
	return b

func _refresh() -> void:
	_title.text = tr("TITLE")
	_subtitle.text = tr("SUBTITLE")
	_explain.text = tr("PROVERB_EXPLAIN")
	_continue_btn.text = tr("CONTINUE")
	_continue_btn.visible = Game.has_save
	_new_btn.text = tr("NEW_GAME")
	_lang_btn.text = tr("LANGUAGE")
	_quit_btn.text = tr("QUIT")
	_credits.text = tr("CREDITS")
	_confirm.dialog_text = tr("CONFIRM_NEW_GAME")
	_confirm.ok_button_text = tr("YES")
	_confirm.cancel_button_text = tr("NO")
