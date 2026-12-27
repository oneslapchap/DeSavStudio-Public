extends SceneTree

# Exercise real controls and rendering budgets under each manifest profile in a
# disposable editor. This does not claim to emulate a browser or its filesystem.
const Main := preload("res://games/prototype/main.gd")
const Original := preload("res://games/original/main.gd")
const SPEC := {"gameId":"platform", "seed":4717, "dimension":"2d",
	"design":{"genre":"Adventure", "title":"Pearl Bay", "pitch":"Bring the pearls home.",
		"mechanic":"expedition", "theme":"reef", "twist":"calm", "avatar":"bot", "pace":3,
		"target":6, "accent":"#ffdd77", "activities":["run", "gather", "fly"], "challenges":["storm"]}}
const BOARD := {"gameId":"original-platform", "seed":36,
	"design":{"title":"Path", "theme":"reef", "hero":"fox", "goal":"escape", "movement":"walk",
		"moves":10, "board":["#######", "#@...E#", "#.....#", "#######"]}}

func _init() -> void:
	var home := OS.get_environment("DESAV_PLATFORM_FIXTURE")
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("Run the editor binary with a disposable profile.")
		quit(1)
		return
	_run.call_deferred()

func _store(spec: Dictionary, platform: String, edition: int) -> void:
	if not platform.is_empty():
		spec.platform = platform
	spec.edition = edition
	var file := FileAccess.open("user://target.json", FileAccess.WRITE)
	file.store_string(JSON.stringify(spec))
	file.close()

func _scene(platform: String, edition: int, kind := "expedition", dimension := "2d") -> Main:
	var spec := SPEC.duplicate(true)
	spec.design.mechanic = kind
	spec.dimension = dimension
	_store(spec, platform, edition)
	var ui := Main.new()
	ui.touch_ui = true
	root.add_child(ui)
	ui.set_process(false)
	return ui

func _key(ui, code: Key, ctrl := false, down := true) -> void:
	var event := InputEventKey.new()
	event.keycode = code
	event.pressed = down
	event.ctrl_pressed = ctrl
	ui._input(event)
	assert(event.keycode == code)

func _click(ui, at: Vector2, down: bool) -> void:
	var event := InputEventMouseButton.new()
	event.button_index = MOUSE_BUTTON_LEFT
	event.position = at + ui.position
	event.pressed = down
	ui._input(event)

func _touch(ui, at: Vector2, down: bool) -> void:
	var event := InputEventScreenTouch.new()
	event.index = 0
	event.position = at + ui.position
	event.pressed = down
	ui._input(event)

