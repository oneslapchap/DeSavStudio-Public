namespace GameFactory.Playtesting;

public record EconomyEdge(int From, int To, int ChargeChange);

public static class RelayEconomy
{
    public static IReadOnlyList<EconomyEdge> ReachableEdges(RelaySimulation simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var edges = new HashSet<EconomyEdge>();
        var seen = new HashSet<RelayState> { simulation.InitialState };
        var frontier = new Queue<RelayState>();
        frontier.Enqueue(simulation.InitialState);
        while (frontier.Count > 0)
        {
            var before = frontier.Dequeue();
            foreach (var action in Enum.GetValues<RelayAction>())
            {
                var after = simulation.Step(before, action);
                // Ignore the turn and charge cap in the structural graph to flag
                // repeatable gain even when the current round bounds mask it.
                if (after.Outcome == RelayOutcome.Playing)
                {
                    edges.Add(new EconomyEdge(Project(simulation, before), Project(simulation, after),
                        after.Charges - before.Charges));
                    if (seen.Add(after))
                    {
                        frontier.Enqueue(after);
                    }
                }
            }
        }
        return edges.OrderBy(edge => edge.From).ThenBy(edge => edge.To).ThenBy(edge => edge.ChargeChange).ToArray();
    }

    public static bool HasGainLoop(int states, IEnumerable<EconomyEdge> movements)
    {
        if (states is < 1 or > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(states));
        }
        ArgumentNullException.ThrowIfNull(movements);
        var edges = movements.Take(4097).ToArray();
        if (edges.Length > 4096 || edges.Any(edge => edge.From < 0 || edge.From >= states || edge.To < 0 || edge.To >= states))
        {
            throw new ArgumentException("Invalid bounded economy transition graph.", nameof(movements));
        }

        // A maximum-gain path without a profitable cycle needs at most states - 1 edges.
        var gains = new long[states];
        for (int pass = 0; pass < states; pass++)
        {
            var next = (long[])gains.Clone();
            foreach (var edge in edges)
            {
                next[edge.To] = Math.Max(next[edge.To], gains[edge.From] + edge.ChargeChange);
            }
            if (next.SequenceEqual(gains))
            {
                return false;
            }
            gains = next;
        }
        return true;
    }

    private static int Project(RelaySimulation simulation, RelayState state) =>
        state.Lit * 3 + simulation.Beam(state);
}
