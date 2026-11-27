class_name GameWorld
extends Node3D
## One sea: builds the scene, runs waves / tide / events, tracks the active
## contract, pays you, and hands off to the HUD for menus and summaries.

const SHORE_DEPTH := 14.0
const WATER_EXTENT := 40.0
const WORKER_WAGE := 1
const STORM_DURATION := 25.0
const FREELANCE_PAY := 1

var sea: Dictionary
var grid: TileGrid
var player: Player
var hud: Hud
var water_mat: ShaderMaterial

var tiles_carried := 0
var breakwaters_left := 0

var contract: Dictionary = {}
var contract_lookup: Dictionary = {}
var contract_total := 0
var lost_this_contract := 0
var _contract_done := false

var wave_timer := 20.0
var wave_active := false
var wave_z := 0.0
var wave_next_row := 0
var storm_time := 0.0
var _storm_waves := 0

var tide_phase := 0.0

var visitor_timer := 30.0
var _whale: Node3D
var _whale_t := -1.0
var _whale_cell := Vector2i(-1, -1)
var _whale_struck := false
var _ship: Node3D
var _ship_active := false
var _ship_row := 0

var workers: Array = []
var _claims: Dictionary = {}
var _wage_warning_cooldown := 0.0

var pallet_pos := Vector3.ZERO
var cinematic := false
var _cine_cam: Camera3D
var _outline: MultiMeshInstance3D
var _outline_mm: MultiMesh
var _outline_cells: Array = []
var _quiet := false
var _breakwater_granted := false

# ------------------------------------------------------------------ setup --
func _ready() -> void:
	sea = SeaData.get_sea(Game.sea_index)
	_build_environment()
	_build_shore()
	_build_water()

	grid = TileGrid.new()
	grid.name = "Grid"
	add_child(grid)
	grid.setup(sea)
	grid.tile_set.connect(_on_tile_set)
	grid.tile_lost.connect(_on_tile_lost)

	_build_outline()
	_build_event_actors()

	player = Player.new()
	player.name = "Player"
	player.world = self
	add_child(player)
	player.global_position = Vector3(grid.w * 0.5, 0.6, -3.0)

	hud = Hud.new()
	hud.name = "HUD"
	hud.world = self
	add_child(hud)

	tiles_carried = Game.tile_capacity()
	breakwaters_left = Game.breakwater_charges()
	_breakwater_granted = Game.has_upgrade("breakwater")
	wave_timer = float(sea["wave_period"])
	visitor_timer = randf_range(20.0, 35.0)

	Game.upgrades_changed.connect(_on_upgrades_changed)
	_spawn_workers()
	_load_contract()

	Sfx.set_ambient(true)
	Sfx.set_storm(false)
	hud.show_intro()

func _exit_tree() -> void:
	Sfx.set_ambient(false)
	Sfx.set_storm(false)

func _build_environment() -> void:
	var env := Environment.new()
	env.background_mode = Environment.BG_SKY
	var sky := Sky.new()
	var skymat := ProceduralSkyMaterial.new()
	skymat.sky_top_color = Color(0.22, 0.52, 0.9)
	skymat.sky_horizon_color = Color(0.78, 0.87, 0.95)
	skymat.ground_bottom_color = Color(0.15, 0.3, 0.4)
	skymat.ground_horizon_color = Color(0.7, 0.8, 0.9)
	skymat.sun_angle_max = 20.0
	sky.sky_material = skymat
	env.sky = sky
	env.ambient_light_source = Environment.AMBIENT_SOURCE_SKY
	env.ambient_light_sky_contribution = 1.0
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.fog_enabled = true
	env.fog_light_color = Color(0.75, 0.86, 0.95)
	env.fog_density = 0.0035
	var we := WorldEnvironment.new()
	we.environment = env
	add_child(we)

	var sun := DirectionalLight3D.new()
	sun.rotation_degrees = Vector3(-48.0, 32.0, 0.0)
	sun.light_energy = 1.25
	sun.light_color = Color(1.0, 0.96, 0.88)
	sun.shadow_enabled = true
	add_child(sun)

