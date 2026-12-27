extends SceneTree

const Duel := preload("res://games/prototype/duel.gd")
const Round := preload("res://games/prototype/round.gd")
const Stage := preload("res://games/prototype/view.gd")
const Tester := preload("res://games/prototype/playtester.gd")
const Timeline := preload("res://games/prototype/timeline.gd")
const Progress := preload("res://games/prototype/progress.gd")
const SPEC := {"gameId": "duel-test", "seed": 25, "edition": 0, "dimension": "2d",
	"design": {"genre": "Arena", "title": "The Bellworks", "pitch": "Face the keeper.",
		"mechanic": "duel", "theme": "dusk", "twist": "pulse", "avatar": "comet", "pace": 4,
		"target": 7, "accent": "#66eaf4", "power": "guard", "rules": ["overtime", "combo"],
		"features": ["rewind", "highlights"], "saveMode": "scores",
		"challenges": ["sprint", "endurance", "storm", "expert", "relax", "moonlight"]}}

func _init() -> void:
	_run.call_deferred()

func _run() -> void:
	_player()
	_challenges()
	for dimension in ["2d", "3d"]:
		var spec := SPEC.duplicate(true)
		spec.dimension = dimension
		var stage := Stage.new()
		root.add_child(stage)
		stage.setup(spec)
		var game := Round.new(spec)
		var timeline := Timeline.new()
		timeline.setup(game)
		game.begin()
		var counters := 0
		var best := 0
		var phase := false
		var ranged := false
		var links := false
		var last_move := -1
		for i in 4800:
			if game.ready():
				game.activate()
			game.step(Round.STEP, game.duel.autoplay(game))
			timeline.record(game)
			var arena := game.duel
			phase = phase or arena.foes[0].phase_two
			ranged = ranged or arena.foes[1].speed != 0
			links = links or arena.air_hits > 0
			best = maxi(best, arena.rank_index())
			if arena.move == Duel.COUNTER and last_move != arena.move:
				counters += 1
			last_move = arena.move
			if i % 76 == 0:
				stage.refresh(game, false)
				await process_frame
				await process_frame
				assert(stage.rendered())
				if stage.model:
					assert(stage.model.used >= 20 and stage.model.pool.size() <= 130 and stage.model.paint.size() <= 50)
			if game.won or game.lost:
				break
		assert(game.won and game.score == game.target and phase, "Both phases of the final keeper")
		assert(links and ranged and counters > 0 and best == 4, "Aerial links, shots, perfect counter and top style rank")
		assert(timeline.start_replay(game, Round.new(spec)))
		timeline.advance(0.7)
		assert(timeline.preview.duel != game.duel and timeline.preview.duel.foes.size() == 2)
		timeline.stop_replay()
		stage.queue_free()
		await process_frame
	print("PROTOTYPE_DUEL_PASS")
	quit()

func _player() -> void:
	var game := Round.new(SPEC)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.begin()
	var ward := game.duel.foes[0]
	for i in 120:
		if game.avatar.distance_to(ward.at) < 88:
			break
		game.step(Round.STEP, Vector2.RIGHT)
	game.action()
	for i in 13:
		game.step(Round.STEP, Vector2.ZERO)
	assert(ward.hp == ward.max_hp and ward.plates_left == 2, "A frontal blade hit meets armor")
	game.duel.switch_weapon(game)
	for i in 12:
		game.step(Round.STEP, Vector2.ZERO)
	game.action()
	for i in 22:
		game.step(Round.STEP, Vector2.ZERO)
	assert(ward.plates_left == 0 and ward.hp < ward.max_hp, "The hammer opens the guard")
	timeline.record(game)
	var before := timeline._capture(game).data
	for i in 240:
		game.step(Round.STEP, Vector2.ZERO)
		timeline.record(game)
	assert(timeline.rewind(game) and timeline._capture(game).data == before)
	for i in 3600:
		game.step(Round.STEP, Vector2.ZERO)
		if game.lost:
			break
	assert(game.lost, "Standing still leaves Nima vulnerable")
	var restart := Round.new(SPEC)
	assert(restart.duel.weapon == Duel.BLADE and restart.duel.foes[0].plates_left == 3 and restart.score == 0)

func _challenges() -> void:
	var progress := Progress.new()
	progress.setup(SPEC, true)
	progress.choices.append("starlight")
	for i in progress.choices.size():
		progress.selection = i
		var result := Tester.new().play(progress.select_mode(SPEC))
		assert(result.won and result.score == result.target, "Bot could not finish " + progress.name())
