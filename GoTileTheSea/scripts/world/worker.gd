class_name Worker
extends Node3D
## Hired help. A "worker" rows a little boat to an empty contract cell, lays a
## tile, waits, cements it, repeats. A "ship" does the same with three tiles
## per stop. Wages are 1 per tile, taken from your money by the GameWorld.

var world: GameWorld
var kind := "worker"
var speed := 2.4

var _phase := 0
var _timer := 0.0
var _target := Vector2i(-1, -1)
var _placed: Array = []

func _ready() -> void:
	if kind == "ship":
		speed = 3.4
		_build_ship()
	else:
		_build_boat()

func _build_boat() -> void:
	var hull := MeshInstance3D.new()
	var hm := BoxMesh.new()
	hm.size = Vector3(1.3, 0.35, 0.7)
	var hmat := StandardMaterial3D.new()
	hmat.albedo_color = Color(0.45, 0.28, 0.16)
	hm.material = hmat
	hull.mesh = hm
	hull.position.y = 0.1
	add_child(hull)
	var body := MeshInstance3D.new()
	var bm := CapsuleMesh.new()
	bm.radius = 0.18
	bm.height = 0.8
	var bmat := StandardMaterial3D.new()
	bmat.albedo_color = Color(0.98, 0.55, 0.1)
	bm.material = bmat
	body.mesh = bm
	body.position.y = 0.65
	add_child(body)

func _build_ship() -> void:
	var hull := MeshInstance3D.new()
	var hm := BoxMesh.new()
	hm.size = Vector3(3.6, 0.9, 1.6)
	var hmat := StandardMaterial3D.new()
	hmat.albedo_color = Color(0.3, 0.32, 0.36)
	hm.material = hmat
	hull.mesh = hm
	hull.position.y = 0.3
	add_child(hull)
	var cabin := MeshInstance3D.new()
	var cm := BoxMesh.new()
	cm.size = Vector3(1.2, 0.9, 1.2)
	var cmat := StandardMaterial3D.new()
	cmat.albedo_color = Color(0.9, 0.9, 0.85)
	cm.material = cmat
	cabin.mesh = cm
	cabin.position = Vector3(-0.9, 1.2, 0.0)
	add_child(cabin)
	var crane := MeshInstance3D.new()
	var km := BoxMesh.new()
	km.size = Vector3(0.15, 2.0, 0.15)
	var kmat := StandardMaterial3D.new()
	kmat.albedo_color = Color(0.95, 0.75, 0.1)
	km.material = kmat
	crane.mesh = km
	crane.position = Vector3(1.0, 1.7, 0.0)
	add_child(crane)

func _process(delta: float) -> void:
	if world == null:
		return
	position.y = world.water_level() - 0.05
	match _phase:
		0:
			_target = world.request_work_cell(self)
			if _target.x < 0:
				_timer = 2.0
				_phase = 3
			else:
				_phase = 1
		1:
			var goal := Vector3(_target.x + 0.5, position.y, _target.y + 0.5)
			var to := goal - position
			to.y = 0.0
			if to.length() > 0.9:
				var step := to.normalized() * speed * delta
				position += step
				var ahead := Vector3(goal.x, position.y, goal.z)
				if ahead.distance_to(position) > 0.05:
					look_at(ahead, Vector3.UP)
			else:
				_placed.clear()
				var count := 3 if kind == "ship" else 1
				for dx in count:
					var c := _target + Vector2i(dx, 0)
					if world.worker_place(c, self):
						_placed.append(c)
				world.release_claim(self)
				if _placed.is_empty():
					_timer = 4.0
					_phase = 3
				else:
					_timer = 0.6 if kind == "ship" else 0.9
					_phase = 2
		2:
			_timer -= delta
			if _timer <= 0.0:
				for c in _placed:
					world.worker_cement(c)
				_placed.clear()
				_phase = 0
		3:
			_timer -= delta
			if _timer <= 0.0:
				_phase = 0
