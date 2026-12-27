#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
if [ "${1-}" = "--refinement" ]; then
    touch "$work_dir/refinement"
elif [ "${1-}" = "--timed" ]; then
    touch "$work_dir/timed"
elif [ "${1-}" = "--platforms" ]; then
    touch "$work_dir/platforms"
elif [ "${1-}" = "--pricing" ]; then
    touch "$work_dir/pricing"
elif [ "${1-}" = "--recovery" ]; then
    touch "$work_dir/recovery"
elif [ "${1-}" = "--prototypes" ]; then
    touch "$work_dir/prototypes"
elif [ "${1-}" = "--courses" ]; then
    touch "$work_dir/courses"
elif [ "${1-}" = "--series" ]; then
    touch "$work_dir/series"
elif [ "${1-}" = "--soak" ]; then
    case "${2-}" in
        ''|*[!0-9]*) echo "Supply a delay in seconds" >&2; exit 2 ;;
    esac
    test "$2" -ge 1 && test "$2" -le 28800 || exit 2
    printf '%s\n' "$2" > "$work_dir/delay"
fi

cat > "$work_dir/codex" <<'STUB'
#!/bin/sh
set -eu
if [ "$*" = 'debug models --bundled' ]; then
    printf '%s\n' '{"models":[{"slug":"fixture-bundled","display_name":"Bundled fixture model","visibility":"list"}]}'
    exit 0
fi
if [ "$1" = login ]; then
    printf '%s\n' 'Logged in using ChatGPT'
    exit 0
fi

test -z "${OPENAI_API_KEY-}${CODEX_API_KEY-}${DESAV_OPENAI_API_KEY-}"
case " $* " in
    *" --sandbox read-only "*" --disable shell_tool "*" --web-search disabled "*" --no-subagents "*" --model fake/model "*) ;;
    *) exit 70 ;;
esac
effort=default
while [ "$#" -gt 1 ] && [ "$1" != --output-last-message ]; do
    if [ "$1" = --effort ]; then
        test "$effort" = default
        case "$2" in low|medium|high|xhigh) effort=$2 ;; *) exit 73 ;; esac
        shift
    fi
    shift
done
test "$1" = --output-last-message
prompt=$(cat)
fixture_dir=$(dirname "$0")
case "$prompt" in
    *"Approved reasoning effort $effort."*) test "$effort" != default ;;
    *"Approved reasoning effort "*) exit 74 ;;
    *) test "$effort" = default ;;
