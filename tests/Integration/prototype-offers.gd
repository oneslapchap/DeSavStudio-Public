extends SceneTree

const Preview := preload("res://shared/offer_preview.gd")
const Round := preload("res://games/prototype/round.gd")
const Progress := preload("res://games/prototype/progress.gd")
const Timeline := preload("res://games/prototype/timeline.gd")

# Real round, challenge and checkpoint objects with a local input/draw host.
class Fixture:
	var spec := {"gameId": "preview", "seed": 909, "edition": 0, "design": {
		"mechanic": "orbit", "pace": 3, "target": 3, "twist": "calm", "features": ["highlights"]}}
	var game: Round
	var progress := Progress.new()
	var timeline := Timeline.new()
	var offers := Preview.new()
	var labels: Array[String] = []
	var test_mode := false
	var touch_ui := false
	var resume_offer := false
	var paused := false
	var reading := false
	var packing := false

	func _init(mode: String, allowed := true, next := false) -> void:
		spec.design.monetization = mode
		if next:
			spec.design.challenges = ["storm"]
		progress.setup(spec, true)
		offers.setup(spec.design, allowed)
		start(false)

	func start(fresh := true) -> void:
		game = Round.new(progress.select_mode(spec))
		game.slot = "offer/" + progress.choices[progress.selection]
		timeline.setup(game)
		offers.new_round(game, fresh)

	func next_round() -> void:
		progress.selection += 1
		start(false)

	func finish(win: bool) -> void:
		game.begin()
		if win:
			for i in game.target:
				game._collect(game.avatar)
		else:
			game.lives = 1
			game._hit()
		progress.finish(game)
		offers.update(self, 0.02)

	func press(yes: bool) -> void:
		var event := InputEventScreenTouch.new()
		event.pressed = true
		event.position = offers._button(Preview.MOBILE if touch_ui else Preview.DESKTOP, yes).get_center()
		assert(offers.handle(self, event))

	func key(code: Key) -> bool:
		var event := InputEventKey.new()
		event.keycode = code
		event.pressed = true
		return offers.handle(self, event)

	func tick(steps: int) -> void:
		for i in steps:
			offers.update(self, 0.1)

	func panel(rect: Rect2, _color: Color, _corner := 12) -> void:
		assert(Rect2(0, 0, 900, 640).encloses(rect))

	func label(title: String, _x, _y, _width, _size, _color, _center := false) -> void:
		labels.append(title)

func _init() -> void:
	var home := OS.get_environment("DESAV_OFFER_FIXTURE")
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("Run the editor binary with a disposable profile.")
		quit(1)
		return
	if not OS.get_cmdline_user_args().is_empty():
		assert(Fixture.new("rewarded").offers.mode == "off", "Self-tests and replay never show offers")
	else:
		_policy()
		_reward()
		_upgrade()
		_skip()
		_interstitial()
	print("OFFER_FIXTURE_PASS")
	quit()

func _policy() -> void:
	var baseline := Preview.new()
	baseline.setup({}, true)
	assert(baseline.mode == "off")
	assert(Fixture.new("off").offers.mode == "off")
	assert(Fixture.new("live").offers.mode == "off")
	assert(Fixture.new("rewarded", false).offers.mode == "off")
	for mode in ["rewarded", "upgrade", "skip", "interstitial"]:
		var ui := Fixture.new(mode)
		ui.game.begin()
		ui.tick(60)
		assert(ui.offers.state == Preview.State.HIDDEN and not ui.key(KEY_Y))
		ui.finish(mode != "skip")
		for touch in [false, true]:
			ui.labels.clear()
			ui.touch_ui = touch
			ui.offers.draw(ui)
			assert(ui.labels[0].begins_with("Test") and ("·  Y" in "".join(ui.labels)) != touch)
		ui.press(false)
		ui.tick(30)
		assert(ui.offers.state == Preview.State.HIDDEN)
		ui.start()
		assert(ui.game.charge == 1 and not ui.game.shield)

func _reward() -> void:
	var ui := Fixture.new("rewarded")
	ui.spec.design.saveMode = "continuous"
	ui.start()
	ui.game.begin()
	assert(ui.timeline.checkpoint(ui.game, true))
	var path := ui.timeline._save._path
	var before := FileAccess.get_file_as_bytes(path)
	ui.finish(false)
	ui.touch_ui = true
	ui.press(true)
	ui.tick(19)
	assert(ui.offers.state == Preview.State.CLIP)
	ui.tick(2)
	assert(ui.offers.state == Preview.State.GRANTED and ui.game.charge == 1)
	assert(FileAccess.get_file_as_bytes(path) == before)
	ui.start(false)
	assert(ui.timeline.resume(ui.game) and ui.game.charge == 1)
	ui.offers.new_round(ui.game, false)
	ui.start()
	assert(ui.game.charge == 2)
	ui.offers.new_round(ui.game, true)
	assert(ui.game.charge == 2 and ui.timeline.discard_save())
	ui.start()
	assert(ui.game.charge == 1)
	for reason in ["focus", "decline", "normal restart", "replay"]:
		ui = Fixture.new("rewarded")
		ui.finish(true)
		ui.press(true)
		ui.tick(10)
		match reason:
			"focus": ui.offers.interrupt()
			"decline": ui.press(false)
			"normal restart": assert(not ui.key(KEY_R))
			"replay": ui.timeline.playing = true
		ui.tick(22)
		ui.start()
		assert(ui.game.charge == 1)

func _upgrade() -> void:
	var ui := Fixture.new("upgrade")
	ui.finish(false)
	assert(ui.key(KEY_Y) and ui.offers.state == Preview.State.CONFIRM)
	assert(ui.key(KEY_ESCAPE))
	ui.start()
	assert(not ui.game.shield)
	ui.finish(false)
	assert(ui.key(KEY_Y) and ui.key(KEY_Y) and not ui.game.shield)
	ui.start()
	assert(ui.game.shield)
	ui.game._hit()
	assert(not ui.game.shield and ui.game.lives == ui.game.max_lives)
	ui.start()
	assert(not ui.game.shield)

func _skip() -> void:
	var ui := Fixture.new("skip", true, true)
	ui.finish(true)
	assert(ui.offers.state == Preview.State.HIDDEN)
	ui.start()
	ui.finish(false)
	var state := ui.progress.state.duplicate(true)
	ui.press(true)
	assert(ui.progress.selection == 1 and not ui.game.started and ui.progress.state == state)
	# A winning profile can unlock Starlight. Exercise the no-challenge
	# fallback with a separate fresh profile that has never won.
	ui = Fixture.new("skip")
	ui.finish(false)
	state = ui.progress.state.duplicate(true)
	ui.press(true)
	ui.start()
	assert(ui.game.charge == 3 and ui.progress.state == state)

func _interstitial() -> void:
	var ui := Fixture.new("interstitial")
	ui.finish(false)
	assert(ui.offers.state == Preview.State.HIDDEN)
	ui.start()
	ui.finish(true)
	ui.press(true)
	assert(ui.offers.state == Preview.State.CARD)
	ui.press(false)
	ui.start()
	ui.finish(true)
	assert(ui.offers.state == Preview.State.HIDDEN, "Cooldown")
	ui.start()
	ui.tick(1810)
	ui.finish(true)
	ui.press(true)
	ui.tick(30)
	assert(ui.offers.state == Preview.State.HIDDEN)
	ui.start()
	ui.tick(1810)
	ui.finish(true)
	assert(ui.offers.state == Preview.State.HIDDEN, "Session cap")
