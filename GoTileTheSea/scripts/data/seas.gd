class_name SeaData
extends RefCounted
## Static definitions of the five seas and their contracts.
## Grid coordinates: x runs along the shore, z runs out to sea (z = 0 touches the sand).

static func count() -> int:
	return 5

static func get_sea(index: int) -> Dictionary:
	match index:
		0: return _pool()
		1: return _khobar()
		2: return _gulf()
		3: return _red_sea()
		_: return _ocean()

# ------------------------------------------------------------------ helpers --
static func _rect(x0: int, z0: int, w: int, h: int) -> Array:
	var cells: Array = []
	for z in range(z0, z0 + h):
		for x in range(x0, x0 + w):
			cells.append(Vector2i(x, z))
	return cells

static func _ring(x0: int, z0: int, w: int, h: int, thickness: int) -> Array:
	var cells: Array = []
	for z in range(z0, z0 + h):
		for x in range(x0, x0 + w):
			var edge := x - x0 < thickness or z - z0 < thickness \
				or x0 + w - 1 - x < thickness or z0 + h - 1 - z < thickness
			if edge:
				cells.append(Vector2i(x, z))
	return cells

static func _diamond(cx: int, cz: int, r: int) -> Array:
	var cells: Array = []
	for z in range(cz - r, cz + r + 1):
		for x in range(cx - r, cx + r + 1):
			if abs(x - cx) + abs(z - cz) <= r:
				cells.append(Vector2i(x, z))
	return cells

static func _subtract(cells: Array, remove: Array) -> Array:
	var out: Array = []
	for c in cells:
		if not remove.has(c):
			out.append(c)
	return out

static func _coral_clusters(w: int, h: int, seed_value: int, clusters: int) -> Array:
	var rng := RandomNumberGenerator.new()
	rng.seed = seed_value
	var cells: Array = []
	for i in clusters:
		var cx := rng.randi_range(2, w - 4)
		var cz := rng.randi_range(3, h - 4)
		var size := rng.randi_range(2, 3)
		for z in range(cz, cz + size):
			for x in range(cx, cx + size):
				var c := Vector2i(x, z)
				if not cells.has(c):
					cells.append(c)
	return cells

static func _contract(name_key: String, client_key: String, cells: Array, style: int,
		pay: int, bonus: int, fine: int, boss_key: String) -> Dictionary:
	return {
		"name": name_key,
		"client": client_key,
		"cells": cells,
		"style": style,
		"pay": pay,
		"bonus": bonus,
		"fine": fine,
		"boss": boss_key,
	}

static func _base(w: int, h: int) -> Dictionary:
	return {
		"w": w,
		"h": h,
		"wave_period": 20.0,
		"wave_speed": 4.0,
		"dry_time": 8.0,
		"heat_mult": 1.0,
		"tide_amp": 0.0,
		"tide_period": 90.0,
		"storm_chance": 0.0,
		"whale_chance": 0.0,
		"ship_chance": 0.0,
		"visitors": false,
		"endless": false,
		"coral": [],
		"land": [],
		"contracts": [],
	}

# -------------------------------------------------------------------- seas --
static func _pool() -> Dictionary:
	var s := _base(12, 8)
	s["name"] = "SEA_1_NAME"
	s["desc"] = "SEA_1_DESC"
	s["wave_period"] = 26.0
	s["wave_speed"] = 3.0
	s["dry_time"] = 7.0
	s["contracts"] = [
		_contract("CON_POOL_NAME", "CON_POOL_CLIENT", _rect(3, 1, 6, 4), 0, 4, 20, 1, "BOSS_1"),
	]
	return s

