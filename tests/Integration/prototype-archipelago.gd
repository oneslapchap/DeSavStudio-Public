extends SceneTree

# The real Expedition, inventory, currents, encounters and vessel rules run
# here in a disposable project. A fresh Player supplies just the round hooks.
const World := preload("res://games/prototype/archipelago.gd")
const Expedition := preload("res://games/prototype/expedition.gd")
const Encounters := preload("res://games/prototype/encounters.gd")
const Flock := preload("res://games/prototype/flock.gd")
const Reactions := preload("res://games/prototype/reactions.gd")
const Hud := preload("res://games/prototype/world_hud.gd")
const Touch := preload("res://games/prototype/touch_controls.gd")
const BOARD := Vector2(900, 640)

class Player:
	const CAPACITY := 4
	var rules := {"title":"The Amber Sound", "genre":"Island expedition", "avatar":"bot", "theme":"reef",
		"mechanic":"expedition", "accent":"#ffcd55", "weather":"breeze", "physics":"tide",
		"activities":["run", "swim", "sail", "fly", "rescue", "fight", "gather", "dash"],
		"features":["vehicles", "terrain", "companion", "rival", "boss", "bank", "inventory", "liquid", "tides"]}
	var expedition := Expedition.new()
	var encounters := Encounters.new()
	var flock := Flock.new()
	var reactions := Reactions.new()
	var seed_value := 4717
	var edition := 1
	var rng := RandomNumberGenerator.new()
	var avatar := Vector2.ZERO
	var cursor := Vector2.ZERO
	var velocity := Vector2.ZERO
	var goal := Vector2.ZERO
	var started := false
	var flying := false
	var won := false
	var lost := false
	var drag := false
	var city := false
	var ocean := false
	var flight := false
	var race := false
	var shield := false
	var hit_time := 0.0
	var burst_time := 0.0
	var burst := Vector2.ZERO
	var target := 9
	var score := 0
	var points := 0
	var charge := 2
	var lives := 3
	var power := "surge"
	var modifiers := []
	var time := 0.0
	func _collect(p: Vector2) -> void:
		score += 1
		burst_time = 0.34
		burst = p
		points += 100
		won = score == target
	func _hit() -> void:
		if hit_time <= 0:
			hit_time = 1.1
			lives -= 1
	func ready() -> bool:
		return charge >= 4
	func active() -> bool:
		return false
	func precision() -> bool:
		return false

class Overlay:
	extends Node2D
	const VIEW_BUTTON := Rect2(674, 16, 83, 74)
	var world: World
	var game := Player.new()
	var size := BOARD
	var draws := 0
	var touch_ui := false
	var touch := Touch.new()
	var paused := false
	var reading := false
	var packing := false
	var resume_offer := false
	var timeline := {"playing": false}
	var progress := {"choices": [0]}
	var save_note := ""
	var font := ThemeDB.fallback_font
	var _hud := Hud.new()
	func _draw() -> void:
		_hud.draw(self, self)
		draws += 1
	func controls() -> String:
		return "Drag to explore." if touch_ui else "Move with WASD or drag. Space uses an action. F flies."
	func has_lens() -> bool:
		return true
	func panel(rect: Rect2, tone: Color, radius: int) -> void:
		var style := StyleBoxFlat.new()
		style.set_corner_radius_all(radius)
		style.bg_color = tone
		draw_style_box(style, rect)
	func label(words: String, x: float, y: float, width: float, pt: int, tint: Color, center := false) -> void:
		while pt > 12 and font.get_string_size(words, HORIZONTAL_ALIGNMENT_LEFT, -1, pt).x > width:
			pt -= 1
		draw_string(font, Vector2(x, y), words, HORIZONTAL_ALIGNMENT_CENTER if center else HORIZONTAL_ALIGNMENT_LEFT, width, pt, tint)

var overlay := Overlay.new()
var world: World
var game := overlay.game
var sim := game.expedition
var view := SubViewport.new()
var display := Sprite2D.new()
var output := ""
var peak := 0
var draws := 0
var props := 0

func _init() -> void:
	_run.call_deferred()

func _layout(wide: bool) -> void:
	var size := Vector2(1424, 640) if wide else BOARD
	view.size = Vector2i(size)
	overlay.size = size
	overlay.position = (size - BOARD) * 0.5
	overlay.touch_ui = wide
	display.scale = Vector2.ONE * (900.0 / size.x)

