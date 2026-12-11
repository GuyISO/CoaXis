extends "res://tests/test_scene_tree.gd"


func _run() -> void:
	var test: Node = load("res://tests/ViewportPickContract.cs").new()
	root.add_child(test)
	test.call("Run")
