extends SceneTree

# The real fixed-step lagoon in a disposable project. The mock supplies the
# Round counters. --render captures the fixture's own viewport only.
const World := preload("res://games/prototype/reef_world.gd")
const Touch := preload("res://games/prototype/touch_controls.gd")
const Hud := preload("res://games/prototype/world_hud.gd")
const BOARD := Vector2(900, 640)
const Dive := preload("res://games/prototype/diving.gd")
const FIELDS := ["natural", "lunar", "magnet", "tide", "wind"]
const TWISTS := ["rush", "precision", "calm", "gusts", "drift", "pulse"]
class Trial:
	var avatar := Vector2.ZERO
	var velocity := Vector2.ZERO
	var goal := Vector2.ZERO
	var stars: Array[Vector2] = []
	var hazards: Array[Vector2] = []
	var started := false
	var won := false
	var lost := false
	var lives := 3
	var target := 10
	var points := 0
	var score := 0
	var edition := 1
	var time := 0.0
	var beat := 0.0
	var field := "natural"
	var twist := "calm"
	var rules := {"complexity":5, "weather":"clear", "theme":"reef", "accent":"#ff8b23", "title":"Luminous Shoal", "genre":"Undersea adventure", "mechanic":"harvest", "avatar":"bot"}
	var rng := RandomNumberGenerator.new()
	var dive := Dive.new()
	var flight = null
	var expedition = null
	var ocean = null
	var city = null
	var race = null
	var shield := false
	var charge := 2
	var hit_time := 0.0
	var burst_time := 0.0
	var power := "surge"
	var power_time := 0.0
	var modifiers := []
	var streak := 0
	var flock := {"positions":PackedVector2Array(), "velocities":PackedVector2Array()}

	func _init(id: int, count := 10) -> void:
		rng.seed = id * 104729
		beat = rng.randf_range(0, TAU)
		field = FIELDS[id % FIELDS.size()]
		twist = TWISTS[id % TWISTS.size()]
		target = count
		dive.setup(self)

	func precision() -> bool:
		return twist == "precision"

	func ready() -> bool:
		return charge >= 4

	func active() -> bool:
		return power_time > 0

	func _hit() -> void:
		lives -= 1
		hit_time = 1.1
		lost = lives <= 0

	func _collect(_at: Vector2) -> void:
		score += 1
		points += 100
		streak += 1
		burst_time = 0.34
		won = score == target

	func step(dt: float, stick: Vector2) -> void:
		time += dt
		hit_time = maxf(0, hit_time - dt)
		burst_time = maxf(0, burst_time - dt)
		dive.step(self, dt, stick)

class Overlay:
	extends Node2D
	const VIEW_BUTTON := Rect2(674, 16, 83, 74)
	var world: World
	var game := Trial.new(78)
	var size := BOARD
	var level := 1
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


func _state(g: Trial) -> bool:
	var data := []
	var player := {}
	var row := {}
	for key in ["avatar","velocity","goal","stars","hazards","score","target"]:
		player[key] = data.size()
		data.append(g.get(key))
	for item in g.dive.get_script().get_script_property_list():
		if item.usage & PROPERTY_USAGE_SCRIPT_VARIABLE:
			row[item.name] = data.size()
			data.append(g.dive.get(item.name))
	return Dive.valid_state(row,data,[player,row])

func _play() -> void:
	var longest := 0.0
	for i in 64:
		var g := Trial.new(i, 3+i%8)
		var d := (0.54 + 0.15 * (i % 9)) / 120.0
		assert(_state(g))
		g.started = true
		for i_jelly in g.target:
			assert(g.dive.jelly_at(i_jelly,0).distance_to(Dive.START) > 4)
		var last := 0.0
		var score := 0
		for j in 12800:
			g.step(d,g.dive.autoplay(g))
			if g.score != score:
				score = g.score
				longest = maxf(longest, g.time - last)
				last = g.time
			if g.lost or g.won:
				break
			if j % 183 == 0:
				assert(_state(g))
		assert(g.won and g.score == g.target and g.stars.is_empty())
	assert(longest < 12.0)
	print("PROTOTYPE_REEF trials=64 longest_leg=%.2fs" % longest)

