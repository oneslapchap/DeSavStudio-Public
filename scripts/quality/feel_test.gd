extends SceneTree

# Studio copies this into a private, disposable game project. No scene, save
# slot, rendered frames, player input recording or wall clock is involved.
const Round := preload("res://games/prototype/round.gd")
const Tester := preload("res://games/prototype/playtester.gd")
const KINDS := ["orbit", "stack", "sling", "echo", "glide", "deflect", "harvest",
	"switch", "sail", "expedition", "race", "duel", "workshop", "city"]
# First reaction in ticks, interval between corrections, thumb radius in
# logical pixels. These are synthetic stress conditions, not human telemetry.
const PROFILES := {
	"precise": [9, 15, 2, 5, 2.5],
	"casual": [21, 34, 12, 20, 12.0],
	"delayed": [38, 57, 22, 32, 20.0],
	"careful": [17, 26, 8, 14, 5.0]
}

class Pilot extends "res://games/prototype/playtester.gd":
	var hand := RandomNumberGenerator.new()
	var offset := Vector2.ZERO
	var radius := 0.0

	func _drag(game: Round, position: Vector2) -> void:
		super._drag(game, position + offset)

	func _shoot(game: Round) -> void:
		# Lead the moving hoop as in the regular test, but with finite aim
		# precision and a drag release that can miss even after a good read.
		var aim := game.goal
		var phase := game.time * 1.7 + game.beat + game.score * 0.5
		for i in 3:
			var duration := game.flight_time(aim)
			aim = game.goal + 60 * Vector2(_drift_delta(game, duration), sin(phase + duration * 1.7) - sin(phase))
		game.press((aim + offset * 2.0).clamp(Round.PLAY.position, Round.PLAY.end))
		game.release()

	func decide(game: Round, frame: int) -> Vector2:
		# Correlated error rather than white noise at 120 Hz. Retain the
		# previous stick position or finger destination between decisions.
		var slip := Vector2.from_angle(hand.randf_range(-PI, PI)) * hand.randf_range(0.25, 1.0)
		offset = offset * 0.42 + radius * slip
		if game.kind == "stack":
			# Tap when passing the perceived centre. The normal bot's 5 px
			# trigger is narrower than one human correction at high speeds.
			var top: Rect2 = game.tower.back()
			var gap := (game.avatar.x - top.get_center().x + offset.x) * game.facing
			if game.landed <= 0 and gap >= -radius and gap < top.size.x:
				game.action()
			return Vector2.ZERO
		if game.kind == "switch" and not game.parkour:
			if game.lane != game.safe_lane:
				game.press(Vector2(game.lane_x(game.safe_lane), game.row_y) + offset)
				game.release()
			return Vector2.ZERO
		# Deflect and harvest normally throttle pointer updates by frame
		# modulus. This controller already schedules them in real time.
		var axes := _control(game, 0 if game.kind in ["deflect", "harvest"] else frame)
		if axes == Vector2.ZERO:
			return axes
		# Stick travel matches touch_controls.gd. A steering slip cannot
		# change a latched throttle or create a vertical duel command.
		var corrected := axes + offset / 78.0
		if game.race or game.ocean or game.duel:
			return Vector2(clampf(corrected.x, -1.0, 1.0), axes.y)
		if game.parkour:
			return Vector2(clampf(corrected.x, -1.0, 1.0), clampf(offset.y / 90.0, 0.0, 1.0))
		return corrected.limit_length()

func _run(trial: Dictionary) -> Dictionary:
	var game := Round.new(trial.spec)
	var pilot := Pilot.new()
	var profile: Array = PROFILES[trial.profile]
	# Keyboard arrows and WASD set each held axis to -1, 0 or 1. Keep
	# the other two profiles continuous to exercise pointer steering too.
	var keyboard: bool = trial.spec.get("platform", "") in ["desktop", "web"] and trial.profile in ["precise", "delayed"]
	pilot._retry = trial.profile == "careful"
	pilot.hand.seed = int(trial.seed)
	pilot.radius = profile[4]
	var due := pilot.hand.randi_range(profile[0], profile[1])
	var axes := Vector2.ZERO
	var decisions := 0
	var last_input := 0
	var powers := 0
	var hits := 0
	var damage := 0
	var last_goal := 0.0
	var first_goal := -1.0
	var longest := 0.0
	var progress := 0.0
	var status := "timeout"
	var surprise := game.kind in ["orbit", "sling", "stack"] or (game.kind == "switch" and not game.parkour)
	var limit := Tester.MAX_STEPS * (2 if game.ocean or game.flight or game.parkour or game.dive else 1)
	game.action()
	for frame in limit:
		var prior := game.score
		var health := game.lives
		var impact := game.hit_time
		# Seeing a light switch off does not require making a new input.
		# Otherwise the slower profiles can miss repeated notes entirely
		# and wait forever with fewer answers than the visible sequence.
		if game.kind == "echo" and game.showing:
			pilot._remember(game)
		if frame >= due:
			decisions += 1
			last_input = frame
			due = frame + pilot.hand.randi_range(profile[2], profile[3])
			if game.ready() and (game.power != "focus" or powers == 0 or pilot._retry):
				game.activate()
				powers += 1
				health = game.lives
			if not game.showing:
				axes = pilot.decide(game, frame)
				if keyboard:
					axes = axes.round()
		game.step(Round.STEP, axes)
		damage += maxi(0, health - game.lives)
		if game.hit_time > impact:
			hits += 1
		longest = maxf(longest, game.elapsed - last_goal)
		if game.score > prior:
			last_goal = game.elapsed
			if first_goal < 0:
				first_goal = last_goal
			progress = game.time
		if game.won or game.lost:
			status = "win" if game.won else "loss"
			break
		# Reacquire a newly revealed target or recover from a collision.
		# Keep steering between anticipated gates on a continuous course.
		if (surprise and game.score > prior) or game.hit_time > impact:
			due = maxi(due, frame + 1 + pilot.hand.randi_range(profile[0], profile[1]))
		# Use the same tempo-adjusted stall criterion as the game verifier.
		if game.time - progress >= Tester.STALL_SECONDS:
			status = "stalled"
			break
	return {"won": game.won, "score": game.score, "target": game.target, "seconds": game.elapsed,
		"status": status, "damage": damage, "hits": hits, "powers": powers, "stalled": status == "stalled",
		"longestGap": longest, "firstGoal": first_goal, "decisions": decisions,
		"meanDecisionMs": last_input * Round.STEP * 1000.0 / maxi(1, decisions)}

