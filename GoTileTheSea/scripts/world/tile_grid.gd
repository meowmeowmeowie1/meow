class_name TileGrid
extends Node3D
## The sea as a grid of cells. Each cell has a state; tiles that are not SET
## are vulnerable to waves. Rendering goes through one MultiMesh so even the
## Ocean's 36x36 grid is a single draw call.

signal tile_set(cell: Vector2i)
signal tile_lost(cell: Vector2i, cause: String)

enum Cell { EMPTY, PLACED, DRYING, SET, CORAL, LAND, BREAKWATER }

const TILE_TOP := 0.1
const TILE_THICK := 0.6
const BREAKWATER_LENGTH := 7

## Two colours per pattern (checkerboard alternation).
const STYLE_COLORS := [
	[Color(0.957, 0.945, 0.871), Color(0.914, 0.769, 0.416)],
	[Color(0.710, 0.325, 0.235), Color(0.949, 0.910, 0.812)],
	[Color(0.165, 0.616, 0.561), Color(0.914, 0.961, 0.949)],
	[Color(0.149, 0.275, 0.325), Color(0.957, 0.635, 0.380)],
]
const WET_TINT := Color(0.45, 0.55, 0.65)

var w: int = 0
var h: int = 0
var state := PackedInt32Array()
var progress := PackedFloat32Array()
var styles := PackedInt32Array()
var protected := PackedByteArray()
var deep := PackedByteArray()

var _multimesh: MultiMesh
var _mm: MultiMeshInstance3D
var _colliders: StaticBody3D
var _shapes: Dictionary = {}
var _drying: Dictionary = {}
var _decor: Node3D

# ------------------------------------------------------------------- setup --
func setup(sea: Dictionary) -> void:
	w = int(sea["w"])
	h = int(sea["h"])
	var n := w * h
	state.resize(n)
	state.fill(Cell.EMPTY)
	progress.resize(n)
	progress.fill(0.0)
	styles.resize(n)
	styles.fill(0)
	protected.resize(n)
	protected.fill(0)
	deep.resize(n)
	deep.fill(0)
	var has_tide: bool = float(sea.get("tide_amp", 0.0)) > 0.0
	if has_tide:
		for z in range(h / 2, h):
			for x in w:
				deep[idx(Vector2i(x, z))] = 1
	for c in sea.get("coral", []):
		if in_bounds(c):
			state[idx(c)] = Cell.CORAL
	for c in sea.get("land", []):
		if in_bounds(c):
			state[idx(c)] = Cell.LAND

	_colliders = StaticBody3D.new()
	_colliders.name = "TileColliders"
	add_child(_colliders)
	_decor = Node3D.new()
	_decor.name = "Decor"
	add_child(_decor)
	_build_multimesh()
	_build_decor()

func _build_multimesh() -> void:
	_multimesh = MultiMesh.new()
	_multimesh.transform_format = MultiMesh.TRANSFORM_3D
	_multimesh.use_colors = true
	var box := BoxMesh.new()
	box.size = Vector3(0.94, TILE_THICK, 0.94)
	var mat := StandardMaterial3D.new()
	mat.vertex_color_use_as_albedo = true
	mat.roughness = 0.55
	box.material = mat
	_multimesh.mesh = box
	_multimesh.instance_count = w * h
	for i in w * h:
		_hide_instance(i)
	_mm = MultiMeshInstance3D.new()
	_mm.name = "Tiles"
	_mm.multimesh = _multimesh
	add_child(_mm)

