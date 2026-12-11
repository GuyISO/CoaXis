extends "res://tests/test_scene_tree.gd"


func _run() -> void:
	var test: Node = load("res://tests/ModelSelectionContract.cs").new()
	root.add_child(test)
	if not test.call("Run"):
		quit(1)
		return
	test.free()
	print("Model selection contract passed.")
	quit(0)