func _build_shore() -> void:
	var w := float(sea["w"])
	var body := StaticBody3D.new()
	body.name = "Shore"
	var size := Vector3(w + WATER_EXTENT * 2.0, 3.0, SHORE_DEPTH)
	var mi := MeshInstance3D.new()
	var box := BoxMesh.new()
	box.size = size
	var sand := StandardMaterial3D.new()
	sand.albedo_color = Color(0.9, 0.82, 0.62)
	sand.roughness = 1.0
	box.material = sand
	mi.mesh = box
	body.add_child(mi)
	var shape := CollisionShape3D.new()
	var bs := BoxShape3D.new()
	bs.size = size
	shape.shape = bs
	body.add_child(shape)
	body.position = Vector3(w * 0.5, TileGrid.TILE_TOP - size.y * 0.5, -SHORE_DEPTH * 0.5)
	add_child(body)

	# Pallet of tiles: walk up and press E.
	pallet_pos = Vector3(2.5, TileGrid.TILE_TOP, -2.5)
	var pallet := StaticBody3D.new()
	pallet.position = pallet_pos
	var wood := StandardMaterial3D.new()
	wood.albedo_color = Color(0.55, 0.38, 0.2)
	var base := MeshInstance3D.new()
	var bm := BoxMesh.new()
	bm.size = Vector3(1.4, 0.15, 1.4)
	bm.material = wood
	base.mesh = bm
	base.position.y = 0.075
	pallet.add_child(base)
	var pal: Array = TileGrid.STYLE_COLORS[0]
	for i in 6:
		var t := MeshInstance3D.new()
		var tm := BoxMesh.new()
		tm.size = Vector3(1.1, 0.08, 1.1)
		var m := StandardMaterial3D.new()
		m.albedo_color = pal[i % 2]
		tm.material = m
		t.mesh = tm
		t.position.y = 0.19 + i * 0.085
		t.rotation.y = randf_range(-0.08, 0.08)
		pallet.add_child(t)
	var pshape := CollisionShape3D.new()
	var pbs := BoxShape3D.new()
	pbs.size = Vector3(1.4, 0.75, 1.4)
	pshape.shape = pbs
	pshape.position.y = 0.375
	pallet.add_child(pshape)
	add_child(pallet)

	# A sign so the player knows where the sea starts.
	var post := MeshInstance3D.new()
	var pm := BoxMesh.new()
	pm.size = Vector3(0.12, 1.6, 0.12)
	pm.material = wood
	post.mesh = pm
	post.position = Vector3(w * 0.5 - 2.0, TileGrid.TILE_TOP + 0.8, -1.2)
	add_child(post)
	var board := MeshInstance3D.new()
	var bdm := BoxMesh.new()
	bdm.size = Vector3(1.4, 0.6, 0.08)
	var bmat := StandardMaterial3D.new()
	bmat.albedo_color = Color(0.95, 0.93, 0.85)
	bdm.material = bmat
	board.mesh = bdm
	board.position = Vector3(w * 0.5 - 2.0, TileGrid.TILE_TOP + 1.5, -1.2)
	add_child(board)

func _build_water() -> void:
	var w := float(sea["w"])
	var h := float(sea["h"])
	var mi := MeshInstance3D.new()
	mi.name = "Water"
	var plane := PlaneMesh.new()
	plane.size = Vector2(w + WATER_EXTENT * 2.0, h + WATER_EXTENT * 2.0)
	plane.subdivide_width = 110
	plane.subdivide_depth = 110
	mi.mesh = plane
	water_mat = ShaderMaterial.new()
	water_mat.shader = load("res://assets/shaders/water.gdshader")
	water_mat.set_shader_parameter("deep_distance", h + 12.0)
	water_mat.set_shader_parameter("wave_front_z", -100.0)
	mi.material_override = water_mat
	mi.position = Vector3(w * 0.5, 0.0, h * 0.5)
	add_child(mi)

	var bed := MeshInstance3D.new()
	var bp := PlaneMesh.new()
	bp.size = plane.size
	var bmat := StandardMaterial3D.new()
	bmat.albedo_color = Color(0.05, 0.22, 0.3)
	bp.material = bmat
	bed.mesh = bp
	bed.position = Vector3(w * 0.5, -3.0, h * 0.5)
	add_child(bed)

