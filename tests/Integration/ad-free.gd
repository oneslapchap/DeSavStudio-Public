extends Node

const Local := preload("res://shared/ad_free.gd")

func _ready() -> void:
	var home := OS.get_environment("DESAV_AD_FREE_FIXTURE")
	if home.is_empty() or home != OS.get_environment("HOME") or not ProjectSettings.globalize_path("user://").begins_with(home + "/"):
		get_tree().quit(1)
		return
	_run.call_deferred()

func _key(code: Key) -> void:
	for down in [true, false]:
		var event := InputEventKey.new()
		event.keycode = code
		event.pressed = down
		get_viewport().push_input(event, true)

func _tap(at: Vector2) -> void:
	for down in [true, false]:
		var event := InputEventScreenTouch.new()
		event.position = at
		event.pressed = down
		get_viewport().push_input(event, true)

func _frames() -> void:
	await get_tree().process_frame
	await get_tree().process_frame

func _finish(ui, kind: String) -> void:
	match kind:
		"prototype":
			ui.game.begin()
			for i in ui.game.target:
				ui.game._collect(ui.game.avatar)
		"lantern-orchard":
			for lane in 3:
				ui._press(ui.lane_hitbox(lane).get_center())
				ui.orchard.step(3.0)
		"lantern-relay":
			for i in 6:
				ui.apply_action(ui.model.target() if ui.model.target() == ui.model.beam() else ui.model.WAIT)
		"clockwork-rain":
			for tank in 2:
				for i in ui.model.goal(tank):
					ui.model._land(tank * 2)
		"tidal-post":
			ui._pointer_button(ui.model.stops[0], 0, true)
			for stop in [1, 3, 4]:
				ui._drag(ui.model.stops[stop])
			ui._pointer_button(ui.model.stops[2], 0, false)
			for i in 120:
				ui.model.step(0.06)
		"original":
			_key(KEY_RIGHT)
			if ui.arcade:
				assert(ui.arcade.score > 0)
				ui.arcade.advance(60)
			else:
				_key(KEY_RIGHT)
				_key(KEY_RIGHT)

func _run() -> void:
	await _frames()
	var label := OS.get_environment("DESAV_OFFER_CASE")
	var ui = get_tree().current_scene
	var prototype: bool = ui.scene_file_path == "res://games/prototype/main.tscn"
	var panel = ui.get_node_or_null("TestOffer")
	var kind: String = "prototype" if prototype else StageOffers.kind
	var off := label.begins_with("off-")
	if off:
		assert(StageOffers.mode == "off" and not panel)
		if prototype:
			assert(ui.offers.mode == "off" and ui.offers.ad_free == null)
	else:
		var store: Local
		var area: Rect2
		if prototype:
			ui.touch_ui = true
			ui.stage.touch_ui = true
			store = ui.offers.ad_free
			area = ui.offers.MOBILE
			assert(ui.offers.mode == "adfree" and not panel)
		else:
			assert(StageOffers.mode == "adfree" and panel and not panel.visible)
			store = panel.preview
			area = panel.PANEL
		assert(store and store.state == Local.State.HIDDEN)
		var path := store._path
		assert(store.owned == (label == "upgrade"))
		if label == "campaign":
			assert(ui.get_node("Campaign").atlas.visible)
			ui.get_node("Campaign").atlas.close_map()
		if label == "loss":
			ui.game.begin()
			ui.game.lives = 1
			ui.game._hit()
			await _frames()
			assert(ui.game.lost and store.state == Local.State.HIDDEN)
		else:
			_finish(ui, kind)
			await _frames()
			if label == "upgrade":
				assert(store.owned and store.state == Local.State.RECEIPT)
				var original := FileAccess.get_file_as_bytes(path)
				_tap(store.button(area, Local.Action.RESTORE).get_center())
				assert(store.state == Local.State.RESTORED and store.owned)
				assert(FileAccess.get_file_as_bytes(path) == original)
			else:
				assert(store.state == Local.State.CARD and not FileAccess.file_exists(path))
				if label == "buy" or label == "endless":
					# A second open instance can explicitly restore a purchase
					# without an app restart. Restore never writes a new record.
					var id: String = ui.spec.gameId if prototype else OS.get_environment("DESAV_OFFER_ID")
					var other := Local.new(id)
					assert(other.open(true))
					var remove := store.button(area, Local.Action.REMOVE).get_center()
					_tap(remove)
					assert(store.state == Local.State.CONFIRM and not store.owned)
					_tap(remove)
					assert(store.state == Local.State.CONFIRM and not FileAccess.file_exists(path))
					_tap(store.button(area, Local.Action.CONFIRM).get_center())
					assert(store.state == Local.State.REMOVED and store.owned)
					var record := FileAccess.get_file_as_bytes(path)
					assert(record == store._receipt)
					var restore := InputEventKey.new()
					restore.pressed = true
					restore.keycode = KEY_U
					assert(other.handle(restore, area))
					assert(other.state == Local.State.RESTORED and other.owned)
					assert(FileAccess.get_file_as_bytes(path) == record)
					_key(KEY_R)
					await _frames()
					_finish(ui, kind)
					await _frames()
					assert(store.state == Local.State.RECEIPT and store.owned)
				elif label == "relay":
					_key(KEY_Y)
					assert(store.state == Local.State.CONFIRM and not store.owned)
					_key(KEY_Y)
					assert(store.state == Local.State.REMOVED and store.owned)
				elif label == "timeout":
					for i in 50:
						store.advance(0.1)
					assert(store.state == Local.State.HIDDEN and not FileAccess.file_exists(path))
				else:
					_key(KEY_U)
					assert(store.state == Local.State.MISSING and not store.owned)
					_key(KEY_Y)
					assert(store.state == Local.State.CONFIRM and not FileAccess.file_exists(path))
					match label:
						"interrupt", "orchard": (ui if prototype else panel).notification(NOTIFICATION_APPLICATION_FOCUS_OUT)
						"different": _tap(store.button(area, Local.Action.DISMISS).get_center())
						_: _key(KEY_N)
					assert(store.state == Local.State.HIDDEN and not FileAccess.file_exists(path))
					_key(KEY_R)
					await _frames()
					assert(not store.owned and not FileAccess.file_exists(path))
					if prototype:
						assert(not ui.game.started)
						_finish(ui, kind)
						await _frames()
						assert(store.state == Local.State.HIDDEN, "Session cooldown")
					else:
						assert(not panel.visible)
						if label == "campaign":
							assert(ui.get_node("Campaign").stars == {0: 2})
	if label == "different":
		_bad_record()
	print("AD_FREE_PASS ", label)
	get_tree().quit()

func _bad_record() -> void:
	var store := Local.new("damaged-fixture")
	var f := FileAccess.open(store._path, FileAccess.WRITE)
	f.store_string("incomplete")
	f.close()
	assert(not store.open(true) and store.state == Local.State.UNAVAILABLE)
	store._choose(Local.Action.RESTORE)
	assert(not store.owned and store.state == Local.State.UNAVAILABLE)
	assert(FileAccess.get_file_as_string(store._path) == "incomplete")