func _interactions() -> void:
	var a := Trial.new(15)
	var b := Trial.new(15)
	assert(a.dive.marks == b.dive.marks and a.dive.reefs == b.dive.reefs)
	assert(a.dive.marks != Trial.new(3).dive.marks)
	a.started = true
	b.started = true
	for i in 92:
		a.step(1./120.,Vector2(.59,-.76))
		b.step(1./120.,Vector2(-.59,.76))
	assert(a.dive.altitude > b.dive.altitude and a.avatar.x > b.avatar.x)
	assert(_state(a) and _state(b))
	a.dive.tether = 11
	assert(not _state(a))
	a.dive.tether = -1
	a.dive.pearls_taken = 8
	assert(not _state(a))
	a.dive.pearls_taken = 0
	a.stars.pop_back()
	assert(not _state(a))
	var saved := b.dive.hush[0]
	b.dive.hush[0] = 100.0
	assert(not _state(b))
	b.dive.hush[0] = saved
	# Bypass the suggested pearl and recover a different one first.
	var point := b.dive.marks[4]
	var first := b.goal
	b.avatar = Dive.chart(point)
	b.dive.altitude = point.y
	b.step(1./120.,Vector2.ZERO)
	assert(b.score == 1 and b.goal == first and b.points == 135 and _state(b))
	for quiet in [false,true]:
		var g := Trial.new(12)
		g.started = true
		g.time = 3.03
		var hazard := g.dive.jelly_at(0,g.time)
		g.avatar = Dive.chart(hazard)
		g.dive.altitude = hazard.y
		assert(g.dive.jelly_state(0,g.time) == Dive.ACTIVE)
		if quiet:
			g.dive.action(g)
			assert(g.dive.jelly_state(0,g.time) == Dive.CALM)
		for j in 6:
			g.step(1./120.,Vector2.ZERO)
		assert(g.lives == (3 if quiet else 2))
		if quiet:
			var recovery := g.dive.cooldown
			g.dive.action(g)
			assert(g.dive.cooldown == recovery and _state(g))
	var g := Trial.new(32)
	g.started = true
	g.avatar = Dive.chart(g.dive.marks[2]+Vector3(5,0,0))
	g.dive.altitude = g.dive.marks[2].y
	g.dive.action(g)
	assert(g.dive.tether == 2 and _state(g))
	for i in 85:
		g.step(1./120.,Vector2.UP)
	assert(g.score == 1 and g.points == 100 and not g.dive.available(2))
	assert(_state(g) and g.dive.tether == -1)
	# Coast toward the edge and verify the shelf turns the swimmer back.
	var rim := Trial.new(2)
	rim.started = true
	var outer := 0.0
	var returned := false
	for j in 1860:
		rim.step(1./120.,Vector2.ZERO)
		var distance := rim.avatar.distance_to(Dive.CENTER)/Dive.UNITS
		assert(distance < Dive.RADIUS+.001)
		outer = maxf(outer,distance)
		if outer > 26 and distance < 22:
			returned = true
	assert(returned)

func _new(style: String) -> void:
	if is_instance_valid(world):
		world.free()
	game = Trial.new(78)
	game.rules.weather = style
	if style == "aurora":
		game.rules.theme = "cosmos"
	var spec := {"seed":78, "design":game.rules}
	if style == "clear":
		var data: Array = World.Sculpted._DATA["bot"]
		spec.mesh = {"vertices":data[0],"indices":data[1]}
	else:
		game.rules.avatar = "kite"
	world = World.new()
	overlay.world = world
	overlay.game = game
	view.add_child(world)
	world.setup(spec)
	assert((world.scout != null) == (style=="clear"))

func _observe() -> void:
	var count := 0
	var total := 0
	assert(world.camera.transform.is_finite())
	if game.started:
		assert(world.swimmer.position == game.dive.position(game))
		var pixel := world.camera.unproject_position(world.swimmer.position)-overlay.position
		assert(Rect2(119,109,663,413).has_point(pixel))
	for item in world.find_children("*","GeometryInstance3D",true,false):
		if not item.is_visible_in_tree():
			continue
		var mesh: Mesh = item.mesh if item is MeshInstance3D else item.multimesh.mesh
		var amount: int = 1 if item is MeshInstance3D else item.multimesh.visible_instance_count
		if amount < 1:
			continue
		count += mesh.get_surface_count()
		total += amount * mesh.get_faces().size() / 3
	peak = maxi(peak,total)
	draws = maxi(draws,count)
	props = maxi(props,world._path.visible_instance_count)