func _build_decor() -> void:
	var sand := StandardMaterial3D.new()
	sand.albedo_color = Color(0.86, 0.78, 0.58)
	var rock := StandardMaterial3D.new()
	rock.albedo_color = Color(0.45, 0.45, 0.47)
	var coral_mat := StandardMaterial3D.new()
	coral_mat.albedo_color = Color(0.95, 0.45, 0.6)
	var coral_mat2 := StandardMaterial3D.new()
	coral_mat2.albedo_color = Color(0.75, 0.35, 0.85)
	for z in h:
		for x in w:
			var c := Vector2i(x, z)
			var s := state[idx(c)]
			if s == Cell.LAND:
				_add_block(c, Vector3(1.0, 1.0, 1.0), Vector3(0.5, TILE_TOP - 0.5, 0.5), sand, true)
			elif s == Cell.CORAL:
				var rng := RandomNumberGenerator.new()
				rng.seed = x * 131 + z * 17
				for k in 3:
					var sphere := MeshInstance3D.new()
					var m := SphereMesh.new()
					var r := rng.randf_range(0.14, 0.26)
					m.radius = r
					m.height = r * 2.0
					m.material = coral_mat if k % 2 == 0 else coral_mat2
					sphere.mesh = m
					sphere.position = Vector3(x + rng.randf_range(0.25, 0.75), -0.05 + r * 0.6, z + rng.randf_range(0.25, 0.75))
					_decor.add_child(sphere)

func _add_block(c: Vector2i, size: Vector3, offset: Vector3, mat: Material, collide: bool) -> void:
	var mi := MeshInstance3D.new()
	var box := BoxMesh.new()
	box.size = size
	box.material = mat
	mi.mesh = box
	mi.position = Vector3(c.x, 0.0, c.y) + offset
	_decor.add_child(mi)
	if collide:
		var shape := CollisionShape3D.new()
		var bs := BoxShape3D.new()
		bs.size = size
		shape.shape = bs
		shape.position = mi.position
		_colliders.add_child(shape)

# ---------------------------------------------------------------- helpers --
func idx(c: Vector2i) -> int:
	return c.y * w + c.x

func in_bounds(c: Vector2i) -> bool:
	return c.x >= 0 and c.y >= 0 and c.x < w and c.y < h

func get_state(c: Vector2i) -> int:
	if not in_bounds(c):
		return Cell.LAND
	return state[idx(c)]

func cell_center(c: Vector2i) -> Vector3:
	return Vector3(c.x + 0.5, TILE_TOP, c.y + 0.5)

func is_solid(c: Vector2i) -> bool:
	var s := get_state(c)
	return s == Cell.PLACED or s == Cell.DRYING or s == Cell.SET or s == Cell.LAND

func is_tile(c: Vector2i) -> bool:
	var s := get_state(c)
	return s == Cell.PLACED or s == Cell.DRYING or s == Cell.SET

func is_deep(c: Vector2i) -> bool:
	return in_bounds(c) and deep[idx(c)] == 1

## Returns "" when a tile may be placed, otherwise a translation key saying why not.
func place_reason(c: Vector2i, tide_high: bool) -> String:
	if not in_bounds(c):
		return "OUT"
	var s := state[idx(c)]
	if s == Cell.CORAL:
		return "CORAL_PROTECTED"
	if s != Cell.EMPTY:
		return "OCCUPIED"
	if tide_high and deep[idx(c)] == 1:
		return "TOO_DEEP"
	return ""

func count_in(cells: Array, wanted: int) -> int:
	var n := 0
	for c in cells:
		if get_state(c) == wanted:
			n += 1
	return n

func count_style_in(cells: Array, style: int) -> int:
	var n := 0
	for c in cells:
		if in_bounds(c) and state[idx(c)] == Cell.SET and styles[idx(c)] == style:
			n += 1
	return n

func random_set_cell() -> Vector2i:
	var found: Array = []
	for z in h:
		for x in w:
			if state[idx(Vector2i(x, z))] == Cell.SET:
				found.append(Vector2i(x, z))
	if found.is_empty():
		return Vector2i(-1, -1)
	return found[randi() % found.size()]

# --------------------------------------------------------------- mutation --
func place(c: Vector2i, style: int) -> void:
	var i := idx(c)
	state[i] = Cell.PLACED
	styles[i] = style
	progress[i] = 0.0
	_show_instance(i, c)
	_add_collider(i, c)
	Sfx.play("tock", -2.0, 0.1)

func cement(c: Vector2i) -> bool:
	if get_state(c) != Cell.PLACED:
		return false
	var i := idx(c)
	state[i] = Cell.DRYING
	progress[i] = 0.0
	_drying[i] = true
	_refresh_color(i, c)
	Sfx.play("cement", -6.0, 0.15)
	return true

