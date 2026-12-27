extends SceneTree

const Main := preload("res://games/prototype/main.gd")
const Touch := preload("res://games/prototype/touch_controls.gd")
const SPEC := {"gameId": "touch", "seed": 4717, "edition": 1, "dimension": "2d",
	"design": {"genre": "Adventure", "title": "Pearl Bay", "pitch": "Bring the pearls home.",
		"mechanic": "expedition", "theme": "reef", "twist": "calm", "avatar": "bot", "pace": 3,
		"target": 6, "accent": "#ffdd77", "activities": ["run", "swim", "sail", "gather", "dash", "fly"],
		"challenges": ["storm"], "features": ["rewind", "highlights", "inventory", "liquid", "bank", "vehicles"]}}

func _init() -> void:
	var home := OS.get_environment("DESAV_TOUCH_FIXTURE")
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		push_error("Run the editor binary with a disposable profile.")
		quit(1)
		return
	_run.call_deferred()

func _scene(kind: String, mobile := true, dimension := "2d", course := false) -> Main:
	var spec := SPEC.duplicate(true)
	spec.design.mechanic = kind
	spec.dimension = dimension
	if course:
		spec.gameId = "touch-courses"
		spec.previousCourses = [{"seed":62,"edition":0,"pace":2,"target":4,"twist":"pulse",
			"weather":"rain","physics":"tide","accent":"#77ccff","theme":"reef","artStyle":"natural"}]
	if kind != "expedition":
		spec.design.features = ["rewind", "highlights"]
	var file := FileAccess.open("user://touch.json", FileAccess.WRITE)
	file.store_string(JSON.stringify(spec))
	file.close()
	var ui := Main.new()
	ui.touch_ui = mobile
	root.add_child(ui)
	ui.set_process(false)
	return ui

func _contact(ui: Main, id: int, point: Vector2, down: bool, cancel := false) -> void:
	var finger := InputEventScreenTouch.new()
	finger.index = id
	finger.position = point + ui.position
	finger.pressed = down
	finger.canceled = cancel
	ui._input(finger)

func _slide(ui: Main, point: Vector2) -> void:
	var drag := InputEventScreenDrag.new()
	drag.index = 0
	drag.position = point + ui.position
	ui._input(drag)

func _tap(ui: Main, point: Vector2) -> void:
	_contact(ui, 1, point, true)
	_contact(ui, 1, point, false)

func _menu(ui: Main, action: String) -> void:
	var index := ui.touch._menu(ui).find(action)
	assert(index >= 0)
	_tap(ui, ui.touch.menu_rect(index).get_center())

