extends "res://tests/test_scene_tree.gd"


func _run() -> void:
	var test: Node = load("res://tests/ViewportCameraTweenContract.cs").new()
	root.add_child(test)
	test.call("Run")
