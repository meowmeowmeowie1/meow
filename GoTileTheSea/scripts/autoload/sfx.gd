extends Node
## Tiny sound manager: a pool of players for one-shots and two ambient loops.

const SOUNDS := {
	"tock": "res://assets/audio/tock.wav",
	"cement": "res://assets/audio/cement.wav",
	"splash": "res://assets/audio/splash.wav",
	"set": "res://assets/audio/set.wav",
	"coin": "res://assets/audio/coin.wav",
	"fail": "res://assets/audio/fail.wav",
	"whale": "res://assets/audio/whale.wav",
	"ui_click": "res://assets/audio/ui_click.wav",
}

const POOL_SIZE := 10

var _streams: Dictionary = {}
var _pool: Array[AudioStreamPlayer] = []
var _next := 0
var _waves: AudioStreamPlayer
var _storm: AudioStreamPlayer

func _ready() -> void:
	for key in SOUNDS.keys():
		var s := load(SOUNDS[key])
		if s != null:
			_streams[key] = s
	for i in POOL_SIZE:
		var p := AudioStreamPlayer.new()
		p.bus = "Master"
		add_child(p)
		_pool.append(p)
	_waves = _make_loop("res://assets/audio/waves_loop.wav", -10.0)
	_storm = _make_loop("res://assets/audio/storm_loop.wav", -6.0)

func _make_loop(path: String, volume_db: float) -> AudioStreamPlayer:
	var p := AudioStreamPlayer.new()
	var s := load(path)
	if s != null:
		p.stream = s
	p.volume_db = volume_db
	p.finished.connect(func() -> void:
		if p.is_inside_tree() and p.get_meta("looping", false):
			p.play()
	)
	add_child(p)
	return p

func play(name: String, volume_db: float = 0.0, pitch_jitter: float = 0.06) -> void:
	if not _streams.has(name):
		return
	var p := _pool[_next]
	_next = (_next + 1) % POOL_SIZE
	p.stream = _streams[name]
	p.volume_db = volume_db
	p.pitch_scale = 1.0 + randf_range(-pitch_jitter, pitch_jitter)
	p.play()

func set_ambient(on: bool) -> void:
	_waves.set_meta("looping", on)
	if on and not _waves.playing:
		_waves.play()
	elif not on:
		_waves.stop()

func set_storm(on: bool) -> void:
	_storm.set_meta("looping", on)
	if on and not _storm.playing:
		_storm.play()
	elif not on:
		_storm.stop()
