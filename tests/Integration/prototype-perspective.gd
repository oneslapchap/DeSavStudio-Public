extends SceneTree

const Main := preload("res://games/prototype/main.gd")
const Round := preload("res://games/prototype/round.gd")
const Touch := preload("res://games/prototype/touch_controls.gd")
const Voyage := preload("res://games/prototype/ocean_voyage.gd")
const Play := preload("res://games/prototype/playtester.gd")
var spec: Dictionary

func _init() -> void:
	var home := OS.get_environment("DESAV_PERSPECTIVE_FIXTURE")
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("Run the editor binary with a disposable profile.")
		quit(1)
		return
	spec = JSON.parse_string(FileAccess.get_file_as_string("res://tempest-reach.json"))
	_run.call_deferred()

func _scene(kind: String, mobile: bool, weather := "") -> Main:
	var data := spec.duplicate(true)
	data.design.mechanic = kind
	if not weather.is_empty():
		data.design.weather = weather
	data.design.features = ["highlights", "rewind"]
	data.design.challenges = ["storm"]
	data.design.saveMode = "scores"
	var file := FileAccess.open("user://view.json", FileAccess.WRITE)
	file.store_string(JSON.stringify(data))
	file.close()
	var ui := Main.new()
	ui.touch_ui = mobile
	root.add_child(ui)
	ui.set_process(false)
	ui.test_mode = true
	return ui

func _key(ui: Main, key: Key, down: bool) -> void:
	var event := InputEventKey.new()
	event.keycode = key
	event.pressed = down
	ui._input(event)

func _finger(ui: Main, index: int, point: Vector2, pressed: bool) -> void:
	var finger := InputEventScreenTouch.new()
	finger.index = index
	finger.position = point + ui.position
	finger.pressed = pressed
	ui._input(finger)

func _slide(ui: Main, at: Vector2) -> void:
	var drag := InputEventScreenDrag.new()
	drag.index = 3
	drag.position = at + ui.position
	ui._input(drag)

func _check_display(ui: Main, lights: bool) -> void:
	var view := ui.stage.perspective
	assert(view and view.viewport.own_world_3d and view.screen.texture == view.viewport.get_texture())
	assert(view.viewport.get_camera_3d() == view.world.camera)
	assert(view.screen.material == view.finish and view.finish.get_shader_parameter("style") == 0)
	assert(view.world.camera.projection == Camera3D.PROJECTION_PERSPECTIVE)
	var scale := Vector2(view.viewport.size) * view.screen.scale
	assert(scale.is_equal_approx(root.get_visible_rect().size))
	assert(view.viewport.size.x * view.viewport.size.y <= 1901600)
	var pos := ui.game.avatar
	for detail in [2,1,0]:
		ui.stage._set_detail(detail)
		view.world.present(ui.game, 2.54, 1.0 / 60, detail)
		assert(view.level == detail)
		assert(view.finish.get_shader_parameter("full_detail") == (detail == 2))
		if lights:
			var sea = view.world
			assert(sea.key.shadow_enabled == (detail > 0))
			assert(sea.water.plane.subdivide_depth == [195,133,93][2-detail])
			assert(sea.weather.rain.multimesh.visible_instance_count == [1350,2400,3920][detail])
			assert(sea.weather.flash > 0.6 and sea.weather.bolt.visible)
			assert(sea.water.water.get_shader_parameter("wave_a").is_equal_approx(Voyage.WAVES[0]))
			assert(is_equal_approx(sea.water.water.get_shader_parameter("magnitude"),ui.game.ocean.swell))
	assert(pos == ui.game.avatar and ui.game.time == 0.0, "LOD and camera cannot change simulation")
	for i in 8 * 60:
		ui.stage.sample_frame(1.0/60)
	assert(view.level == 1)
	for i in 2 * 30:
		ui.stage.sample_frame(1.0/30)
	assert(view.level == 0)