func _build_outline() -> void:
	_outline_mm = MultiMesh.new()
	_outline_mm.transform_format = MultiMesh.TRANSFORM_3D
	var box := BoxMesh.new()
	box.size = Vector3(0.9, 0.02, 0.9)
	var mat := StandardMaterial3D.new()
	mat.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	mat.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	mat.albedo_color = Color(1.0, 0.9, 0.3, 0.35)
	box.material = mat
	_outline_mm.mesh = box
	_outline_mm.instance_count = 0
	_outline = MultiMeshInstance3D.new()
	_outline.multimesh = _outline_mm
	add_child(_outline)

func _build_event_actors() -> void:
	_whale = Node3D.new()
	var body := MeshInstance3D.new()
	var cm := CapsuleMesh.new()
	cm.radius = 1.1
	cm.height = 5.0
	var m := StandardMaterial3D.new()
	m.albedo_color = Color(0.18, 0.22, 0.3)
	cm.material = m
	body.mesh = cm
	body.rotation_degrees = Vector3(90.0, 0.0, 0.0)
	_whale.add_child(body)
	_whale.visible = false
	add_child(_whale)

	_ship = Node3D.new()
	var hull := MeshInstance3D.new()
	var hm := BoxMesh.new()
	hm.size = Vector3(4.5, 1.2, 1.9)
	var hmat := StandardMaterial3D.new()
	hmat.albedo_color = Color(0.75, 0.2, 0.15)
	hm.material = hmat
	hull.mesh = hm
	hull.position.y = 0.5
	_ship.add_child(hull)
	var cabin := MeshInstance3D.new()
	var cbm := BoxMesh.new()
	cbm.size = Vector3(1.5, 1.0, 1.5)
	var cmat := StandardMaterial3D.new()
	cmat.albedo_color = Color(0.95, 0.95, 0.9)
	cbm.material = cmat
	cabin.mesh = cbm
	cabin.position = Vector3(-1.0, 1.6, 0.0)
	_ship.add_child(cabin)
	_ship.visible = false
	add_child(_ship)

# ------------------------------------------------------------------- loop --
func _process(delta: float) -> void:
	_update_tide(delta)
	_update_waves(delta)
	grid.tick(delta, dry_time())
	_update_events(delta)
	_wage_warning_cooldown = maxf(0.0, _wage_warning_cooldown - delta)
	if cinematic and _cine_cam != null:
		_cine_cam.look_at(Vector3(grid.w * 0.5, 0.0, grid.h * 0.5), Vector3.UP)
	water_mat.set_shader_parameter("water_level", water_level())
	water_mat.set_shader_parameter("storm", 1.0 if storm_time > 0.0 else 0.0)

func dry_time() -> float:
	return float(sea["dry_time"]) * float(sea["heat_mult"]) * Game.dry_multiplier()

func wave_period() -> float:
	var p := float(sea["wave_period"])
	return p / 3.0 if storm_time > 0.0 else p

func input_locked() -> bool:
	return cinematic or get_tree().paused or (hud != null and hud.is_overlay_open())

func arena_bounds() -> Rect2:
	return Rect2(-6.0, -SHORE_DEPTH + 1.5, grid.w + 12.0, grid.h + SHORE_DEPTH + 6.0)

# ------------------------------------------------------------------- tide --
func _update_tide(delta: float) -> void:
	var amp := float(sea["tide_amp"])
	if amp <= 0.0:
		return
	tide_phase = fmod(tide_phase + delta * TAU / float(sea["tide_period"]), TAU)

