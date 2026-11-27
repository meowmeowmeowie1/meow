class_name UpgradeData
extends RefCounted
## The supplier's catalogue. Order here is the order shown in the shop.

const LIST := [
	{"id": "boat", "name": "UPG_BOAT_NAME", "desc": "UPG_BOAT_DESC", "cost": 60, "max": 1},
	{"id": "dryer", "name": "UPG_DRYER_NAME", "desc": "UPG_DRYER_DESC", "cost": 120, "max": 1},
	{"id": "breakwater", "name": "UPG_BREAKWATER_NAME", "desc": "UPG_BREAKWATER_DESC", "cost": 200, "max": 1},
	{"id": "lifter", "name": "UPG_LIFTER_NAME", "desc": "UPG_LIFTER_DESC", "cost": 350, "max": 1},
	{"id": "worker", "name": "UPG_WORKER_NAME", "desc": "UPG_WORKER_DESC", "cost": 250, "max": 3},
	{"id": "ship", "name": "UPG_SHIP_NAME", "desc": "UPG_SHIP_DESC", "cost": 900, "max": 1},
]

static func get_by_id(id: String) -> Dictionary:
	for u in LIST:
		if u["id"] == id:
			return u
	return {}

static func cost_for(id: String, current_level: int) -> int:
	var u := get_by_id(id)
	if u.is_empty():
		return 0
	# Repeatable upgrades (workers) get pricier each hire.
	return int(u["cost"]) * (current_level + 1)
