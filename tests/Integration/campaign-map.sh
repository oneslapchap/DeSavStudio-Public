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

func tap(position: Vector2) -> void:
	var event := InputEventScreenTouch.new()
	event.position = position
	event.pressed = true
	get_viewport().push_input(event, true)
	event.pressed = false
	get_viewport().push_input(event, true)

func _ready() -> void:
	if "--self-test" not in OS.get_cmdline_user_args():
		drive.call_deferred()

func settle() -> void:
	for i in 4:
		await get_tree().process_frame

func finish() -> void:
	for i in 4:
		key(KEY_RIGHT)

func drive() -> void:
	await settle()
	var scenario := OS.get_environment("SCENARIO")
	var scene = get_tree().current_scene
	var campaign = scene.get_node("Campaign")
	assert(campaign.atlas.visible)
	match scenario:
		"locks":
			assert(campaign.total == 2 and campaign.index == 0 and campaign.stars.is_empty())
			assert(not campaign.test_mode and campaign.is_unlocked(0) and not campaign.is_unlocked(1))
			key(KEY_RIGHT)
			assert(campaign.atlas.cursor == 1 and scene.game.moves == 0)
			key(KEY_ENTER)
			key(KEY_SPACE)
			tap(campaign.atlas.PLAY.get_center())
			assert(campaign.atlas.visible and not campaign.changing)
			key(KEY_ESCAPE)
			assert(not campaign.atlas.visible and campaign.index == 0)
			key(KEY_BRACKETRIGHT)
			tap(campaign.NEXT.get_center())
			campaign.switch_to(1)
			assert(not campaign.changing and campaign.lock_hint > 0.0)
			key(KEY_L)
			tap(campaign.atlas.cell(1).get_center())
			tap(campaign.atlas.PLAY.get_center())
			assert(campaign.atlas.visible and not campaign.changing)
			tap(campaign.atlas.BACK.get_center())
			assert(campaign.index == 0 and not campaign.atlas.visible)
			finish()
			key(KEY_L) # The win and the map request arrive in the same frame.
			assert(campaign.stars == {0: 2} and campaign.is_unlocked(1))
			assert(campaign.atlas.visible and campaign.atlas.cursor == 1)
			print("CAMPAIGN_LOCKS_PASS keyboard touch back escape next jump")
		"trial":
			assert(campaign.test_mode and campaign.save_path.is_empty() and campaign.stars.is_empty())
			key(KEY_RIGHT)
			key(KEY_ENTER)
			await settle()
			campaign = get_tree().current_scene.get_node("Campaign")
			assert(campaign.test_mode and campaign.index == 1)
			finish()
			await settle()
			assert(campaign.stars == {1: 2})
			print("CAMPAIGN_TEST_MODE_PASS")
		"resume":
			assert(campaign.stars == {0: 2} and campaign.index == 1 and campaign.atlas.cursor == 1)
			key(KEY_ENTER)
			assert(not campaign.atlas.visible)
			key(KEY_RIGHT)
			key(KEY_E)
			assert(campaign.spent and scene.game.moves == 0)
			finish()
			await get_tree().create_timer(1.1).timeout
			assert(campaign.stars == {0: 2, 1: 1} and campaign.atlas.visible and campaign.atlas.celebration)
			print("CAMPAIGN_MAP_PASS keyboard powers stars finale")
		"reopen":
			assert(campaign.atlas.celebration and campaign.stars == {0: 2, 1: 1})
			print("CAMPAIGN_REOPEN_PASS")
		"extension":
			assert(campaign.total == 4 and campaign.stars == {0: 2, 1: 1})
			assert(campaign.index == 2 and campaign.is_unlocked(2) and not campaign.is_unlocked(3))
			key(KEY_ESCAPE)
			finish()
			tap(campaign.NEXT.get_center())
			await settle()
			campaign = get_tree().current_scene.get_node("Campaign")
			assert(campaign.index == 3 and campaign.stars.get(2) == 2)
			key(KEY_BRACKETLEFT)
			await settle()
			campaign = get_tree().current_scene.get_node("Campaign")
			assert(campaign.index == 2)
			key(KEY_BRACKETRIGHT)
			await settle()
			assert(get_tree().current_scene.get_node("Campaign").index == 3)
			print("CAMPAIGN_EXTENSION_PASS")
		"chapters":
			assert(campaign.total == 16 and campaign.atlas.cursor == 0 and campaign.test_mode)
			for i in 4:
				assert(campaign.atlas.cursor == i * 4 and scene.game.moves == 0)
				await get_tree().process_frame
				key(KEY_DOWN)
			assert(campaign.atlas.cursor == 15)
			key(KEY_ENTER)
			await settle()
			campaign = get_tree().current_scene.get_node("Campaign")
			assert(campaign.index == 15 and not campaign.atlas.visible and campaign.host.game.moves == 0)
			print("CAMPAIGN_CHAPTERS_PASS")
		"legacy":
			assert(campaign.total == 16 and campaign.stars.is_empty() and campaign.index == 0)
			# Prior runtimes let a player clear arbitrary stages. Leave a gap after stage one.
			campaign.stars = {0: 2, 2: 2, 14: 1}
			campaign.save_progress()
			print("CAMPAIGN_LEGACY_PASS")
		"gaps":
			assert(campaign.index == 1 and campaign.stars == {0: 2, 2: 2, 14: 1})
			assert(not campaign.is_unlocked(2) and not campaign.is_unlocked(3) and not campaign.is_unlocked(15))
			tap(campaign.atlas.cell(15).get_center())
			key(KEY_ENTER)
			assert(campaign.atlas.visible and not campaign.changing)
			key(KEY_ESCAPE)
			finish()
			await settle()
			assert(campaign.is_unlocked(3) and not campaign.is_unlocked(4))
			print("CAMPAIGN_GAPS_PASS")
	get_tree().quit()
