extends SceneTree


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	await process_frame
	var application_name: String = ProjectSettings.get_setting("application/config/name")
	var application_version: String = ProjectSettings.get_setting("application/config/version")
	var expected_title := "%s v%s" % [application_name, application_version]
	if root.title != expected_title:
		push_error("ウィンドウタイトルが期待値と異なります: '%s' != '%s'" % [root.title, expected_title])
		quit(1)
		return

	print("Window title contract passed.")
	quit(0)