func water_level() -> float:
	var amp := float(sea["tide_amp"])
	if amp <= 0.0:
		return 0.0
	return -amp * (1.0 - sin(tide_phase))

func has_tide() -> bool:
	return float(sea["tide_amp"]) > 0.0

func tide_high() -> bool:
	var amp := float(sea["tide_amp"])
	return amp > 0.0 and water_level() > -amp * 0.5

func tide_rising() -> bool:
	return cos(tide_phase) > 0.0

# ------------------------------------------------------------------ waves --
func _update_waves(delta: float) -> void:
	if storm_time > 0.0:
		storm_time -= delta
		if storm_time <= 0.0:
			Sfx.set_storm(false)
			if _storm_waves >= 3:
				SteamBridge.unlock("storm_survivor")
	if wave_active:
		var speed := float(sea["wave_speed"]) * (1.5 if storm_time > 0.0 else 1.0)
		wave_z -= speed * delta
		while wave_next_row >= 0 and wave_z < wave_next_row + 0.5:
			_sweep_row(wave_next_row)
			wave_next_row -= 1
		if wave_z < -2.5:
			wave_active = false
			wave_timer = wave_period()
			if storm_time > 0.0:
				_storm_waves += 1
	else:
		wave_timer -= delta
		if wave_timer <= 0.0:
			_spawn_wave()
	water_mat.set_shader_parameter("wave_front_z", wave_z if wave_active else -100.0)

func _spawn_wave() -> void:
	wave_active = true
	wave_z = grid.h + 4.0
	wave_next_row = grid.h - 1
	_roll_events()

func _sweep_row(z: int) -> void:
	var storm := storm_time > 0.0
	var lost := 0
	for x in grid.w:
		if grid.wave_hit(Vector2i(x, z), storm):
			lost += 1
	if lost > 0:
		Sfx.play("splash", -4.0, 0.2)

func wave_fraction() -> float:
	if wave_active:
		return 0.0
	return clampf(1.0 - wave_timer / wave_period(), 0.0, 1.0)

# ----------------------------------------------------------------- events --
func _roll_events() -> void:
	if cinematic:
		return
	if storm_time <= 0.0 and randf() < float(sea["storm_chance"]):
		storm_time = STORM_DURATION
		_storm_waves = 0
		Sfx.set_storm(true)
		Game.notify(tr("STORM"), "event")
	if _whale_t < 0.0 and randf() < float(sea["whale_chance"]):
		_start_whale()
	if not _ship_active and randf() < float(sea["ship_chance"]):
		_start_ship()

func _update_events(delta: float) -> void:
	if bool(sea["visitors"]) and not cinematic:
		visitor_timer -= delta
		if visitor_timer <= 0.0:
			visitor_timer = randf_range(25.0, 45.0)
			Game.notify(tr("VISIT_%d" % (randi() % 6)), "info")
	if _whale_t >= 0.0:
		_whale_t += delta
		var centre := Vector3(_whale_cell.x + 0.5, 0.0, _whale_cell.y + 0.5)
		var up_t := clampf(_whale_t / 1.5, 0.0, 1.0)
		var down_t := clampf((_whale_t - 3.5) / 1.5, 0.0, 1.0)
		var y := lerpf(-4.0, 1.6, smoothstep(0.0, 1.0, up_t)) - 5.6 * smoothstep(0.0, 1.0, down_t)
		_whale.position = centre + Vector3(0.0, y, 0.0)
		if not _whale_struck and _whale_t >= 1.1:
			_whale_struck = true
			var any := false
			for dz in range(-1, 2):
				for dx in range(-1, 2):
					if grid.destroy(_whale_cell + Vector2i(dx, dz), "whale"):
						any = true
			if any:
				Sfx.play("splash", 0.0)
				SteamBridge.unlock("whale")
		if _whale_t > 5.2:
			_whale_t = -1.0
			_whale.visible = false
	if _ship_active:
		_ship.position.x += 6.0 * delta
		_ship.position.y = water_level() + 0.1
		var cx := floori(_ship.position.x)
		for dx in range(-2, 3):
			for dz in 2:
				grid.destroy(Vector2i(cx + dx, _ship_row + dz), "ship")
		if _ship.position.x > grid.w + 8.0:
			_ship_active = false
			_ship.visible = false

