extends Node
## Optional Steamworks bridge. Works with the GodotSteam GDExtension
## (https://godotsteam.com) dropped into addons/godotsteam/. If the extension is
## absent the game runs exactly the same, without achievements or overlay.
##
## All calls go through call() on the Steam singleton so this script parses and
## runs even when the extension is not installed.

const ACHIEVEMENTS := {
	"first_tile": "ACH_FIRST_TILE",
	"first_contract": "ACH_FIRST_CONTRACT",
	"boat": "ACH_BOAT",
	"sea_2": "ACH_SEA_KHOBAR",
	"sea_3": "ACH_SEA_GULF",
	"sea_4": "ACH_SEA_RED",
	"ending": "ACH_LAST_METER",
	"whale": "ACH_WHALE",
	"tiles_1000": "ACH_TILES_1000",
	"storm_survivor": "ACH_STORM",
}

var steam: Object = null
var available := false
var _embedded_callbacks := false

func _ready() -> void:
	if Engine.has_singleton("Steam"):
		steam = Engine.get_singleton("Steam")
	if steam == null:
		print("[Steam] GodotSteam not present; running without Steamworks.")
		return
	var result: Variant = steam.call("steamInitEx")
	if typeof(result) == TYPE_DICTIONARY and int(result.get("status", 1)) == 0:
		available = true
		print("[Steam] Initialized for app ", steam.call("getAppID"))
	else:
		print("[Steam] Init failed: ", result)
		steam = null

func _process(_delta: float) -> void:
	if available and not _embedded_callbacks:
		steam.call("run_callbacks")

func unlock(key: String) -> void:
	if not available:
		return
	if not ACHIEVEMENTS.has(key):
		return
	steam.call("setAchievement", ACHIEVEMENTS[key])
	steam.call("storeStats")

func set_stat(name: String, value: int) -> void:
	if not available:
		return
	steam.call("setStatInt", name, value)
	steam.call("storeStats")

func _exit_tree() -> void:
	if available:
		steam.call("steamShutdown")
