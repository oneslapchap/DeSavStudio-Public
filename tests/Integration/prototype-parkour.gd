extends SceneTree

const Parkour := preload("res://games/prototype/parkour.gd")
const World := preload("res://games/prototype/parkour_world.gd")
const Runner := preload("res://games/prototype/parkour_models.gd")
const FIELDS := ["natural","lunar","magnet","tide","wind"]
const TWISTS := ["rush","precision","calm","gusts","drift","pulse"]

class Trial:
	extends RefCounted
	var avatar := Vector2.ZERO
	var velocity := Vector2.ZERO
	var goal := Vector2.ZERO
	var started := false
	var won := false
	var lost := false
	var lives := 3
	var hit_time := .0
	var target := 10
	var points := 0
	var score := 0
	var time := .0
	var beat := .0
	var field := "natural"
	var twist := "calm"
	var rules := {"complexity":5,"weather":"rain"}
	var rng := RandomNumberGenerator.new()
	var parkour := Parkour.new()
	var guarded := false
	var shield := false
	var power_time := .0

	func _init(id: int) -> void:
		rng.seed = id*104729
		beat = rng.randf_range(0,TAU)
		field = FIELDS[id%FIELDS.size()]
		twist = TWISTS[id%TWISTS.size()]
		target = 3+id%8
		parkour.setup(self)

	func precision() -> bool:
		return twist=="precision"

	func _hit() -> void:
		lives -= 1
		lost = lives<=0

	func _collect(_at: Vector2) -> void:
		score += 1
		points += 100
		won = score==target


func _initialize() -> void:
	_run.call_deferred()

func _state(game: Trial) -> bool:
	var state := []
	var player := {}
	var row := {}
	for key in ["avatar","goal","velocity","score","target"]:
		player[key] = state.size()
		state.append(game.get(key))
	for property in game.parkour.get_script().get_script_property_list():
		if property.usage & PROPERTY_USAGE_SCRIPT_VARIABLE:
			row[property.name] = state.size()
			state.append(game.parkour.get(property.name))
	return Parkour.valid_state(row,state,[player,row])


func _run() -> void:
	_courses()
	_forks()
	_fall()
	_first_cue()
	_scene()
	print("PROTOTYPE_PARKOUR_PASS")
	quit()


func _courses() -> void:
	var first := Trial.new(7)
	assert(first.parkour.marks==Trial.new(7).parkour.marks)
	assert(first.parkour.marks!=Trial.new(15).parkour.marks)
	assert(_state(first))
	first.parkour.distance = -1.
	assert(not _state(first))
	first.parkour.distance = 1.
	first.parkour.wall_runs = 12
	assert(not _state(first))
	for i in 240:
		var game := Trial.new(i)
		var nav := game.parkour
		var d := clampf(.54+(i%11)*.122,.54,1.74)/120.
		var highest := .0
		var spring := false
		game.started = true
		for j in 12800:
			game.time += d
			var axis := nav.autoplay(game)
			assert(axis.length()<=1.0001)
			var before := game.score
			nav.step(game,d,axis)
			highest = maxf(highest,game.avatar.y-nav.marks[game.score].y)
			spring = spring or nav.spring
			if game.score>before:
				assert(nav.grounded and nav.floor_at(game.score,game.avatar.x,nav.distance))
			if game.won or game.lost:
				break
			if j%151==0:
				assert(_state(game))
		assert(game.won and game.lives==3 and game.time<21.)
		assert(spring and highest>4.5)


func _forks() -> void:
	# Two ways to clear the first gap. Run up the side wall and drift
	# onto its narrow eave or kick back onto the wide central tiles.
	for use_kick in [false,true]:
		for i in 55:
			var game := Trial.new(i)
			var f := game.parkour
			var touched := false
			game.started = true
			for j in 691:
				var turn := Vector2.ZERO
				game.time += 1./120.
				if not f.touched_wall and f.lip(game)<3.54:
					turn.x = f.gates[1].x
				if f.grounded and f.lip(game)<1.86:
					f.action(game)
				if f.on_wall:
					touched = true
					assert(_state(game))
					assert(absf(absf(f.wall_x(1)-game.avatar.x)-Parkour.WALL_CLEAR)<.001)
					if use_kick:
						f.action(game)
				f.step(game,1./120.,turn)
				if game.score>0 or game.lives<3:
					break
			assert(touched and game.score==1 and f.wall_runs==1 and game.points==180)
			assert(_state(game))
			for j in 440:
				game.time += 1./120.
				f.step(game,1./120.,f.autoplay(game))
				if game.score==2 or game.lives<3:
					break
			assert(game.score==2 and game.lives==3)


