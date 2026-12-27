extends SceneTree

const Flight := preload("res://games/prototype/soaring.gd")
const World := preload("res://games/prototype/flight_world.gd")
const Valley := preload("res://games/prototype/flight_valley.gd")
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
	var target := 10
	var points := 0
	var score := 0
	var time := .0
	var beat := .0
	var field := "natural"
	var twist := "calm"
	var rules := {"complexity":5,"weather":"rain"}
	var rng := RandomNumberGenerator.new()
	var flight := Flight.new()
	var guarded := false
	var shield := false
	var power_time := .0

	func _init(id: int) -> void:
		rng.seed = id*104729
		beat = rng.randf_range(0,TAU)
		field = FIELDS[id%FIELDS.size()]
		twist = TWISTS[id%TWISTS.size()]
		flight.setup(self)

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
	for key in ["avatar","goal","velocity","score"]:
		player[key] = state.size()
		state.append(game.get(key))
	for key in ["station","distance","marks","gates","gusts","bank","bank_rate","pitch","speed",
			"clean_rings","notice","lift","wind","impact","notice_time"]:
		row[key] = state.size()
		state.append(game.flight.get(key))
	return Flight.valid_state(row,state,[player,row])


func _physics() -> void:
	var game := Trial.new(7)
	var f := game.flight
	assert(_state(game))
	assert(f.marks==Trial.new(7).flight.marks and f.marks!=Trial.new(8).flight.marks)
	for leg in Flight.LEGS:
		var a := f.marks[leg]
		var b := f.marks[(leg+1)%Flight.LEGS]
		assert(a==a.clamp(Flight.LOW,Flight.HIGH) and a.distance_to(b)<16.)
	f.bank = 1.
	assert(not _state(game))
	f.bank = 0.
	f.distance = Flight.STEP+1.
	assert(not _state(game))
	f.distance = 0.
	var other := Trial.new(7)
	for i in 90:
		f.step(game,1./120.,Vector2(.44,.8))
		other.flight.step(other,1./120.,Vector2(-.44,-.8))
	assert(game.avatar.x>other.avatar.x and game.avatar.y<other.avatar.y)
	assert(f.speed>other.flight.speed and f.bank<0.)
	assert(_state(game))
	for i in 120:
		f.step(game,1./120.,Vector2.ZERO)
	assert(absf(f.bank)<.01 and absf(f.pitch)<.01)


func _contacts() -> void:
	for i in 3:
		var game := Trial.new(1)
		var f := game.flight
		var radius := Flight.radius(game.precision())
		var offset: float = [.1,radius-.01,radius+.01][i]
		f.distance = Flight.STEP-.078
		game.avatar = game.goal+Vector2(offset,.0)
		f.step(game,1./120.,Vector2.ZERO)
		assert(f.station==1 and game.goal==f.marks[1] and _state(game))
		assert(f.notice==[Flight.CENTERED,Flight.PASSED,Flight.MISSED][i])
		assert(game.points==[145,100,0][i] and game.lives==[3,3,2][i])
	var breezy := Trial.new(8)
	var stream := breezy.flight.thermal(0)
	breezy.flight.distance = -stream.z
	breezy.avatar = Vector2(stream.x,stream.y)
	breezy.flight.step(breezy,1./120.,Vector2.ZERO)
	assert(breezy.flight.lift>.9 and breezy.velocity.y>0.)
	for high in [false,true]:
		var game := Trial.new(8)
		var f := game.flight
		var peak := f.obstacle(0)
		game.avatar = Vector2(peak.x,peak.y+(1. if high else -1.))
		f.distance = -peak.z
		for i in 5:
			f.step(game,1./120.,Vector2.ZERO)
		assert(game.lives==(3 if high else 2))
		if not high:
			assert(f.notice==Flight.CLIPPED and absf(game.avatar.x-peak.x)>1.)