static func _khobar() -> Dictionary:
	var w := 20
	var h := 14
	var s := _base(w, h)
	s["name"] = "SEA_2_NAME"
	s["desc"] = "SEA_2_DESC"
	s["wave_period"] = 18.0
	s["wave_speed"] = 4.0
	s["dry_time"] = 9.0
	s["visitors"] = true
	s["whale_chance"] = 0.04
	var cx := w / 2
	var island := _rect(cx - 2, h - 3, 5, 3)
	s["land"] = island
	s["contracts"] = [
		_contract("CON_WALKWAY_NAME", "CON_WALKWAY_CLIENT", _rect(cx - 1, 0, 2, h - 3), 1, 4, 40, 1, "BOSS_2"),
		_contract("CON_PADEL_NAME", "CON_PADEL_CLIENT", _rect(2, 2, 10, 5), 2, 4, 60, 1, "BOSS_3"),
	]
	return s

static func _gulf() -> Dictionary:
	var w := 26
	var h := 18
	var s := _base(w, h)
	s["name"] = "SEA_3_NAME"
	s["desc"] = "SEA_3_DESC"
	s["wave_period"] = 15.0
	s["wave_speed"] = 4.5
	s["dry_time"] = 12.0
	s["heat_mult"] = 0.7
	s["tide_amp"] = 0.35
	s["tide_period"] = 80.0
	s["storm_chance"] = 0.08
	s["whale_chance"] = 0.05
	s["ship_chance"] = 0.05
	s["contracts"] = [
		_contract("CON_SMART_NAME", "CON_SMART_CLIENT", _diamond(w / 2, 6, 5), 2, 5, 80, 2, "BOSS_4"),
		_contract("CON_PARKING_NAME", "CON_PARKING_CLIENT", _rect(4, 1, 14, 8), 3, 5, 120, 2, "BOSS_5"),
	]
	return s

static func _red_sea() -> Dictionary:
	var w := 22
	var h := 14
	var s := _base(w, h)
	s["name"] = "SEA_4_NAME"
	s["desc"] = "SEA_4_DESC"
	s["wave_period"] = 13.0
	s["wave_speed"] = 5.0
	s["dry_time"] = 11.0
	s["tide_amp"] = 0.3
	s["tide_period"] = 70.0
	s["storm_chance"] = 0.1
	s["whale_chance"] = 0.07
	s["ship_chance"] = 0.07
	var coral := _coral_clusters(w, h, 4242, 5)
	s["coral"] = coral
	var promenade := _subtract(_ring(2, 1, 18, 11, 2), coral)
	var everything := _subtract(_rect(0, 0, w, h), coral)
	s["contracts"] = [
		_contract("CON_PROMENADE_NAME", "CON_PROMENADE_CLIENT", promenade, 1, 6, 150, 3, "BOSS_6"),
		_contract("CON_LASTMETER_NAME", "CON_LASTMETER_CLIENT", everything, 0, 6, 400, 3, "BOSS_7"),
	]
	return s

static func _ocean() -> Dictionary:
	var s := _base(36, 36)
	s["name"] = "SEA_5_NAME"
	s["desc"] = "SEA_5_DESC"
	s["wave_period"] = 11.0
	s["wave_speed"] = 5.5
	s["dry_time"] = 11.0
	s["tide_amp"] = 0.3
	s["tide_period"] = 60.0
	s["storm_chance"] = 0.12
	s["whale_chance"] = 0.1
	s["ship_chance"] = 0.1
	s["endless"] = true
	s["contracts"] = []
	return s

## Endless-mode contracts: plots that grow with every one you finish.
static func make_ocean_contract(n: int, w: int, h: int) -> Dictionary:
	var rng := RandomNumberGenerator.new()
	rng.seed = 9000 + n
	var pw := mini(6 + n * 2, w - 2)
	var ph := mini(4 + n, h - 2)
	var x0 := rng.randi_range(0, w - pw)
	var z0 := rng.randi_range(0, maxi(0, h - ph - 1))
	var style := rng.randi_range(0, 3)
	return _contract("CON_OCEAN_NAME", "CON_OCEAN_CLIENT", _rect(x0, z0, pw, ph), style,
		7, 100 + n * 40, 3, "")