func _fall() -> void:
	var game := Trial.new(31)
	game.started = true
	var nav := game.parkour
	var from := nav.distance
	for j in 620:
		game.time += 1./120.
		nav.step(game,1./120.,Vector2.ZERO)
		if game.lives<3:
			break
	assert(game.lives==2 and game.score==0 and nav.grounded and nav.distance==from)
	assert(game.points==0 and _state(game))
	# Late and buffered jumps both use the same physical landing test.
	for seconds in [-.056,.392]:
		var practice := Trial.new(15)
		var f := practice.parkour
		var jumped := false
		for i in 660:
			practice.time += 1./120.
			if not jumped and f.lip(practice)/f.speed<=seconds:
				f.action(practice)
				jumped = true
			f.step(practice,1./120.,Vector2.ZERO)
			if practice.score==1:
				break
		assert(practice.score==1 and practice.lives==3)


func _geometry(world: World) -> Vector2i:
	var total := Vector2i.ZERO
	for child in world.find_children("*","MeshInstance3D",true,false):
		if child.is_visible_in_tree():
			var geometry: Mesh = child.mesh
			total.x += geometry.get_faces().size()/3
			total.y += geometry.get_surface_count()
	return total


func _first_cue() -> void:
	# A tap on the very first frame of the HUD cue is always accepted,
	# even if the player immediately changes from sprinting to braking.
	for i in 240:
		var game := Trial.new(i)
		var nav := game.parkour
		var d := clampf(.54+(i%11)*.122,.54,1.74)/120.
		var jumped := false
		game.started = true
		for j in 1280:
			game.time += d
			if not jumped and nav.lip(game)<=Parkour.JUMP_ZONE+Parkour.HELD*nav.speed:
				nav.action(game)
				jumped = true
			var axis := Vector2.ZERO if i%2==0 else (Vector2.DOWN if jumped else Vector2.UP)
			nav.step(game,d,axis)
			if game.score==1 or game.lives<3:
				break
		assert(game.score==1 and game.lives==3)


func _observe(world: World,game: Trial,size: Vector2) -> void:
	var f := game.parkour
	var center := Vector2(450.,320.)
	var cam := world.camera
	assert(cam.transform.is_finite())
	var p := (cam.unproject_position(world.hero.foot_at)-size*.5)*640./size.y+center
	var top := (cam.unproject_position(world.hero.head_at)-size*.5)*640./size.y+center
	assert(p.x>140. and p.x<760. and p.y>88. and p.y<537.)
	assert(top.x>130. and top.x<770. and top.y>84. and top.y<531.)
	assert(world.hero.root.position==f.position(game))
	assert(world.route.charm.transform.is_finite())
	assert(world.route.roofs.size()==game.target+1)
	var platform := world.route.roofs[game.score]
	assert(platform.visible and platform.position==f.marks[game.score]*Vector3(1.,1.,-1.))
	if world.reduced:
		assert(absf(cam.rotation.z)<.0001 and is_equal_approx(cam.fov,58.))
	var rig := world.hero.rig
	for id in Runner.COUNT:
		var basis := rig.get_bone_pose(id).basis
		assert(basis.is_finite() and absf(basis.determinant()-1.)<.003)
	for i in 2:
		var thigh := Runner.THIGH+i*6
		for j in [thigh,thigh+1,thigh+3,thigh+4]:
			var a := rig.get_bone_pose(j).origin
			var b := rig.get_bone_pose(j+1).origin
			assert(absf(a.distance_to(b)-(.429 if j<thigh+2 else .311))<.002)


func _scene() -> void:
	var window := SubViewport.new()
	window.render_target_update_mode = SubViewport.UPDATE_DISABLED
	root.add_child(window)
	var world := World.new()
	window.add_child(world)
	var token := {"vertices":[0,390,0,-386,-270,0,350,-270,0,0,0,330],
		"indices":[0,1,2,0,3,1,0,2,3,1,3,2]}
	world.setup({"seed":31,"design":{"theme":"dusk","avatar":"bird","accent":"#ff5522",
		"weather":"rain"},"mesh":token})
	assert(world.route.charm.mesh.get_faces().size()==12)
	assert(world.hero.rig.get_bone_count()==Runner.COUNT)
	var low := Vector2i.ZERO
	for mode in 4:
		window.size = Vector2i(1050,512) if mode in [0,2] else Vector2i(900,640)
		var game := Trial.new(31)
		world.reduced = mode==3
		var level := mode%3
		world.present(game,0.,.016,level)
		assert(world.camera_mode==level and world.route.kite)
		var children := world.get_child_count()
		game.started = true
		for i in 5500:
			game.time += 1./120.
			game.parkour.step(game,1./120.,game.parkour.autoplay(game))
			if i%6==0:
				var avatar := game.avatar
				var distance := game.parkour.distance
				# Simulate a capture advancing the game faster than its rendering clock.
				world.present(game,game.time,.002,level)
				assert(world.get_child_count()==children and game.avatar==avatar and game.parkour.distance==distance)
				_observe(world,game,Vector2(window.size))
			if i==5 and mode!=3:
				var count := _geometry(world)
				print("Parkour geometry at detail ",level," in triangles and surfaces ",count)
				if mode==0:
					low = count
				else:
					assert(count.x>low.x and count.y>low.y)
				assert(count.x<119000 and count.y<26)
			if game.won:
				break
		assert(game.won)
		world.switch_camera()
	window.free()