func _run() -> void:
	root.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_EXPAND
	root.size = Vector2i(2424, 1080)
	await process_frame
	var ui := _scene("race")
	await process_frame
	assert(ui.position.x > 260 and ui.position.y == 0, "Wide viewport has centered gameplay")
	assert(ui.stage.touch_ui and "steer" in ui.controls() and "Space" not in ui.controls())
	_tap(ui, Vector2(-110, 340))
	assert(not ui.game.started, "Decorative side scenery cannot fire a control")
	_contact(ui, 0, Vector2(220, 270), true)
	assert(ui.game.started and ui.axes == Vector2.UP)
	_slide(ui, Vector2(316, 361))
	assert(ui.axes == Vector2(1, 1))
	_tap(ui, Vector2(495, 327))
	assert(ui.game.race.boosting > 0 and ui.touch_id == 0)
	ui.game.charge = 2
	_tap(ui, Touch.POWER.get_center())
	assert(ui.game.active() and ui.touch_id == 0)
	_contact(ui, 0, Vector2(316, 361), false, true)
	assert(ui.axes == Vector2.ZERO and ui.touch_id == -1)
	_tap(ui, Touch.HEADER.get_center())
	assert(ui.paused)
	_menu(ui, "Restart")
	assert(not ui.game.started)
	ui.queue_free()

	root.size = Vector2i(1334, 750)
	await process_frame
	ui = _scene("expedition")
	await process_frame
	assert(ui.position.x > 100 and ui.position.x < 130)
	var world := ui.game.expedition
	_contact(ui, 0, Vector2(320, 278), true)
	_slide(ui, Vector2(320, 236))
	assert(ui.game.cursor.is_equal_approx(Vector2(320, 236)))
	_tap(ui, Touch.ACTION.get_center())
	assert(world.dash > 0 and ui.game.drag)
	_tap(ui, Touch.FLIGHT.get_center())
	assert(ui.game.flying)
	_tap(ui, Touch.FLIGHT.get_center())
	ui.game.encounters.loot = 55
	_tap(ui, Touch.SCORE.get_center())
	assert(ui.game.encounters.banked == 55 and ui.game.drag)
	assert(not world.voyage.can_transfer(ui.game, world))
	var vessel := world.voyage.ships[0]
	ui.game.avatar = vessel.at
	_tap(ui, vessel.at)
	assert(world.voyage.helm == vessel)
	for i in 60:
		ui.game.step(Main.Round.STEP, Vector2.ZERO)
		ui.timeline.record(ui.game)
	_tap(ui, Touch.HEADER.get_center())
	assert(ui.paused and not ui.game.drag)
	_menu(ui, "How to play")
	assert(ui.reading)
	_tap(ui, Touch.HEADER.get_center())
	_menu(ui, "Pack")
	assert(ui.packing)
	_tap(ui, Main.Inventory.CLOSE.get_center())
	assert(not ui.packing and ui.paused)
	_menu(ui, "Rewind")
	assert(ui.timeline.used and not ui.paused)
	ui.queue_free()

	root.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_KEEP
	await process_frame
	for kind in ["sling", "sail", "switch", "deflect", "harvest", "orbit", "stack", "glide", "echo"]:
		ui = _scene(kind)
		assert(ui.position.is_zero_approx())
		_contact(ui, 0, Vector2(365, 250), true)
		_slide(ui, Vector2(650, 310))
		assert(ui.game.started)
		if kind == "switch":
			assert(ui.game.lane == 2)
		if kind in ["sail", "sling", "deflect", "harvest"]:
			assert(ui.game.drag and ui.game.cursor == Vector2(650, 310))
		_contact(ui, 0, Vector2(650, 310), false)
		assert(not ui.game.drag and (kind != "sling" or ui.game.flying))
		await process_frame
		ui.queue_free()

	ui = _scene("duel")
	_tap(ui, Vector2(454, 235))
	var initial := ui.game.duel.weapon
	_contact(ui, 0, Vector2(442, 210), true)
	_slide(ui, Vector2(442, 300))
	_contact(ui, 0, Vector2(442, 312), false)
	assert(ui.game.started and ui.game.duel.weapon != initial, "One down swipe swaps once")
	ui.queue_free()
	ui = _scene("duel", false)
	ui._stroke(KEY_Q)
	assert(ui.game.started and ui.game.duel.weapon != initial)
	ui.queue_free()

	ui = _scene("city")
	_tap(ui, ui.game.city.job_rect(1).get_center())
	assert(ui.game.started and ui.game.city.selected == 1 and not ui.game.drag)
	_contact(ui, 0, Vector2(454, 235), true)
	_slide(ui, Vector2(520, 285))
	assert(ui.game.drag and ui.game.cursor == Vector2(520, 285))
	_tap(ui, Touch.ACTION.get_center())
	assert(ui.game.city.mission == 0 and ui.game.drag)
	_contact(ui, 0, Vector2(520, 285), false)
	ui.queue_free()
	ui = _scene("city", false)
	ui._tap(ui.game.city.ACTION.get_center())
	assert(ui.game.started and ui.game.city.mission == 0 and not ui.game.drag)
	ui.queue_free()

	ui = _scene("workshop")
	var index := (ui.game.workshop.pick + 1) % 4
	_tap(ui, ui.game.workshop.card(index).get_center())
	assert(ui.game.started and ui.game.workshop.pick == index)
	ui.queue_free()
	ui = _scene("workshop", false)
	ui._stroke(KEY_4)
	assert(ui.game.started and ui.game.workshop.pick == 3)
	ui.queue_free()

	ui = _scene("expedition", false)
	assert("Space" in ui.controls() and not ui.stage.touch_ui)
	ui._stroke(KEY_SPACE)
	ui._tap(Main.PAUSE.get_center())
	assert(ui.paused)
	ui._stroke(KEY_P)
	ui._tap(Main.Inventory.BUTTON.get_center())
	assert(ui.packing)
	ui._stroke(KEY_I)
	var mouse := InputEventMouseButton.new()
	mouse.button_index = MOUSE_BUTTON_LEFT
	mouse.pressed = true
	mouse.position = Vector2(300, 203)
	ui._input(mouse)
	assert(ui.game.drag and ui.game.cursor == mouse.position)
	mouse.pressed = false
	ui._input(mouse)
	assert(not ui.game.drag)
	ui.queue_free()
	await process_frame
	ui = _scene("sail",true,"3d",true)
	await process_frame
	assert(ui.progress.name()=="Voyage 2" and ui.game.target==6)
	_tap(ui,Touch.MODES.get_center())
	assert(ui.progress.name()=="Voyage 1" and ui.game.seed_value==62 and ui.game.target==4)
	_tap(ui,Touch.MODES.get_center())
	assert(ui.progress.name()=="Storm")
	ui._stroke(KEY_TAB)
	assert(ui.progress.name()=="Voyage 2" and ui.game.seed_value==4717)
	ui.queue_free()
	await process_frame
	# Same actions on a true 3D trail camera. Hit tests must follow the
	# projected world on a wide viewport and return after a screen resize.
	for mobile in [true,false]:
		root.size = Vector2i(2424,1080) if mobile else Vector2i(1280,720)
		await process_frame
		ui = _scene("expedition",mobile,"3d")
		await process_frame
		var view = ui.stage.perspective
		var islands = view.world
		assert(view and view.has_lens() and ui.stage.rendered())
		var original_lens: int = islands.camera_mode
		_tap(ui,view.VIEW_BUTTON.get_center())
		assert(islands.camera_mode != original_lens and not ui.game.started)
		ui._stroke(KEY_C)
		assert(islands.camera_mode == original_lens)
		_contact(ui,0,Vector2(355,322),true)
		var heading := Vector2(365,214)
		_slide(ui,heading)
		var dest: Vector2 = islands.steering(ui.game,heading,view.size)
		assert(ui.game.drag and ui.game.cursor.is_equal_approx(dest) and not dest.is_equal_approx(heading))
		_tap(ui,Touch.ACTION.get_center())
		assert(ui.game.expedition.dash > 0 and ui.game.drag)
		_tap(ui,ui.touch._flight_rect(ui.game).get_center())
		assert(ui.game.flying)
		_tap(ui,ui.touch._flight_rect(ui.game).get_center())
		ui.game.encounters.loot = 55
		_tap(ui,Touch.WORLD_SCORE.get_center())
		assert(ui.game.encounters.banked == 55 and ui.game.drag)
		_contact(ui,0,heading,false)
		assert(not ui.game.drag)
		var ground: Vector2 = islands.motion(Vector2.UP)
		assert(is_equal_approx(ground.length(),1.0))
		assert(absf(ground.dot(islands.motion(Vector2.RIGHT))) < 0.0001)
		_tap(ui,Touch.HEADER.get_center())
		_menu(ui,"Pack")
		assert(ui.packing)
		_tap(ui,Main.Inventory.CLOSE.get_center())
		assert(not ui.packing and ui.paused)
		_menu(ui,"Reduce motion")
		assert(islands.reduced)
		_menu(ui,"Resume")
		assert(not ui.paused)
		ui.restart()
		ui.game.begin()
		var harbor := ui.game.expedition
		var boat := harbor.voyage.ships[0]
		ui.game.avatar = boat.at
		ui.stage.refresh(ui.game,false)
		await process_frame
		var tag: Vector2 = islands.vessel_point(ui.game)
		assert(tag.is_finite())
		_tap(ui,tag)
		assert(harbor.voyage.helm == boat)
		ui.queue_free()
		await process_frame

	for kind in ["duel","workshop","glide","harvest","switch"]:
		ui = _scene(kind,true,"3d")
		await process_frame
		assert(ui.stage.perspective and ui.stage.rendered())
		if kind in ["switch","harvest"]:
			var lens = ui.stage.perspective.world
			var initial_mode: int = lens.camera_mode
			_tap(ui,ui.stage.perspective.VIEW_BUTTON.get_center())
			assert(lens.camera_mode != initial_mode and not ui.game.started)
			_contact(ui,0,Vector2(301,277),true)
			assert(ui.game.started and ui.touch_id == 0)
			_slide(ui,Vector2(340,221))
			if kind == "harvest":
				assert(ui.game.dive and ui.axes.x > 0 and ui.axes.y < 0)
				_tap(ui,Touch.ACTION.get_center())
				assert(ui.game.dive.sonar > 0 and ui.touch_id == 0 and ui.axes.y < 0)
				ui.game.dive.cooldown = 0.0
				_tap(ui,Vector2(412,237))
				assert(ui.game.dive.cooldown > 0 and ui.touch_id == 0)
			else:
				assert(ui.game.parkour and is_equal_approx(ui.axes.x,.5))
				assert(not ui.game.parkour.grounded and ui.game.velocity.y > 0.0)
				ui.game.parkour.command = 0.0
				_slide(ui,Vector2(340,206))
				assert(ui.game.parkour.command == 0.0)
				_slide(ui,Vector2(340,277))
				_slide(ui,Vector2(340,206))
				assert(ui.game.parkour.command > 0)
			_contact(ui,0,Vector2(340,206),false,true)
			assert(ui.touch_id == -1 and ui.axes == Vector2.ZERO)
		elif kind == "glide":
			var flight = ui.stage.perspective.world
			var camera: int = flight.camera_mode
			assert(ui.game.flight and not flight.reduced)
			ui._stroke(KEY_C)
			ui._stroke(KEY_L)
			assert(flight.camera_mode != camera and flight.reduced and not ui.game.started)
			_contact(ui,0,Vector2(300,260),true)
			assert(ui.game.started and ui.axes == Vector2.ZERO)
			_slide(ui,Vector2(378,182))
			assert(ui.axes.is_equal_approx(Vector2(1,-1).normalized()))
			_contact(ui,0,Vector2(378,182),false)
			assert(ui.axes == Vector2.ZERO)
		elif kind == "duel":
			_tap(ui,Vector2(450,309))
			var weapon := ui.game.duel.weapon
			_contact(ui,0,Vector2(320,218),true)
			_slide(ui,Vector2(320,367))
			_contact(ui,0,Vector2(320,380),false)
			assert(ui.game.duel.weapon != weapon)
		else:
			var part := (ui.game.workshop.pick + 1)%4
			_tap(ui,ui.game.workshop.card(part).get_center())
			assert(ui.game.started and ui.game.workshop.pick == part)
		_tap(ui,Touch.HEADER.get_center())
		assert(ui.paused)
		_menu(ui,"Restart")
		assert(not ui.game.started)
		ui.queue_free()
		await process_frame
	print("PROTOTYPE_TOUCH_PASS")
	quit()
