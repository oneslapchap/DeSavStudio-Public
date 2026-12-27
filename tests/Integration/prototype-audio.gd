extends Node

# Inspect the actual in-engine digital mix. The Dummy output device keeps CI
# silent. No microphone, external audio, download or editor cache is involved.
var sound
var ui
var cues: Array[String] = []
var recorder := AudioEffectCapture.new()

func _ready() -> void:
	var home := OS.get_environment("DESAV_AUDIO_FIXTURE")
	if not OS.is_debug_build() or home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home+"/"):
		get_tree().quit(1)
		return
	_run.call_deferred()

func _run() -> void:
	await get_tree().process_frame
	sound = get_node("/root/GameSound")
	ui = get_tree().current_scene
	assert(sound._music and sound._music.playing and sound._music.stream.loop)
	assert(sound._players.size() == 6)
	sound.cue_played.connect(func(key): cues.append(key))
	if sound._kind == "prototype":
		await _test_prototype()
	else:
		await _test_other()
	assert(not get_tree().auto_accept_quit and not get_tree().quit_on_go_back)
	get_tree().root.propagate_notification(NOTIFICATION_WM_GO_BACK_REQUEST if sound._kind == "post" else NOTIFICATION_WM_CLOSE_REQUEST)
	assert(sound._closing and sound._cache.is_empty())
	for p in sound.get_children():
		assert(not p.playing and not p.stream)
	print("GAME_SOUND_PASS ",sound._kind," ",cues.size()," cues")

func _key(code: Key) -> void:
	for down in [true,false]:
		var event := InputEventKey.new()
		event.keycode = code
		event.pressed = down
		get_viewport().push_input(event,true)

func _tap(at: Vector2) -> void:
	for down in [true,false]:
		var event := InputEventScreenTouch.new()
		event.index = 3
		event.position = at + sound.position
		event.pressed = down
		get_viewport().push_input(event,true)

func _peak(label: String, audible: bool) -> void:
	await get_tree().create_timer(0.15).timeout
	recorder.clear_buffer()
	await get_tree().create_timer(0.32).timeout
	var count := recorder.get_frames_available()
	var frames := recorder.get_buffer(count)
	assert(count > 1024)
	var peak := 0.0
	for frame in frames:
		peak = maxf(peak,maxf(absf(frame.x),absf(frame.y)))
	print("AUDIO_SAMPLE ",label," frames=",count," peak=",peak)
	assert(peak < 1.0 and ((audible and peak > 0.0007) or (not audible and peak < 0.00001)))

func _test_prototype() -> void:
	recorder.buffer_length = 1.2
	AudioServer.add_bus_effect(0,recorder)
	assert(sound._ambient.playing and sound._rain.playing and not sound._engine.playing)
	await _peak("mix",true)
	sound.levels = [1.0,0.0]
	await _peak("score",true)
	sound.levels = [0.0,1.0]
	await _peak("surf_rain",true)
	_key(KEY_M)
	await _peak("mute",false)
	_key(KEY_M)
	assert(not sound.muted)
	_tap(Vector2(640,53))
	assert(sound.opened and not ui.game.started)
	_tap(Vector2(450,245))
	_tap(Vector2(330,350))
	assert(is_equal_approx(sound.levels[0],0.5) and is_equal_approx(sound.levels[1],0.25))
	_tap(sound.CLOSE.get_center())
	assert(not sound.opened and not ui.game.started)
	sound.levels = [0.0,0.0]
	sound._read_settings()
	assert(sound.levels == [0.5,0.25] and not sound.muted)
	_key(KEY_SPACE)
	await get_tree().process_frame
	await get_tree().process_frame
	assert(ui.game.started and "gust" in cues)
	_key(KEY_P)
	await _peak("pause",false)
	assert(ui.paused)
	_tap(sound.BUTTON.get_center())
	assert(sound.opened)
	_key(KEY_RIGHT)
	assert(is_equal_approx(sound.levels[1],0.30))
	_key(KEY_ESCAPE)
	assert(ui.paused and not sound.opened)
	_key(KEY_P)
	await _peak("resume",true)
	sound._notification(NOTIFICATION_APPLICATION_FOCUS_OUT)
	await _peak("focus_out",false)
	sound._notification(NOTIFICATION_APPLICATION_FOCUS_IN)
	await _peak("focus_in",true)
	AudioServer.remove_bus_effect(0,0)
	ui.set_process(false)
	sound.set_process(false)
	ui.stage.perspective.world.weather.flash = 1.0
	cues.clear()
	sound._process(0.1)
	ui.stage.perspective.world.weather.flash = 0.0
	ui.game.score += 1
	for i in 12:
		sound._process(0.1)
	assert(cues.count("thunder") == 1 and cues.count("bell") == 1)
	ui.game.won = true
	sound._process(0.1)
	assert("success" in cues)
	ui.restart()
	sound._process(0.1)
	assert(not ui.game.started)
	for p in sound._players:
		assert(not p.playing)
	# The same game can move between calm, storm and bonus rounds. The
	# soundtrack continues, while the independent rain layer follows the sky.
	var music = sound._music.stream
	ui.original_spec.design.weather = "clear"
	ui.restart()
	sound._process(0.1)
	assert(not sound._rain.stream and sound._music.stream == music)
	ui.original_spec.design.weather = "rain"
	ui.restart()
	sound._process(0.1)
	assert(sound._rain.playing and sound._music.stream == music)
	await _test_adaptive_score()
	var bank = JSON.parse_string(FileAccess.get_file_as_string(sound.BANK + "bank.json"))
	assert(bank.size() == 33)
	for file in bank:
		assert(FileAccess.get_sha256(sound.BANK+file) == bank[file])
		var key: String = file.get_basename()
		var clip = sound._clip(key,key in ["craft","temple","tide","circuit","motor","air","rain","leaves","quay","surf"])
		assert(clip and clip.get_length() > 0.20 and clip.get_length() < 60)
		if clip.loop:
			assert(clip.get_length() > 7)
	for kind in ui.HOW:
		ui.original_spec.design.mechanic = kind
		ui.original_spec.design.activities = ["run","swim","sail","fly"] if kind == "expedition" else []
		ui._build_stage()
		sound._process(0.02)
		assert(sound._profile == kind and sound._music.playing)
		cues.clear()
		ui.game.begin()
		ui.game.action()
		ui.game.step(1.0/120.0,Vector2.UP)
		sound._process(0.1)
		if ui.game.dive:
			assert("spark" in cues and "bubbles" in cues and not sound._rain.stream)
			assert(sound._music.stream == sound._clip("tide",true))
		elif ui.game.parkour:
			assert(sound._music.stream == sound._clip("temple",true))
			ui.game.parkour.grounded = false
			sound._process(0.1)
			assert("sweep" in cues)
			ui.game.parkour.squash = 0.16
			sound._process(0.1)
			assert("drop" in cues)
		ui.game.hit_time = 1.2
		ui.game.lost = true
		sound._process(0.1)
		assert(cues.back() == "miss")
		if kind == "race":
			assert(sound._engine.playing)
			var before: float = sound._engine.pitch_scale
			ui.game.race.speed = 338.0
			sound._process(0.25)
			assert(sound._engine.pitch_scale > before)
		await get_tree().process_frame
	print("AUDIO_BANK_PASS 33 sounds 14 mechanics")

