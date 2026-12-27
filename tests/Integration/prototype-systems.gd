extends SceneTree

const Main := preload("res://games/prototype/main.gd")
const Round := preload("res://games/prototype/round.gd")
const Inventory := preload("res://games/prototype/inventory.gd")
const SPEC := {"gameId": "systems", "seed": 4717, "edition": 1, "dimension": "2d",
	"design": {"genre": "Adventure", "title": "Pearl Bay", "pitch": "Bring the pearls home.",
		"mechanic": "expedition", "theme": "reef", "twist": "calm", "avatar": "bot", "pace": 3,
		"target": 6, "accent": "#ffdd77", "activities": ["run", "swim", "sail", "gather", "rescue"],
		"features": ["rewind", "highlights", "inventory", "liquid"], "saveMode": "continuous"}}

func _init() -> void:
	var home := OS.get_environment("DESAV_SYSTEMS_FIXTURE")
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("Run the editor binary with a disposable profile.")
		quit(1)
		return
	_run.call_deferred()

func _run() -> void:
	_systems()
	_patrols()
	_routes()
	for dimension in ["2d", "3d"]:
		var spec := SPEC.duplicate(true)
		spec.dimension = dimension
		spec.design.encounters = ["scout", "smuggler", "warden", "decoy"]
		spec.gameId += dimension
		var file := FileAccess.open("user://fixture.json", FileAccess.WRITE)
		file.store_string(JSON.stringify(spec))
		file.close()
		var ui := Main.new()
		root.add_child(ui)
		ui.set_process(false)
		ui._stroke(KEY_SPACE)
		var pack := ui.game.expedition.inventory
		ui.game.avatar = pack.chest_sites[0]
		ui.game.step(Round.STEP, Vector2.ZERO)
		ui.game.avatar = ui.game.expedition.fruit[0]
		ui.game.step(Round.STEP, Vector2.ZERO)
		if dimension == "3d":
			# The full-width view puts inventory in the pause menu.
			ui._tap(Main.TouchControls.HEADER.get_center())
			assert(ui.paused)
			var pack_index := ui.touch._menu(ui).find("Pack")
			assert(pack_index >= 0)
			ui._tap(ui.touch.menu_rect(pack_index).get_center())
		else:
			ui._tap(Inventory.BUTTON.get_center())
		assert(ui.packing and not ui.game.drag)
		var elapsed := ui.game.elapsed
		ui._process(0.1)
		assert(ui.game.elapsed == elapsed, "Opening the pack pauses the world")
		await process_frame
		await process_frame
		assert(ui.stage.rendered())
		ui._tap(pack._card(Inventory.Item.VEST).get_center())
		assert(pack.gear_levels[Inventory.Item.VEST] == 2 and pack.shells == 0)
		ui.game.lives -= 1
		ui._stroke(KEY_5)
		assert(ui.game.lives == ui.game.max_lives and pack.tonics == 0)
		ui._stroke(KEY_ESCAPE)
		if dimension == "3d":
			assert(ui.paused and not ui.packing)
			ui._tap(ui.touch.menu_rect(0).get_center())
		assert(not ui.packing and not ui.paused)
		ui._stroke(KEY_I)
		ui._tap(Inventory.CLOSE.get_center())
		assert(not ui.packing and ui.timeline.has_save())
		ui.queue_free()
		await process_frame
	print("PROTOTYPE_SYSTEMS_PASS")
	quit()

