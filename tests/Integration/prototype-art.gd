extends SceneTree

const View := preload("res://games/prototype/view.gd")
const Round := preload("res://games/prototype/round.gd")
const Timeline := preload("res://games/prototype/timeline.gd")
const SPEC := {"seed": 4717, "edition": 1, "dimension": "2d", "design": {
	"mechanic": "orbit", "theme": "forest", "twist": "calm", "avatar": "bot", "pace": 3,
	"target": 6, "accent": "#ffdd77", "features": ["rewind", "highlights"],
	"cues": [{"name": "Wisp", "species": "birds", "behavior": "follow", "count": 12,
		"agility": 7, "cohesion": 6, "separation": 5}]}}
const SETTINGS := {"forest": "breeze", "reef": "rain", "glacier": "snow", "cosmos": "aurora",
	"desert": "clear", "garden": "fireflies", "neon": "clear", "dusk": "rain"}

func _init() -> void:
	if not OS.is_debug_build():
		quit(1)
		return
	if "--render" in OS.get_cmdline_user_args():
		_compare_graphics.call_deferred()
	else:
		_exercise.call_deferred()

func _compare_graphics() -> void:
	for dimension in ["2d", "3d"]:
		var spec := SPEC.duplicate(true)
		spec.dimension = dimension
		spec.platform = "web"
		if dimension == "3d":
			spec.design.mechanic = "race"
		var before := await _frame(spec)
		spec.design.visualDetail = 1
		var after := await _frame(spec)
		var different := 0
		for y in range(120, 500, 4):
			for x in range(60, 840, 4):
				var a := before.get_pixel(x, y)
				var b := after.get_pixel(x, y)
				if maxf(absf(a.r - b.r), maxf(absf(a.g - b.g), absf(a.b - b.b))) >= 0.035:
					different += 1
		assert(different > 920, "The graphics pass must visibly change at least 5% of the gameplay area")
		print("GRAPHICS_RENDER ", dimension, " changed ", different, " of 18525 samples at low detail")
	var native := SPEC.duplicate(true)
	native.dimension = "3d"
	native.platform = "desktop"
	native.edition = 0
	native.design.mechanic = "race"
	native.design.visualDetail = 6
	await _frame(native)
	native.design.mechanic = "sail"
	native.design.weather = "rain"
	await _frame(native)
	print("PROTOTYPE_ART_PASS")
	quit()

func _frame(spec: Dictionary) -> Image:
	var viewport := SubViewport.new()
	viewport.size = Vector2i(900, 640)
	viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(viewport)
	var scene := View.new()
	viewport.add_child(scene)
	scene.setup(spec)
	if spec.platform == "desktop":
		scene._set_detail(2)
		assert(scene.perspective.viewport.size.x > 900 * 1.55)
		assert(scene.perspective.viewport.size.length_squared() <= Vector2i(1640, 1167).length_squared())
		assert(scene.perspective.viewport.msaa_3d == Viewport.MSAA_4X)
		scene._set_detail(0)
		assert(scene.perspective.viewport.size == Vector2i(765, 544))
		assert(scene.perspective.viewport.msaa_3d == Viewport.MSAA_DISABLED)
		print("GRAPHICS_RENDER adaptive 3D resolution and edge smoothing")
	var game := Round.new(spec)
	game.begin()
	scene.refresh(game, false)
	if spec.design.mechanic == "sail":
		var sea = scene.perspective.world
		sea.present(game, 0.1, 0.016, 2)
		assert(sea.water.plane.subdivide_width > 195)
		assert(sea.water.water.get_shader_parameter("sail_reflection") > 0.0)
		assert(sea.weather.spray.multimesh.instance_count > 580)
		sea.present(game, 0.2, 0.016, 0)
		assert(sea.water.plane.subdivide_width == 93)
		assert(sea.water.water.get_shader_parameter("sail_reflection") == 0.0)
		scene._set_detail(2)
		scene.refresh(game, false)
		print("GRAPHICS_RENDER refined waves, sail reflection and spray with adaptive low fallback")
	await RenderingServer.frame_post_draw
	await RenderingServer.frame_post_draw
	var frame := viewport.get_texture().get_image()
	viewport.queue_free()
	return frame