esac
printf '%s\n' "$effort" >> "$fixture_dir/efforts.log"
printf '%s\n' dispatch >> "$fixture_dir/dispatches.log"
printf '%s\n' "$prompt" >> "$fixture_dir/prompts.log"
case "$prompt" in
    *'Design a playable prototype with seed'*)
        mechanic=$(printf '%s\n' "$prompt" | sed -n '1s/.*Allowed interactions: \([a-z]*\).*/\1/p')
        case "$mechanic" in orbit|stack|sling|echo|glide|deflect|harvest|switch|race|sail|expedition|workshop|duel|city) ;; *) exit 72 ;; esac
        avatar=kite
        art=stylized
        case "$prompt" in *"Use artStyle natural."*) art=natural ;; *"Use artStyle graphic."*) art=graphic ;; esac
        pace=3
        effect=null
        strength=null
        activities='[]'
        features='[]'
        if [ "$mechanic" = race ]; then features='["ghost"]'; fi
        challenges='[]'
        if [ "$mechanic" = expedition ]; then
            features='["terrain"]'
            activities='["run","sail","swim","fly","dash","rescue","gather"]'
            case "$prompt" in
                *'Mature themes and stylized violence allowed'*|*'Unexpected unsafe result'*) activities='["run","fight","sail","swim","fly","dash","rescue","gather"]' ;;
            esac
        fi
        title="Dawn $mechanic"
        case "$prompt" in
            *'RPG with liquid simulation'*)
                title="Glasswake"
                avatar=bot
                features='["terrain","inventory","liquid"]'
                printf '%s\n' '{"type":"item.completed","item":{"type":"reasoning","text":"STUDIO 98 balance"}}'
                printf '%s\n' '{"type":"item.completed","item":{"type":"agent_message","text":"STUDIO 100 visuals"}}'
                printf '%s\n' '{"type":"item.completed","item":{"type":"agent_message","text":"STUDIO 64 SENSITIVE_RAW_STATUS"}}'
                printf '%s' '{"type":"item.completed","item":{"type":"agent_'
                sleep 0.1
                printf '%s\n' 'message","text":"STUDIO 54 visuals"}}'
                printf '%s\n' '{"type":"item.completed","item":{"type":"agent_message","text":"STUDIO 99 review"}}'
                sleep 2 ;;
            *'Timed creation fixture'*) avatar=bot ;;
            *'Opt-in action fixture'*) title="Duel at Daybreak" ;;
        esac
        case "$prompt" in
            *'Timed development · Graphics and effects'*)
                case "$prompt" in *'More sparks'*) effect='"sparks"' ;; *) effect='"shards"' ;; esac ;;
            *'Timed development · Physics'*) strength=120 ;;
            *'Timed development · Gameplay'*) pace=2 ;;
            *'Pass 2 of 3.'*'Series interrupted'*) printf '%s\n' '{"title":"Incomplete"}' > "$2"; exit 0 ;;
            *'Pass 2 of 3.'*) pace=2; challenges='["sprint"]' ;;
            *'Pass 3 of 3.'*) pace=1; challenges='["storm"]' ;;
            *'Series returning'*) pace=4; challenges='["moonlight"]' ;;
            *'Prioritize lighting, materials and scene readability.'*) ;;
            *'Polish the selected game'*) pace=1; challenges='["sprint","storm"]' ;;
            *'Bug fix only.'*) pace=2 ;;
        esac
        result=$(printf '{"title":"%s","genre":"Arcade","pitch":"Guide a kite through the sunrise.","mechanic":"%s","artStyle":"%s","theme":"dusk","avatar":"%s","twist":"pulse","pace":%s,"target":5,"accent":"#ffad77","power":"guard","rules":["battery","pressure","insurance","overdrive"],"weather":"rain","surface":"water","physics":"wind","scoreEffect":%s,"fieldStrength":%s,"saveMode":"scores","activities":%s,"features":%s,"challenges":%s,"cues":[{"name":"Leading the way","species":"birds","behavior":"guide","count":20,"cohesion":6,"separation":5,"agility":7},{"name":"A rolling storm","species":"fish","behavior":"shelter","count":24,"cohesion":9,"separation":4,"agility":8}]}' "$title" "$mechanic" "$art" "$avatar" "$pace" "$effect" "$strength" "$activities" "$features" "$challenges") ;;
    *'Extend this game to '*'levels.'*)
        result='{"title":"Another title","theme":"ember","hero":"fox","movement":"trail","goal":"escape","moves":28,"board":["@....",".#...","..X..","....E"]}' ;;
    *'Long generation fixture'*)
        sleep "$(cat "$fixture_dir/delay")"
        result='{"title":"Midnight","theme":"orchid","hero":"fox","movement":"trail","goal":"escape","moves":12,"board":["@...E",".#...","...X.","....."]}' ;;
    *'Repair 4.'*'Arcade test'*)
        result='{"title":"Reef Sprint","theme":"reef","hero":"ship","movement":"walk","goal":"collect","moves":28,"board":["@...#.*",".#.....","..*X#..","...#...","*....#."]}' ;;
    *'Repair 3.'*'Arcade test'*) result='{"title":"Wrong Objective","theme":"grove","hero":"fox","movement":"walk","goal":"escape","moves":12,"board":["@...E",".#...","...X.","....."]}' ;;
    *'Arcade test'*) result='{"title":"Incomplete"}' ;;
    *'Design a new connected 3D endless arena'*)
        result='{"title":"Reef Return","theme":"grove","hero":"fox","movement":"walk","goal":"collect","moves":22,"board":["@...*..",".#...#.","..X....","...#...","*...#.."]}' ;;
    *'Labyrinth test'*)
        result='{"title":"Stone Path","theme":"ember","hero":"fox","movement":"trail","goal":"collect","moves":6,"board":["@#...*","##....",".....X","*..#.."]}' ;;
    *'Broken finale'*)
        result='{"title":"Flood","theme":"ember","hero":"ship","movement":"walk","goal":"collect","moves":6,"board":["@##..*","##....",".....X","*..#.."]}' ;;
    *'Design a new game with seed'*'Design the finale for a '*)
        result='{"title":"Another title","theme":"ember","hero":"fox","movement":"walk","goal":"collect","moves":28,"board":["@...#*",".#....","...X..","*..#.."]}' ;;
    *tidal-post*'Design the finale for a '*) result='{"variant":3}' ;;
    *'Design a new game with seed'*'Pair of puzzles'*)
        if [ -f "$fixture_dir/first-puzzle" ]; then
            result='{"title":"Amber Box","theme":"ember","hero":"robot","movement":"walk","goal":"deliver","moves":10,"board":["@.B.o",".....","..X..","....."]}'
        else
            touch "$fixture_dir/first-puzzle"
            result='{"title":"Paint Trail","theme":"orchid","hero":"ship","movement":"walk","goal":"paint","moves":22,"board":["@....",".....",".....","....."]}'
        fi ;;
    *'Design a new game with seed'*'Ocean slide'*) result='{"title":"Ocean Slide","theme":"reef","hero":"ship","movement":"slide","goal":"collect","moves":8,"board":["@...*",".....",".....","*...*"]}' ;;
    *'Genre: Endless arcade. Required goal: collect.'*) result='{"title":"Lantern Burst","theme":"ember","hero":"fox","movement":"walk","goal":"collect","moves":28,"board":["@....*.","....#..","..*X#..","...#...","*....#."]}' ;;
    *'Required goal: collect.'*) result='{"title":"Forest Stars","theme":"grove","hero":"robot","movement":"walk","goal":"collect","moves":18,"board":["@....*","......","......","*....."]}' ;;
    *'Required goal: deliver.'*) result='{"title":"Island Post","theme":"reef","hero":"ship","movement":"walk","goal":"deliver","moves":14,"board":["@.B..o","......","..X...","......"]}' ;;
    *'Required goal: paint.'*) result='{"title":"Poppy Field","theme":"orchid","hero":"fox","movement":"walk","goal":"paint","moves":28,"board":["@.....","......","......","......"]}' ;;
    *'Required goal: escape.'*'Single escape puzzle in the glade'*) result='{"title":"Glade Runner","theme":"grove","hero":"fox","movement":"trail","goal":"escape","moves":12,"board":["@...E",".#...","...X.","....."]}' ;;
    *'Required goal: escape.'*) result='{"title":"Secret Exit","theme":"grove","hero":"robot","movement":"walk","goal":"escape","moves":12,"board":["@....E",".#....","......","...#.."]}' ;;
    *'Wait for the stop test'*) exec sleep 75 ;;
    *'Malformed turn events'*) printf '%s\n' 'invalid JSON'; exit 0 ;;
    *'Ambiguous transport failure'*) printf '%s\n' '{"type":"turn.failed"}'; exit 0 ;;
    *'Reject every candidate'*) result='{"variant":9,"tuning":9}' ;;
    *'Godot infrastructure failure'*|*'Godot playtest timeout'*) result='{"variant":2,"tuning":1}' ;;
    *clockwork-rain*'previous completed attempt'*) result='{"variant":2,"tuning":1}' ;;
    *clockwork-rain*) result='{"variant":2,"tuning":1}' ;;
    *lantern-orchard*) result='{"flowers":[32,45,58],"windInterval":6,"dangerLimit":5}' ;;
    *lantern-relay*) result='{"variant":1,"tuning":1}' ;;
    *tidal-post*'previous completed attempt'*) result='{"variant":1}' ;;
    *tidal-post*) result='{"variant":2}' ;;
    *) exit 71 ;;
