using GameFactory.Playtesting;

if (args is ["--replay", var replayPath])
{
    if (new FileInfo(replayPath).Length > 8192)
    {
        throw new InvalidDataException("Replay JSON is too large.");
    }
    var saved = RelaySimulation.Read(File.ReadAllText(replayPath));
    var outcome = RelaySimulation.FromReplay(saved).Play(saved);
    Console.WriteLine($"PLAYTESTING_REPLAY {outcome.Outcome} turn={outcome.Turn} lit={outcome.Lit} charges={outcome.Charges}");
    return;
}

var settings = new RelaySettings(42, 2);
var simulation = new RelaySimulation(settings);
var initial = simulation.InitialState;
Require(simulation.Target(initial) == 0 && simulation.Beam(initial) == 2, "seed 42 variant 2 fixture origin and beam");

var goal = RelayBots.Play(simulation, RelayBot.Goal, 0);
Require(goal.Actions.SequenceEqual([RelayAction.Wait, RelayAction.Lantern0, RelayAction.Lantern1, RelayAction.Lantern2]),
    "goal bot first waits for alignment, then lights all three without spending charge");
Require(simulation.Play(goal) == new RelayState(4, 3, 2, RelayOutcome.Won), "goal fixture final state");

var random = RelayBots.Play(simulation, RelayBot.Random, 42);
Require(random.Actions.SequenceEqual([RelayAction.Lantern2, RelayAction.Lantern0, RelayAction.Lantern2]),
    "seeded random fixture is stable");
Require(simulation.Play(random) == new RelayState(3, 1, 0, RelayOutcome.Lost), "random fixture fails at a known step");

var bridge = simulation.Record([RelayAction.Bridge, RelayAction.Wait, RelayAction.Lantern1, RelayAction.Lantern2]);
Require(simulation.Play(bridge) == new RelayState(4, 3, 1, RelayOutcome.Won), "bridge spends charge and bypasses initial beam");
var lastCharge = new RelaySimulation(settings with { StartingCharges = 1 });
Require(lastCharge.Step(lastCharge.InitialState, RelayAction.Bridge) == new RelayState(1, 0, 0, RelayOutcome.Lost),
    "bridge cannot light a target with the last charge");

var exactDeadline = new RelaySimulation(new RelaySettings(42, 0, MaximumTurns: 3));
Require(exactDeadline.FindWinningOutcome() == new RelayState(3, 3, 2, RelayOutcome.Won),
    "winning on the turn limit takes precedence");
var impossible = new RelaySimulation(settings with { MaximumTurns = 2 });
Require(RelayBots.FindPlan(impossible) is null && impossible.Play(RelayBots.Play(impossible, RelayBot.Goal, 0)).Outcome == RelayOutcome.Lost,
    "three lights are impossible within two turns");

RequireFails(() => RelaySimulation.Read("""{"seed":42,"variant":2,"actions":[9]}"""), "unknown action");
RequireFails(() => RelaySimulation.Read("""{"seed":42,"seed":5,"variant":2,"actions":[3]}"""), "duplicate seed");
RequireFails(() => RelaySimulation.Read("""{"seed":42,"variant":2,"actions":[2,0,2,3]}"""), "after terminal state");
RequireFails(() => RelaySimulation.Read("""{"seed":42,"variant":2,"actions":[3],"code":"open"}"""), "non-data field");
RequireFails(() => RelaySimulation.Read("""{"seed":-3,"variant":2,"actions":[]}"""), "seed bounds");

var workspace = args switch
{
    ["--evidence", var directory] => Directory.CreateDirectory(Path.GetFullPath(directory)),
    [] => Directory.CreateTempSubdirectory("desav-relay-replays-"),
    _ => throw new ArgumentException("Usage: Playtesting [--evidence DIRECTORY] | --replay REPLAY_FILE"),
};
try
{
    PersistAndReproduce("lantern-relay.goal.json", goal, new RelayState(4, 3, 2, RelayOutcome.Won));
    PersistAndReproduce("lantern-relay.random-loss.json", random, new RelayState(3, 1, 0, RelayOutcome.Lost));
    PersistAndReproduce("lantern-relay.bridge.json", bridge, new RelayState(4, 3, 1, RelayOutcome.Won));
}
finally
{
    if (args.Length == 0)
    {
        workspace.Delete(recursive: true);
    }
}

var fixedBatch = Enumerable.Range(0, 48).Select(seed => new RelaySettings(seed, seed % 4, 3, 1)).ToArray();
var tunedBatch = fixedBatch.Select(fixture => fixture with { MaximumTurns = 8, StartingCharges = 2 }).ToArray();
var beforeGoal = RelayBots.Measure(fixedBatch, RelayBot.Goal);
var afterGoal = RelayBots.Measure(tunedBatch, RelayBot.Goal);
var beforeRandom = RelayBots.Measure(fixedBatch, RelayBot.Random);
var afterRandom = RelayBots.Measure(tunedBatch, RelayBot.Random);
Require(beforeGoal.Wins == 24 && afterGoal.Wins == 48, "fixed-seed tuning changes optimal outcome rate");
Require(beforeRandom.MeanCharges <= 1 && afterRandom.MeanCharges <= 2 && afterRandom.MeanCharges > beforeRandom.MeanCharges &&
    afterRandom.MeanBridges >= beforeRandom.MeanBridges, "tuning preserves bounded economy");
var relayEdges = RelayEconomy.ReachableEdges(simulation);
Require(relayEdges.Count > 0 && relayEdges.All(edge => edge.ChargeChange <= 0) &&
    !RelayEconomy.HasGainLoop(9, relayEdges), "relay cannot farm charge");
Require(!RelayEconomy.HasGainLoop(3, [new(0, 1, 1), new(1, 2, 0)]), "one-way gain is not a loop");
Require(RelayEconomy.HasGainLoop(3, [new(0, 1, -1), new(1, 2, 2), new(2, 0, 0)]), "detects a deliberately introduced +1 charge loop");

Console.WriteLine(FormattableString.Invariant(
    $"Simulated goal wins {beforeGoal.Wins}/{beforeGoal.Runs} -> {afterGoal.Wins}/{afterGoal.Runs}; random wins {beforeRandom.Wins}/{beforeRandom.Runs} -> {afterRandom.Wins}/{afterRandom.Runs}; random mean charge {beforeRandom.MeanCharges:F2} -> {afterRandom.MeanCharges:F2}; random bridge use {beforeRandom.MeanBridges:F2} -> {afterRandom.MeanBridges:F2}."));
Console.WriteLine("PLAYTESTING_TEST_PASS exact_rules random goal saved_loss tuning impossible_target gain_loop");

void PersistAndReproduce(string name, RelayReplay original, RelayState expected)
{
    var path = Path.Combine(workspace.FullName, name);
    var json = RelaySimulation.Write(original);
    File.WriteAllText(path, json);
    var restored = RelaySimulation.Read(File.ReadAllText(path));
    Require(RelaySimulation.Write(restored) == json, "replay serialization round trip");
    Require(RelaySimulation.FromReplay(restored).Play(restored) == expected, "reproduce after reload");
}

static void Require(bool test, string detail)
{
    if (!test)
    {
        throw new Exception($"Relay playtest assertion failed: {detail}");
    }
}

static void RequireFails(Action check, string detail)
{
    try
    {
        check();
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new Exception($"Relay accepted a rejected replay: {detail}");
}

internal static class FixtureExtensions
{
    internal static RelayState? FindWinningOutcome(this RelaySimulation simulation)
    {
        var replay = RelayBots.FindPlan(simulation);
        return replay is null ? null : simulation.Play(replay);
    }
}
