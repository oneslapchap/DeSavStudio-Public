extends "res://readability.gd"

# Copy this test and scripts/quality/readability.gd to an isolated game root.
# Run --headless --script res://readability-metrics.gd. No display is needed.
func _start() -> void:
	complete = true
	var passed := _verify()
	screen.free()
	if passed:
		print("READABILITY_METRICS_PASS contrast linear-light motion glare waypoint")
	else:
		push_error("Unexpected readability measurements.")
	quit(0 if passed else 1)

func _verify() -> bool:
	var shown := Image.create_empty(SIZE.x, SIZE.y, false, Image.FORMAT_RGBA8)
	var hidden := Image.create_empty(SIZE.x, SIZE.y, false, Image.FORMAT_RGBA8)
	var box := Rect2i(12, 28, 155, 28)
	shown.fill(Color.BLACK)
	hidden.fill(Color.BLACK)
	shown.fill_rect(box, Color("808080"))
	if absf(_contrast(shown, hidden, box) - 5.317) > 0.01:
		return false
	shown.fill_rect(box, Color.WHITE)
	_measure(shown, hidden, {"progress": box, "waypoint": box})
	if risky != 0 or markers.size() != 1 or not is_equal_approx(hud[0], 21.0):
		return false
	shown.fill(Color.WHITE)
	_measure(shown, hidden, {"progress": box})
	if risky != 1 or washed != 1 or motion != 1 or not is_equal_approx(max_jump, 1.0):
		return false
	_measure(shown, shown, {"progress": box, "waypoint": box})
	return risky == 2 and markers.size() == 2 and markers[1] == 1.0 and hud[2] == 1.0
