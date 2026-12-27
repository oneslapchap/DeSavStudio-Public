extends SceneTree

const Round := preload("res://games/prototype/round.gd")
const Timeline := preload("res://games/prototype/timeline.gd")
const Progress := preload("res://games/prototype/progress.gd")

func _init() -> void:
	var home := OS.get_environment("DESAV_SAVE_FIXTURE")
	if home.is_empty() or OS.get_environment("HOME") != home or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("The test profile must be inside the disposable home.")
		quit(1)
		return
	if not OS.is_debug_build():
		push_error("Use the Godot editor binary so the regression assertions run.")
		quit(1)
		return
	_race()
	_expedition()
	_city()
	_open_water()
	_preserved_courses()
	_legacy_water()
	_flight()
	_journey("harvest")
	_journey("switch")
	print("PROTOTYPE_SAVES_PASS")
	quit()

func _round(spec: Dictionary) -> Round:
	var game := Round.new(spec)
	game.slot = "saves-fixture/" + game.kind
	return game

func _advance(game: Round, timeline: Timeline) -> void:
	game.step(Round.STEP, game.race.autoplay(game))
	timeline.record(game)
	timeline.checkpoint(game)

func _stamp(game: Round) -> Array:
	return [game.elapsed, game.time, game.avatar, game.score, game.points, game.rng.state,
		game.race.distance, game.race.rivals[1].distance, game.trail.duplicate()]

