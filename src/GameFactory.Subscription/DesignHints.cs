namespace GameFactory.Subscription;

// Only these fixed hints can be inserted in an approved repair. Rejected
// output, exception messages and local playtest logs never enter a prompt.
public enum DesignIssue
{
    Invalid, OutputSize, Missing, Format, Text, Accent, Rules, Activities, Features, Cues,
    Audience, Offer, Duplicate, Direction, Playtest, Unchanged, Puzzle, Course
}

public static class DesignHints
{
    public const string Slot = "[Studio validation hint]";
    public static IEnumerable<string> All => Enum.GetValues<DesignIssue>().Select(Hint);
    public static string Summary(this DesignIssue issue)
    {
        var hint = issue.Hint();
        return hint[..(hint.IndexOf('.') + 1)];
    }

    public static string Hint(this DesignIssue issue) => issue switch
    {
        DesignIssue.OutputSize => "The response exceeded 8 KiB. Return one compact JSON object with short labels.",
        DesignIssue.Missing => "The completed turn supplied no design file. Return the complete game settings.",
        DesignIssue.Format => "The response did not match the data format. Return all required fields exactly once and only their allowed values.",
        DesignIssue.Text => "A game label or pitch was invalid. Keep title and genre within 36 characters, pitch within 160 and cue names within 28.",
        DesignIssue.Accent => "The accent was invalid. Use a # followed by exactly six hexadecimal digits.",
        DesignIssue.Rules => "The game rules were invalid. Use 2 to 12 different supported rules and a single power.",
        DesignIssue.Activities => "The activities did not fit the controls. Expedition needs run and at least two other allowed activities. All other games use an empty activities array.",
        DesignIssue.Features => "A feature did not fit its mechanic or lacked a prerequisite. Use ghost only for racing, inventory with gather, vehicles with sail, and tides or liquid with swim or sail.",
        DesignIssue.Cues => "The agent cues were invalid. Supply 2 to 4 distinct short cues with valid counts and behavior settings.",
        DesignIssue.Audience => "The proposed game violated the family-friendly setting. Use a new peaceful concept and child-friendly language throughout.",
        DesignIssue.Offer => "The test offer did not match the approval. Follow the exact monetization instruction.",
        DesignIssue.Duplicate => "This title or gameplay is already in the Library. Choose a different title and a new player decision within the approved controls.",
        DesignIssue.Direction => "The design changed the approved direction. Preserve the controls, objective and all explicitly required and excluded features.",
        DesignIssue.Playtest => "The game failed its playtest. Make every objective reachable and give the player time to react.",
        DesignIssue.Unchanged => "The candidate kept the original gameplay settings. Change a meaningful setting within the requested scope.",
        DesignIssue.Puzzle => "The puzzle was invalid. Verify the board dimensions, objective tiles, movement rule and a complete winning route.",
        DesignIssue.Course => "A course was invalid. Keep the original controls and ensure all routes can be finished.",
        DesignIssue.Invalid => "The design failed a game rule. Check the allowed values, ranges and dependencies for the selected game.",
        _ => throw new ArgumentOutOfRangeException(nameof(issue))
    };
}