func _integer(value: Variant, low: int, high: int) -> bool:
	return (value is float or value is int) and value >= low and value <= high and value == int(value)

func _choices(values: Variant, allowed: Array) -> bool:
	if not values is Array or values.size() > allowed.size():
		return false
	for value in values:
		if value not in allowed or values.count(value) > 1:
			return false
	return true

# Studio validates the complete manifest before launch. Recheck all values
# consumed by Round here before starting *any* trial in the batch.
func _valid(trial: Variant) -> bool:
	if not trial is Dictionary or trial.size() != 3 or not trial.get("spec") is Dictionary or \
			not trial.get("profile") is String or not PROFILES.has(trial.profile) or \
			not _integer(trial.get("seed"), -2147483648, 2147483647):
		return false
	var spec: Dictionary = trial.spec
	if spec.has("platform") and spec.platform not in ["desktop", "web", "mobile"]:
		return false
	if not _integer(spec.get("schemaVersion"), 1, 1) or not spec.get("gameId") is String or spec.gameId.is_empty() or \
			spec.get("dimension") not in ["2d", "3d"] or not _integer(spec.get("seed"), 0, 2147483647) or \
			not _integer(spec.get("edition"), 0, 10000) or not spec.get("design") is Dictionary:
		return false
	var d: Dictionary = spec.design
	if d.get("mechanic") not in KINDS or d.get("twist") not in ["gusts", "pulse", "drift", "precision", "rush", "calm"] or \
			not _integer(d.get("target"), 3, 10) or not _integer(d.get("pace"), 1, 5) or \
			not _integer(d.get("complexity", 2), 1, 5) or d.get("power", "focus") not in ["focus", "guard", "mend", "surge"] or \
			d.get("theme") not in ["cosmos", "reef", "forest", "dusk", "glacier", "desert", "garden", "neon"] or \
			d.get("physics", "natural") not in ["natural", "wind", "tide", "lunar", "magnet"] or \
			d.get("weather", "clear") not in ["clear", "rain", "snow", "breeze", "aurora", "fireflies"] or \
			d.get("surface", "dry") not in ["dry", "water", "ice"]:
		return false
	if d.has("tuning"):
		var t: Variant = d.tuning
		if not t is Dictionary or t.size() != 5 or \
				not _integer(t.get("rate"), 92, 108) or not _integer(t.get("center"), 0, 8) or \
				not _integer(t.get("response"), 80, 120) or not _integer(t.get("view"), -4, 4) or \
				not _integer(t.get("glare"), 0, 12):
			return false
		if d.get("complexity") != 5 and (not _integer(d.get("visualDetail"), 3, 6) or \
				t.rate != 100 or t.center != 0 or t.response != 100):
			return false
	var activities: Variant = d.get("activities", [])
	if not _choices(activities, ["run", "fight", "sail", "swim", "fly", "dash", "rescue", "gather"]) or \
			not _choices(d.get("features", []), ["ghost", "terrain", "vehicles", "boss", "tides", "companion",
				"rival", "bank", "inventory", "liquid", "rewind", "highlights"]) or \
			not _choices(d.get("rules", []), ["combo", "battery", "gambit", "overtime", "recovery", "momentum",
				"pressure", "resonance", "insurance", "overdrive", "comeback", "patience"]):
		return false
	if d.mechanic == "expedition":
		if activities.size() < 3 or "run" not in activities:
			return false
	elif not activities.is_empty():
		return false
	var cues: Variant = d.get("cues", [])
	if not cues is Array or cues.size() > 6:
		return false
	for cue in cues:
		if not cue is Dictionary or not cue.get("name") is String or \
				cue.get("species") not in ["birds", "fish", "drones", "motes", "butterflies"] or \
				cue.get("behavior") not in ["follow", "guide", "flee", "orbit", "patrol", "shelter"] or \
				not _integer(cue.get("count"), 6, 48):
			return false
		for stat in ["cohesion", "separation", "agility"]:
			if not _integer(cue.get(stat), 1, 10):
				return false
	return true

func _initialize() -> void:
	quit(1)
	var args := OS.get_cmdline_user_args()
	if args.size() != 2 or args[0] != "--input" or not args[1].is_absolute_path() or "://" in args[1]:
		return
	var file := FileAccess.open(args[1], FileAccess.READ)
	if not file or file.get_length() > 2 * 1024 * 1024:
		return
	var parser := JSON.new()
	if parser.parse(file.get_as_text()) != OK:
		return
	var batch: Variant = parser.data
	if not batch is Dictionary or batch.size() != 1 or not batch.get("trials") is Array or \
			batch.trials.is_empty() or batch.trials.size() > 64:
		return
	for trial in batch.trials:
		if not _valid(trial):
			return
	var results: Array[Dictionary] = []
	for trial in batch.trials:
		var result := _run(trial)
		if result.is_empty():
			return
		results.append(result)
	print("FEEL_TEST ", JSON.stringify({"trials": results}))
	quit(0)