func _start_whale() -> void:
	var cell := grid.random_set_cell()
	if cell.x < 0:
		return
	_whale_cell = cell
	_whale_t = 0.0
	_whale_struck = false
	_whale.visible = true
	_whale.position = Vector3(cell.x + 0.5, -4.0, cell.y + 0.5)
	Sfx.play("whale", 0.0, 0.05)
	Game.notify(tr("WHALE"), "event")

func _start_ship() -> void:
	if grid.h < 5:
		return
	_ship_row = randi_range(1, grid.h - 3)
	_ship_active = true
	_ship.visible = true
	_ship.position = Vector3(-7.0, water_level(), _ship_row + 1.0)
	_ship.rotation = Vector3.ZERO
	Game.notify(tr("SHIP_CRASH"), "event")

# -------------------------------------------------------------- contracts --
func _load_contract() -> void:
	lost_this_contract = 0
	_contract_done = false
	if bool(sea["endless"]):
		contract = SeaData.make_ocean_contract(Game.ocean_contracts_done, grid.w, grid.h)
	else:
		var list: Array = sea["contracts"]
		if Game.contract_index >= list.size():
			Game.contract_index = list.size() - 1
		contract = list[Game.contract_index]
	contract_lookup = {}
	for c in contract["cells"]:
		if grid.in_bounds(c) and grid.get_state(c) != TileGrid.Cell.CORAL and grid.get_state(c) != TileGrid.Cell.LAND:
			contract_lookup[c] = true
	contract_total = contract_lookup.size()
	_refresh_outline()

func contract_progress() -> int:
	var n := 0
	for c in contract_lookup.keys():
		if grid.get_state(c) == TileGrid.Cell.SET:
			n += 1
	return n

func _refresh_outline() -> void:
	_outline_cells.clear()
	for c in contract_lookup.keys():
		if grid.get_state(c) != TileGrid.Cell.SET:
			_outline_cells.append(c)
	_outline_mm.instance_count = _outline_cells.size()
	for i in _outline_cells.size():
		var c: Vector2i = _outline_cells[i]
		_outline_mm.set_instance_transform(i, Transform3D(Basis.IDENTITY, Vector3(c.x + 0.5, TileGrid.TILE_TOP + 0.02, c.y + 0.5)))

func _on_tile_set(c: Vector2i) -> void:
	Game.record_tile_set()
	if contract_lookup.has(c):
		Game.add_money(int(contract["pay"]))
		_refresh_outline()
		_check_contract()
	else:
		Game.add_money(FREELANCE_PAY)

func _on_tile_lost(c: Vector2i, _cause: String) -> void:
	Game.record_tile_lost()
	if contract_lookup.has(c):
		lost_this_contract += 1
		_refresh_outline()

func _check_contract() -> void:
	if _contract_done or contract_total == 0:
		return
	if contract_progress() >= contract_total:
		_complete_contract()