esac
if [ -e "$fixture_dir/recovery-mode" ]; then
    case "$(cat "$fixture_dir/recovery-mode")" in
        local-fix) result=$(printf '%s' "$result" | sed 's/"battery","pressure"/"battery","battery"/') ;;
        target)
            case "$prompt" in
                *'Repair 1. The response did not match the data format.'*) ;;
                *) result='{"title":"PRIVATE_REJECTED_TEXT"}' ;;
            esac ;;
        unusable) result='{"title":"PRIVATE_REJECTED_TEXT"}' ;;
        independent) case "$prompt" in *clockwork-rain*) result='{"variant":17}' ;; esac ;;
        *) exit 83 ;;
    esac
fi
case "$prompt" in
    *"Model overrides complexity"*) result=$(printf '%s' "$result" | sed 's/}$/,"complexity":5}/'); offer= ;;
    *"Unauthorized placement fixture"*) offer=upgrade ;;
    *"Approved test model auto."*) offer=rewarded ;;
    *"Approved test model rewarded."*) offer=rewarded ;;
    *"Approved test model upgrade."*) offer=upgrade ;;
    *"Approved test model skip."*) offer=skip ;;
    *"Approved test model interstitial."*) offer=interstitial ;;
    *"Approved test model paid."*) offer=paid ;;
    *"Approved test model adfree."*) offer=adfree ;;
    *) offer= ;;
esac
if [ -n "$offer" ]; then result=$(printf '%s' "$result" | sed 's/}$/,"monetization":"'"$offer"'"}/'); fi
printf '%s\n' "$result" > "$2"
printf '%s\n' '{"type":"turn.completed","usage":{"input_tokens":10,"output_tokens":5}}'
STUB
cat > "$work_dir/godot-without-pass" <<'STUB'
#!/bin/sh
set -eu
while [ "$#" -gt 1 ] && [ "$1" != --log-file ]; do
    shift
done
test "$1" = --log-file
printf '%s\n' 'Fixture exited without a gameplay result' > "$2"
STUB
cat > "$work_dir/godot-timeout" <<'STUB'
#!/bin/sh
exec sleep 75
STUB
cat > "$work_dir/play-godot" <<'STUB'
#!/bin/sh
set -eu
test "$5" = res://games/original/main.tscn
test "$7" = --spec
printf '%s\n' "${DESAV_TEST_MODE-0}" > "$(dirname "$0")/testing-mode"
cp "$8" "$(dirname "$0")/launched.tmp"
mv "$(dirname "$0")/launched.tmp" "$(dirname "$0")/launched.json"
STUB
chmod +x "$work_dir/codex" "$work_dir/godot-without-pass" "$work_dir/godot-timeout" "$work_dir/play-godot"
dotnet run --no-build --project tests/CodexDashboard -- "$PWD" "$work_dir/codex"