func _race() -> void:
	var spec := {"seed": 73422, "edition": 1, "design": {"mechanic": "race", "pace": 3,
		"target": 6, "twist": "calm", "features": ["rewind", "highlights", "ghost"], "saveMode": "checkpoints"}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.begin()
	assert(not timeline.checkpoint(game, true) and not timeline.has_save(), "No checkpoint before a goal")
	for i in 121:
		_advance(game, timeline)
	var earlier := _stamp(game)
	for i in 360:
		_advance(game, timeline)
	var later := _stamp(game)
	assert(not game.race._path.is_empty() and not game.race._run.is_empty(), "Ghost recording starts for a fresh run")
	game.rng.randi()
	assert(timeline.rewind(game) and _stamp(game) == earlier, "Rewind restores three seconds, including RNG")
	for i in 360:
		_advance(game, timeline)
	assert(_stamp(game) == later and not timeline.rewind(game), "Same inputs reproduce the run, rewind spent")
	assert(game.score > 0 and timeline.has_save() and not timeline.checkpoint(game, true))
	var other := _round(spec)
	other.slot += "/other"
	timeline.setup(other)
	assert(not timeline.has_save(), "A second profile cannot see the checkpoint")

	game = _round(spec)
	timeline.setup(game)
	game.begin()
	game.lives = 1
	game._hit()
	assert(game.lost and timeline.resume(game) and not game.lost and game.score > 0)
	assert(timeline.used and game.race._path.is_empty() and game.race._checked_slot, "A resume cannot earn another rewind or set a ghost")
	for i in 3600:
		if game.won or game.lost:
			break
		_advance(game, timeline)
	assert(game.won and timeline.can_replay(game))
	var final := _stamp(game)
	assert(timeline.start_replay(game, Round.new(spec)) and timeline.duration > 2.9 and timeline.duration <= 3.00001)
	timeline.advance(0.7)
	var replay: Round = timeline.preview
	assert(replay != game and replay.race.distance < game.race.distance and replay.slot.is_empty())
	replay.race.rivals[1].distance += 500
	replay.trail.clear()
	replay.rng.randi()
	timeline.advance(3.1)
	assert(not timeline.playing and _stamp(game) == final and game.won, "Replay never mutates the final run")
	assert(timeline.discard_save() and not timeline.has_save())

func _preserved_courses() -> void:
	var first := {"gameId":"voyages", "seed":4717, "edition":0, "dimension":"3d",
		"design":{"mechanic":"sail","pace":3,"target":5,"twist":"drift","weather":"rain",
			"physics":"tide","theme":"reef","artStyle":"natural","accent":"#ffb346",
			"saveMode":"continuous","complexity":5,"title":"Grey Sky",
			"features":["highlights"],"challenges":[],"pitch":"Sail in a storm."}}
	var progress := Progress.new()
	progress.setup(first,false)
	assert(progress.slot()=="main" and progress.best()==0 and progress.name()=="Original")
	var game := Round.new(first)
	game.slot = "voyages/main"
	var timeline := Timeline.new()
	timeline.setup(game)
	game.action()
	for i in 240:
		game.step(Round.STEP,game.ocean.autoplay(game))
		timeline.record(game)
	assert(timeline.checkpoint(game,true))
	var saved_avatar := game.avatar
	var marks := game.ocean.marks.duplicate()
	for i in 16000:
		game.step(Round.STEP,game.ocean.autoplay(game))
		if game.won or game.lost:
			break
	assert(game.won)
	progress.finish(game)
	var expanded := first.duplicate(true)
	expanded.seed = 8275
	expanded.edition = 3
	expanded.design.target = 8
	expanded.design.weather = "breeze"
	expanded.design.pitch = "Follow a warm wind, or try the earlier squall."
	expanded.design.challenges = ["sprint"]
	expanded.design.features.append("rewind")
	expanded.previousCourses = [{"seed":4717, "edition":0, "pace":3, "target":5, "twist":"drift",
		"weather":"rain", "physics":"tide", "theme":"reef", "artStyle":"natural", "accent":"#ffb346"}]
	progress.setup(expanded,false)
	assert(progress.name()=="Voyage 2" and progress.best()==0 and progress.slot()=="course2")
	var fresh := Round.new(progress.select_mode(expanded))
	fresh.slot = "voyages/" + progress.slot()
	timeline.setup(fresh)
	assert(fresh.ocean.marks != marks and fresh.target==8 and not timeline.has_save())
	progress.selection = 1
	assert(progress.name()=="Voyage 1" and progress.best()==game.points and progress.slot()=="main")
	var revisit := Round.new(progress.select_mode(expanded))
	revisit.slot = "voyages/" + progress.slot()
	assert(revisit.ocean.marks==marks and revisit.target==5 and revisit.rules.weather=="rain")
	timeline.setup(revisit)
	assert(timeline.resume(revisit) and revisit.avatar==saved_avatar)
	assert(revisit.rules.features == ["highlights", "rewind"] and game.rules.features == ["highlights"])
	for property in ["target", "physics", "features", "rules", "complexity", "saveMode"]:
		var other := progress.select_mode(expanded)
		other.design[property] = {"target":8, "physics":"wind", "features":["inventory"],
			"rules":["momentum"], "complexity":4, "saveMode":"checkpoints"}[property]
		var changed := Round.new(other)
		changed.slot = revisit.slot
		timeline.setup(changed)
		assert(not timeline.has_save(), "Incompatible change: " + property)
	timeline.setup(revisit)
	assert(timeline.has_save())
	assert(timeline.discard_save())
	assert(expanded.design.weather=="breeze" and expanded.seed==8275 and expanded.edition==3)
	print("PROTOTYPE_COURSE_SAVE_PASS distinct scores, course geometry, checkpoint after expansion")

func _legacy_water() -> void:
	var spec := {"seed":312, "edition":0, "dimension":"3d", "design":{"mechanic":"sail",
		"pace":2, "target":7, "twist":"drift", "weather":"rain", "physics":"wind",
		"saveMode":"continuous", "pitch":"A storm approaches."}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.action()
	for i in 200:
		game.step(Round.STEP, game.ocean.autoplay(game))
	var key := JSON.stringify([game.slot, game.seed_value, game.edition, game.rules], "", true, true).sha256_text()
	var old_path := "user://run-" + key + ".sav"
	var save = timeline._save
	var header: PackedByteArray = save._header
	save._header = ("DSR1" + key).to_ascii_buffer() + header.slice(68)
	var bytes: PackedByteArray = save._encode(timeline._capture(game).data)
	var disk := FileAccess.open(old_path, FileAccess.WRITE)
	disk.store_buffer(bytes)
	disk.close()
	var copy := _round(spec)
	timeline.setup(copy)
	assert(timeline.has_save() and timeline.resume(copy))
	assert(copy.avatar == game.avatar and copy.rng.state == game.rng.state)
	assert(timeline._save._path != old_path and FileAccess.get_file_as_bytes(old_path) == bytes)
	var polish := spec.duplicate(true)
	polish.design.pitch = "The new map has two crossings."
	polish.design.features = ["highlights","rewind"]
	copy = _round(polish)
	timeline.setup(copy)
	assert(timeline.resume(copy) and copy.avatar == game.avatar)
	assert(timeline.discard_save())
	timeline.setup(_round(spec))
	assert(not timeline.has_save() and timeline.save_error == "")
	assert(FileAccess.get_file_as_bytes(old_path) == bytes, "Rollback retains the original run")
	assert(not timeline.resume(_round(spec)), "Cleared legacy checkpoints stay cleared")
	print("PROTOTYPE_LEGACY_SAVE_PASS validated copy, compatible polish, rollback, completion")

func _open_water() -> void:
	var spec := {"seed": 5441, "dimension": "3d", "edition": 1, "design": {"mechanic": "sail", "pace": 3,
		"target": 6, "twist": "pulse", "weather": "rain", "physics": "tide", "complexity": 5,
		"features": ["rewind", "highlights"], "saveMode": "continuous"}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.begin()
	var low := 4.0
	var high := -4.0
	for i in 2000:
		game.step(Round.STEP, game.ocean.autoplay(game))
		low = minf(low, game.ocean.lift)
		high = maxf(high, game.ocean.lift)
		timeline.record(game)
	assert(game.score >= 1 and high - low > 1.0 and timeline.can_rewind(game))
	assert(timeline.rewind(game))
	assert(timeline.checkpoint(game, true), "Continuous save at sea")
	var copy := _round(spec)
	timeline.setup(copy)
	assert(timeline.resume(copy))
	assert(copy.avatar == game.avatar and copy.ocean.marks == game.ocean.marks)
	assert(copy.ocean.lift == game.ocean.lift and copy.ocean.turn_rate == game.ocean.turn_rate)
	for i in 16000:
		game.step(Round.STEP, game.ocean.autoplay(game))
		copy.step(Round.STEP, copy.ocean.autoplay(copy))
		assert(copy.avatar == game.avatar and copy.ocean.pitch == game.ocean.pitch)
		if copy.lost or copy.won:
			break
	assert(copy.won and copy.points == game.points and copy.ocean.clean_gates >= 1)
	assert(timeline.discard_save())

func _flight() -> void:
	var spec := {"seed": 487, "dimension": "3d", "edition": 2, "design": {"mechanic": "glide", "pace": 4,
		"target": 9, "twist": "pulse", "weather": "breeze", "physics": "wind", "complexity": 5,
		"features": ["rewind","highlights"], "saveMode": "continuous"}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.action()
	for i in 1520:
		game.step(Round.STEP,game.flight.autoplay(game))
		timeline.record(game)
	assert(game.score >= 1 and game.flight.bank != 0 and not game.lost and not game.won)
	assert(timeline.rewind(game))
	assert(timeline.checkpoint(game,true))
	var resumed := _round(spec)
	timeline.setup(resumed)
	assert(timeline.resume(resumed))
	assert(resumed.avatar == game.avatar and resumed.velocity == game.velocity)
	assert(resumed.flight.bank == game.flight.bank and resumed.flight.bank_rate == game.flight.bank_rate)
	assert(resumed.flight.distance == game.flight.distance and resumed.flight.pitch == game.flight.pitch)
	assert(resumed.flight.gusts == game.flight.gusts and resumed.flight.gates == game.flight.gates)
	for i in 15000:
		game.step(Round.STEP,game.flight.autoplay(game))
		resumed.step(Round.STEP,resumed.flight.autoplay(resumed))
		assert(resumed.avatar == game.avatar and resumed.flight.distance == game.flight.distance)
		if resumed.won or resumed.lost:
			break
	assert(resumed.won and resumed.points == game.points and resumed.flight.clean_rings > 0)
	assert(timeline.discard_save())

func _journey(kind: String) -> void:
	var spec := {"seed": 456, "dimension": "3d", "edition": 2, "design": {"mechanic": kind, "pace": 4,
		"target": 10, "twist": "pulse", "weather": "breeze", "physics": "wind", "complexity": 5,
		"features": ["rewind","highlights"], "saveMode": "continuous"}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.action()
	var driver = game.dive if game.dive else game.parkour
	for i in 2460:
		game.step(Round.STEP,driver.autoplay(game))
		timeline.record(game)
		if i >= 720 and game.score >= 2:
			break
	assert(game.score >= 2 and not game.lost and not game.won)
	assert(timeline.rewind(game))
	if game.dive:
		game.dive.action(game)
	else:
		while not game.parkour.grounded:
			game.step(Round.STEP,driver.autoplay(game))
		game.parkour.action(game)
	assert(timeline.checkpoint(game,true),timeline.save_error)
	var resumed := _round(spec)
	timeline.setup(resumed)
	assert(timeline.resume(resumed))
	var copy = resumed.dive if resumed.dive else resumed.parkour
	assert(driver.marks == copy.marks)
	assert(resumed.avatar == game.avatar and resumed.velocity == game.velocity)
	for i in 15000:
		game.step(Round.STEP,driver.autoplay(game))
		resumed.step(Round.STEP,copy.autoplay(resumed))
		assert(resumed.avatar == game.avatar and resumed.velocity == game.velocity and resumed.points == game.points)
		if game.dive:
			assert(copy.pearls_taken == driver.pearls_taken and copy.altitude == driver.altitude)
		else:
			assert(copy.distance == driver.distance and copy.grounded == driver.grounded)
		if resumed.won or resumed.lost:
			break
	assert(resumed.won and game.won)
	assert(timeline.discard_save())

func _city() -> void:
	var spec := {"seed": 24689, "edition": 2, "design": {"mechanic": "city", "pace": 3,
		"target": 5, "twist": "pulse", "complexity": 5, "features": ["rewind"], "saveMode": "continuous"}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.begin()
	for i in 4200:
		game.step(Round.STEP, game.city.autoplay(game))
		if game.score >= 1 and game.city.mission >= 0:
			break
	assert(game.score == 1 and game.city.city_level == 5)
	assert(timeline.checkpoint(game, true), "Continuous save during a multi-stop city job")
	var copy := _round(spec)
	timeline.setup(copy)
	assert(timeline.resume(copy))
	assert(copy.city.pos == game.city.pos and copy.city.route == game.city.route)
	assert(copy.city.funds == game.city.funds and copy.city.flags == game.city.flags)
	for i in 14400:
		copy.step(Round.STEP, copy.city.autoplay(copy))
		if copy.lost or copy.won:
			break
	assert(copy.won and copy.city.lit.size() == 5)
	assert(timeline.discard_save())

func _expedition() -> void:
	var spec := {"seed": 73422, "edition": 1, "design": {"mechanic": "expedition", "pace": 3,
		"target": 10, "twist": "calm", "surface": "water", "saveMode": "continuous",
		"activities": ["run", "sail", "swim", "fight", "rescue", "gather"],
		"features": ["terrain", "vehicles", "tides", "boss", "bank", "companion", "rival"],
		"cues": [{"name": "Lead", "species": "birds", "behavior": "guide", "count": 12,
			"cohesion": 5, "separation": 7, "agility": 6}]}}
	var game := _round(spec)
	var timeline := Timeline.new()
	timeline.setup(game)
	game.begin()
	for i in 1200:
		game.step(Round.STEP, Vector2.ZERO)
		assert(timeline.checkpoint(game) == (i == 1199), "Automatic save at exactly ten seconds")
	var voyage := game.expedition.voyage
	voyage.helm = voyage.ships[1]
	voyage.helm.captured = true
	voyage.boss.health = 3
	game.expedition.stops.remove_at(1)
	game.encounters.banked = 90
	game.encounters.role = Round.Encounters.Role.GUARD
	var flock := game.flock.positions.duplicate()
	assert(timeline.checkpoint(game, true), "Continuous pause save")
	var copy := _round(spec)
	timeline.setup(copy)
	assert(timeline.resume(copy))
	var restored := copy.expedition.voyage
	assert(restored.helm == restored.ships[1] and restored.helm != voyage.helm and restored.helm.captured)
	assert(copy.expedition.crabs.has(restored.boss) and restored.boss.health == 3)
	assert(copy.expedition.stops.size() == game.expedition.stops.size() and copy.flock.positions == flock)
	assert(copy.encounters.banked == 90 and copy.encounters.role == Round.Encounters.Role.GUARD)

	# Corrupt only the fixture file. Even a fresh session must preserve it.
	var path := timeline._save._path
	var damaged := FileAccess.get_file_as_bytes(path)
	damaged[-1] ^= 1
	var file := FileAccess.open(path, FileAccess.WRITE)
	file.store_buffer(damaged)
	file.close()
	copy = _round(spec)
	timeline.setup(copy)
	assert(not timeline.has_save() and not timeline.resume(copy) and timeline.save_error != "")
	copy.begin()
	assert(not timeline.checkpoint(copy, true) and not timeline.discard_save())
	assert(FileAccess.get_file_as_bytes(path) == damaged)
