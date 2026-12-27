extends SceneTree

# Drive the same main scene, input handling, fixed simulation and adaptive renderer as play.
const Main := preload("res://games/prototype/main.gd")
const Touch := preload("res://games/prototype/touch_controls.gd")
const SCENE := preload("res://games/prototype/main.tscn")
const SPEC := {"gameId": "benchmark", "seed": 4717, "edition": 1, "dimension": "3d",
	"design": {"genre": "Adventure", "title": "Reef crossing", "pitch": "Bring the pearls home.",
		"mechanic": "expedition", "theme": "reef", "twist": "calm", "avatar": "bot", "pace": 3,
		"target": 9, "accent": "#ffdd77", "weather": "rain", "artStyle": "natural",
		"surface": "water", "physics": "tide", "power": "surge",
		"rules": ["resonance", "patience", "combo", "battery"],
		"activities": ["run", "swim", "sail", "gather", "dash", "fly", "fight", "rescue"],
		"features": ["rewind", "highlights", "inventory", "liquid", "bank", "vehicles",
			"companion", "rival", "boss", "tides", "terrain"],
		"cues": [{"name": "Shoal", "species": "fish", "behavior": "guide", "count": 32,
			"agility": 7, "cohesion": 6, "separation": 5},
			{"name": "Gulls", "species": "birds", "behavior": "follow", "count": 24,
			"agility": 6, "cohesion": 5, "separation": 7}]}}
const TIERS := ["low", "standard", "high"]
const WARMUP_US := 2_000_000
const MEASURE_US := 15_000_000

var ui: Main
var structural := false
var frames := 0
var first := -1
var start := -1
var previous := 0
var intervals := PackedInt64Array()
var tier_frames := {"low": 0, "standard": 0, "high": 0}
var peak_meshes := 0
var peak_batched := 0
var goals := 0
var kind := OS.get_environment("DESAV_BENCH_SCENE")
var spec := SPEC.duplicate(true)
var peak_draws := 0
var last_at: Vector2
var distance := 0.0
var drags := 0
var actions := 0
var flights := 0
var powers := 0
var restarts := 0
var resumes := 0
var next_action := 0.15
var next_flight := 0.8

func _init() -> void:
	var home := OS.get_environment("DESAV_BENCH_HOME")
	structural = "--structural" in OS.get_cmdline_user_args()
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or \
			not ProjectSettings.globalize_path("user://").begins_with(home + "/") or \
			structural != (DisplayServer.get_name() == "headless"):
		push_error("Run the benchmark launcher with its disposable profile and matching renderer.")
		quit(1)
		return
	OS.low_processor_usage_mode = false
	_run.call_deferred()

func _run() -> void:
	var file := FileAccess.open("user://benchmark.json", FileAccess.WRITE)
	if kind == "sail":
		spec = JSON.parse_string(FileAccess.get_file_as_string("res://sail.json"))
		spec.gameId = "benchmark"
	elif kind != "expedition":
		spec.design.mechanic = kind
		spec.design.surface = "water" if kind == "harvest" else "dry"
		spec.design.physics = "natural"
		spec.design.activities = []
		spec.design.features = ["ghost"] if kind == "race" else []
		spec.design.target = 4 if kind == "workshop" else 7
		spec.design.title = kind.capitalize()
	file.store_string(JSON.stringify(spec))
	file.close()
	ui = SCENE.instantiate()
	ui.touch_ui = true
	root.add_child(ui)
	ui.set_process_input(false)
	current_scene = ui
	root.get_node("GameSound")._bind()
	assert(ui.stage.perspective and ui.stage.perspective.viewport.get_camera_3d())
	if kind == "expedition":
		assert(ui.game.expedition.liquid and ui.stage.perspective.world._bot.mesh is ArrayMesh)
	process_frame.connect(_drive)
	if structural:
		process_frame.connect(_sample)
	else:
		RenderingServer.frame_post_draw.connect(_sample)