func _test_adaptive_score() -> void:
	# Reproduce the JSON numbers and keys written by the development pass.
	ui.original_spec.soundtrack = JSON.parse_string('{"tracks":["tide","temple","circuit","craft"],"depth":3,"clarity":3}')
	sound._profile_start("sail","rain",true)
	assert(sound._tracks.size() == 4 and sound._slot == 0)
	assert(sound._music.stream == sound._clip("tide",true))
	recorder.clear_buffer()
	AudioServer.add_bus_effect(0,recorder)
	sound.levels = [0.8,0.0]
	ui.game.begin()
	sound._process(0.5)
	assert(sound._music.playing and sound._incoming.playing and sound._next_slot == 1)
	assert(sound._music.volume_linear > 0.1 and sound._incoming.volume_linear > 0.1)
	await _peak("score_crossfade",true)
	var progress: float = sound._fade
	ui.paused = true
	sound._process(0.3)
	assert(sound._music.stream_paused and sound._incoming.stream_paused and progress == sound._fade)
	await _peak("score_paused",false)
	ui.paused = false
	sound.muted = true
	sound._process(0.2)
	assert(sound._music.stream_paused and sound._incoming.stream_paused and progress == sound._fade)
	sound.muted = false
	sound._process(0.8)
	assert(sound._slot == 1 and not sound._incoming.playing and sound._music.stream == sound._clip("temple",true))
	await _peak("score_active",true)
	sound.levels = [0.0,0.7]
	cues.clear()
	ui.game.hit_time = 0.8
	sound._process(0.1)
	assert(sound._music.stream_paused and "thump" in cues and "drop" in cues)
	var deep := false
	for player in sound._players:
		if player.playing and player.stream == sound._clip("thump",false):
			deep = player.pitch_scale < 0.9
	assert(deep)
	await _peak("effects_only",true)
	sound.levels = [0.8,0.7]
	ui.game.score += 1
	sound._process(1.2)
	assert("bell" in cues and "catch" in cues)
	assert(sound._slot == 2 and sound._music.stream == sound._clip("circuit",true))
	ui.game.hit_time = 0.0
	sound._process(0.5)
	assert(sound._slot == 2 and sound._next_slot == -1)
	ui.game.won = true
	sound._process(1.2)
	assert(sound._slot == 3 and sound._music.stream == sound._clip("craft",true))
	ui.restart()
	sound._process(1.2)
	assert(sound._slot == 0 and not sound._incoming.stream)
	ui.game.begin()
	sound._process(0.3)
	ui.restart()
	sound._process(0.4)
	assert(sound._slot == 0 and not sound._incoming.stream)
	AudioServer.remove_bus_effect(0,0)
	ui.original_spec.soundtrack.tracks[1] = "../private"
	sound._profile_start("sail","rain",true)
	assert(sound._tracks.size() == 1 and sound._depth == 0 and not sound._cache.has("../private"))
	ui.original_spec.erase("soundtrack")
	print("AUDIO_ADAPTIVE_PASS 4 tracks · transitions, pressure hold, layered cues, mute and restart")

func _test_other() -> void:
	_key(KEY_M)
	await get_tree().process_frame
	await get_tree().process_frame
	assert(sound.muted and sound._music.stream_paused)
	_key(KEY_M)
	await get_tree().process_frame
	await get_tree().process_frame
	assert(not sound.muted and not sound._music.stream_paused)
	_key(KEY_O)
	assert(sound.opened)
	_tap(sound.CLOSE.get_center())
	assert(not sound.opened)
	match sound._kind:
		"orchard": ui.orchard.phase = 3
		"relay": ui.model.outcome = 1
		"post","clockwork": ui.model.phase = 3
		"original": ui.game.outcome = "You win"
	sound._process(0.1)
	assert("success" in cues)
