#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
godot="${DESAV_GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}"
mkdir -p "$work/game/games" "$work/home"
cp game/project.godot "$work/game/"
cp -R game/shared "$work/game/"
cp -R game/games/original "$work/game/games/"
cat >> "$work/game/project.godot" <<'CONFIG'

[autoload]
Driver="*res://driver.gd"
CONFIG
cat > "$work/game/driver.gd" <<'GD'
extends Node

func key(code: Key) -> void:
	var event := InputEventKey.new()
	event.pressed = true
	event.keycode = code
	get_viewport().push_input(event, true)

func _ready() -> void:
	run.call_deferred()

func settle() -> void:
	for i in 6:
		await get_tree().process_frame

func run() -> void:
	await settle()
	var scene = get_tree().current_scene
	var display := OS.get_environment("VIEW")
	var scenario := OS.get_environment("SCENARIO")
	assert(scene.view == display and scene.enhanced)
	if display == "3d":
		assert(scene.board.screen is SubViewport and scene.board.screen.get_camera_3d() != null)
		assert(scene.board.figure is MeshInstance3D and scene.board.figure.mesh.get_surface_count() > 0)
	else:
		assert(scene.board._art.trail is Texture2D and scene.board._art.trail.get_width() > 0)
	if scenario == "trail":
		var campaign = scene.get_node("Campaign")
		assert(scene.help_visible and campaign.index == 0)
		key(KEY_ENTER)
		key(KEY_RIGHT)
		assert(not scene.help_visible and scene.board.has_wall(Vector2i.ZERO))
		key(KEY_LEFT)
		assert(scene.game.moves == 1 and scene.game.player == Vector2i.RIGHT)
		key(KEY_E)
		assert(scene.game.moves == 0 and not scene.board.has_wall(Vector2i.ZERO))
		for i in 4:
			key(KEY_RIGHT)
			assert(scene.board.has_wall(Vector2i(i, 0)))
		key(KEY_BRACKETRIGHT)
		await settle()
		scene = get_tree().current_scene
		assert(scene.get_node("Campaign").index == 1 and not scene.help_visible)
		key(KEY_RIGHT)
		key(KEY_R)
		assert(not scene.help_visible and not scene.board.has_wall(Vector2i.ZERO))
		for i in 4:
			key(KEY_RIGHT)
			assert(scene.board.has_wall(Vector2i(i, 0)))
		assert(scene.game.outcome == "You win")
	else:
		assert(not scene.has_node("Campaign"))
		var game = scene.arcade
		assert(game.left == game.START_TIME and game.score == 0)
		if scenario == "reopen":
			assert(game.best > 0)
		else:
			assert(game.best == 0)
			key(KEY_RIGHT)
			assert(game.pickups == 1 and game.score == 100)
			key(KEY_SPACE)
			var frozen: float = game.left
			await settle()
			key(KEY_RIGHT)
			assert(game.moves == 1 and game.left == frozen)
			key(KEY_SPACE)
			await settle()
			assert(game.left < frozen)
			for i in 11:
				for direction in game.path_to_gem():
					scene.step(direction)
				assert(game.tiles.count("*") == 3 and game.outcome == "")
				await get_tree().process_frame
			assert(game.pickups == 12 and game.combo == 10 and game.score > 7500)
			game.left = 0.02
			await settle()
			assert(game.outcome == "Time up")
			var saved: int = game.best
			key(KEY_R)
			assert(game.best == saved and game.left == game.START_TIME and game.score == 0)
	print("VIEW_PASS %s %s" % [display, scenario])
	get_tree().quit()
GD
python3 - "$work" <<'PY'
import json,sys
for dimension in ('2d','3d'):
    game_id = 'original-' + ('2' if dimension=='2d' else '3') * 32 + '-0'
    spec = dict(schemaVersion=1,gameId=game_id,seed=371,dimension=dimension,
                design=dict(title="Trails",hero="fox",theme="orchid",goal="escape",movement="trail",
                            moves=15,board=["@...E","...#.","..X..","....."]))
    older = dict(spec,seed=370,design=dict(spec["design"],board=["@...E",".#...",".....","....."]))
    with open(f"{sys.argv[1]}/{dimension}-trail.json","w") as f:
        json.dump(dict(spec,previousLevels=[older]),f)
    spec.update(mode="endless",edition=1)
    spec['design'].update(goal="collect",movement="walk",board=["@*....","...#.*","....X.",".*...."])
    with open(f"{sys.argv[1]}/{dimension}-arena.json","w") as f:
        json.dump(spec,f)
PY
for view in 2d 3d
do
    for scenario in trail arena reopen
    do
        type=$scenario
        if [ "$scenario" = reopen ]; then type=arena; fi
        log="$work/$view-$scenario.log"
        HOME="$work/home" XDG_DATA_HOME="$work/home" VIEW="$view" SCENARIO="$scenario" DESAV_TEST_MODE=0 \
            "$godot" --headless --path "$work/game" --fixed-fps 60 --quit-after 200 --log-file "$log" \
            res://games/original/main.tscn -- --spec "$work/$view-$type.json"
        if grep -q '^SCRIPT ERROR' "$log"; then exit 1; fi
        grep -q "^VIEW_PASS $view $scenario" "$log"
    done
done
