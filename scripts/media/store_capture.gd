extends Node

# Studio-only autoload. Movie Maker records the root viewport and its actual
# mixer. No desktop, microphone, input recording, synthetic images or game
# patches. The caller supplies an isolated profile, project and empty folder.
const FRAMES := 660
const STILLS := [47, 159, 282, 421, 567]
const REVIEW_STILLS := [32, 68, 104]
const REVIEW_FRAMES := 120
const SIZES := [Vector2i(1280,720), Vector2i(1920,1080), Vector2i(2796,1290)]
const SCENES := {
	"res://games/prototype/main.tscn": "prototype",
	"res://games/original/main.tscn": "original",
	"res://orchard.tscn": "orchard",
	"res://games/lantern-relay/main.tscn": "relay",
	"res://games/clockwork-rain/main.tscn": "rain",
	"res://games/tidal-post/main.tscn": "post"
}
var directory := ""
var check := false
var inspection := false
var size := Vector2i.ZERO
var frame := 0
var count := 0
var activity := 0
var scene_id := 0
var kind := ""
var age := 0
var finish := 0
var attempt := 0
var pilot
var puzzle_path := ""
var tick := 0
var powers := 0
var relay_states := {}
var cue_count := 0

func _ready() -> void:
	var args := OS.get_cmdline_user_args()
	var packaged := args.is_empty() and FileAccess.file_exists("res://game.json")
	var home := OS.get_environment("HOME")
	var data := OS.get_environment("XDG_DATA_HOME")
	var user := ProjectSettings.globalize_path("user://")
	var isolated := home.is_absolute_path() and (user.begins_with(home + "/") or
		(data.is_absolute_path() and user.begins_with(data + "/")))
	directory = OS.get_environment("DESAV_CAPTURE_DIR")
	check = OS.get_environment("DESAV_CAPTURE_CHECK") == "1"
	inspection = OS.get_environment("DESAV_VISUAL_REVIEW") == "1"
	if not isolated or not directory.is_absolute_path() or "://" in directory or \
			(not packaged and (args.size() != 2 or args[0] != "--spec" or not args[1].is_absolute_path())) or \
			check != (DisplayServer.get_name() == "headless"):
		_fail("setup")
		return
	var output := DirAccess.open(directory)
	if not output or not output.get_files().is_empty() or not output.get_directories().is_empty():
		_fail("output")
		return
	var window := get_window()
	size = window.size
	var valid_size := size == Vector2i(960, 540) if inspection else size in SIZES
	if not check and (not valid_size or Engine.get_write_movie_path().is_empty()):
		_fail("movie")
		return
	# Keep the real board proportions with full-width gameplay when the
	# scene supports it. A campaign may resize its window during _ready.
	window.content_scale_mode = Window.CONTENT_SCALE_MODE_CANVAS_ITEMS
	window.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_EXPAND
	window.content_scale_size = Vector2i(900, 640)
	process_priority = -20

func _fail(reason: String) -> void:
	set_process(false)
	printerr("STORE_CAPTURE_FAIL ", reason)
	get_tree().quit(1)

func _attach(ui) -> bool:
	var next: String = SCENES.get(ui.scene_file_path, "")
	if next.is_empty() or (kind != "" and next != kind):
		return false
	kind = next
	scene_id = ui.get_instance_id()
	var campaign = ui.get_node_or_null("Campaign")
	if campaign:
		campaign.set_process_input(false)
	var window := get_window()
	if window.size != size:
		window.size = size
	var board := Vector2i(900, 712 if campaign else 640)
	window.content_scale_size = board
	ui.position = (get_viewport().get_visible_rect().size - Vector2(board)) * 0.5
	ui.set_process_input(false)
	var sound = get_node_or_null("/root/GameSound")
	if not sound and not check:
		return false
	if sound:
		sound.set_process_input(false)
		if not sound.cue_played.is_connected(_heard):
			sound.cue_played.connect(_heard)
	if kind == "prototype":
		if not ui.game or not ui.stage:
			return false
		# Four fixed simulation ticks per output frame. The Studio framerate
		# is synthetic, so do not feed it into the device quality governor.
		ui.set_process(false)
		ui.touch_ui = ui.platform.is_empty()
		ui.stage.touch_ui = ui.touch_ui
	elif kind == "original" and not ui.arcade:
		# The solver mutates its own private round. Only normal movements
		# from the resulting path are applied to the visible board.
		puzzle_path = ui.Round.new(ui.design).winning_path()
		if puzzle_path.is_empty():
			return false
	return _start(ui)

