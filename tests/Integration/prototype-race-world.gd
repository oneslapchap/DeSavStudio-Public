extends SceneTree

const World := preload("res://games/prototype/race_world.gd")
const Race := preload("res://games/prototype/racing.gd")

class Driver:
	extends RefCounted
	var race := Race.new()
	var rules: Dictionary
	var beat := 1.24
	var avatar := Vector2.ZERO
	var goal := Vector2.ZERO
	var velocity := Vector2.ZERO
	var field := "natural"
	var score := 0
	var points := 0
	var target := 5
	var won := false
	var lost := false
	var started := false
	var guarded := false
	var shield := false
	var power_time := .0
	var time := .0
	var drag := false
	var cursor := Vector2.ZERO
	var hit_time := .0

	func _init(design: Dictionary) -> void:
		rules = design
		race.setup(self)

	func precision() -> bool:
		return rules.get("twist")=="precision"

	func _collect(_at: Vector2) -> void:
		score += 1
		won = score == target

	func _hit() -> void:
		hit_time = .85


func _initialize() -> void:
	_run.call_deferred()


func _projection(world: World, size: Vector2) -> void:
	var model := world.cars.player
	var left := INF
	var right := -INF
	# Map the actual camera projection back to the centered logical board.
	# Check all eight corners, including the wing, against both control strips.
	for i in 8:
		var point := model.global_transform * model.get_aabb().get_endpoint(i)
		assert(not world.camera.is_position_behind(point))
		var pixel := world.camera.unproject_position(point)
		var board := (pixel - size*.5) * (640./size.y) + Vector2(450,320)
		assert(board.is_finite() and board.y>106 and board.y<538)
		assert(board.x>209 and board.x<700)
		left = minf(left,board.x)
		right = maxf(right,board.x)
	assert(right-left > 128.)


func _drive(world: World,design: Dictionary, size: Vector2, mode: int) -> void:
	var driver := Driver.new(design)
	var race := driver.race
	driver.started = true
	world.reduced = mode==3
	world.camera_mode = mode%3
	var dt := 1./120.
	var count := world.get_child_count()
	var boost_seen := false
	for i in 3600:
		driver.time += dt
		race.step(driver,dt,race.autoplay(driver))
		if driver.won:
			break
		if i%6==0:
			var before := Vector3(race.offset,race.distance,race.nitro)
			world.present(driver,driver.time,dt*6,0)
			assert(Vector3(race.offset,race.distance,race.nitro)==before)
			assert(world.cars.player.position.is_equal_approx(world.road.point(race.distance,race.offset,.023)))
			assert(world.camera.transform.is_finite() and not world.key.shadow_enabled)
			assert(world.get_child_count()==count)
			_projection(world,size)
			boost_seen = boost_seen or world.cars.jets.visible
	assert(boost_seen and driver.won and race.rank==1)


func _check(size: Vector2i,theme: String,weather: String) -> void:
	var spec := {"seed":5,"design":{"theme":theme,"weather":weather,"accent":"#ff7623"}}
	var window := SubViewport.new()
	window.size = size
	window.render_target_update_mode = SubViewport.UPDATE_DISABLED
	root.add_child(window)
	var world := World.new()
	window.add_child(world)
	var driver := Driver.new(spec.design)
	world.setup(spec)
	world.present(driver,0.,.016,2)
	var model := world.cars.player
	var triangles := model.mesh.get_faces().size()/3
	assert(triangles>=3000 and triangles<7000)
	assert(world.cars.rivals.size()==3 and world.key.shadow_enabled)
	for rival in world.cars.rivals:
		assert(rival.mesh == model.mesh and rival.material_override != model.material_override)
	for i in 4:
		_drive(world,spec.design,Vector2(size),i)
	# Exercise a saved ghost, braking, an extended comeback and a rewind.
	driver.started = true
	var race := driver.race
	race._ghost = PackedVector2Array([Vector2(45,0),Vector2(75,12)])
	race._best_ms = 100
	race._clock_ms = 50
	race.braking = true
	world.present(driver,3.,.016,1)
	assert(world.cars.paint.get_shader_parameter("drive").y==1.)
	assert(world.cars.ghost.visible)
	assert(world.cars.ghost.position.is_equal_approx(world.road.point(60,6,.027)))
	var slots := world.road.chunks.size()
	race._clock_ms = 100
	race.distance = 13252.
	world.present(driver,5.,.016,2)
	assert(not world.cars.ghost.visible and world.road.chunks.size()==slots)
	race.distance = 0.
	world.present(driver,0.,.016,0)
	assert(world.road.chunks.size()==slots and world.road.chunks[1].visible)
	print("Car triangles ",triangles,", landscape ",size,", ",theme,", ",weather)
	window.free()


func _run() -> void:
	_check(Vector2i(854,480),"dusk","rain")
	_check(Vector2i(1000,470),"neon","clear")
	print("PROTOTYPE_RACE_WORLD_PASS")
	quit()