func _run() -> void:
	root.size = Vector2i(2424,1080)
	await process_frame
	var ui := _scene("sail",true)
	await process_frame
	assert(ui.position.x > 255 and ui.position.y == 0.0)
	_check_display(ui,true)
	var view := ui.stage.perspective
	var world = view.world
	var start: Vector3 = world.camera.position
	ui._tap(view.VIEW_BUTTON.get_center())
	assert(world.camera_mode == 1 and not ui.game.started)
	ui._stroke(KEY_C)
	assert(world.camera_mode == 2)
	# A touch beyond the 900-wide board still drives the actual boat.
	var at := Vector2(-105,300)
	_finger(ui,3,at,true)
	assert(ui.game.started and ui.axes == Vector2.UP)
	for i in 230:
		ui.game.step(Round.STEP,ui.axes)
	var ocean = ui.game.ocean
	var a: float = ocean.heading
	var speed: float = ocean.speed
	assert(speed > 3.0 and ocean.trim > 0.98)
	_slide(ui,at + Vector2(102,5))
	assert(ui.axes == Vector2(1,-1))
	for i in 70:
		ui.game.step(Round.STEP,ui.axes)
		if i % 2 == 0:
			world.present(ui.game,ui.game.time,1.0/60,1)
	assert(ocean.heading > a + 0.1 and ocean.turn_rate > 0.1)
	assert(world.camera.position.distance_to(start) > 3 and world.weather.spray.visible)
	assert(absf(world.ship.rotation.z) > 0.001 and absf(world.ship.rotation.x) > 0.001)
	_slide(ui,at + Vector2(0,90))
	assert(ui.axes == Vector2.DOWN)
	for i in 120:
		ui.game.step(Round.STEP,ui.axes)
	assert(ocean.speed < speed*0.4)
	_finger(ui,3,at,false)
	assert(ui.axes == Vector2.ZERO and ui.touch_id == -1)
	ui._tap(Touch.HEADER.get_center())
	assert(ui.paused)
	var index := ui.touch._menu(ui).find("Reduce motion")
	assert(index >= 0)
	ui._tap(ui.touch.menu_rect(index).get_center())
	world.present(ui.game,2.54,1.0/60,1)
	assert(world.reduced and not world.weather.bolt.visible and world.weather.flash == 0)
	assert(world.weather.rain.multimesh.visible_instance_count == 550)
	ui.next_round()
	assert(ui.stage.perspective.world.reduced)
	ui._stroke(KEY_L)
	assert(not ui.stage.perspective.world.reduced)
	ui.queue_free()
	root.size = Vector2i(1334,750)
	await process_frame
	ui = _scene("sail",false)
	await process_frame
	_key(ui,KEY_SPACE,true)
	assert(ui.axes == Vector2.UP and ui.game.started)
	_key(ui,KEY_D,true)
	assert(ui.axes == Vector2(1,-1))
	_key(ui,KEY_D,false)
	_key(ui,KEY_SPACE,false)
	assert(ui.axes == Vector2.ZERO)
	# Supported course and a full-speed contact with a sea stack.
	var reef: Vector2 = ui.game.ocean.reefs[0]
	ui.game.avatar = reef - Vector2.RIGHT
	ui.game.ocean.speed = 8.0
	ui.game.step(Round.STEP,Vector2.UP)
	assert(ui.game.avatar.distance_to(reef) >= Voyage.ROCK_RADIUS and ui.game.lives == 2 and ui.game.ocean.impact > 1)
	ui.restart()
	ui.game.begin()
	for step in 120 * 180:
		ui.game.step(Round.STEP,ui.game.ocean.autoplay(ui.game))
		ui.timeline.record(ui.game)
		if step == 603:
			ui.rewind()
			assert(ui.timeline.used and ui.game.elapsed < 2.2)
		if ui.game.won or ui.game.lost:
			break
	assert(ui.game.won and ui.game.ocean.clean_gates > 0 and ui.timeline.can_replay(ui.game))
	var end := ui.game.avatar
	ui.highlight()
	assert(ui.timeline.playing)
	for i in 200:
		ui.timeline.advance(1.0/60)
		if not ui.timeline.playing:
			break
		ui.stage.perspective.present(ui.timeline.preview,1.0/60,0)
	assert(not ui.timeline.playing and end == ui.game.avatar and ui.game.won)
	ui.queue_free()
	await process_frame
	ui = _scene("sail",true,"aurora")
	await process_frame
	var polar = ui.stage.perspective.world
	assert(polar.water.darkness > 0.7)
	for detail in [2,1,0]:
		ui.stage._set_detail(detail)
		polar.reduced = false
		polar.present(ui.game, 1.53, 1.0/60, detail)
		var sky_time: float = polar.water.sky.get_shader_parameter("aurora_time")
		assert(absf(sky_time) > 0.01 and is_equal_approx(sky_time,polar.water.water.get_shader_parameter("aurora_time")))
		polar.reduced = true
		polar.present(ui.game, 3.1, 1.0/60, detail)
		assert(polar.water.sky.get_shader_parameter("aurora_time") == 0.0)
		assert(polar.weather.flash == 0 and polar.weather.bolt == null)
	ui.queue_free()
	await process_frame
	var original := spec.duplicate(true)
	var crests := {}
	for i in 3:
		spec.gameId = original.gameId + "-" + str(i)
		spec.design.artStyle = ["natural","stylized","graphic"][i]
		spec.edition = i
		ui = _scene("sail",false)
		var stage := ui.stage.perspective
		var art: int = stage.world.ship._canvas.get_shader_parameter("crest")
		assert(art == posmod(str(spec.gameId).hash(),3))
		crests[art] = true
		assert(stage.finish.get_shader_parameter("style") == i)
		assert(stage.finish.get_shader_parameter("refinement") == 0.5*i)
		ui._stroke(KEY_SPACE)
		ui.game.score = 1
		ui.game.burst_time = 0.32
		ui.queue_redraw()
		await process_frame
		ui._stroke(KEY_L)
		assert(stage.world.reduced)
		ui.queue_redraw()
		await process_frame
		ui.next_round()
		ui.toggle_pause()
		ui.next_round()
		assert(ui.stage.perspective.world.ship._canvas.get_shader_parameter("crest") == art)
		ui.queue_free()
		await process_frame
	assert(crests.size() == 3)
	spec = original
	ui = _scene("race",true)
	await process_frame
	_check_display(ui,false)
	ui._tap(ui.stage.perspective.VIEW_BUTTON.get_center())
	assert(ui.stage.perspective.world.camera_mode == 1 and not ui.game.started)
	_finger(ui,3,Vector2(185,300),true)
	ui._tap(Touch.ACTION.get_center())
	assert(ui.game.race.boosting > 0 and ui.touch_id == 3)
	ui._stroke(KEY_L)
	assert(ui.stage.perspective.world.reduced)
	ui.queue_free()
	await process_frame
	ui = _scene("city",true)
	await process_frame
	_check_display(ui,false)
	ui._tap(ui.game.city.job_rect(1).get_center())
	assert(ui.game.city.selected == 1)
	_finger(ui,3,Vector2(493,255),true)
	assert(ui.game.drag and ui.game.cursor != Vector2(493,255))
	_finger(ui,3,Vector2(493,255),false)
	ui.queue_free()
	await process_frame
	var count := 50 if "--sweep" in OS.get_cmdline_user_args() else 4
	var designs := {}
	for i in count:
		var course := spec.duplicate(true)
		course.seed = i*823567 + 43
		course.design.pace = 1 + i % 5
		course.design.twist = ["calm","gusts","drift","precision","rush","pulse"][i%6]
		course.design.complexity = 5-i%5
		course.design.target = 3+i%8
		course.design.weather = ["clear","rain","snow","aurora"][i%4]
		course.design.cues = []
		var round := Round.new(course)
		var nav = round.ocean
		assert(nav.marks == Round.new(course).ocean.marks)
		assert(not designs.has(nav.marks[0]))
		designs[nav.marks[0]] = true
		var attempt := Play.new().play(course)
		assert(attempt.won and attempt.score == round.target, "Failed voyage %d" % i)
	print("PROTOTYPE_PERSPECTIVE courses=",count," touch=2 cameras=3 adaptive_detail=3")
	print("PROTOTYPE_PERSPECTIVE_PASS")
	quit()
