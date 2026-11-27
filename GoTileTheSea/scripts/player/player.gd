class_name Player
extends CharacterBody3D
## First-person tiler. Walks on sand and tiles, swims (slowly) in water,
## aims at a grid cell and places / cements tiles through the GameWorld.

const WALK_SPEED := 4.5
const SWIM_SPEED := 1.5
const BOAT_SPEED := 5.0
const JUMP_VELOCITY := 5.0
const SWIM_JUMP_VELOCITY := 5.6
const GRAVITY := 14.0
const ACTION_COOLDOWN := 0.18

var world: GameWorld
var cam: Camera3D
var swimming := false
var target_cell := Vector2i(-1, -1)
var target_reason := "OUT"
var has_target := false

var _highlight: MeshInstance3D
var _highlight_mat: StandardMaterial3D
var _cooldown := 0.0
var _pitch := 0.0

func _ready() -> void:
	var shape := CollisionShape3D.new()
	var capsule := CapsuleShape3D.new()
	capsule.radius = 0.3
	capsule.height = 1.7
	shape.shape = capsule
	shape.position.y = 0.85
	add_child(shape)

	cam = Camera3D.new()
	cam.position.y = 1.55
	cam.fov = 78.0
	cam.near = 0.05
	add_child(cam)
	cam.make_current()

	_highlight = MeshInstance3D.new()
	var quad := BoxMesh.new()
	quad.size = Vector3(1.0, 0.04, 1.0)
	_highlight_mat = StandardMaterial3D.new()
	_highlight_mat.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	_highlight_mat.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	_highlight_mat.albedo_color = Color(0.3, 1.0, 0.4, 0.45)
	quad.material = _highlight_mat
	_highlight.mesh = quad
	_highlight.top_level = true
	add_child(_highlight)

	floor_snap_length = 0.4
	floor_max_angle = deg_to_rad(50.0)

func _input(event: InputEvent) -> void:
	if world != null and world.input_locked():
		return
	if event is InputEventMouseMotion and Input.mouse_mode == Input.MOUSE_MODE_CAPTURED:
		var s: float = Game.mouse_sensitivity
		rotate_y(-event.relative.x * s)
		_pitch = clampf(_pitch - event.relative.y * s, deg_to_rad(-85.0), deg_to_rad(85.0))
		cam.rotation.x = _pitch

func _physics_process(delta: float) -> void:
	if world == null:
		return
	var locked: bool = world.input_locked()
	var water_y: float = world.water_level()
	swimming = global_position.y < water_y - 0.3

	var input_dir := Vector2.ZERO
	if not locked:
		input_dir = Input.get_vector("move_left", "move_right", "move_forward", "move_back")
	var wish := (transform.basis * Vector3(input_dir.x, 0.0, input_dir.y))
	if wish.length() > 1.0:
		wish = wish.normalized()

	if swimming:
		var speed := BOAT_SPEED if Game.has_upgrade("boat") else SWIM_SPEED
		velocity.x = move_toward(velocity.x, wish.x * speed, 20.0 * delta)
		velocity.z = move_toward(velocity.z, wish.z * speed, 20.0 * delta)
		var float_y := water_y - 0.6
		velocity.y = lerpf(velocity.y, (float_y - global_position.y) * 4.0, 0.2)
		if not locked and Input.is_action_just_pressed("jump"):
			velocity.y = SWIM_JUMP_VELOCITY
	else:
		if not is_on_floor():
			velocity.y -= GRAVITY * delta
		elif not locked and Input.is_action_just_pressed("jump"):
			velocity.y = JUMP_VELOCITY
		var accel := 40.0 if is_on_floor() else 10.0
		velocity.x = move_toward(velocity.x, wish.x * WALK_SPEED, accel * delta)
		velocity.z = move_toward(velocity.z, wish.z * WALK_SPEED, accel * delta)

	move_and_slide()
	_clamp_to_arena()
	_update_target()

	_cooldown = maxf(0.0, _cooldown - delta)
	if not locked:
		_handle_actions()

func _clamp_to_arena() -> void:
	var b: Rect2 = world.arena_bounds()
	global_position.x = clampf(global_position.x, b.position.x, b.end.x)
	global_position.z = clampf(global_position.z, b.position.y, b.end.y)
	if global_position.y < -6.0:
		global_position.y = 0.5

func _update_target() -> void:
	has_target = false
	var vp := get_viewport()
	var centre := vp.get_visible_rect().size * 0.5
	var from := cam.project_ray_origin(centre)
	var dir := cam.project_ray_normal(centre)
	var plane_y := TileGrid.TILE_TOP
	if dir.y < -0.02:
		var t := (plane_y - from.y) / dir.y
		if t > 0.0 and t < 60.0:
			var hit := from + dir * t
			var cell := Vector2i(floori(hit.x), floori(hit.z))
			var centre3 := Vector3(cell.x + 0.5, plane_y, cell.y + 0.5)
			var flat := Vector2(global_position.x, global_position.z).distance_to(Vector2(centre3.x, centre3.z))
			if flat <= Game.reach():
				target_cell = cell
				target_reason = world.cell_reason(cell, self)
				has_target = true
	_highlight.visible = has_target
	if has_target:
		_highlight.global_position = Vector3(target_cell.x + 0.5, plane_y + 0.03, target_cell.y + 0.5)
		var ok := target_reason == "" or target_reason == "OCCUPIED"
		_highlight_mat.albedo_color = Color(0.3, 1.0, 0.4, 0.45) if ok else Color(1.0, 0.35, 0.3, 0.45)

func _handle_actions() -> void:
	if Input.is_action_just_pressed("interact"):
		world.try_interact(self)
	if Input.is_action_just_pressed("breakwater") and has_target:
		world.try_breakwater(target_cell, self)
	for i in Game.STYLE_COUNT:
		if Input.is_action_just_pressed("style_%d" % (i + 1)):
			world.select_style(i)
	if _cooldown > 0.0 or not has_target:
		return
	if Input.is_action_pressed("place"):
		if Input.is_key_pressed(KEY_SHIFT) and Game.has_upgrade("lifter"):
			world.try_place_row(target_cell, self)
		else:
			world.try_place(target_cell, self)
		_cooldown = ACTION_COOLDOWN
	elif Input.is_action_pressed("cement"):
		world.try_cement(target_cell, self)
		_cooldown = ACTION_COOLDOWN