func _new_world(style: String) -> void:
	if is_instance_valid(world):
		world.free()
	world = World.new()
	game = Player.new()
	game.rules.weather = style
	sim = game.expedition
	if style == "snow":
		game.rules.activities = ["run", "fly", "fight", "gather"]
		game.rules.features = []
		game.rules.avatar = "kite"
	elif style == "rain":
		game.rules.artStyle = "natural"
		game.rules.encounters = ["scout", "smuggler", "warden", "decoy"]
	overlay.game = game
	overlay.world = world
	view.add_child(world)
	game.rng.seed = game.seed_value
	sim.setup(game)
	game.encounters.setup(game)
	var spec := {"design":game.rules}
	if style == "breeze":
		var data: Array = world.Sculpted._DATA["bot"]
		spec.mesh = {"vertices":data[0], "indices":data[1]}
	world.setup(spec)
	assert(world.used_bot_mesh == (style == "breeze"))
	assert((world._bot != null) == (game.rules.avatar == "bot"))
	for i in 48:
		game.flock.positions.append(Vector2(160 + i * 13, 205 + 24 * sin(i * 3.2)))
		game.flock.velocities.append(Vector2(40, 4))

func _run() -> void:
	if not OS.get_cmdline_user_args().is_empty():
		output = OS.get_cmdline_user_args()[0]
	root.add_child(view)
	view.own_world_3d = true
	view.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	view.msaa_3d = Viewport.MSAA_2X
	root.add_child(display)
	display.texture = view.get_texture()
	display.position = BOARD * 0.5
	_layout(false)
	view.add_child(overlay)
	_new_world("breeze")
	await _capture("01-title")
	assert(world.camera.current and world.camera.projection == Camera3D.PROJECTION_PERSPECTIVE)
	var nodes := world.find_children("*", "", true, false).size()
	game.started = true
	world.present(game, 0, 0.016, 2)
	var initial := game.avatar
	var heading := world.motion(Vector2.UP)
	assert(heading.dot(initial.direction_to(game.goal)) > 0.97)
	for i in 12:
		game.time += 1.0 / 120
		sim.step(game, 1.0 / 120, heading)
		game.encounters.step(game, 1.0 / 120)
		world.present(game, game.time, 1.0 / 120, 2)
	assert((game.avatar - initial).dot(heading) > 5)
	await _capture("02-beach")
	game.goal = sim.islands[2]
	for i in 12:
		world.present(game, game.time, 0.05, 2)
		assert(world.motion(Vector2.UP).is_equal_approx(heading))
	world.motion(Vector2.ZERO)
	game.goal = sim.stops[0].at
	_place(Vector2(248, 303))
	assert(sim.sailing)
	await _capture("03-sail")
	assert(world._hero.boat.visible)
	_layout(true)
	var ship = sim.voyage.ships[0]
	_place(ship.at + Vector2(27, 0))
	game.encounters.loot = 65
	await _capture("04-vessel")
	var tag := world.vessel_point(game)
	assert(tag.is_finite() and Rect2(Vector2.ZERO, BOARD).has_point(tag))
	assert(not world.tap_vessel(game, Vector2(88, 98)))
	assert(world.tap_vessel(game, tag) and sim.voyage.helm == ship)
	assert(not world.tap_vessel(game, tag))
	sim.voyage.transfer = 0
	world.present(game, game.time, 0.03, 1)
	assert(world.tap_vessel(game, world.vessel_point(game)) and sim.voyage.helm == null)
	_place(game.goal - Vector2(29, 0))
	assert(sim.swimming)
	await _capture("05-swim")
	sim.action(game)
	assert(sim.dive > 0)
	_layout(false)
	await _capture("06-dive")
	assert(world._hero.root.position.y < 0 and world._water._floor.visible)
	game.avatar = game.goal
	sim._objectives(game)
	assert(game.score == 1)
	sim.dive = 0.0
	sim.cooldown = 0.0
	game.burst_time = 0.0
	var boss = sim.voyage.boss
	assert(boss != null)
	_place(boss.at + Vector2(-58, 4))
	boss.aim = boss.at.direction_to(game.avatar)
	boss.phase = "warn"
	_aim(boss.home)
	await _capture("07-boss")
	sim.fly(game)
	assert(game.flying)
	sim.lift = 1.0
	_aim(Vector2(633, 300))
	_place(Vector2(508, 269))
	_layout(true)
	await _capture("08-glide")
	assert(world._hero.glider.visible and world._hero.root.position.y > 36)
	var distance := world._distance
	world.switch_camera()
	await _capture("09-survey")
	assert(world._distance > distance)
	world.reduced = true
	world.switch_camera()
	for level in 3:
		world.present(game, game.time, 0.04, level)
		assert(world._water.sun.shadow_enabled == (level > 0))
		assert(world.motion(Vector2.RIGHT).is_equal_approx(Vector2.RIGHT))
		_check()
	for species in ["fish", "drones", "butterflies", "motes", "birds"]:
		game.flock._species = species
		world.present(game, game.time, 0.04, 1)
		assert(world._birds.visible_instance_count <= world.FLOCK)
	assert(nodes == world.find_children("*", "", true, false).size())
	_layout(false)
	_new_world("rain")
	game.started = true
	_place(Vector2(258, 317))
	await _capture("10-rain")
	for kind in game.rules.encounters:
		assert(world._models[kind].get_surface_count() == 1)
	assert(world._water._particles.visible_instance_count > 60)
	_new_world("snow")
	game.started = true
	_place(Vector2(355, 310))
	await _capture("11-inland")
	assert(not sim.sea and world._water._ocean == null)
	assert(props < world.PROPS and peak < 127000 and draws < 145)
	print("PROTOTYPE_ARCHIPELAGO peak_triangles=%d peak_draws=%d prop_slots=%d" % [peak, draws, props])
	print("PROTOTYPE_ARCHIPELAGO_PASS")
	quit()

