extends SceneTree

const City := preload("res://games/prototype/city.gd")
const Diorama := preload("res://games/prototype/diorama.gd")
const DT := 1.0 / 120

class Game:
	var seed_value := 0
	var edition := 0
	var target := 6
	var score := 0
	var points := 0
	var won := false
	var lost := false
	var hits := 0
	var avatar := Vector2.ZERO
	var goal := Vector2.ZERO
	var velocity := Vector2.ZERO
	var burst := Vector2.ZERO
	var burst_time := 0.0
	var cursor := Vector2.ZERO
	var charge := 1
	var drag := false
	var rules := {"complexity": 2}
	var time := 0.0
	func _collect(_point: Vector2) -> void:
		score += 1
		won = score == target
	func _hit() -> void:
		hits += 1

class CityView:
	extends Node2D
	var model: Diorama
	var touch_ui := true
	var accent := Color("78eedc")
	var deep := Color("243259")
	var detail := 2
	var backdrop := StyleBoxFlat.new()
	var font := ThemeDB.fallback_font
	var game := Game.new()
	var city := City.new()
	var frames := 0

	func _draw() -> void:
		if model:
			model.begin_frame()
		city.draw(self, game)
		if model:
			model.end_frame()
		frames += 1

func _init() -> void:
	_run.call_deferred()

func _run() -> void:
	for level in range(1, 6):
		for seed_value in [5, 194, 0, 7]:
			var game := Game.new()
			game.seed_value = seed_value
			game.target = 10
			game.rules = {"complexity": level}
			var city := City.new()
			city.setup(game)
			var dt: float = DT * {5: 1.0, 194: 1.24, 0: 0.68, 7: 1.74}[seed_value]
			var last_score_time := 0.0
			for i in 120 * 120:
				if game.won:
					break
				if i % 181 == 0:
					_check_frame(game, city)
				var before := game.score
				game.time += dt
				city.step(game, dt, city.autoplay(game))
				assert(game.time - last_score_time < 24)
				if game.score > before:
					last_score_time = game.time
				if i == 2999:
					assert(game.score > 0)
			if not game.won:
				print("stalled ", level, " ", seed_value, " ", city.pos, " ", city.route, " ", city.mission, " ", game.score)
			assert(game.won and game.hits == 0 and game.score == game.target)
			assert(city.lit.size() == game.target and city.funds >= 80)
		_job(level, City.TAXI)
		if level > 1:
			_job(level, City.RALLY)
	_garden()
	_collision()
	for modeled in [false, true]:
		await _render(modeled)
	print("PROTOTYPE_CITY_PASS")
	quit()

func _check_frame(game: Game, city: City) -> void:
	var row := {}
	var root_row := {&"score": 0, &"seed_value": 1, &"edition": 2}
	var data := [game.score, game.seed_value, game.edition]
	for prop in city.get_script().get_script_property_list():
		if prop.usage & PROPERTY_USAGE_SCRIPT_VARIABLE:
			row[prop.name] = data.size()
			var value = city.get(prop.name)
			assert(typeof(value) in [TYPE_INT, TYPE_BOOL, TYPE_FLOAT, TYPE_VECTOR2, TYPE_STRING, TYPE_ARRAY])
			if value is Array:
				assert(value.size() <= 64 and value.get_typed_builtin() in [TYPE_FLOAT, TYPE_VECTOR2])
			data.append(value)
	assert(City.valid_state(row, data, [root_row]))
	data[row.ride] = 50
	assert(not City.valid_state(row, data, [root_row]))
	data[row.ride] = city.ride
	data[row.route] = []
	assert(not City.valid_state(row, data, [root_row]))

func _job(level: int, kind: int) -> void:
	var game := Game.new()
	game.rules = {"complexity": level}
	var city := City.new()
	city.setup(game)
	assert(city.button(game, city.job_rect(kind).get_center()))
	assert(city.selected == kind)
	var boarded := false
	var rival := false
	for i in 4200:
		game.time += DT
		city.step(game, DT, city.autoplay(game))
		if i % 50 == 0:
			_check_frame(game, city)
		boarded = boarded or city.ride >= 0
		rival = rival or city.rival_leg > 0
		if game.score > 0:
			break
	if not game.score:
		print("blocked job ", level, " ", kind, " ", city.pos, " ", city.route, " ", city.mission)
	assert(game.score == 1 and city.mission == -1 and boarded and city.funds >= 12)
	if kind == City.RALLY:
		assert(rival == (level >= 3))
	if level >= 4:
		assert(city.bridge(city.rows / 2), "First job lights the central bridge")

func _drag(game: Game, city: City, at: Vector2) -> void:
	game.drag = true
	for i in 220:
		game.cursor = game.avatar + at - city.pos
		city.step(game, DT, Vector2.ZERO)
		if at.distance_to(city.pos) <= 11:
			break
	game.drag = false
	assert(at.distance_to(city.pos) < 14)

func _garden() -> void:
	var game := Game.new()
	game.rules = {"complexity": 5}
	var city := City.new()
	city.setup(game)
	var start := city.pos
	assert(not city.bridge(city.rows / 2))
	assert(not city._free(Vector2((city.cols / 2 + 0.5) * City.CELL.x, city.pos.y), true))
	assert(city._free(city.secret(0), false) and not city._free(city.secret(0), true))
	_drag(game, city, city.secret(0))
	assert(city.funds == 12 and game.charge == 2 and city.finds == 1)
	_drag(game, city, start)
	_drag(game, city, city.vehicles[0])
	assert(city.touch_action(game) == "Drive")
	city.button(game, City.ACTION.get_center())
	assert(city.ride == 0 and city.touch_action(game) == "Park")
	var parked := city.pos
	city.action(game)
	assert(city.ride == -1 and city.vehicles[0] == parked)
	_drag(game, city, city.secret(0))
	assert(city.funds == 12 and game.charge == 2, "Discoveries are collected once")
	_drag(game, city, city.garage())
	city.funds += 12
	assert(city.touch_action(game).begins_with("Tune"))
	city.action(game)
	assert(city.tune == 1 and city.funds == 6)

func _collision() -> void:
	var game := Game.new()
	game.rules = {"complexity": 5}
	var city := City.new()
	city.setup(game)
	city.ride = 0
	city.pos = city.traffic_at(0)
	city.vehicles[0] = city.pos
	game.velocity = Vector2.RIGHT * 220
	city.step(game, DT, Vector2.RIGHT)
	assert(game.hits == 1 and city.jolt > 0 and city.comfort == 2)
	assert(game.velocity.length() < 100 and city.traffic.size() == 11)

func _render(modeled: bool) -> void:
	var view := CityView.new()
	var city := view.city
	var game := view.game
	game.rules = {"complexity": 5}
	city.setup(game)
	root.add_child(view)
	if modeled:
		view.model = Diorama.new()
		view.add_child(view.model)
		view.model.setup(view.accent)
		view.model.set_resolution(Vector2i(720, 512))
	for i in 6:
		if i == 1:
			city.action(game)
		if i == 2:
			city.pos = city.vehicles[0]
			city.action(game)
		if i == 3:
			city.pos = city.map_size()
		if i == 4:
			city.pos = city.garage()
		if i == 5:
			view.touch_ui = false
			view.detail = 0
			city.pos = Vector2.ZERO
		city.step(game, DT, Vector2.ZERO)
		var frames := view.frames
		view.queue_redraw()
		await process_frame
		await process_frame
		assert(view.frames > frames)
		if modeled:
			assert(view.model.used >= 8 and view.model.used < 265 and view.model.paint.size() < 64)
	view.queue_free()
	await process_frame
