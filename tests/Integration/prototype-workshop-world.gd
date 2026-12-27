extends SceneTree

const Workshop := preload("res://games/prototype/workshop.gd")
const World := preload("res://games/prototype/workshop_world.gd")
const Hud := preload("res://games/prototype/world_hud.gd")
const BOARD := Vector2(900, 640)

class Player:
	var workshop := Workshop.new()
	var rules := {"title":"Copper Circuit", "genre":"PC workshop", "accent":"#59d9c2", "mechanic":"workshop"}
	var seed_value := 24
	var edition := 0
	var target := 7
	var score := 0
	var points := 0
	var charge := 2
	var lives := 3
	var avatar := Vector2.ZERO
	var goal := Vector2.ZERO
	var started := false
	var won := false
	var lost := false
	var flight = null
	var expedition = null
	var city := false
	var ocean := false
	var race := false
	var power := "guard"
	var modifiers := []
	var time := 0.0
	func _collect(_p: Vector2) -> void:
		score += 1
		points += 80
		won = score == target
	func _hit() -> void:
		lives -= 1
	func ready() -> bool:
		return false
	func active() -> bool:
		return false

class Overlay:
	extends Node2D
	var world := World.new()
	var game := Player.new()
	var size := BOARD
	var draws := 0
	var touch_ui := false
	var touch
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
		return "Tap hardware to swap parts." if touch_ui else "Choose 1–4, Space to fit or test. Tap hardware to swap."

	func has_lens() -> bool:
		return false

	func panel(rect: Rect2, tone: Color, radius: int) -> void:
		var style := StyleBoxFlat.new()
		style.set_corner_radius_all(radius)
		style.bg_color = tone
		draw_style_box(style, rect)

	func label(words: String, x: float, y: float, width: float, pt: int, tint: Color, center := false) -> void:
		draw_string(font, Vector2(x, y), words, HORIZONTAL_ALIGNMENT_CENTER if center else HORIZONTAL_ALIGNMENT_LEFT, width, pt, tint)

var overlay := Overlay.new()
var world := overlay.world
var game := overlay.game
var sim := game.workshop
var view := SubViewport.new()
var display := Sprite2D.new()
var output := ""
var peak := [0, 0, 0]

func _init() -> void:
	_run.call_deferred()

func _layout(wide: bool) -> void:
	var size := Vector2(1424, 640) if wide else BOARD
	view.size = Vector2i(size)
	overlay.size = size
	overlay.position = (size - BOARD) * 0.5
	overlay.touch_ui = wide
	display.scale = Vector2.ONE * (900.0 / size.x)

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
	view.add_child(world)
	view.add_child(overlay)
	world.setup({"design":game.rules})
	sim.setup(game)
	await _capture("01-title")
	assert(world.camera.current and world.camera.projection == Camera3D.PROJECTION_PERSPECTIVE)
	var intro := world.camera.transform
	var nodes := world.find_children("*", "", true, false).size()
	game.started = true
	_tick(60)
	await _capture("02-board")
	assert(world._inspect.visible and world.camera.transform != intro)
	for bay in sim.TUNE:
		if bay == sim.GPU:
			_layout(true)
		if bay == sim.PSU:
			_layout(false)
		sim.press(game, sim.BAYS[bay].get_center())
		assert(sim.bay_index == bay)
		for id in 4:
			sim.press(game, sim.card(id).get_center())
			assert(sim.pick == id)
			_tick(10)
			for detail in 3:
				_check(detail)
			assert(world._inspect.mesh == world._rig[bay].mesh)
		sim.press(game, sim.card(sim._plan[bay]).get_center())
		_tick(80)
		if bay in [sim.CPU, sim.GPU, sim.COOLER]:
			await _capture("0%d-%s" % [3 if bay == sim.CPU else (4 if bay == sim.GPU else 5), sim.NAMES[bay]])
		sim.press(game, sim.CONFIRM.get_center())
		assert(sim.fitted == bay and sim.snap > 0)
		_check(1)
		var height: float = world._rig[bay].position.z
		_tick(75)
		assert(world._rig[bay].position.z < height)
	assert(sim.bay_index == sim.TUNE and game.score == 6 and not sim.parts.has(-1))
	assert(world._cache.size() == 24 and not world._inspect.visible)
	var rotation := world._fans[2].basis
	sim.press(game, sim.card(sim._plan[sim.TUNE]).get_center())
	sim.press(game, sim.CONFIRM.get_center())
	_tick(251)
	assert(sim.testing and world._fans[2].basis != rotation and world._heat > 0)
	await _capture("06-benchmark")
	_tick(110)
	assert(sim.passed and game.lives == 3)
	await _capture("07-deliver")
	assert(world.find_children("*", "", true, false).size() == nodes)
	sim.press(game, sim.CONFIRM.get_center())
	assert(game.won)
	print("PROTOTYPE_WORKSHOP_WORLD_TRIANGLES ", peak)
	print("PROTOTYPE_WORKSHOP_WORLD_PASS")
	quit()

func _capture(title: String) -> void:
	var before := overlay.draws
	world.present(game, game.time, 1.0 / 60.0, 2)
	overlay.queue_redraw()
	await process_frame
	await process_frame
	assert(overlay.draws > before)
	if output != "":
		await RenderingServer.frame_post_draw
		var frame := view.get_texture().get_image()
		assert(frame != null and not frame.is_empty())
		var filename := output.path_join(title + ".png")
		assert(not FileAccess.file_exists(filename))
		var result := frame.save_png(filename)
		assert(result == OK)

func _tick(steps: int) -> void:
	for i in steps:
		game.time += 1.0 / 120.0
		sim.step(game, 1.0 / 120.0, Vector2.ZERO)
		if i % 6 == 0:
			world.present(game, game.time, 0.05, 2)
	world.present(game, game.time, 1.0 / 120.0, 2)

func _check(detail: int) -> void:
	var state := [sim.bay_index, sim.pick, sim.parts.duplicate(), sim.fan, sim.snap, sim.trace.duplicate(), game.score]
	world.present(game, game.time, 1.0 / 60.0, detail)
	assert(state == [sim.bay_index, sim.pick, sim.parts, sim.fan, sim.snap, sim.trace, game.score])
	assert(world.sun.shadow_enabled == (detail > 0) and world._trim.visible == (detail > 1))
	for i in sim.TUNE:
		var pixel := world.camera.unproject_position(world._rig[i].global_position)
		var board := (pixel - Vector2(view.size) * 0.5) * (640.0 / view.size.y) + BOARD * 0.5
		assert(sim.BAYS[i].has_point(board), "3D socket drifted outside its touch region")
	var total := 0
	var draws := 0
	for instance in world.find_children("*", "MeshInstance3D", true, false):
		if not instance.is_visible_in_tree():
			continue
		draws += 1
		assert(instance.mesh.get_surface_count() == 1)
		total += instance.mesh.surface_get_array_index_len(0) / 3
	peak[detail] = maxi(peak[detail], total)
	assert(total < 24000 and draws < 30 and world._cache.size() <= 24)