func _exercise() -> void:
	for dimension in ["2d", "3d"]:
		for style in ["stylized", "natural", "graphic"]:
			for example in SETTINGS.keys() + ["islands"]:
				var theme: String = "reef" if example == "islands" else example
				var spec := SPEC.duplicate(true)
				spec.dimension = dimension
				spec.design.theme = theme
				spec.design.weather = SETTINGS[theme]
				if style != "stylized":
					spec.design.artStyle = style
				if example == "islands":
					spec.design.mechanic = "expedition"
					spec.design.activities = ["run", "sail", "swim", "gather", "fight", "fly"]
					spec.design.features.append_array(["inventory", "liquid", "terrain", "vehicles", "boss", "tides"])
				var scene := View.new()
				scene.touch_ui = true
				root.add_child(scene)
				scene.setup(spec)
				scene._set_detail(0)
				var game := Round.new(spec)
				var clip := Timeline.new()
				clip.setup(game)
				game.begin()
				scene.refresh(game, false)
				var fx := scene.atmosphere
				if scene.perspective:
					assert(fx == null and scene.model == null)
					assert(scene.perspective.finish.get_shader_parameter("style") == ["natural","stylized","graphic"].find(style))
				else:
					assert(fx.art.style == style and scene.sky == fx.art.sky)
				game.flock.positions[0] = game.avatar + Vector2(26, 0)
				game._collect(game.avatar)
				game._hit()
				game.activate()
				game.step(Round.STEP, Vector2.ZERO)
				var state := clip._capture(game).data
				scene.refresh(game, false)
				await process_frame
				await process_frame
				assert(scene.rendered() and game.reactions._reached > 0)
				if scene.perspective:
					assert(scene.perspective.viewport.get_camera_3d() == scene.perspective.world.camera)
				else:
					assert(fx.particle_count > fx.budget(18) + fx.budget(11) + fx.budget(14))
				assert(clip._capture(game).data == state, "Drawing and particles must leave the round unchanged")
				if scene.model:
					assert(scene.model.used < scene.model.MAX_PIECES and scene.model.paint.size() < scene.model.MAX_PAINT)
					assert(scene.model._key.light_color == fx.art.key_color)
					if style == "graphic" and theme == "reef":
						_stress(scene.model)
				elif fx and style == "natural":
					assert(fx.art._orb != null)
				if theme == "forest":
					_particles(fx)
				scene.queue_free()
				await process_frame
	print("PROTOTYPE_ART_PASS")
	quit()

func _particles(fx: View.Weather) -> void:
	fx.set_detail(2)
	for i in 12:
		fx._emit(Vector2(400, 286), fx.Effect.SPARK, 18)
	assert(fx.particle_count == fx.MAX_PARTICLES)
	var first := fx.particles[0]
	var start := first.at
	var vertical := first.velocity.y
	fx._step_particles(0.05)
	assert(first.at != start and first.velocity.y > vertical)
	fx.set_detail(0)
	assert(fx.particle_count == fx.budget(fx.MAX_PARTICLES))
	for i in 90:
		fx._step_particles(1.0 / 60)
	assert(fx.particle_count == 0 and fx.particles.size() == fx.MAX_PARTICLES)
	fx.art.update("clear", 0)
	var sun := fx.art.energy
	fx.art.update("rain", 0)
	assert(fx.art.energy < sun)

func _stress(model: View.Diorama) -> void:
	model.begin_frame()
	for i in model.MAX_PIECES + 48:
		model.put("orb", Vector2(450, 320), Vector2(8, 8), Color.from_hsv(i / 500.0, 0.4, 0.9), 0, 0, 0)
	model.end_frame()
	assert(model.pool.size() == model.MAX_PIECES and model.paint.size() == model.MAX_PAINT)
	for i in 1024:
		model._paint(Color.from_hsv(i / 1024.0, 0.7, 0.53, i / 1024.0))
	assert(model._aliases.size() <= 512 and model.paint.size() == model.MAX_PAINT)
	model.begin_frame()
	model.end_frame()
	assert(not model.pool[0].visible)
