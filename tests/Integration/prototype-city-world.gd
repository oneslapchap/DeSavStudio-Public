extends SceneTree

const City := preload("res://games/prototype/city.gd")
const World := preload("res://games/prototype/city_world.gd")
const SIZES := [Vector2i(720, 512), Vector2i(900, 640), Vector2i(1350, 960)]
const DT := 1.0 / 60.0

class Game:
	var seed_value := 24
	var edition := 0
	var rules := {"complexity": 5}
	var avatar := Vector2.ZERO
	var cursor := Vector2.ZERO
	var goal := Vector2.ZERO
	var velocity := Vector2.ZERO
	var time := 0.0
	var city := City.new()
	var drag := false
	var won := false
	var lost := false
	var score := 0
	var points := 0
	var charge := 1
	var burst := Vector2.ZERO
	var burst_time := 0.0

	func _collect(_at: Vector2) -> void:
		score += 1

	func _hit() -> void:
		pass

class Overlay:
	extends Node2D
	var world := World.new()
	var game := Game.new()
	var frames := 0

	func _draw() -> void:
		world.hud(self, game)
		frames += 1

var screen := SubViewport.new()
var overlay := Overlay.new()
var world := overlay.world
var game := overlay.game
var draws := [0, 0, 0]
var triangles := [0, 0, 0]

func _init() -> void:
	_run.call_deferred()

func _run() -> void:
	root.add_child(screen)
	screen.own_world_3d = true
	screen.size = SIZES[1]
	screen.add_child(world)
	world.setup({})
	root.add_child(overlay)
	for level in [5, 1, 4, 2, 3]:
		game.rules.complexity = level
		game.seed_value = level * 37
		game.city = City.new()
		game.city.setup(game)
		game.time = 0.0
		world.present(game, 0, DT, 2)
		assert(world.camera.current and world.camera.projection == Camera3D.PROJECTION_PERSPECTIVE)
		assert(world._blocks.size() == (game.city.cols - int(level >= 4)) * game.city.rows)
		assert(world._cars.size() == game.city.vehicles.size())
		assert(world._traffic.size() == game.city.traffic.size())
		assert(world._people.size() >= 7 and world._boats.size() >= 6)
		var stage := world._stage
		for detail in 3:
			screen.size = SIZES[detail]
			world.present(game, game.time, DT, detail)
			assert(world.sun.shadow_enabled == (detail > 0))
			_projection()
			_budget(detail)
			await _draw_overlay()
		if level == 5:
			_widescreen()
			await _drive()
			_occlusion()
		assert(world._stage == stage and world._meshes.size() < 68)
	print("PROTOTYPE_CITY_WORLD_BUDGET visible mesh batches ", draws, " triangles ", triangles)
	print("PROTOTYPE_CITY_WORLD_PASS")
	quit()

func _draw_overlay() -> void:
	var before := overlay.frames
	overlay.queue_redraw()
	await process_frame
	await process_frame
	assert(overlay.frames > before)

func _projection() -> void:
	var city := game.city
	var origin := world.camera.unproject_position(world._at(city.pos)) * World.BOARD / Vector2(screen.size)
	assert(Rect2(210, 169, 449, 324).has_point(origin), "Camera lost player")
	for delta: Vector2 in [Vector2.ZERO, Vector2(32, 0), Vector2(-30, 0), Vector2(0, 49), Vector2(0, -56)]:
		var pixel := world.camera.unproject_position(world._at(city.pos + delta))
		var steering := world.steering(game, pixel * World.BOARD / Vector2(screen.size))
		assert(steering.distance_to(city.C + delta) < 0.02, "Perspective drag drift")
	for point: Vector2 in [Vector2.ZERO, World.BOARD, Vector2(450, 15), Vector2(450, 636)]:
		assert(world.steering(game, point).is_finite())

func _widescreen() -> void:
	var original := screen.size
	for canvas: Vector2 in [Vector2(1137, 640), Vector2(1422, 640)]:
		screen.size = Vector2i(canvas * 0.8)
		for offset: Vector2 in [Vector2.ZERO, Vector2(30, 0), Vector2(-30, 0), Vector2(0, 27), Vector2(0, -50)]:
			var pixel := world.camera.unproject_position(world._at(game.city.pos + offset))
			var input := pixel * canvas / Vector2(screen.size) - (canvas - World.BOARD) * 0.5
			assert(world.steering(game, input, canvas).distance_to(game.city.C + offset) < 0.03)
	screen.size = original

