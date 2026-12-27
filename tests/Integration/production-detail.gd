extends SceneTree

const Main := preload("res://games/prototype/main.gd")
const View := preload("res://games/prototype/view.gd")
const Round := preload("res://games/prototype/round.gd")
const SPEC := {"seed": 4717, "edition": 0, "dimension": "2d", "gameId": "prototype-test-0",
	"design": {"mechanic": "orbit", "theme": "forest", "twist": "calm", "avatar": "bot", "pace": 3,
	"title": "Firefly", "genre": "Arcade", "pitch": "Collect stars", "target": 6,
	"accent": "#ffdd77", "features": ["rewind", "highlights"], "activities": ["run", "sail", "swim", "gather", "fight", "fly"]}}

class Stage extends Main:
	func _ready() -> void:
		test_mode = true
		touch_ui = false
		progress.setup(original_spec, true)
		_build_stage()

func _init() -> void:
	_verify.call_deferred()

func _verify() -> void:
	var render := "--render" in OS.get_cmdline_user_args()
	var sample: Image
	for level in 4:
		var frame := await _test_board(level, render)
		if render and sample:
			var body := 0
			var hud := 0
			for y in range(640):
				for x in range(900):
					if sample.get_pixel(x, y) != frame.get_pixel(x, y):
						if y > 115 and y < 518:
							body += 1
						elif y < 100:
							hud += 1
			assert(body > 30, "Each animation tier must change the character")
			assert(hud > 100, "Each interface tier must change the HUD")
			print("DETAIL_RENDER ", level, " changed ", body, " playfield pixels and ", hud, " header pixels")
		sample = frame
	for kind in ["race", "duel", "glide", "switch", "harvest", "sail", "city", "expedition", "workshop"]:
		await _test_world(kind)
	print("PRODUCTION_DETAIL_PASS")
	quit()

func _test_board(level: int, render: bool) -> Image:
	var spec := SPEC.duplicate(true)
	if level:
		spec.merge({"animationDetail": level, "interfaceDetail": level, "performanceDetail": level})
	var viewport := SubViewport.new()
	viewport.size = Vector2i(900, 640)
	viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(viewport)
	var ui := Stage.new()
	ui.original_spec = spec
	viewport.add_child(ui)
	var budget = ui.stage.budget
	var anim = ui.stage.presentation
	var game = ui.game
	ui.stage.atmosphere.t = 0.0
	assert(anim.animation == level and anim.interface_level == level and budget.tier == level)
	var mirror := Round.new(SPEC)
	game.begin()
	mirror.begin()
	for step in 18:
		game.step(Round.STEP, Vector2.ZERO)
		mirror.step(Round.STEP, Vector2.ZERO)
		ui.stage.refresh(game, false, Round.STEP)
	assert(game.time == mirror.time and game.avatar == mirror.avatar and game.rng.state == mirror.rng.state)
	assert((anim.angle != 0.0) == (level >= 1))
	assert((anim.stretch != Vector2.ONE) == (level >= 2))
	assert((anim.caption(game) != "") == (level >= 2))
	var style = budget.panel(Color("ddffee"), 11)
	assert((style == budget.panel(Color("ddffee"), 11)) == (level >= 1))
	var hits: int = budget.label_hits
	for i in 2:
		budget.fit(ui.font, "A long heading that must shrink", 112, 22)
	assert((budget.label_hits > hits) == (level >= 2))
	for i in 60:
		budget.preview(1.0 / 60.0, true)
	assert(budget.previews_skipped == (30 if level == 3 else 0))
	assert(budget.preview(1.0 / 120.0, false) > 0.0)
	var before: int = ui.stage.detail
	for i in 30:
		ui.stage.sample_frame(1.0 / 30.0)
	assert(ui.stage.detail == before - (1 if level == 3 else 0))
	ui.stage._set_detail(before)
	for i in 225:
		budget.panel(Color.from_hsv(i / 225.0, 0.7, 0.9), 8)
		budget.fit(ui.font, str(i), 150, 17)
	assert(budget.styles.size() <= budget.STYLE_LIMIT and budget.labels.size() <= budget.TEXT_LIMIT)
	ui.queue_redraw()
	await process_frame
	await process_frame
	var frame: Image
	if render:
		await RenderingServer.frame_post_draw
		frame = viewport.get_texture().get_image()
	if level == 3:
		game._collect(game.avatar)
		ui.stage.refresh(game, false)
		assert("points" in anim.caption(game))
		game._hit()
		ui.stage.refresh(game, false)
		assert("Hit" in anim.caption(game))
		ui.toggle_help()
		ui._stroke(KEY_1)
		assert(not anim.option(0) and ui.reading)
		ui._tap(anim.option_rect(1).get_center())
		assert(not anim.option(1) and anim.caption(game).is_empty() and ui.reading)
		ui._stroke(KEY_3)
		ui._stroke(KEY_4)
		assert(not anim.option(2) and anim.steady(null) and ui.reading)
		ui.touch_ui = true
		await process_frame
		ui.toggle_help()
		ui.restart()
		assert(anim.angle == 0.0 and anim.stretch == Vector2.ONE and anim.steady(null))
		print("DETAIL_CACHE ", budget.style_hits, " panel hits, ", budget.label_hits, " label hits, ", budget.previews_skipped, " previews skipped")
	viewport.queue_free()
	await process_frame
	return frame

func _test_world(kind: String) -> void:
	var spec := SPEC.duplicate(true)
	spec.design.mechanic = kind
	spec.dimension = "3d"
	spec.merge({"animationDetail": 3, "interfaceDetail": 3, "performanceDetail": 3})
	var view := View.new()
	root.add_child(view)
	view.setup(spec)
	var game := Round.new(spec)
	game.begin()
	view.refresh(game, false)
	var scene := view.perspective
	var anim := view.presentation
	var actor: Node3D = anim._actor
	var base: Basis = anim._base
	var head: int = anim._head
	var look: Quaternion = anim._look
	var rig: Skeleton3D = anim._rig
	if kind in ["duel", "switch"]:
		assert(not rig.get_bone_pose_rotation(head).is_equal_approx(look))
	if kind in ["glide", "sail", "expedition", "city"]:
		assert(anim._hinges.size() > 0)
	assert(not actor.basis.is_equal_approx(base))
	anim.restore()
	assert(actor.basis.is_equal_approx(base))
	if rig:
		assert(rig.get_bone_pose_rotation(head).is_equal_approx(look))
	if scene.has_lens():
		scene.world.reduced = true
	else:
		anim.preferences[3] = true
	view.refresh(game, false)
	assert(anim._actor == null and anim.angle == 0.0)
	view.budget.modal(scene.viewport, true)
	assert(scene.viewport.render_target_update_mode == SubViewport.UPDATE_ONCE)
	view.budget.modal(scene.viewport, false)
	assert(scene.viewport.render_target_update_mode == SubViewport.UPDATE_WHEN_VISIBLE)
	view.budget.modal(scene.viewport, false, true)
	assert(scene.viewport.render_target_update_mode == SubViewport.UPDATE_ONCE)
	view.budget.modal(scene.viewport, false, false)
	assert(scene.viewport.render_target_update_mode == SubViewport.UPDATE_WHEN_VISIBLE)
	view.queue_free()
	await process_frame
