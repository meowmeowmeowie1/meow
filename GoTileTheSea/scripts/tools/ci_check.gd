extends SceneTree
## Headless sanity check used by CI:
##   godot --headless --path . --script res://scripts/tools/ci_check.gd
## Compiles every GDScript file and parses every scene. Exits 1 on any error.
## Runs from _initialize() so the autoload singletons (Game, Loc, Sfx, SteamBridge)
## are already registered as globals when the scripts are compiled.

func _initialize() -> void:
	var failed := 0
	var scripts := _collect("res://scripts", ".gd")
	for path in scripts:
		var res := ResourceLoader.load(path, "GDScript", ResourceLoader.CACHE_MODE_IGNORE)
		var script := res as GDScript
		if script == null:
			printerr("FAIL load: ", path)
			failed += 1
			continue
		var err := script.reload(true)
		if err != OK or not script.can_instantiate():
			printerr("FAIL compile: ", path, " (", err, ")")
			failed += 1
		else:
			print("ok  ", path)
	for path in _collect("res://scenes", ".tscn"):
		var scene := ResourceLoader.load(path, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
		if scene == null or not scene.can_instantiate():
			printerr("FAIL scene: ", path)
			failed += 1
		else:
			print("ok  ", path)
	var shader := ResourceLoader.load("res://assets/shaders/water.gdshader") as Shader
	if shader == null or shader.code.is_empty():
		printerr("FAIL shader: water.gdshader")
		failed += 1
	else:
		print("ok  res://assets/shaders/water.gdshader")
	print("ci_check: %d failures" % failed)
	quit(1 if failed > 0 else 0)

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