func _systems() -> void:
	var game := Round.new(SPEC)
	game.slot = "system-test"
	var timeline := Main.Timeline.new()
	timeline.setup(game)
	game.begin()
	var world := game.expedition
	var pack := world.inventory
	var water := world.liquid
	assert(not pack.use(game, 0), "Cannot equip a locked item")
	for i in pack.chest_sites.size():
		game.avatar = pack.chest_sites[i]
		game.step(Round.STEP, Vector2.ZERO)
	assert(pack.opened == 63)
	var shells := pack.shells
	game.step(Round.STEP, Vector2.ZERO)
	assert(pack.shells == shells, "Chests cannot be farmed")
	game._hit()
	var plates := pack.plates
	assert(game.lives == game.max_lives and pack.use(game, Inventory.Item.BOOTS) and pack.speed() > 1)
	assert(pack.use(game, Inventory.Item.VEST) and pack.plates == plates)
	for id in [Inventory.Item.MAGNET, Inventory.Item.BELL]:
		if pack.charm != id:
			assert(pack.use(game, id))
		if id == Inventory.Item.MAGNET:
			assert(pack.reach() > 0)
		else:
			var prior := game.points
			game._collect(game.avatar)
			assert(game.points > prior + 100)
	game.avatar = Vector2(446, 308)
	game.activate()
	assert(water.current(game.avatar).length() > 1, "A power creates a real current")
	for i in 121:
		game.step(Round.STEP, Vector2.ZERO)
		timeline.record(game)
	assert(Array(water.heights).max() > 0 and Array(water.heights).min() < 0)
	var state := timeline._capture(game).data
	assert(timeline.checkpoint(game, true))
	var copy := Round.new(SPEC)
	copy.slot = game.slot
	var restored := Main.Timeline.new()
	restored.setup(copy)
	assert(restored.resume(copy) and restored._capture(copy).data == state)
	for i in 360:
		game.step(Round.STEP, Vector2.UP)
		copy.step(Round.STEP, Vector2.UP)
		timeline.record(game)
	assert(restored._capture(copy).data == timeline._capture(game).data)
	assert(timeline.rewind(game) and timeline._capture(game).data == state)
	game.avatar = water.beads[0]
	var points := game.points
	game.step(Round.STEP, Vector2.ZERO)
	assert(water.caught & 1 and game.points == points + 30)
	var path := timeline._save._path
	var before := FileAccess.get_file_as_bytes(path)
	water.flux.resize(1)
	assert(not timeline.checkpoint(game, true) and FileAccess.get_file_as_bytes(path) == before)

func _patrols() -> void:
	var original := Round.new(SPEC)
	assert(original.encounters.patrols.is_empty())
	var spec := SPEC.duplicate(true)
	spec.design.encounters = ["scout", "smuggler", "warden", "decoy"]
	var game := Round.new(spec)
	assert(game.rng.state == original.rng.state and game.goal == original.goal)
	game.slot = "drone-test"
	var timeline := Main.Timeline.new()
	timeline.setup(game)
	game.begin()
	var party := game.encounters
	var scout := party.patrols[0]
	var smuggler := party.patrols[1]
	var warden := party.patrols[2]
	var decoy := party.patrols[3]
	game.avatar = scout.at
	party.step(game, Round.STEP)
	assert(scout.claimed and game.points == 55 and game.score == 0)
	party.step(game, Round.STEP)
	assert(game.points == 55, "A tagged drone pays only once")
	game.avatar = smuggler.at + Vector2(49, 0)
	party.step(game, Round.STEP)
	assert(smuggler.evasion > 2.24 and smuggler.at.distance_to(game.avatar) > 49)
	assert(timeline.checkpoint(game, true))
	var copy := Round.new(spec)
	copy.slot = game.slot
	var restored := Main.Timeline.new()
	restored.setup(copy)
	assert(restored.resume(copy) and restored._capture(copy).data == timeline._capture(game).data)
	game.avatar = warden.at
	party.step(game, Round.STEP)
	assert(warden.shielded(game) and not warden.claimed)
	game.time = 2.5
	party.step(game, Round.STEP)
	game.avatar = warden.at
	party.step(game, Round.STEP)
	assert(warden.claimed and game.points == 155)
	game.avatar = decoy.reflection()
	party.step(game, Round.STEP)
	assert(not decoy.claimed)
	game.avatar = decoy.at
	party.step(game, Round.STEP)
	assert(decoy.claimed and game.points == 230)
	assert(Main.Tester.new().play(spec).won)

func _routes() -> void:
	for activities in [["run"], ["run", "gather"], ["run", "swim"], ["run", "sail"], SPEC.design.activities]:
		var spec := SPEC.duplicate(true)
		spec.design.activities = activities
		var world := Round.new(spec).expedition
		assert((world.inventory != null) == ("gather" in activities))
		assert((world.liquid != null) == ("swim" in activities or "sail" in activities))
		assert(Main.Tester.new().play(spec).won, "A peaceful expedition remains winnable")
	var full := SPEC.duplicate(true)
	full.design.encounters = ["scout", "smuggler", "warden", "decoy"]
	full.design.activities.append_array(["fly", "fight", "dash"])
	full.design.features.append_array(["tides", "terrain", "vehicles", "bank", "rival", "boss", "companion"])
	assert(Main.Tester.new().play(full).won, "Expedition systems cooperate")
