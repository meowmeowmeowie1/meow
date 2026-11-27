extends Node
## Persistent game state, save/load, input map, scene flow.

signal money_changed(value: int)
signal upgrades_changed
signal toast(text: String, kind: String)
signal stats_changed

const SAVE_PATH := "user://save.json"
const STYLE_COUNT := 4

var money: int = 0
var sea_index: int = 0
var contract_index: int = 0
var ocean_contracts_done: int = 0
var upgrades: Dictionary = {}
var tiles_set_total: int = 0
var tiles_lost_total: int = 0
var ending_seen: bool = false
var intro_seen: bool = false
var mouse_sensitivity: float = 0.0025
var has_save: bool = false
var style: int = 0

func _ready() -> void:
	_setup_input()
	load_game()

# ---------------------------------------------------------------- upgrades --
func has_upgrade(id: String) -> bool:
	return int(upgrades.get(id, 0)) > 0

func upgrade_level(id: String) -> int:
	return int(upgrades.get(id, 0))

func tile_capacity() -> int:
	return 20 if has_upgrade("boat") else 6

func reach() -> float:
	return 6.0 if has_upgrade("lifter") else 3.5

func dry_multiplier() -> float:
	return 0.5 if has_upgrade("dryer") else 1.0

func breakwater_charges() -> int:
	return 3 if has_upgrade("breakwater") else 0

func try_buy(id: String) -> bool:
	var data := UpgradeData.get_by_id(id)
	if data.is_empty():
		return false
	var level := upgrade_level(id)
	if level >= int(data["max"]):
		return false
	var cost := UpgradeData.cost_for(id, level)
	if money < cost:
		notify(tr("NOT_ENOUGH"), "warn")
		Sfx.play("fail")
		return false
	add_money(-cost)
	upgrades[id] = level + 1
	upgrades_changed.emit()
	Sfx.play("coin")
	if id == "boat":
		SteamBridge.unlock("boat")
	save_game()
	return true

# ------------------------------------------------------------------- money --
func add_money(delta: int) -> void:
	money = max(0, money + delta)
	money_changed.emit(money)

func record_tile_set() -> void:
	tiles_set_total += 1
	if tiles_set_total == 1:
		SteamBridge.unlock("first_tile")
	if tiles_set_total == 1000:
		SteamBridge.unlock("tiles_1000")
	stats_changed.emit()

func record_tile_lost() -> void:
	tiles_lost_total += 1
	stats_changed.emit()

func notify(text: String, kind: String = "info") -> void:
	toast.emit(text, kind)

# -------------------------------------------------------------------- save --
func save_game() -> void:
	var data := {
		"version": 1,
		"money": money,
		"sea_index": sea_index,
		"contract_index": contract_index,
		"ocean_contracts_done": ocean_contracts_done,
		"upgrades": upgrades,
		"tiles_set_total": tiles_set_total,
		"tiles_lost_total": tiles_lost_total,
		"ending_seen": ending_seen,
		"intro_seen": intro_seen,
		"mouse_sensitivity": mouse_sensitivity,
		"style": style,
	}
	var f := FileAccess.open(SAVE_PATH, FileAccess.WRITE)
	if f == null:
		push_warning("Could not write save: %s" % FileAccess.get_open_error())
		return
	f.store_string(JSON.stringify(data, "\t"))
	f.close()
	has_save = true

func load_game() -> void:
	has_save = false
	if not FileAccess.file_exists(SAVE_PATH):
		return
	var f := FileAccess.open(SAVE_PATH, FileAccess.READ)
	if f == null:
		return
	var parsed: Variant = JSON.parse_string(f.get_as_text())
	f.close()
	if typeof(parsed) != TYPE_DICTIONARY:
		return
	var d: Dictionary = parsed
	money = int(d.get("money", 0))
	sea_index = clampi(int(d.get("sea_index", 0)), 0, SeaData.count() - 1)
	contract_index = int(d.get("contract_index", 0))
	ocean_contracts_done = int(d.get("ocean_contracts_done", 0))
	var u: Variant = d.get("upgrades", {})
	upgrades = {}
	if typeof(u) == TYPE_DICTIONARY:
		for k in u.keys():
			upgrades[str(k)] = int(u[k])
	tiles_set_total = int(d.get("tiles_set_total", 0))
	tiles_lost_total = int(d.get("tiles_lost_total", 0))
	ending_seen = bool(d.get("ending_seen", false))
	intro_seen = bool(d.get("intro_seen", false))
	mouse_sensitivity = float(d.get("mouse_sensitivity", 0.0025))
	style = clampi(int(d.get("style", 0)), 0, STYLE_COUNT - 1)
	has_save = true

func new_game() -> void:
	money = 0
	sea_index = 0
	contract_index = 0
	ocean_contracts_done = 0
	upgrades = {}
	tiles_set_total = 0
	tiles_lost_total = 0
	ending_seen = false
	intro_seen = false
	style = 0
	save_game()
	money_changed.emit(money)
	upgrades_changed.emit()

# ------------------------------------------------------------------- flow --
func start_game() -> void:
	get_tree().change_scene_to_file("res://scenes/game.tscn")

func go_to_menu() -> void:
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	get_tree().paused = false
	get_tree().change_scene_to_file("res://scenes/main_menu.tscn")

func advance_contract() -> void:
	var sea := SeaData.get_sea(sea_index)
	if bool(sea.get("endless", false)):
		ocean_contracts_done += 1
		contract_index += 1
	else:
		contract_index += 1
	save_game()

func sea_is_finished() -> bool:
	var sea := SeaData.get_sea(sea_index)
	if bool(sea.get("endless", false)):
		return false
	return contract_index >= (sea["contracts"] as Array).size()

func advance_sea() -> void:
	if sea_index < SeaData.count() - 1:
		sea_index += 1
		contract_index = 0
		match sea_index:
			1: SteamBridge.unlock("sea_2")
			2: SteamBridge.unlock("sea_3")
			3: SteamBridge.unlock("sea_4")
	save_game()

# ------------------------------------------------------------------ input --
func _setup_input() -> void:
	_add_keys("move_forward", [KEY_W, KEY_UP])
	_add_keys("move_back", [KEY_S, KEY_DOWN])
	_add_keys("move_left", [KEY_A, KEY_LEFT])
	_add_keys("move_right", [KEY_D, KEY_RIGHT])
	_add_keys("jump", [KEY_SPACE])
	_add_keys("interact", [KEY_E])
	_add_keys("shop", [KEY_TAB])
	_add_keys("pause", [KEY_ESCAPE])
	_add_keys("breakwater", [KEY_B])
	_add_keys("style_1", [KEY_1])
	_add_keys("style_2", [KEY_2])
	_add_keys("style_3", [KEY_3])
	_add_keys("style_4", [KEY_4])
	_add_mouse("place", MOUSE_BUTTON_LEFT)
	_add_mouse("cement", MOUSE_BUTTON_RIGHT)

func _add_keys(action: String, keys: Array) -> void:
	if not InputMap.has_action(action):
		InputMap.add_action(action)
	for k in keys:
		var ev := InputEventKey.new()
		ev.physical_keycode = k
		InputMap.action_add_event(action, ev)

func _add_mouse(action: String, button: MouseButton) -> void:
	if not InputMap.has_action(action):
		InputMap.add_action(action)
	var ev := InputEventMouseButton.new()
	ev.button_index = button
	InputMap.action_add_event(action, ev)
