#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
cat > "$work_dir/NuGet.Config" <<'CONFIG'
<configuration><packageSources><clear /></packageSources></configuration>
CONFIG
for project in GameFactory.Core GameFactory.Subscription; do
    mkdir -p "$work_dir/src/$project"
    cp "src/$project/"*.cs "src/$project/$project.csproj" "$work_dir/src/$project"
done
cat > "$work_dir/Test.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.cs" />
    <ProjectReference Include="src/GameFactory.Subscription/GameFactory.Subscription.csproj" />
  </ItemGroup>
</Project>
PROJECT
cat > "$work_dir/codex" <<'STUB'
#!/bin/sh
set -eu
fixture_dir=$(dirname "$0")
mode=$(cat "$fixture_dir/mode")
if [ "$1" = login ]; then
    if [ "$mode" = api ]; then
        printf '%s\n' 'Logged in using API key'
    else
        printf '%s\n' 'Logged in using ChatGPT'
    fi
    exit 0
fi
printf '%s\n' dispatch >> "$fixture_dir/dispatch.log"
test -z "${OPENAI_API_KEY-}${CODEX_API_KEY-}${DESAV_OPENAI_API_KEY-}"
case " $* " in
    *" --sandbox read-only "*" --model fake/model "*) ;;
    *) exit 74 ;;
esac
case " $* " in
    *" --disable shell_tool "*" --web-search disabled "*" --no-subagents "*" forced_login_method=\"chatgpt\" "*) ;;
    *) exit 74 ;;
esac
test "$mode" != interrupted || exit 75
cat > "$fixture_dir/prompt"
while [ "$#" -gt 0 ]; do
    case "$1" in
      --output-schema) cp "$2" "$fixture_dir/schema" ;;
      --output-last-message)
        cat "$fixture_dir/candidate.json" > "$2"
        if [ "$mode" = failed ]; then
            printf '%s\n' '{"type":"turn.failed"}'
        else
            if [ "$mode" = unexpected-tool ]; then
                printf '%s\n' '{"type":"item.completed","item":{"type":"command_execution"}}'
            fi
            printf '%s\n' '{"type":"turn.completed","usage":{"input_tokens":11,"output_tokens":8}}'
        fi
        exit 0 ;;
    esac
    shift
done
exit 76
STUB
chmod +x "$work_dir/codex"
cat > "$work_dir/Program.cs" <<'CS'
using GameFactory.Subscription;

var directory = args[0];
var cli = Path.Combine(directory, "codex");
var adapter = new SubscriptionAdapter(cli);
const string model = "fake/model";
const string idea = "Start with a short challenge.";

var initial = adapter.PlanGame(model, "clockwork-rain", 42, idea);
var repair = adapter.PlanGame(model, "clockwork-rain", 42, idea, repair: true);
var tidal = adapter.PlanGame(model, "tidal-post", 42, idea);
Require(initial.ApprovalDigest != repair.ApprovalDigest && initial.ApprovalDigest != tidal.ApprovalDigest);
Require(repair.Prompt.Contains("failed the local validator", StringComparison.Ordinal));
Require(Dispatches() == 0);

Write("mode", "good");
Write("candidate.json", """{"variant":3,"tuning":1}""");
var result = await adapter.GenerateGameAsync(model, "clockwork-rain", 42, idea, initial.ApprovalDigest);
Require(Dispatches() == 1 && result.Manifest.GetProperty("gameId").GetString() == "clockwork-rain");
Require(result.Manifest.GetProperty("variant").GetInt32() == 3 && result.Manifest.GetProperty("tuning").GetInt32() == 1);
Require(result.ReportedUsage?.InputTokens == 11 && File.ReadAllText(Path.Combine(directory, "schema")).Contains("tuning"));

await Reject<InvalidOperationException>(() => adapter.GenerateGameAsync(model, "clockwork-rain", 42, idea,
    initial.ApprovalDigest, repair: true));
Require(Dispatches() == 1);

Write("candidate.json", """{"variant":9,"tuning":1}""");
var rejected = await Reject<SubscriptionCandidateRejectedException>(() =>
    adapter.GenerateGameAsync(model, "clockwork-rain", 42, idea, initial.ApprovalDigest));
Require(rejected.ReportedUsage?.OutputTokens == 8 && Dispatches() == 2);

Write("candidate.json", """{"variant":1,"tuning":2}""");
_ = await adapter.GenerateGameAsync(model, "clockwork-rain", 42, idea, repair.ApprovalDigest, repair: true);
Require(Dispatches() == 3 && File.ReadAllText(Path.Combine(directory, "prompt")) == repair.Prompt);

Write("candidate.json", """{"variant":0}""");
var chart = await adapter.GenerateGameAsync(model, "tidal-post", 42, idea, tidal.ApprovalDigest);
Require(chart.Manifest.GetProperty("variant").GetInt32() == 0 &&
    !File.ReadAllText(Path.Combine(directory, "schema")).Contains("tuning"));

Write("mode", "interrupted");
await Reject<InvalidOperationException>(() => adapter.GenerateGameAsync(model, "tidal-post", 42, idea, tidal.ApprovalDigest));
Require(Dispatches() == 5);
Write("mode", "failed");
await Reject<InvalidDataException>(() => adapter.GenerateGameAsync(model, "tidal-post", 42, idea, tidal.ApprovalDigest));
Require(Dispatches() == 6);
Write("mode", "unexpected-tool");
await Reject<InvalidDataException>(() => adapter.GenerateGameAsync(model, "tidal-post", 42, idea, tidal.ApprovalDigest));
Require(Dispatches() == 7);
Write("mode", "api");
await Reject<InvalidOperationException>(() => adapter.GenerateGameAsync(model, "tidal-post", 42, idea, tidal.ApprovalDigest));
Require(Dispatches() == 7);

Console.WriteLine("SUBSCRIPTION_BATCH_TRANSPORT_PASS plans schema approval output_usage failure_classification auth_no_fallback");

void Write(string name, string content) => File.WriteAllText(Path.Combine(directory, name), content);
int Dispatches() => File.Exists(Path.Combine(directory, "dispatch.log"))
    ? File.ReadAllLines(Path.Combine(directory, "dispatch.log")).Length : 0;
static void Require(bool condition)
{
    if (!condition) throw new Exception("Batch transport assertion failed.");
}
static async Task<T> Reject<T>(Func<Task> run) where T : Exception
{
    try { await run(); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
CS
dotnet build "$work_dir/Test.csproj" --artifacts-path "$work_dir/build" --disable-build-servers -m:1 \
    -p:RestoreConfigFile="$work_dir/NuGet.Config" -v:quiet
dotnet "$work_dir/build/bin/Test/debug/Test.dll" "$work_dir"