func _heard(_cue: String) -> void:
	cue_count += 1

func _start(ui) -> bool:
	age = 0
	finish = 0
	tick = 0
	powers = 0
	if kind == "prototype":
		pilot = ui.Tester.new()
		pilot._retry = attempt % 2 == 1
		ui.game.action()
	return true

func _ended(ui) -> bool:
	match kind:
		"prototype": return ui.game.won or ui.game.lost
		"original": return not ui.game.outcome.is_empty()
		"orchard": return ui.orchard.phase >= 3
		"relay": return ui.model.outcome != 0
		_: return ui.model.phase >= 3

func _again(ui, campaign) -> void:
	attempt += 1
	if campaign and campaign.won and campaign.index + 1 < campaign.total:
		campaign.switch_to(campaign.index + 1)
		return
	match kind:
		"prototype":
			if ui.progress.choices.size() > 1:
				ui.next_round()
			else:
				ui.restart()
		"original": ui.restart()
		_: ui._restart()
	_start(ui)

func _prototype(ui) -> void:
	var game = ui.game
	var stage = ui.stage
	if ui.paused:
		ui.toggle_pause()
	if frame in [166, 331, 496] and stage.perspective and stage.perspective.has_lens():
		stage.perspective.world.switch_camera()
	for i in 4:
		if game.ready() and (powers == 0 or game.power != "focus" or pilot._retry):
			game.activate()
			powers += 1
		# Round expects playfield-space controls, even in a rotated camera.
		# The same controller covers drags, lane taps, jumps and power use.
		var axes: Vector2 = pilot._control(game, tick)
		game.step(ui.Round.STEP, axes)
		tick += 1
		if game.won or game.lost:
			ui.progress.finish(game)
			break
	if game.started and game.elapsed > 0.0:
		activity += 1
	stage.refresh(game, false)
	ui.queue_redraw()

func _original(ui) -> void:
	if ui.arcade:
		if age % 10 == 5:
			var route: Array = ui.arcade.path_to_gem()
			if not route.is_empty():
				ui.step(route[0])
	else:
		var spacing := clampi(roundi(420.0 / puzzle_path.length()), 10, 34)
		if age >= 15 and (age - 15) % spacing == 0 and ui.game.moves < puzzle_path.length():
			var arrow := int(puzzle_path[ui.game.moves])
			ui.step(ui.Round.DIRECTIONS[arrow])
	if ui.game.moves > 0:
		activity += 1

func _orchard(ui) -> void:
	var moth = ui.orchard
	var lane: int = (moth.lit_count() + attempt + 1) % 3
	if moth.active != lane:
		ui._press(ui.lane_hitbox(lane).get_center())
	if moth.active >= 0:
		activity += 1

func _relay(ui) -> void:
	var lamps = ui.model
	if age % 38 == 16:
		if attempt % 2 == 1 and lamps.lit == 0:
			ui.apply_action(lamps.BRIDGE)
		else:
			ui.apply_action(lamps.target() if lamps.beam() == lamps.target() else lamps.WAIT)
	if lamps.turn > 0:
		activity += 1

func _rain(ui) -> void:
	var rain = ui.model
	# Include airborne drops already past the fork when deciding which
	# reservoir needs the next one. Use the same keys as a human player.
	var left: int = rain.goal(0) - rain.charge[0]
	var right: int = rain.goal(1) - rain.charge[1]
	for drop in rain.drops:
		if drop.route == 0:
			left -= 1
		if drop.route == 2:
			right -= 1
	var gate := 0 if left > right or (left == right and attempt % 2 == 0) else 2
	if rain.gate != gate:
		var press := InputEventKey.new()
		press.pressed = true
		press.keycode = KEY_RIGHT if posmod(gate - rain.gate, 3) == 1 else KEY_LEFT
		ui._input(press)
	if rain.phase == 1:
		activity += 1