func _contact(id: int, point: Vector2, down: bool) -> void:
	var event := InputEventScreenTouch.new()
	event.index = id
	event.position = ui.get_global_transform_with_canvas() * point
	event.pressed = down
	ui._input(event)

func _tap(button: Rect2) -> void:
	_contact(1, button.get_center(), true)
	_contact(1, button.get_center(), false)

func _drive() -> void:
	# Focus loss normally pauses play. Resume this synthetic fixture and renew the gesture.
	if ui.paused:
		ui.toggle_pause()
		resumes += 1
	goals = maxi(goals,ui.game.score)
	if ui.game.won or ui.game.lost:
		ui._stroke(KEY_R)
		next_action = 0.15
		next_flight = 0.8
		restarts += 1
		last_at = ui.game.avatar
	if kind != "expedition":
		_drive_course()
		return
	var game := ui.game
	var t := game.elapsed
	var point := Vector2(446 + 302 * sin(0.82 * t), 305 + 106 * sin(1.64 * t))
	if ui.touch_id == -1:
		_contact(0, point, true)
	else:
		var event := InputEventScreenDrag.new()
		event.index = 0
		event.position = ui.get_global_transform_with_canvas() * point
		ui._input(event)
		if game.drag and game.cursor.is_finite() and game.cursor.distance_to(game.avatar) > 0.1:
			drags += 1
	if t >= next_action:
		next_action += 1.15
		var before := game.expedition.cooldown
		_tap(Touch.ACTION)
		if game.expedition.cooldown > before:
			actions += 1
	if t >= next_flight:
		next_flight += 2.2
		var before := game.flying
		_tap(ui.touch._flight_rect(game))
		if game.flying != before:
			flights += 1
	if game.ready():
		_tap(Touch.POWER)
		if game.active():
			powers += 1

func _drive_course() -> void:
	var game := ui.game
	if not game.started:
		ui._stroke(KEY_SPACE)
	if game.kind in ["race","sail","glide","switch","harvest"]:
		var anchor := Vector2(293,390)
		if ui.touch_id == -1:
			_contact(0,anchor,true)
		var axes: Vector2
		if game.dive:
			axes = game.dive.autoplay(game)
		elif game.parkour:
			axes = game.parkour.autoplay(game)
		elif game.flight:
			axes = game.flight.autoplay(game)
		else:
			axes = game.ocean.autoplay(game) if game.ocean else game.race.autoplay(game)
		var at := anchor + (axes*78.0 if game.flight or game.dive or game.parkour else Vector2(axes.x*77.0,65.0 if axes.y > 0 else 0.0))
		var gesture := InputEventScreenDrag.new()
		gesture.position = ui.get_global_transform_with_canvas() * at
		gesture.index = 0
		ui._input(gesture)
		if ui.axes.is_equal_approx(axes):
			drags += 1
	elif game.city:
		ui.axes = game.city.autoplay(game)
	elif game.duel:
		ui.axes = game.duel.autoplay(game)
	elif game.workshop:
		ui.axes = game.workshop.autoplay(game)

func _count_objects() -> void:
	var visible := 0
	var batches := 0
	for mesh in ui.stage.perspective.world.find_children("*","MeshInstance3D",true,false):
		if mesh.mesh and mesh.is_visible_in_tree():
			visible += 1
	for group in ui.stage.perspective.world.find_children("*","MultiMeshInstance3D",true,false):
		if group.multimesh and group.is_visible_in_tree():
			var count: int = group.multimesh.visible_instance_count
			batches += count if count >= 0 else group.multimesh.instance_count
	peak_meshes = maxi(peak_meshes,visible)
	peak_batched = maxi(peak_batched,batches)

