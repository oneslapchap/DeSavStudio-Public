extends SceneTree

# Copy next to project.godot in an isolated, verified game project. Use the
# native renderer and Dummy audio. Only the private game viewport is read.
const UI := preload("res://games/prototype/main.gd")
const SIZE := Vector2i(1138, 640)
const STEPS := 12 # 0.1 s at the game's fixed 120 Hz
const LIMIT := 52
const LOW := 3.0
const JUMP := 0.16
const CAVEAT := "Early gameplay sampled at 10 Hz. Estimates cover HUD text and available target cues. Samples can miss brief flashes and cannot assess object recognition or your target display."

# Use the game's own layout, materials, field of view, HUD and fonts. On a
# second draw remove only the measured glyphs, retaining glass, shadows and
# the exact same frozen 3D buffer. Keep profiles and real input disabled.
class ProbeUI:
	extends "res://games/prototype/main.gd"
	var omit := false
	var regions := {}

	func _ready() -> void:
		touch_ui = true
		test_mode = true
		progress.setup(original_spec, true)
		offers.setup(original_spec.design, false)
		_fit_touch()
		_build_stage()
		stage._set_detail(View.Detail.STANDARD)
		set_process(false)
		set_process_input(false)

	func label(words: String, x: float, y: float, width: float, size: int, color: Color, center := false) -> void:
		var key := ""
		if y == 44 and x == 29:
			key = "progress"
		elif y == 44 and x == 523:
			key = "points"
		elif game.kind == "switch" and x == 32 and y == 589 and width == 177:
			if words.begins_with("Edge in ") or words in ["Jump to kick off", "Jump now", "Leap now!"]:
				key = "waypoint"
		elif center and y >= 76 and y <= 490:
			# Only known waypoint labels. Avoid interpreting unrelated bright
			# world geometry or arbitrary captions as readable targets.
			match game.kind:
				"sail" when width == 86 and size == 19: key = "waypoint"
				"glide" when width == 78 and size == 17: key = "waypoint"
				"harvest" when (width == 68 or width == 108) and size == 17: key = "waypoint"
				"expedition" when width == 112 and size == 17: key = "waypoint"
		if not key.is_empty():
			if omit:
				return
			var top := Vector2i((position + Vector2(x, y - size - 2)).floor())
			regions[key] = Rect2i(top, Vector2i(ceili(width), size + 8))
		super.label(words, x, y, width, size, color, center)

var frame_size := SIZE
var scenario := {}
var screen := SubViewport.new()
var ui: ProbeUI
var hud: Array[float] = []
var markers: Array[float] = []
var previous := PackedFloat32Array()
var max_jump := 0.0
var risky := 0
var washed := 0
var motion := 0
var complete := false
var start_ms := Time.get_ticks_msec()

func _init() -> void:
	_start.call_deferred()

func _process(_delta: float) -> bool:
	if not complete and Time.get_ticks_msec() - start_ms > 30000:
		_finish("The graphics check timed out. Retry with other rendering tasks closed.")
	return false

func _read() -> Dictionary:
	var args := OS.get_cmdline_user_args()
	if args.size() != 2 or args[0] != "--input":
		return {}
	var file := FileAccess.open(args[1], FileAccess.READ)
	if not file or file.get_length() > 65536:
		return {}
	var parser := JSON.new()
	if parser.parse(file.get_as_text()) != OK:
		return {}
	var spec = parser.data
	if spec is Dictionary and spec.has("scenario"):
		var request = spec.scenario
		if not request is Dictionary or not request.get("wide") is bool or not request.get("lowDetail") is bool:
			return {}
		for key in ["start","lens"]:
			if not request.get(key) is float or request[key] != floor(request[key]) or request[key] < 0:
				return {}
		if request.start > 120 or request.lens > 2:
			return {}
		scenario = request
		if scenario.wide:
			frame_size = Vector2i(1422,640)
		spec = spec.get("spec")
	if not spec is Dictionary or spec.get("dimension") != "3d" or not spec.get("design") is Dictionary:
		return {}
	var d: Dictionary = spec.design
	if not spec.get("gameId") is String or not (spec.get("seed") is float or spec.get("seed") is int):
		return {}
	for field in ["mechanic", "title", "genre", "avatar", "accent", "theme", "twist"]:
		if not d.get(field) is String:
			return {}
	if not UI.View.PALETTES.has(d.get("theme")) or not UI.View.Perspective.supports(spec):
		return {}
	for field in ["target", "pace"]:
		if not (d.get(field) is float or d.get(field) is int):
			return {}
	if d.target < 3 or d.target > 10 or d.pace < 1 or d.pace > 5:
		return {}
	for field in ["activities", "features", "rules", "cues", "challenges"]:
		if d.has(field) and (not d[field] is Array or d[field].size() > 32):
			return {}
	spec.edition = int(spec.get("edition", 0))
	return spec