func _post(ui) -> void:
	var route := [0, 1, 3, 4, 2] if attempt % 2 == 0 else [0, 2, 4, 3, 1]
	var step := age - 6
	if step == 0:
		ui._pointer_button(ui.model.stops[0], 0, true)
	elif step > 0 and step < 72:
		var edge := floori(step / 18.0)
		var start: Vector2 = ui.model.stops[route[edge]]
		var end: Vector2 = ui.model.stops[route[edge + 1]]
		ui._drag(start.lerp(end, (step % 18) / 18.0))
	elif step == 72:
		ui._pointer_button(ui.model.stops[route[4]], 0, false)
	if ui.model.phase == 2:
		activity += 1

func _due(ui) -> bool:
	if inspection:
		return count < REVIEW_STILLS.size() and frame >= REVIEW_STILLS[count]
	if count >= STILLS.size() or age < 12:
		return false
	# Relay has no idle animations. Pick different real board positions,
	# including one turn spent bridging, instead of duplicating stills.
	if kind == "relay":
		var key := Vector3i(ui.model.turn, ui.model.lit, ui.model.charge)
		if relay_states.has(key):
			return false
		relay_states[key] = true
		return true
	return frame >= STILLS[count]

func _still() -> bool:
	if check:
		return true
	var path := directory.path_join("screenshot-%02d.png" % (count + 1))
	var output := DirAccess.open(directory)
	if not output or output.is_link(path.get_file()) or FileAccess.file_exists(path) or DirAccess.dir_exists_absolute(path):
		return false
	var image := get_viewport().get_texture().get_image()
	if not image or image.is_empty() or image.get_size() != size:
		return false
	image.convert(Image.FORMAT_RGB8)
	if image.save_png(path) != OK:
		return false
	if inspection:
		# A compact RGB sample also supports machines without ImageMagick.
		image.resize(160, 90, Image.INTERPOLATE_BILINEAR)
		var samples := FileAccess.open(path.get_basename() + ".rgb", FileAccess.WRITE)
		if not samples:
			return false
		samples.store_buffer(image.get_data())
		samples.close()
	return true

func _process(_delta: float) -> void:
	if frame == (REVIEW_FRAMES if inspection else FRAMES):
		_finish()
		return
	frame += 1
	var ui = get_tree().current_scene
	if not ui:
		return
	if scene_id != ui.get_instance_id() and not _attach(ui):
		_fail("scene")
		return
	var campaign = ui.get_node_or_null("Campaign")
	if campaign:
		if campaign.changing:
			return
		if campaign.atlas.visible:
			campaign.atlas.close_map()
	# Inspections sample the same moments across versions, including any
	# visible results screen. Store screenshots always show active gameplay.
	if inspection and _due(ui):
		if not _still():
			_fail("review screenshot")
			return
		count += 1
	if _ended(ui):
		# Briefly show the genuine result and let its sound play, then use
		# Next or Restart. Never take a store still of a results menu.
		finish += 1
		if finish == 15:
			_again(ui, campaign)
		return
	# Read the last completed frame, before applying this frame's inputs.
	if not inspection and _due(ui):
		if not _still():
			_fail("screenshot")
			return
		count += 1
	age += 1
	match kind:
		"prototype": _prototype(ui)
		"original": _original(ui)
		"orchard": _orchard(ui)
		"relay": _relay(ui)
		"rain": _rain(ui)
		"post": _post(ui)

func _finish() -> void:
	set_process(false)
	if inspection:
		if count != REVIEW_STILLS.size():
			_fail("missing review screenshots")
			return
		print("VISUAL_CAPTURE_PASS frames=", frame, " active=", activity, " cues=", cue_count)
		get_tree().root.propagate_notification(NOTIFICATION_WM_CLOSE_REQUEST)
		return
	if count != STILLS.size() or activity < 120:
		_fail("incomplete")
		return
	if check:
		print("STORE_CAPTURE_CHECK_PASS frames=", frame, " scene=", kind)
		get_tree().quit()
		return
	print("STORE_CAPTURE_CUES count=", cue_count)
	print("STORE_CAPTURE_PASS frames=", frame)
	# Production GameSound releases its streams and drains the real mixer.
	get_tree().root.propagate_notification(NOTIFICATION_WM_CLOSE_REQUEST)
