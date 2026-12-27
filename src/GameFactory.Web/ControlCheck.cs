using GameFactory.Core;

namespace GameFactory.Web;

internal sealed record ControlCheck(string Style, int Wins, int Attempts, int Stalls, double Progress)
{
    // Reuse the same input errors across settings and later versions. The game
    // seed, rules and latest course still come from the selected version.
    internal static async Task<ControlCheck[]> RunAsync(IPrototypeLab lab, PrototypeGame game, CancellationToken ct)
    {
        const int repeats = 4;
        var trials = (from profile in TouchTrial.Profiles
                      from seed in Enumerable.Range(113, repeats)
                      select new TouchTrial(game, seed, profile)).ToArray();
        var runs = await lab.TestAsync(trials, ct);
        if (runs.Length != trials.Length) throw new IOException("Incomplete controls test.");
        return runs.Chunk(repeats).Select((group, i) =>
        {
            var profile = TouchTrial.Profiles[i];
            var style = char.ToUpperInvariant(profile[0]) + profile[1..];
            if (game.Platform is GamePlatform.Desktop or GamePlatform.Web && game.UsesAnalogSteering)
                style += profile is "precise" or "delayed" ? " · keys" : " · pointer";
            return new ControlCheck(style, group.Count(r => r.Won), group.Length, group.Count(r => r.Stalled),
                group.Average(r => (double)r.Score / r.Target));
        }).ToArray();
    }
}