func _start() -> void:
	var spec := _read()
	if spec.is_empty():
		_finish("Choose a verified 3D game with a perspective camera.")
		return
	if DisplayServer.get_name() == "headless":
		_finish("Run with a native graphics session. Headless mode cannot render frames here.")
		return
	root.unfocusable = true
	root.transparent_bg = true
	root.mode = Window.MODE_MINIMIZED
	screen.size = frame_size
	screen.gui_disable_input = true
	root.add_child(screen)
	ui = ProbeUI.new()
	ui.original_spec = spec
	screen.add_child(ui)
	var scene := ui.stage.perspective
	var game := ui.game
	var pilot := UI.Tester.new()
	if scenario.get("lowDetail",false):
		ui.stage._set_detail(UI.View.Detail.LOW)
	if scene.has_lens():
		for j in int(scenario.get("lens",0)):
			scene.world.switch_camera()
	game.action()
	# Flush setup and the intro before sampling. Advance simulated time only
	# with the regular player controls, including two camera changes if present.
	await process_frame
	var offset := int(scenario.get("start",0)) * 10
	for tick in (LIMIT + offset):
		for i in STEPS:
			game.step(UI.Round.STEP, pilot._control(game, tick * STEPS + i))
			if game.won or game.lost:
				break
		if game.won or game.lost:
			break
		if scene.has_lens() and (tick-offset) in [12, 36]:
			scene.world.switch_camera()
		scene.present(game, STEPS * UI.Round.STEP, ui.stage.detail)
		if tick < offset:
			continue
		scene.viewport.render_target_update_mode = SubViewport.UPDATE_ONCE
		ui.regions.clear()
		var shown := await _frame(false)
		var hidden := await _frame(true)
		if not _valid(shown) or not _valid(hidden) or not ui.regions.has("progress"):
			_finish("No rendered HUD was available. Retry in a native graphics session.")
			return
		_measure(shown, hidden, ui.regions)
	if hud.size() < 3:
		_finish("This round ended before enough moving frames were available.")
		return
	_finish()

func _frame(omit: bool) -> Image:
	ui.omit = omit
	ui.queue_redraw()
	screen.render_target_update_mode = SubViewport.UPDATE_ONCE
	await process_frame
	# A minimized host may skip automatic display refreshes. Do not present
	# this pass to the display or inspect any texture outside our viewport.
	RenderingServer.force_draw(false, 0.0)
	return screen.get_texture().get_image()

func _valid(frame: Image) -> bool:
	return frame != null and not frame.is_empty() and frame.get_size() == frame_size

func _contrast(shown: Image, hidden: Image, area: Rect2i) -> float:
	var box := area.intersection(Rect2i(Vector2i.ZERO, frame_size))
	var ratios := PackedFloat32Array()
	for y in range(box.position.y, box.end.y):
		for x in range(box.position.x, box.end.x):
			var a := shown.get_pixel(x, y)
			var b := hidden.get_pixel(x, y)
			if a == b:
				continue
			var ink := a.srgb_to_linear().get_luminance()
			var backdrop := b.srgb_to_linear().get_luminance()
			ratios.append((maxf(ink, backdrop) + 0.05) / (minf(ink, backdrop) + 0.05))
	if ratios.size() < 8:
		return 1.0
	# The upper quartile emphasizes solid strokes over thin antialiased edges.
	ratios.sort()
	return ratios[floori((ratios.size() - 1) * 0.75)]

func _measure(shown: Image, hidden: Image, regions: Dictionary) -> void:
	var contrast := _contrast(shown, hidden, regions.progress)
	if regions.has("points"):
		contrast = minf(contrast, _contrast(shown, hidden, regions.points))
	hud.append(contrast)
	var weak := contrast < LOW
	if regions.has("waypoint"):
		var marker := _contrast(shown, hidden, regions.waypoint)
		markers.append(marker)
		weak = weak or marker < LOW
	# Ignore the shared HUD bands for the world brightness and motion grid.
	var grid := PackedFloat32Array()
	var change := 0.0
	var jump := 0.0
	var white := 0
	for y in range(98, frame_size.y - 98, 12):
		for x in range(14, frame_size.x - 14, 12):
			var light := shown.get_pixel(x, y).srgb_to_linear().get_luminance()
			if light > 0.90:
				white += 1
			if not previous.is_empty():
				var diff := light - previous[grid.size()]
				change += absf(diff)
				jump += diff
			grid.append(light)
	previous = grid
	jump = absf(jump) / grid.size()
	max_jump = maxf(max_jump, jump)
	var glare := white > grid.size() * 0.35
	var rapid := change / grid.size() > 0.20
	washed += int(glare)
	motion += int(rapid)
	risky += int(weak or glare or rapid or jump > JUMP)

func _finish(failure := "") -> void:
	if complete:
		return
	complete = true
	if not failure.is_empty():
		hud.clear()
		markers.clear()
		max_jump = 0.0
		risky = 0
	hud.sort()
	markers.sort()
	var suggestion: String = failure
	if failure.is_empty():
		if max_jump > JUMP or washed:
			suggestion = "Soften bright weather effects and ease sudden lighting changes."
		elif hud[0] < LOW:
			suggestion = "Strengthen the dark backing behind progress and points."
		elif not markers.is_empty() and markers[0] < LOW:
			suggestion = "Give the waypoint text a stronger contrasting backplate."
		elif motion:
			suggestion = "Try gentler camera transitions and compare reduced motion."
		else:
			suggestion = "No sampled warning. Check readability on the target display during later action."
	var result := {
		"samples": hud.size(),
		"minContrast": snappedf(hud[0], 0.01) if not hud.is_empty() else 0.0,
		"typicalContrast": snappedf(hud[hud.size() >> 1], 0.01) if not hud.is_empty() else 0.0,
		"maxBrightnessJump": snappedf(max_jump, 0.001), "riskySamples": risky,
		"targetSamples": markers.size(),
		"minTargetContrast": snappedf(markers[0], 0.01) if not markers.is_empty() else 0.0,
		"suggestion": suggestion, "caveat": CAVEAT if failure.is_empty() else "No rendered frames were measured."
	}
	print("READABILITY ", JSON.stringify(result))
	if not screen.is_inside_tree():
		screen.free()
	quit(0 if failure.is_empty() else 1)