func tick(delta: float, dry_time: float) -> void:
	if _drying.is_empty():
		return
	var done: Array = []
	for i in _drying.keys():
		progress[i] = minf(1.0, progress[i] + delta / maxf(0.5, dry_time))
		var c := Vector2i(i % w, i / w)
		if progress[i] >= 1.0:
			state[i] = Cell.SET
			done.append(i)
			_refresh_color(i, c)
			tile_set.emit(c)
		else:
			_refresh_color(i, c)
	for i in done:
		_drying.erase(i)
	if not done.is_empty():
		Sfx.play("set", -4.0)

## Called when a wave front passes the cell. Returns true if a tile was lost.
func wave_hit(c: Vector2i, storm: bool) -> bool:
	var s := get_state(c)
	if s != Cell.PLACED and s != Cell.DRYING:
		return false
	if protected[idx(c)] == 1 and not storm:
		return false
	_remove_tile(c, "wave")
	return true

## Destroys any tile, SET or not (whales, ships).
func destroy(c: Vector2i, cause: String) -> bool:
	if not is_tile(c):
		return false
	_remove_tile(c, cause)
	return true

func _remove_tile(c: Vector2i, cause: String) -> void:
	var i := idx(c)
	state[i] = Cell.EMPTY
	progress[i] = 0.0
	_drying.erase(i)
	_hide_instance(i)
	_remove_collider(i)
	tile_lost.emit(c, cause)

## Drops a line of rocks centred on `c` along x. Everything shoreward of it
## (smaller z) in that x range is protected from ordinary waves.
func add_breakwater(c: Vector2i) -> bool:
	var half := BREAKWATER_LENGTH / 2
	var cells: Array = []
	for dx in range(-half, half + 1):
		var cc := Vector2i(c.x + dx, c.y)
		if in_bounds(cc):
			if state[idx(cc)] != Cell.EMPTY:
				return false
			cells.append(cc)
	if cells.is_empty():
		return false
	var rock := StandardMaterial3D.new()
	rock.albedo_color = Color(0.42, 0.43, 0.46)
	for cc in cells:
		state[idx(cc)] = Cell.BREAKWATER
		_add_block(cc, Vector3(0.9, 1.0, 0.7), Vector3(0.5, TILE_TOP - 0.3, 0.5), rock, true)
		for z in range(0, cc.y):
			protected[idx(Vector2i(cc.x, z))] = 1
	Sfx.play("splash", -2.0)
	return true

# -------------------------------------------------------------- rendering --
func _hide_instance(i: int) -> void:
	_multimesh.set_instance_transform(i, Transform3D(Basis.IDENTITY.scaled(Vector3.ZERO), Vector3.ZERO))

func _show_instance(i: int, c: Vector2i) -> void:
	var pos := Vector3(c.x + 0.5, TILE_TOP - TILE_THICK * 0.5, c.y + 0.5)
	_multimesh.set_instance_transform(i, Transform3D(Basis.IDENTITY, pos))
	_refresh_color(i, c)

func _refresh_color(i: int, c: Vector2i) -> void:
	var pal: Array = STYLE_COLORS[clampi(styles[i], 0, STYLE_COLORS.size() - 1)]
	var base: Color = pal[(c.x + c.y) % 2]
	var col := base
	match state[i]:
		Cell.PLACED:
			col = base * WET_TINT
		Cell.DRYING:
			col = (base * WET_TINT).lerp(base, progress[i])
		_:
			col = base
	_multimesh.set_instance_color(i, col)

func _add_collider(i: int, c: Vector2i) -> void:
	if _shapes.has(i):
		return
	var shape := CollisionShape3D.new()
	var bs := BoxShape3D.new()
	bs.size = Vector3(1.0, TILE_THICK, 1.0)
	shape.shape = bs
	shape.position = Vector3(c.x + 0.5, TILE_TOP - TILE_THICK * 0.5, c.y + 0.5)
	_colliders.add_child(shape)
	_shapes[i] = shape

func _remove_collider(i: int) -> void:
	if _shapes.has(i):
		var shape: CollisionShape3D = _shapes[i]
		_shapes.erase(i)
		shape.queue_free()
