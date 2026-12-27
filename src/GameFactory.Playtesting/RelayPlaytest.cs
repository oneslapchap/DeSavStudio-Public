using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameFactory.Playtesting;

public enum RelayAction { Lantern0, Lantern1, Lantern2, Wait, Bridge }
public enum RelayOutcome { Playing, Won, Lost }

public sealed record RelaySettings(int Seed, int Variant, int MaximumTurns = 8, int StartingCharges = 2);
public readonly record struct RelayState(int Turn, int Lit, int Charges, RelayOutcome Outcome);
public sealed record RelayReplay(int Seed, int Variant, RelayAction[] Actions, int MaximumTurns = 8, int StartingCharges = 2);

public sealed class RelaySimulation
{
    private static readonly JsonSerializerOptions ReplayJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 4,
    };
    public RelaySettings Settings { get; }
    public RelayState InitialState => new(0, 0, Settings.StartingCharges, RelayOutcome.Playing);

    public RelaySimulation(RelaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Seed < 0 || settings.Variant is < 0 or > 3 ||
            settings.MaximumTurns is < 1 or > 128 || settings.StartingCharges is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Relay settings are outside the simulation bounds.");
        }
        Settings = settings;
    }

    public int Target(RelayState state) => (Settings.Seed % 3 + state.Lit) % 3;
    public int Beam(RelayState state) => (Settings.Seed % 3 + state.Turn + Settings.Variant) % 3;

    public RelayState Step(RelayState state, RelayAction action)
    {
        if (state.Outcome != RelayOutcome.Playing)
        {
            throw new InvalidOperationException("A terminal relay run cannot accept another action.");
        }
        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action), "Unknown relay action.");
        }

        int turn = state.Turn + 1;
        int lit = state.Lit;
        int charges = state.Charges;
        if (action == RelayAction.Bridge)
        {
            charges--;
            if (charges > 0)
            {
                lit++;
            }
        }
        else if (action != RelayAction.Wait)
        {
            if ((int)action == Target(state) && (int)action == Beam(state))
            {
                lit++;
            }
            else
            {
                charges--;
            }
        }

        var outcome = lit == 3 ? RelayOutcome.Won
            : charges == 0 || turn >= Settings.MaximumTurns ? RelayOutcome.Lost
            : RelayOutcome.Playing;
        return new(turn, lit, charges, outcome);
    }

    public RelayReplay Record(IEnumerable<RelayAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var replay = new RelayReplay(Settings.Seed, Settings.Variant, actions.Take(Settings.MaximumTurns + 1).ToArray(),
            Settings.MaximumTurns, Settings.StartingCharges);
        _ = Play(replay);
        return replay;
    }

    public RelayState Play(RelayReplay replay)
    {
        if (replay.Seed != Settings.Seed || replay.Variant != Settings.Variant ||
            replay.MaximumTurns != Settings.MaximumTurns || replay.StartingCharges != Settings.StartingCharges ||
            replay.Actions is null || replay.Actions.Length > Settings.MaximumTurns)
        {
            throw new InvalidDataException("Replay parameters or action count do not match the approved fixture.");
        }

        var state = InitialState;
        foreach (var action in replay.Actions)
        {
            if (!Enum.IsDefined(action) || state.Outcome != RelayOutcome.Playing)
            {
                throw new InvalidDataException("Replay contains an unknown action or continues after the game ended.");
            }
            state = Step(state, action);
        }
        return state;
    }

    public static string Write(RelayReplay replay)
    {
        _ = FromReplay(replay).Play(replay);
        return JsonSerializer.Serialize(replay, ReplayJson);
    }

    public static RelayReplay Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 8192)
        {
            throw new InvalidDataException("Replay JSON is too large.");
        }
        try
        {
            var replay = JsonSerializer.Deserialize<RelayReplay>(json, ReplayJson) ??
                throw new InvalidDataException("Replay JSON was empty.");
            _ = FromReplay(replay).Play(replay);
            return replay;
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException)
        {
            throw new InvalidDataException("Replay must use the approved relay settings and numeric actions.", error);
        }
    }

    public static RelaySimulation FromReplay(RelayReplay replay) =>
        new(new RelaySettings(replay.Seed, replay.Variant, replay.MaximumTurns, replay.StartingCharges));
}