func _budget(detail: int) -> void:
	var count := 0
	var total := 0
	for node in world._stage.find_children("*", "MeshInstance3D", true, false):
		if not node.is_visible_in_tree():
			continue
		count += 1
		var mesh: Mesh = node.mesh
		assert(mesh.get_surface_count() == 1)
		if mesh is ArrayMesh:
			total += mesh.surface_get_array_index_len(0) / 3
		else:
			total += 2
	for batch in [world._arrows, world._shadows, world._trees[0], world._trees[1]]:
		assert(batch.visible_instance_count <= batch.instance_count)
		count += 1
		total += batch.visible_instance_count * batch.mesh.surface_get_array_index_len(0) / 3
	draws[detail] = maxi(count, draws[detail])
	triangles[detail] = maxi(total, triangles[detail])
	assert(count < 104 and total < [70000, 89000, 108000][detail])

func _drive() -> void:
	var city := game.city
	var start_view := world.camera.transform
	var first_phase := city.traffic[0]
	city.action(game)
	assert(city.mission == City.POST)
	var route := city.route.duplicate()
	world.present(game, game.time, DT, 1)
	assert(world._arrows.visible_instance_count > 0 and city.route == route)
	await _draw_overlay()
	game.drag = true
	for i in 74:
		var target := world.camera.unproject_position(world._at(city.vehicles[0]))
		game.cursor = world.steering(game, target * World.BOARD / Vector2(screen.size))
		game.time += DT
		city.step(game, DT, Vector2.ZERO)
		world.present(game, game.time, DT, 2)
		if city.pos.distance_to(city.vehicles[0]) < 22:
			break
	game.drag = false
	assert(city.touch_action(game) == "Drive")
	city.button(game, City.ACTION.get_center())
	assert(city.ride == 0)
	for i in 68:
		game.time += DT
		city.step(game, DT, Vector2.LEFT)
		world.present(game, game.time, DT, 2)
		_projection()
	assert(not world._courier.visible and world._cars[0].mesh == world._meshes[44])
	assert(city.traffic[0] != first_phase)
	assert(world.camera.position.y > start_view.origin.y + 35 and world.camera.fov > 52)
	city.action(game)
	world.present(game, game.time, DT, 1)
	assert(city.ride == -1 and world._courier.visible and world._cars[0].mesh == world._meshes[40])
	for i in 1700:
		game.time += DT
		city.step(game, DT, city.autoplay(game))
		world.present(game, game.time, DT, i / 48 % 3)
		if i % 48 == 0:
			_budget(i / 48 % 3)
			_projection()
		if game.score > 0:
			break
	assert(game.score == 1 and world._bridge.mesh == world._meshes["bridge"])
	assert(world._lights[0].visible)
	await _draw_overlay()

func _occlusion() -> void:
	var city := game.city
	game.velocity = Vector2.ZERO
	for dir: Vector2 in [Vector2.ZERO, Vector2.RIGHT, Vector2.UP, Vector2.DOWN, Vector2(-0.7, -0.7)]:
		game.velocity = dir * 220
		for i in 36:
			world.present(game, game.time, DT, 2)
		for y in city.rows:
			for x in city.cols:
				if city.canal(x):
					continue
				for edge: int in [-25, 0, 25]:
					city.pos = Vector2((x + 0.5) * city.CELL.x, y * city.CELL.y + edge)
					_check_street()
					city.pos = Vector2(x * city.CELL.x + edge, (y + 0.5) * city.CELL.y)
					_check_street()

func _check_street() -> void:
	world.present(game, game.time, DT, 2)
	_projection()
	var eye := world.camera.position
	var chest := world._at(game.city.pos, 11)
	for i in world._blocks.size():
		var block := world._blocks[i]
		if not block.visible or world._block_types[i] >= 6:
			continue
		# Test the building envelope, excluding the passable café
		# seats, awnings and trees outside the walls.
		var bounds := AABB(block.position - Vector3(57, 0, 38), Vector3(114, block.mesh.get_aabb().end.y, 76))
		assert(bounds.intersects_segment(chest, eye) == null, "Blocked at %s by %s eye %s" % [chest, bounds, eye])