func _complete_contract() -> void:
	_contract_done = true
	var pattern := grid.count_style_in(contract_lookup.keys(), int(contract["style"]))
	var bonus := int(contract["bonus"]) if pattern >= ceili(contract_total * 0.8) else 0
	var fine := lost_this_contract * int(contract["fine"])
	var payout := contract_total * int(contract["pay"])
	Game.add_money(bonus - fine)
	Sfx.play("coin", 0.0, 0.0)
	SteamBridge.unlock("first_contract")
	var boss_key: String = str(contract.get("boss", ""))
	var contract_name: String = tr(str(contract["name"])) % [Game.ocean_contracts_done + 1] if bool(sea["endless"]) else tr(str(contract["name"]))
	Game.advance_contract()
	var sea_done := Game.sea_is_finished()
	var is_ending := sea_done and Game.sea_index == 3 and not Game.ending_seen
	var data := {
		"name": contract_name,
		"payout": payout,
		"bonus": bonus,
		"fine": fine,
		"sea_done": sea_done,
		"is_ending": is_ending,
		"boss": tr(boss_key) if boss_key != "" and not is_ending else "",
	}
	_start_cinematic(data)

func _start_cinematic(data: Dictionary) -> void:
	cinematic = true
	_cine_cam = Camera3D.new()
	add_child(_cine_cam)
	_cine_cam.global_transform = player.cam.global_transform
	_cine_cam.fov = 70.0
	_cine_cam.make_current()
	var top := Vector3(grid.w * 0.5, maxf(grid.w, grid.h) * 1.05 + 6.0, grid.h * 0.5 - grid.h * 0.35)
	var tw := create_tween()
	tw.tween_property(_cine_cam, "global_position", top, 2.6).set_trans(Tween.TRANS_CUBIC).set_ease(Tween.EASE_IN_OUT)
	tw.tween_interval(1.2)
	tw.tween_callback(func() -> void: hud.show_summary(data))

func on_summary_closed(data: Dictionary) -> void:
	if bool(data["is_ending"]):
		hud.show_ending()
		return
	if bool(data["sea_done"]):
		Game.advance_sea()
		_travel()
		return
	_end_cinematic()
	_load_contract()
	hud.hint_sea_contract()

func on_ending_closed() -> void:
	Game.ending_seen = true
	SteamBridge.unlock("ending")
	Game.advance_sea()
	_travel()

func _travel() -> void:
	get_tree().paused = false
	get_tree().reload_current_scene()

func _end_cinematic() -> void:
	cinematic = false
	if _cine_cam != null:
		player.cam.make_current()
		_cine_cam.queue_free()
		_cine_cam = null

# ---------------------------------------------------------- interactions --
func cell_reason(cell: Vector2i, who: Player) -> String:
	if who.swimming and not Game.has_upgrade("boat"):
		return "SWIMMING_NO_PLACE"
	return grid.place_reason(cell, tide_high())

func try_place(cell: Vector2i, who: Player) -> bool:
	var reason := cell_reason(cell, who)
	if reason == "OCCUPIED":
		if grid.get_state(cell) == TileGrid.Cell.PLACED and not _quiet:
			hud.flash_hint(tr("NEED_CEMENT_FIRST"))
		return false
	if reason != "":
		if reason != "OUT" and not _quiet:
			Game.notify(tr(reason), "warn")
		return false
	if tiles_carried <= 0:
		if not _quiet:
			Game.notify(tr("OUT_OF_TILES"), "warn")
			Sfx.play("fail", -6.0)
		return false
	tiles_carried -= 1
	grid.place(cell, Game.style)
	return true

func try_place_row(cell: Vector2i, who: Player) -> void:
	# Row runs along x, centred on the aimed cell, up to five tiles.
	var placed := 0
	for dx in range(-2, 3):
		var c := Vector2i(cell.x + dx, cell.y)
		_quiet = dx != 0
		if try_place(c, who):
			placed += 1
	_quiet = false

func try_cement(cell: Vector2i, _who: Player) -> bool:
	return grid.cement(cell)

func try_interact(who: Player) -> void:
	if who.global_position.distance_to(pallet_pos) < 3.2:
		tiles_carried = Game.tile_capacity()
		Game.notify(tr("REFILLED"), "info")
		Sfx.play("tock", 0.0, 0.1)

func near_pallet(who: Player) -> bool:
	return who.global_position.distance_to(pallet_pos) < 3.2