func _sample() -> void:
	if not ui.stage.rendered():
		return
	# Structural runs use synthetic fixed ticks and deliberately report no performance numbers.
	var now := roundi(frames * 1000000.0 / 60.0) if structural else Time.get_ticks_usec()
	frames += 1
	if first < 0:
		first = now
		if not structural:
			var signal_file := FileAccess.open(OS.get_environment("DESAV_BENCH_HOME") + "/drawn", FileAccess.WRITE)
			signal_file.close()
	if now - first < WARMUP_US:
		return
	if start < 0:
		start = now
		previous = now
		last_at = ui.game.avatar
		return
	intervals.append(now - previous)
	previous = now
	distance += ui.game.avatar.distance_to(last_at)
	last_at = ui.game.avatar
	tier_frames[TIERS[ui.stage.detail]] += 1
	if intervals.size() % 60 == 1:
		_count_objects()
	if not structural:
		peak_draws = maxi(peak_draws, int(Performance.get_monitor(Performance.RENDER_TOTAL_DRAW_CALLS_IN_FRAME)))
	if now - start >= MEASURE_US:
		# The display server can draw a final frame while quit is pending.
		if not structural:
			RenderingServer.frame_post_draw.disconnect(_sample)
		_finish(now - start)

func _finish(elapsed: int) -> void:
	assert(ui.stage.rendered() and peak_meshes > 0 and peak_meshes < 640)
	var sound := root.get_node("GameSound")
	assert(sound._profile == kind and sound._music.playing)
	if kind == "expedition":
		assert(drags > 50 and actions >= 2 and flights >= 2 and powers >= 1)
		assert(distance > 250 and peak_batched > 0)
		assert(ui.game.expedition.liquid.flux != PackedVector2Array() and not ui.game.flock.positions.is_empty())
	else:
		assert(goals >= 1)
		if kind in ["sail","race","glide","switch","harvest"]:
			assert(drags > 50)
	var report := {"mode": "structural" if structural else "native", "scene": "3d "+kind, "seed": spec.seed, "audio": true,
		"engine": Engine.get_version_info().string, "inputs": "synthetic touch" if kind == "expedition" else "touch with bot" if kind in ["sail","race","glide","switch","harvest"] else "bot", "drags": drags, "actions": actions,
		"flight_toggles": flights, "powers": powers, "restarts": restarts, "focus_resumes": resumes,
		"path_units": roundi(distance), "peak_meshes": peak_meshes, "peak_batch_instances": peak_batched, "highest_score": goals}
	if not structural:
		var driver := RenderingServer.get_current_rendering_driver_name()
		assert(not driver.is_empty() and driver != "dummy" and Engine.get_frames_drawn() > 0)
		intervals.sort()
		var count := intervals.size()
		var median := (intervals[(count - 1) / 2] + intervals[count / 2]) / 2000.0
		var p95 := intervals[ceili(0.95 * count) - 1] / 1000.0
		report.merge({"display": DisplayServer.get_name(), "renderer": RenderingServer.get_current_rendering_method(),
			"driver": driver, "adapter": RenderingServer.get_video_adapter_name(), "max_fps": Engine.max_fps,
			"window_px": str(root.size), "vsync_mode": DisplayServer.window_get_vsync_mode(),
			"warmup_s": snappedf((start - first) / 1e6, 0.001), "measured_s": snappedf(elapsed / 1e6, 0.001),
			"intervals": count, "fps": snappedf(count * 1e6 / elapsed, 0.01),
			"frame_median_ms": snappedf(median, 0.001), "frame_p95_ms": snappedf(p95, 0.001),
			"frames_by_tier": tier_frames, "final_tier": TIERS[ui.stage.detail],
			"final_3d_px": str(ui.stage.perspective.viewport.size), "peak_draw_calls": peak_draws})
	print("BENCHMARK_RESULT ", JSON.stringify(report))
	process_frame.disconnect(_drive)
	if structural:
		process_frame.disconnect(_sample)
		# Fixed FPS fast-forwards timers. Return the final mix ticks to wall
		# time only after recording has ended so the dummy mixer can drain.
		process_frame.connect(func(): OS.delay_msec(17))
	root.propagate_notification(Node.NOTIFICATION_WM_CLOSE_REQUEST)