func _run() -> void:
	root.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_EXPAND
	root.size = Vector2i(1280,720)
	await process_frame
	var ui := _scene("web", 3)
	assert(not ui.touch_ui and ui.position.x > 60)
	assert(ui.stage.detail == 0 and "G flies" in ui.controls())
	for i in 600:
		ui.stage.sample_frame(1.0 / 60)
	assert(ui.stage.detail == 0)
	_key(ui, KEY_T)
	assert(ui.progress.selection == 1 and ui.stage.detail == 0)
	_key(ui, KEY_G)
	assert(ui.game.flying)
	_key(ui, KEY_R, true)
	assert(ui.game.flying)
	_key(ui, KEY_R)
	assert(not ui.game.started)
	_touch(ui, Vector2(220,310), true)
	assert(ui.touch_ui and ui.stage.touch_ui and ui.game.drag)
	# Pointer motion during a finger drag must not steal it on hybrid devices.
	ui._input(InputEventMouseMotion.new())
	assert(ui.touch_ui and ui.game.drag)
	_touch(ui, Vector2(220,310), false)
	var emulated := InputEventMouseMotion.new()
	emulated.device = InputEvent.DEVICE_ID_EMULATION
	ui._input(emulated)
	assert(ui.touch_ui)
	ui._input(InputEventMouseMotion.new())
	assert(not ui.touch_ui and not ui.stage.touch_ui)
	_key(ui, KEY_D)
	assert(not ui.touch_ui and ui.axes.x == 1)
	_key(ui, KEY_D, false, false)
	assert(ui.axes.x == 0)
	ui.queue_free()
	await process_frame
	for kind in Main.HOW:
		ui = _scene("web", 0, kind)
		var hint := ui.controls()
		assert(not hint.is_empty() and "Space" not in hint and "Tab" not in hint and "→" not in hint)
		if kind == "sling":
			_click(ui, Vector2(242,320), true)
			assert(ui.game.drag and ui.game.started)
			_click(ui, Vector2(185,390), false)
			assert(not ui.game.drag)
		ui.queue_free()
		await process_frame
	ui = _scene("web", 0, "race", "3d")
	assert(ui.stage.perspective.level == 0 and ui.stage.perspective.viewport.msaa_3d == Viewport.MSAA_DISABLED)
	_key(ui, KEY_W)
	_key(ui, KEY_J)
	assert(ui.stage.perspective and ui.game.started and ui.game.race.boosting > 0)
	ui.queue_free()
	await process_frame
	ui = _scene("web", 1, "orbit", "3d")
	assert(ui.stage.model and ui.stage.detail == 0)
	ui.progress.state.starlight_unlocked = true
	assert("Press T" in ui._progress_hint())
	ui.queue_free()
	await process_frame
	for edition in [0,1]:
		ui = _scene("desktop", edition, "orbit")
		assert(not ui.touch_ui and ui.stage.max_detail == 1 + edition)
		for i in 60:
			ui.stage.sample_frame(1.0 / 30)
		assert(ui.stage.detail == edition)
		for i in 600:
			ui.stage.sample_frame(1.0 / 60)
		assert(ui.stage.detail == 1 + edition)
		assert("Space" in ui.controls())
		_key(ui, KEY_SPACE)
		assert(ui.game.started)
		ui.queue_free()
		await process_frame
	ui = _scene("", 0, "race")
	assert(ui.touch_ui and ui.stage.touch_ui and "Space" not in ui.controls())
	ui.queue_free()
	await process_frame

	root.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_KEEP
	for dimension in ["2d","3d"]:
		for profile in [["web", 1, 1.0], ["desktop", 0, 1.5], ["desktop", 1, 2.0], ["", 0, 2.0]]:
			var spec := BOARD.duplicate(true)
			spec.dimension = dimension
			_store(spec, profile[0], profile[1])
			var puzzle := Original.new()
			root.add_child(puzzle)
			await process_frame
			assert(puzzle.render_scale == profile[2])
			if dimension == "3d":
				assert(puzzle.board.screen.size == Vector2i(Vector2(puzzle.board.FRAME) * puzzle.render_scale))
				assert(puzzle.board.dust.size() == (8 if profile[0] == "web" else 18 if profile[1] > 0 else 0))
			else:
				assert(puzzle.board._art.hero.get_width() == 64 * puzzle.render_scale)
			var at: Vector2 = puzzle.board.player_position() + Vector2(42,0)
			assert(at.is_finite())
			_click(puzzle, at, true)
			_click(puzzle, at, false)
			if profile[0] == "":
				assert(puzzle.game.moves == 0)
			else:
				assert(puzzle.game.moves == 1 and "click" in puzzle.control_hint())
				_key(puzzle, KEY_R, true)
				assert(puzzle.game.moves == 1)
				_touch(puzzle, at, true)
				_touch(puzzle, at + Vector2(70,0), false)
				assert(puzzle.game.moves == 2 and "Swipe" in puzzle.control_hint())
				_key(puzzle, KEY_D)
				assert(puzzle.game.moves == 3 and not puzzle.touch_ui)
			puzzle.queue_free()
			await process_frame
	print("PLATFORMS_PASS")
	quit()
