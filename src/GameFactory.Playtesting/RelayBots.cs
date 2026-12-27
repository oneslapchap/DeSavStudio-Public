namespace GameFactory.Playtesting;

public enum RelayBot { Random, Goal }
public record RelayStats(int Runs, int Wins, int Losses, double MeanTurns, double MeanCharges, double MeanBridges)
{
    public double WinRate => (double)Wins / Runs;
}

public static class RelayBots
{
    public static RelayReplay Play(RelaySimulation simulation, RelayBot bot, uint decisionSeed)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        return bot switch
        {
            RelayBot.Random => PlayRandom(simulation, decisionSeed),
            RelayBot.Goal => FindPlan(simulation) ?? PlayUntilExhausted(simulation),
            _ => throw new ArgumentOutOfRangeException(nameof(bot)),
        };
    }

    public static RelayReplay? FindPlan(RelaySimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var start = simulation.InitialState;
        var seen = new Dictionary<RelayState, (RelayState Previous, RelayAction Action)> { [start] = default };
        var frontier = new Queue<RelayState>();
        frontier.Enqueue(start);
        while (frontier.Count > 0)
        {
            var state = frontier.Dequeue();
            if (state.Outcome == RelayOutcome.Won)
            {
                return Backtrack(simulation, seen, start, state);
            }
            if (state.Outcome == RelayOutcome.Lost)
            {
                continue;
            }

            // An incorrect press advances the beam like waiting but costs charge.
            var choices = simulation.Target(state) == simulation.Beam(state)
                ? new[] { (RelayAction)simulation.Target(state), RelayAction.Wait }
                : new[] { RelayAction.Wait, RelayAction.Bridge };
            foreach (var choice in choices)
            {
                var next = simulation.Step(state, choice);
                if (seen.TryAdd(next, (state, choice)))
                {
                    frontier.Enqueue(next);
                }
            }
        }
        return null;
    }

    public static RelayStats Measure(IEnumerable<RelaySettings> fixtures, RelayBot bot)
    {
        ArgumentNullException.ThrowIfNull(fixtures);
        int wins = 0, losses = 0;
        long turns = 0, charges = 0, bridges = 0;
        foreach (var settings in fixtures)
        {
            var simulation = new RelaySimulation(settings);
            var replay = Play(simulation, bot, (uint)settings.Seed);
            var end = simulation.Play(replay);
            if (end.Outcome == RelayOutcome.Won)
            {
                wins++;
            }
            else
            {
                losses++;
            }
            turns += end.Turn;
            charges += end.Charges;
            bridges += replay.Actions.Count(action => action == RelayAction.Bridge);
        }

        int runs = wins + losses;
        if (runs == 0)
        {
            throw new ArgumentException("At least one fixed fixture is required.", nameof(fixtures));
        }
        return new(runs, wins, losses, (double)turns / runs, (double)charges / runs, (double)bridges / runs);
    }

    private static RelayReplay Backtrack(RelaySimulation simulation,
        Dictionary<RelayState, (RelayState Previous, RelayAction Action)> seen, RelayState start, RelayState end)
    {
        var path = new Stack<RelayAction>();
        for (var state = end; state != start;)
        {
            var (previous, action) = seen[state];
            path.Push(action);
            state = previous;
        }
        return simulation.Record(path);
    }

    private static RelayReplay PlayRandom(RelaySimulation simulation, uint decisionSeed)
    {
        var actions = new List<RelayAction>();
        var state = simulation.InitialState;
        var bits = decisionSeed;
        while (state.Outcome == RelayOutcome.Playing)
        {
            // Fixed integer generator keeps the fixture reproducible across runtime versions.
            bits = unchecked(1664525u * bits + 1013904223u);
            var action = (RelayAction)((bits >> 16) % 5);
            actions.Add(action);
            state = simulation.Step(state, action);
        }
        return simulation.Record(actions);
    }

    private static RelayReplay PlayUntilExhausted(RelaySimulation simulation) =>
        simulation.Record(Enumerable.Repeat(RelayAction.Wait, simulation.Settings.MaximumTurns));
}
