extends SceneTree
## Headless sanity check used by CI:
##   godot --headless --path . --script res://scripts/tools/ci_check.gd
## Loads (and therefore compiles) every GDScript file, parses every scene and
## the water shader, then exits 1 on any failure. Runs on the first frame so
## the autoload singletons (Game, Loc, Sfx, SteamBridge) already exist as
## globals; compile errors in them are printed by Godot as SCRIPT ERROR lines,
## which the workflow greps for.

var _done := false

func _process(_delta: float) -> bool:
	if _done:
		return true
	_done = true
	var failed := 0
	for path in _collect("res://scripts", ".gd"):
		var script := load(path) as GDScript
		if script == null or not script.can_instantiate():
			printerr("FAIL compile: ", path)
			failed += 1
		else:
			print("ok  ", path)
	for path in _collect("res://scenes", ".tscn"):
		var scene := load(path) as PackedScene
		if scene == null or not scene.can_instantiate():
			printerr("FAIL scene: ", path)
			failed += 1
		else:
			print("ok  ", path)
	var shader := load("res://assets/shaders/water.gdshader") as Shader
	if shader == null or shader.code.is_empty():
		printerr("FAIL shader: water.gdshader")
		failed += 1
	else:
		print("ok  res://assets/shaders/water.gdshader")
	print("ci_check: %d failures" % failed)
	quit(1 if failed > 0 else 0)
	return true

func _collect(dir_path: String, ext: String) -> Array[String]:
	var out: Array[String] = []
	var dir := DirAccess.open(dir_path)
	if dir == null:
		return out
	dir.list_dir_begin()
	var name := dir.get_next()
	while name != "":
		var full := dir_path.path_join(name)
		if dir.current_is_dir():
			if not name.begins_with("."):
				out.append_array(_collect(full, ext))
		elif name.ends_with(ext):
			out.append(full)
		name = dir.get_next()
	dir.list_dir_end()
	out.sort()
	return out
