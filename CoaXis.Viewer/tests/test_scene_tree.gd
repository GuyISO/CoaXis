extends SceneTree

var _ipc_isolation: RefCounted
var _ipc_configured := false


func _initialize() -> void:
	var application := root.get_node_or_null("Application")
	if application == null or application.is_inside_tree():
		push_error("テスト用IPC分離をApplicationの初期化前に設定できません。")
		quit(1)
		return

	_ipc_isolation = load("res://tests/TestIpcIsolation.cs").new()
	application.child_entered_tree.connect(_on_application_child_entered)
	_start_test.call_deferred()


func _on_application_child_entered(child: Node) -> void:
	if child.name == "Settings":
		child.ready.connect(_on_setting_ready, CONNECT_ONE_SHOT)


func _on_setting_ready() -> void:
	_ipc_configured = _ipc_isolation.call("DisableAutomaticServer")


func _start_test() -> void:
	if not _ipc_configured or not _ipc_isolation.call("RestoreSetting"):
		push_error("テスト用IPC分離を適用できませんでした。")
		quit(1)
		return

	call("_run")
