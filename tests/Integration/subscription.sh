#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
cat > "$work_dir/codex" <<'STUB'
#!/bin/sh
if [ "$1" = login ]; then
  printf '%s\n' 'Logged in using ChatGPT'
  exit 0
fi
test -z "${OPENAI_API_KEY-}" || exit 73
case " $* " in
  *" --sandbox read-only "*" --model fake/model "*) ;;
  *) exit 74 ;;
esac
while [ "$#" -gt 0 ]; do
  if [ "$1" = --output-last-message ]; then
    printf '%s\n' '{"flowers":[32,45,58],"windInterval":6,"dangerLimit":5}' > "$2"
    printf '%s\n' '{"type":"turn.completed","usage":{"input_tokens":11,"output_tokens":8}}'
    exit 0
  fi
  shift
done
exit 75
STUB
chmod +x "$work_dir/codex"
printf '%s\n' 'Three lanterns in an orchard' > "$work_dir/idea.txt"
# Shell positional handling is kept explicit for POSIX sh.
dotnet run --no-build --project src/GameFactory.Subscription -- plan "$work_dir/codex" fake/model 42 "$work_dir/idea.txt" > "$work_dir/plan.json"
approval=$(sed -n 's/.*"approvalDigest": "\([A-F0-9]*\)".*/\1/p' "$work_dir/plan.json")
test -n "$approval"
dotnet run --no-build --project src/GameFactory.Subscription -- generate "$work_dir/codex" fake/model 42 "$work_dir/idea.txt" "$approval" > "$work_dir/candidate.json"
grep -q '"gameId": "lantern-orchard"' "$work_dir/candidate.json"
if dotnet run --no-build --project src/GameFactory.Subscription -- generate "$work_dir/codex" fake/model 42 "$work_dir/idea.txt" INVALID; then
  echo 'Invalid approval accepted' >&2
  exit 1
fi
printf '%s\n' '#!/bin/sh' 'printf "%s\n" "Logged in using API key"' > "$work_dir/codex"
if dotnet run --no-build --project src/GameFactory.Subscription -- generate "$work_dir/codex" fake/model 42 "$work_dir/idea.txt" "$approval"; then
  echo 'API-key login accepted' >&2
  exit 1
fi
echo 'SUBSCRIPTION_ADAPTER_PASS'
