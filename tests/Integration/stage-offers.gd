extends Node

const Offers := preload("res://shared/stage_offers.gd")
const TEST := Vector2(606, 449)
const DISMISS := Vector2(769, 449)

func _ready() -> void:
	var home := OS.get_environment("DESAV_OFFER_FIXTURE")
	if home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("A disposable test profile is required.")
		get_tree().quit(1)
		return
	_run.call_deferred()

func _key(code: Key) -> void:
	for down in [true, false]:
		var event := InputEventKey.new()
		event.keycode = code
		event.pressed = down
		get_viewport().push_input(event, true)

func _tap(at: Vector2) -> void:
	for down in [true, false]:
		var event := InputEventScreenTouch.new()
		event.position = at
		event.pressed = down
		get_viewport().push_input(event, true)

func _frame() -> void:
	await get_tree().process_frame
	await get_tree().process_frame

func _run() -> void:
	await _frame()
	var label := OS.get_environment("DESAV_OFFER_CASE")
	var game = get_tree().current_scene
	var panel = game.get_node_or_null("TestOffer")
	for args in [["--spec", "relative.json"], ["--spec", "res://game.json"], ["--spec", "user://game.json"],
			["--spec", "/tmp/file.json", "--self-test"], ["--playtest"], ["--replay"]]:
		assert(Offers._manifest(PackedStringArray(args)).is_empty())
	if label != "off":
		assert(panel != null and not panel.visible)
	match label:
		"off":
			assert(panel == null and StageOffers.mode == "off")
		"skip":
			await _campaign(game)
		"endless":
			_key(KEY_RIGHT)
			var path: String = game.arcade.score_path
			var before := FileAccess.get_file_as_bytes(path)
			assert(game.arcade.best == 100 and not before.is_empty())
			game.arcade.advance(60)
			game.refresh()
			await _frame()
			_tap(TEST)
			_tap(TEST)
			assert(game.arcade.left == 35 and game.arcade.score_path == "")
			for key in [KEY_RIGHT, KEY_RIGHT, KEY_RIGHT, KEY_RIGHT, KEY_DOWN, KEY_DOWN, KEY_LEFT, KEY_LEFT]:
				_key(key)
			assert(game.arcade.score > 100 and FileAccess.get_file_as_bytes(path) == before)
			_key(KEY_R)
			assert(game.arcade.best == 100 and game.arcade.score_path == path and game.arcade.left == 30)
		"package":
			assert(OS.get_cmdline_user_args().is_empty())
			_key(KEY_DOWN)
			await _frame()
			assert(game.game.outcome == "Hazard hit" and panel.visible)
			_tap(TEST)
			assert(panel.confirming and game.game.limit == 4)
			_tap(TEST)
			assert(not panel.visible and game.game.limit == 8 and game.game.moves == 0)
			_tap(game.RESTART.get_center())
			assert(game.game.limit == 4)
			_key(KEY_DOWN)
			await _frame()
			assert(not panel.visible, "At most one offer per stage")
		"between":
			while game.model.outcome == 0:
				game.apply_action(game.model.target() if game.model.target() == game.model.beam() else game.model.WAIT)
			await _frame()
			assert(game.model.outcome == 1 and panel.visible)
			_tap(DISMISS)
			assert(not panel.visible and game.model.outcome == 1)
			_key(KEY_R)
			assert(game.model.outcome == 0)
		"upgrade":
			for i in game.model.spill_limit:
				game.model._land(1)
			await _frame()
			assert(panel.visible)
			_key(KEY_T)
			assert(panel.confirming and game.model.phase == 4)
			_key(KEY_T)
			assert(game.model.charge == [1, 0] and game.model.phase == 0)
			_key(KEY_R)
			assert(game.model.charge == [0, 0])
		"tide":
			game.model.phase = 4
			await _frame()
			assert(panel.visible and not panel._can_skip())
			_tap(TEST)
			assert(game.model.clock == -4 and game.model.phase == 0)
			_key(KEY_R)
			assert(game.model.clock == 0)
		"orchard":
			game.orchard.phase = 4
			await _frame()
			assert(panel.visible)
			_tap(TEST)
			_key(KEY_R)
			await _frame()
			assert(not panel.visible and game.orchard.progress == [0.0, 0.0, 0.0], "Free retry even during preview")
		_:
			push_error("Unknown offer fixture")
			get_tree().quit(1)
			return
	print("STAGE_OFFERS_PASS ", label)
	get_tree().quit()

func _campaign(game) -> void:
	var campaign = game.get_node("Campaign")
	assert(campaign.atlas.visible and campaign.index == 0)
	campaign.atlas.close_map()
	_key(KEY_RIGHT)
	_key(KEY_RIGHT)
	await _frame()
	var path: String = campaign.save_path
	var saved := FileAccess.get_file_as_bytes(path)
	assert(campaign.stars == {0: 2} and not saved.is_empty())
	campaign.switch_to(1)
	await get_tree().scene_changed
	await _frame()
	game = get_tree().current_scene
	_key(KEY_DOWN)
	await _frame()
	assert(game.get_node("TestOffer").visible and game.game.outcome == "Hazard hit")
	_tap(TEST)
	await get_tree().scene_changed
	await _frame()
	game = get_tree().current_scene
	campaign = game.get_node("Campaign")
	assert(campaign.index == 2 and campaign.test_mode and not campaign.visible and not campaign.is_processing())
	assert(game.get_node("TestOffer").practice and campaign.save_path == "")
	_key(KEY_RIGHT)
	_key(KEY_RIGHT)
	await _frame()
	assert(game.game.outcome == "You win" and campaign.stars == {0: 2})
	_key(KEY_L)
	await get_tree().scene_changed
	await _frame()
	campaign = get_tree().current_scene.get_node("Campaign")
	assert(campaign.atlas.visible and campaign.index == 1 and not campaign.test_mode)
	assert(campaign.stars == {0: 2} and not campaign.is_unlocked(2))
	assert(FileAccess.get_file_as_bytes(path) == saved, "A preview cannot alter campaign progress")