func _play() -> void:
	for i in 60:
		var game := Trial.new(i)
		var step := (.62+(i%9)*.14)/120.
		var f := game.flight
		game.started = true
		for j in 12800:
			game.time += step
			var input := f.autoplay(game)
			assert(input.length()<=1.0001)
			f.step(game,step,input)
			if game.won or game.lost:
				break
			if j%151==0:
				assert(_state(game))
		assert(game.won and f.clean_rings==10 and game.lives==3)


func _geometry(world: World) -> Vector2i:
	var total := Vector2i.ZERO
	for child in world.find_children("*","MeshInstance3D",true,false):
		if child.is_visible_in_tree():
			var geometry: Mesh = child.mesh
			total.x += geometry.get_faces().size()/3
			total.y += geometry.get_surface_count()
	return total


func _observe(world: World,game: Trial,size: Vector2) -> void:
	var f := game.flight
	var center := Vector2(450.,320.)
	var cam := world.camera
	assert(cam.transform.is_finite())
	var p := (cam.unproject_position(world.craft.plane.position)-size*.5)*640./size.y+center
	assert(p.x>110. and p.x<790. and p.y>100. and p.y<514.)
	assert(world.craft.plane.position==f.position(game))
	assert(world.craft.scout.transform.is_finite())
	if not game.won:
		var index := posmod(f.station,Valley.SLOTS)
		var portal := world.valley.portals[index]
		var rock := world.valley.spires[index]
		assert(portal.visible and portal.position==f.ring(f.station))
		assert(rock.position.is_equal_approx(f.obstacle(f.station)*Vector3(1.,.0,1.)))
		assert(is_equal_approx(rock.scale.y,f.obstacle(f.station).y))
		var goal := (cam.unproject_position(portal.position)-size*.5)*640./size.y+center
		assert(goal.x>44. and goal.x<856. and goal.y>80. and goal.y<534.)


func _scene() -> void:
	var window := SubViewport.new()
	window.render_target_update_mode = SubViewport.UPDATE_DISABLED
	root.add_child(window)
	var world := World.new()
	window.add_child(world)
	var override_mesh := {"vertices":[0,390,0,-386,-270,0,350,-270,0,0,0,330],
		"indices":[0,1,2,0,3,1,0,2,3,1,3,2]}
	world.setup({"seed":5,"design":{"theme":"forest","avatar":"bird","accent":"#ff5522",
		"weather":"rain"},"mesh":override_mesh})
	assert(world.craft.scout.mesh.get_faces().size()==12)
	assert(world.droplets and world.valley.sections.size()==Valley.POOL)
	var body: MeshInstance3D = world.craft.plane.get_node("Airframe")
	var dimensions := body.mesh.get_aabb().size
	assert(dimensions.x>8. and dimensions.y>1.3 and dimensions.z>3.9)
	var children := world.get_child_count()
	var low := Vector2i.ZERO
	for mode in 4:
		window.size = Vector2i(1050,512) if mode in [0,2] else Vector2i(900,640)
		var game := Trial.new(5)
		world.reduced = mode==3
		var level := mode%3
		world.present(game,0.,.016,level)
		assert(world.camera_mode==level and world.craft.scout)
		game.started = true
		for i in 5500:
			game.time += 1./120.
			game.flight.step(game,1./120.,game.flight.autoplay(game))
			if i%6==0:
				var previous := game.avatar
				var heading := game.flight.bank
				world.present(game,game.time,.05,level)
				assert(world.get_child_count()==children and game.avatar==previous and game.flight.bank==heading)
				_observe(world,game,Vector2(window.size))
			if i==5 and mode!=3:
				var count := _geometry(world)
				print("Flight geometry at detail ",level," in triangles and surfaces ",count)
				if mode==0:
					low = count
				else:
					assert(count.x>low.x and count.y>low.y)
				assert(count.x<91000 and count.y<=40)
			if game.won:
				break
		assert(game.won)
		world.switch_camera()
	window.free()


func _run() -> void:
	_physics()
	_contacts()
	_play()
	_scene()
	print("PROTOTYPE_FLIGHT_PASS")
	quit()
