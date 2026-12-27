extends SceneTree

const Workshop := preload("res://games/prototype/workshop.gd")
const Diorama := preload("res://games/prototype/diorama.gd")
const DT := 1.0 / 120

class Game:
	var seed_value := 0
	var edition := 0
	var target := 6
	var score := 0
	var won := false
	var lost := false
	var hits := 0
	var avatar := Vector2.ZERO
	var goal := Vector2.ZERO
	var time := 0.0
	func _collect(_point: Vector2) -> void:
		score += 1
		won = score == target
	func _hit() -> void:
		hits += 1

class BenchView:
	extends Node2D
	var model: Diorama
	var touch_ui := true
	var accent := Color("78eedc")
	var backdrop := StyleBoxFlat.new()
	var font := ThemeDB.fallback_font
	var game := Game.new()
	var bench := Workshop.new()
	var frames := 0

	func _draw() -> void:
		if model:
			model.begin_frame()
		bench.draw(self, game)
		if model:
			model.end_frame()
		frames += 1

	func tap_choice(id: int) -> void:
		bench.press(game, bench.card(id).get_center())
		bench.press(game, Workshop.CONFIRM.get_center())

	func tap_slot(id: int) -> void:
		bench.press(game, Workshop.BAYS[id].get_center())

func _init() -> void:
	_run.call_deferred()

func _run() -> void:
	for seed_value in 4:
		for target in range(3, 11):
			var game := Game.new()
			game.seed_value = seed_value
			game.target = target
			var bench := Workshop.new()
			bench.setup(game)
			assert(bench._plan.size() == 7)
			for i in 2400:
				if game.won:
					break
				if i % 60 == 0:
					_check_frame(game, bench)
				bench.step(game, DT, bench.autoplay(game))
			assert(game.won and game.hits == 0 and game.score == target)
			assert(bench.passed and bench.trace.size() <= 48)
			assert(bench.job == (1 if target > 7 else 0))
	for modeled in [false, true]:
		await _play_by_touch(modeled)
	print("PROTOTYPE_WORKSHOP_PASS")
	quit()

func _check_frame(game: Game, bench: Workshop) -> void:
	var row := {}
	var root_row := {&"score": 0, &"target": 1, &"seed_value": 2, &"edition": 3}
	var data := [game.score, game.target, game.seed_value, game.edition]
	for prop in bench.get_script().get_script_property_list():
		if prop.usage & PROPERTY_USAGE_SCRIPT_VARIABLE:
			row[prop.name] = data.size()
			var value = bench.get(prop.name)
			assert(typeof(value) in [TYPE_INT, TYPE_BOOL, TYPE_FLOAT, TYPE_VECTOR2, TYPE_STRING, TYPE_ARRAY])
			if value is Array:
				assert(value.size() <= 64 and value.get_typed_builtin() in [TYPE_INT, TYPE_VECTOR2])
			data.append(value)
	assert(Workshop.valid_state(row, data, [root_row]))
	data[0] += 1
	assert(not Workshop.valid_state(row, data, [root_row]))
	data[0] -= 1
	data[row.parts] = []
	assert(not Workshop.valid_state(row, data, [root_row]))

func _render(view: BenchView) -> void:
	var count := view.frames
	view.queue_redraw()
	await process_frame
	await process_frame
	assert(view.frames > count)
	if view.model:
		assert(view.model.used >= 4 and view.model.used < 128)
		assert(view.model.paint.size() < 24)

func _play_by_touch(modeled: bool) -> void:
	var view := BenchView.new()
	var game := view.game
	var bench := view.bench
	game.target = 7
	bench.setup(game)
	root.add_child(view)
	if modeled:
		view.model = Diorama.new()
		view.add_child(view.model)
		view.model.setup(view.accent)
		view.model.set_resolution(Vector2i(720, 512))
	await _render(view)
	view.tap_choice(0) # Board with A socket and M4 memory.
	view.tap_choice(2) # Incompatible CPU.
	assert(game.hits == 1 and game.score == 1 and bench.parts[Workshop.CPU] == -1)
	view.tap_choice(1)
	view.tap_choice(3) # Incompatible memory.
	assert(game.hits == 2 and game.score == 2)
	view.tap_choice(1)
	view.tap_slot(Workshop.BOARD)
	view.tap_choice(3)
	assert(bench.parts[Workshop.CPU] == -1 and bench.parts[Workshop.RAM] == -1)
	assert(bench.price(bench.parts) == 97 and game.score == 3)
	_check_frame(game, bench)
	view.tap_slot(Workshop.BOARD)
	view.tap_choice(0)
	view.tap_choice(1)
	view.tap_choice(1)
	assert(game.score == 3, "Swaps never farm progress")
	view.tap_choice(3)
	view.tap_choice(3)
	view.tap_choice(3)
	assert(game.hits == 3 and game.score == 5 and bench.notice.contains("budget"))
	view.tap_slot(Workshop.GPU)
	view.tap_choice(2)
	view.tap_slot(Workshop.PSU)
	view.tap_choice(0)
	view.tap_choice(2)
	assert(game.score == 6 and bench.bay_index == Workshop.TUNE)
	view.tap_choice(2) # Overload the small power supply.
	assert(bench.testing)
	view.tap_slot(Workshop.RAM)
	view.tap_choice(0)
	assert(bench.bay_index == Workshop.TUNE and bench.pick == 2, "Benchmark locks inputs")
	for i in 400:
		bench.step(game, DT, Vector2.ZERO)
	assert(game.hits == 4 and bench.notice.contains("overload") and not game.won)
	view.tap_slot(Workshop.PSU)
	view.tap_choice(2)
	view.tap_slot(Workshop.COOLER)
	view.tap_choice(0)
	view.tap_choice(2)
	for i in 400:
		bench.step(game, DT, Vector2.ZERO)
	assert(game.hits == 5 and bench.notice.contains("hot") and not game.won)
	view.tap_slot(Workshop.COOLER)
	view.tap_choice(2)
	view.touch_ui = false
	await _render(view)
	var turbo := bench.metrics(bench.preview(2))
	var eco := bench.metrics(bench.preview(0))
	assert(turbo[Workshop.WATTS] > eco[Workshop.WATTS] and turbo[Workshop.FPS] > eco[Workshop.FPS])
	bench.step(game, DT, Vector2.LEFT)
	assert(bench.pick == 1)
	view.tap_choice(2)
	for i in 175:
		bench.step(game, DT, Vector2.ZERO)
	assert(bench.testing and bench.trace.size() > 15)
	_check_frame(game, bench)
	await _render(view)
	for i in 230:
		bench.step(game, DT, Vector2.ZERO)
	assert(bench.passed and not game.won and bench.live == turbo)
	_check_frame(game, bench)
	await _render(view)
	bench.press(game, Workshop.CONFIRM.get_center())
	assert(game.won and game.score == 7)
	view.queue_free()
	await process_frame