func try_breakwater(cell: Vector2i, _who: Player) -> void:
	if breakwaters_left <= 0:
		return
	if grid.add_breakwater(cell):
		breakwaters_left -= 1

func select_style(i: int) -> void:
	Game.style = clampi(i, 0, Game.STYLE_COUNT - 1)
	Sfx.play("ui_click", -8.0, 0.0)

# ---------------------------------------------------------------- workers --
func _spawn_workers() -> void:
	var want_workers := Game.upgrade_level("worker")
	var have_workers := 0
	var have_ship := false
	for wk in workers:
		if wk.kind == "ship":
			have_ship = true
		else:
			have_workers += 1
	for i in range(have_workers, want_workers):
		_add_worker("worker", Vector3(3.0 + i * 2.0, 0.0, 0.6))
	if Game.has_upgrade("ship") and not have_ship:
		_add_worker("ship", Vector3(grid.w - 4.0, 0.0, 1.5))

func _add_worker(kind: String, pos: Vector3) -> void:
	var wk := Worker.new()
	wk.kind = kind
	wk.world = self
	wk.position = pos
	add_child(wk)
	workers.append(wk)

func _on_upgrades_changed() -> void:
	if Game.has_upgrade("breakwater") and not _breakwater_granted:
		_breakwater_granted = true
		breakwaters_left = Game.breakwater_charges()
	tiles_carried = mini(tiles_carried, Game.tile_capacity())
	_spawn_workers()

func request_work_cell(worker: Worker) -> Vector2i:
	var best := Vector2i(-1, -1)
	var best_d := INF
	var high := tide_high()
	var wp := Vector2(worker.position.x, worker.position.z)
	for c in contract_lookup.keys():
		if grid.get_state(c) != TileGrid.Cell.EMPTY:
			continue
		if high and grid.is_deep(c):
			continue
		if _claims.has(c) and _claims[c] != worker:
			continue
		var d := wp.distance_squared_to(Vector2(c.x + 0.5, c.y + 0.5))
		if d < best_d:
			best_d = d
			best = c
	if best.x >= 0:
		_claims[best] = worker
	return best

func release_claim(worker: Worker) -> void:
	for c in _claims.keys():
		if _claims[c] == worker:
			_claims.erase(c)

func worker_place(cell: Vector2i, _worker: Worker) -> bool:
	if grid.place_reason(cell, tide_high()) != "":
		return false
	if Game.money < WORKER_WAGE:
		if _wage_warning_cooldown <= 0.0:
			_wage_warning_cooldown = 12.0
			Game.notify(tr("NO_MONEY_WORKERS"), "warn")
		return false
	Game.add_money(-WORKER_WAGE)
	grid.place(cell, int(contract.get("style", 0)))
	return true

func worker_cement(cell: Vector2i) -> void:
	grid.cement(cell)

# -------------------------------------------------------------------- hud --
func hud_state() -> Dictionary:
	var tide_text := ""
	if has_tide():
		tide_text = tr("TIDE_HIGH") if tide_high() else tr("TIDE_LOW")
	var contract_name: String = tr(str(contract.get("name", ""))) % [Game.ocean_contracts_done + 1] if bool(sea["endless"]) else tr(str(contract.get("name", "")))
	return {
		"tiles": tiles_carried,
		"capacity": Game.tile_capacity(),
		"wave_fraction": wave_fraction(),
		"wave_active": wave_active,
		"tide_text": tide_text,
		"storm": storm_time > 0.0,
		"contract_name": contract_name,
		"client": tr(str(contract.get("client", ""))),
		"progress": contract_progress(),
		"total": contract_total,
		"lost": lost_this_contract,
		"breakwaters": breakwaters_left,
		"style": Game.style,
		"requested_style": int(contract.get("style", 0)),
		"near_pallet": player != null and near_pallet(player),
		"swimming": player != null and player.swimming,
		"endless": bool(sea["endless"]),
		"ocean_done": Game.ocean_contracts_done,
	}