GD
python3 - "$work" <<'PY'
import json, sys
level = dict(schemaVersion=1, gameId='original-'+'1'*32+'-0', seed=44,
             design=dict(title="Lighthouse", theme="reef", hero="ship", goal="escape",
                         movement="walk", moves=12, board=["@...E","...#.",".....","....."]))
for size, seed in [(2, 43), (4, 43), (16, 70)]:
    variants = []
    for i in range(size):
        board = [*level["design"]["board"][:-1], "." + "".join("#" if i & (1 << n) else "." for n in range(4))]
        design = dict(level["design"], theme=("ember","reef","grove","orchid")[i%4], board=board)
        variants.append(dict(level, seed=seed+i, design=design))
    with open(f"{sys.argv[1]}/{size}.json", "w") as stream:
        json.dump(dict(variants[-1], previousLevels=variants[:-1]), stream)
PY
for scenario in locks trial resume reopen extension chapters legacy gaps self_test
do
    size=2
    mode=0
    set --
    case "$scenario" in
        trial) mode=1 ;;
        extension) size=4 ;;
        chapters) size=16; mode=1 ;;
        legacy|gaps) size=16 ;;
        self_test) size=16; set -- --self-test ;;
    esac
    HOME="$work/home" XDG_DATA_HOME="$work/home" SCENARIO="$scenario" DESAV_TEST_MODE="$mode" "$godot" --headless --path "$work/game" \
        --quit-after 320 --fixed-fps 60 --log-file "$work/$scenario.log" res://games/original/main.tscn -- --spec "$work/$size.json" "$@"
    if grep -q 'SCRIPT ERROR' "$work/$scenario.log"; then exit 1; fi
    case "$scenario" in
        self_test) grep '^CAMPAIGN_PASS puzzle levels=16' "$work/$scenario.log"; grep '^SELF_TEST_PASS original ' "$work/$scenario.log" ;;
        *) grep '^CAMPAIGN_.*_PASS' "$work/$scenario.log" ;;
    esac
done