func _capture(title: String, detail := 2) -> void:
	var state := [game.avatar,game.goal,game.velocity,game.rng.state,game.dive.pearls_taken,game.dive.altitude,game.time,game.score]
	var previous := overlay.draws
	for i in 20:
		world.present(game,game.time,.05,detail)
	overlay.queue_redraw()
	await process_frame
	await process_frame
	assert(overlay.draws > previous)
	assert(state == [game.avatar,game.goal,game.velocity,game.rng.state,game.dive.pearls_taken,game.dive.altitude,game.time,game.score])
	_observe()
	if title in ["02-current","05-pearl"]:
		# A straight approach keeps the goal clear of both the swimmer and
		# the distance chip, even in the final metres before a catch.
		var point := world._pearls[game.dive.guide()].position
		var from := world.camera.position
		var line := from.direction_to(point)
		assert((world.swimmer.position-from).cross(line).length() > .83)
		var pixel := world.camera.unproject_position(point)-overlay.position
		assert(world._last_tag.has_area() and not world._last_tag.grow(20).has_point(pixel))
		assert(world._obstructed(world.swimmer.position))
		assert(world._obstructed(world._jellies[0].position))
	if output != "":
		await RenderingServer.frame_post_draw
		var frame := view.get_texture().get_image()
		assert(frame != null and not frame.is_empty())
		var filename := output.path_join(title + ".png")
		assert(not FileAccess.file_exists(filename))
		assert(frame.save_png(filename) == OK)

func _shift(p: Vector3,direction: Vector3) -> void:
	game.avatar = Dive.chart(p)
	game.dive.altitude = p.y
	game.dive.heading = atan2(direction.x,-direction.z)
	game.dive.angular = 0.0
	game.dive.pitch = 0.0
	game.dive.stroke = 1.77
	game.dive.speed = 4.65

func _run() -> void:
	if not OS.get_cmdline_user_args().is_empty():
		output = OS.get_cmdline_user_args()[0]
	root.add_child(view)
	view.own_world_3d = true
	view.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	view.msaa_3d = Viewport.MSAA_2X
	root.add_child(display)
	display.texture = view.get_texture()
	display.position = BOARD * .5
	_layout(false)
	view.add_child(overlay)
	_new("clear")
	await _capture("01-title")
	var nodes := world.find_children("*","",true,false).size()
	assert(world.camera.current and world.camera.projection==Camera3D.PROJECTION_PERSPECTIVE)
	game.started = true
	for i in 50:
		game.step(1./120.,game.dive.autoplay(game))
	await _capture("02-current")
	_layout(true)
	game.time = 3.09
	var j := game.dive.jelly_at(0,game.time)
	_shift(j+Vector3(-2,.07,5),Vector3.FORWARD)
	await _capture("03-jelly")
	assert(world._hud_alert >= 0)
	game.dive.action(game)
	for i in 35:
		game.step(1./120.,Vector2.ZERO)
	await _capture("04-pulse")
	assert(world._pulse.visible and game.dive.hush[0] > 0)
	_layout(false)
	game.time = 4.8
	game.dive.sonar = 0
	game.dive.tether = -1
	game.dive.cooldown = 0
	_shift(game.dive.marks[0]+Vector3(0,1.67,4.4),Vector3.FORWARD)
	await _capture("05-pearl")
	world.switch_camera()
	assert(world.camera_mode == 1)
	_shift(Vector3(7,5.1,8),Vector3(0.65,0,-0.73))
	await _capture("06-shelf")
	world.switch_camera()
	assert(world.camera_mode == 2)
	_layout(true)
	game.time = 8.78
	_shift(Vector3(2,15.4,8),Vector3(0.34,0,-1))
	await _capture("07-ray")
	world.switch_camera()
	world.reduced = true
	_layout(false)
	await _capture("08-reduced",0)
	assert(not world._key.shadow_enabled)
	for i in 18:
		game.flock.positions.append(Dive.CENTER+Vector2(12+i*3,2*sin(i*.36)))
		game.flock.velocities.append(Vector2(30,12))
	world.present(game,game.time,.016,1)
	assert(world._wild.visible_instance_count == 18)
	assert(nodes == world.find_children("*","",true,false).size())
	_new("aurora")
	game.started = true
	game.time = 11.6
	_shift(Vector3(-2,8,18), Vector3(0.22,0,-1))
	await _capture("09-midnight")
	assert(world._key.shadow_enabled)
	_play()
	_interactions()
	assert(peak < 126000 and draws < 81 and props <= World.GUIDE_FISH)
	print("PROTOTYPE_REEF triangles=%d surfaces=%d guide_fish=%d" % [peak,draws,props])
	print("PROTOTYPE_REEF_PASS")
	quit()