func _aim(at: Vector2) -> void:
	for stop in sim.stops:
		if stop.at == at:
			sim.stops.erase(stop)
			sim.stops.push_front(stop)
			game.goal = at
			return
	assert(false)

func _place(point: Vector2) -> void:
	game.avatar = point
	game.time += 1.0
	game.velocity = Vector2(122, 0)
	sim.bearing = point.direction_to(game.goal)
	sim._weather(game.time)
	sim._water_mode(game)
	game.encounters._pip = game.avatar + Vector2(21, 28)

func _check() -> void:
	var base := world._hero.root.position
	var px := world._project(base, overlay.size)
	assert(Rect2(Vector2.ZERO, BOARD).has_point(px))
	var bias := Vector2.DOWN * sim.lift * 24
	var target := world.steering(game, px, overlay.size)
	assert((target + bias).distance_to(game.avatar) < 0.1)
	var forward := world.steering(game, px + Vector2.UP * 43, overlay.size) + bias - game.avatar
	assert(forward.normalized().dot(world._forward()) > 0.994)
	assert(world.camera.transform.is_finite() and not world._occludes(base + Vector3(134, 5, 151), 1.0, 1.0))
	var triangles := 0
	var surfaces := 0
	for part in world.find_children("*", "GeometryInstance3D", true, false):
		if not part.is_visible_in_tree():
			continue
		var mesh: Mesh = part.mesh if part is MeshInstance3D else part.multimesh.mesh
		var n: int = 1 if part is MeshInstance3D else part.multimesh.visible_instance_count
		if n < 1:
			continue
		surfaces += mesh.get_surface_count()
		for s in mesh.get_surface_count():
			triangles += n * maxi(mesh.surface_get_array_index_len(s), mesh.surface_get_array_len(s)) / 3
	draws = maxi(draws, surfaces)
	peak = maxi(peak, triangles)
	props = maxi(props, world._used)

func _capture(title: String) -> void:
	var state := [game.avatar, game.goal, game.rng.state, game.points, game.score, sim.tide, sim.stamina, game.velocity, sim.stops.size()]
	var before := overlay.draws
	for i in 20:
		world.present(game, game.time, 0.05, 2)
	assert(state == [game.avatar, game.goal, game.rng.state, game.points, game.score, sim.tide, sim.stamina, game.velocity, sim.stops.size()])
	overlay.queue_redraw()
	await process_frame
	await process_frame
	assert(overlay.draws > before)
	_check()
	if output != "":
		await RenderingServer.frame_post_draw
		var frame := view.get_texture().get_image()
		assert(frame != null and not frame.is_empty())
		var filename := output.path_join(title + ".png")
		assert(not FileAccess.file_exists(filename))
		assert(frame.save_png(filename) == OK)
