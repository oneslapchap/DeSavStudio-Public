using System.Diagnostics;
using System.Text.Json;

namespace GameFactory.Subscription;

// Only short public status markers may influence the meter. Never forward raw
// model text, hidden reasoning, tool data or arbitrary progress descriptions.
internal sealed class DesignProgressReader(Action<int, string> publish)
{
    private int updates;
    private int highest;
    private long lastTime;

    internal void Observe(string line)
    {
        if (updates >= 8 || updates > 0 && Stopwatch.GetElapsedTime(lastTime) < TimeSpan.FromMinutes(1)) return;
        try
        {
            using var json = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 8 });
            var value = json.RootElement;
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("type", out var type) ||
                !type.ValueEquals("item.completed") || !value.TryGetProperty("item", out var item) ||
                item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("type", out var kind) ||
                !kind.ValueEquals("agent_message") || !item.TryGetProperty("text", out var message) ||
                message.ValueKind != JsonValueKind.String) return;
            var text = message.GetString()!.Trim();
            if (text.Length > 32 || text.Split(' ') is not ["STUDIO", var percent, var step] ||
                percent.Length is < 1 or > 2 || !percent.All(char.IsAsciiDigit) ||
                !int.TryParse(percent, out var number) || number <= highest || number >= 100) return;
            var activity = step switch
            {
                "concept" => "Choosing the game concept.",
                "mechanics" => "Designing controls and gameplay.",
                "visuals" => "Refining visual effects and readability.",
                "assets" => "Planning the game’s visual assets.",
                "balance" => "Balancing challenges and rewards.",
                "review" => "Reviewing the design before playtesting.",
                _ => null
            };
            if (activity is null) return;
            highest = number;
            updates++;
            lastTime = Stopwatch.GetTimestamp();
            publish(number, activity);
        }
        // The complete event stream still undergoes strict validation at the end of the turn.
        catch (JsonException) { }
        catch (InvalidOperationException) { }
    }
}
