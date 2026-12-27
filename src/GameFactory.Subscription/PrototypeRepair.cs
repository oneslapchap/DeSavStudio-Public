using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GameFactory.Core;

namespace GameFactory.Subscription;

// One deterministic pass over a rejected provider design. Never accepts a
// manifest, changes the interaction, or supplies Studio-owned metadata.
public static class PrototypeRepair
{
    private const int Limit = 8192;
    private const string CheckId = "prototype-00000000000000000000000000000000-0";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 6, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Free text is the only unconstrained string in the provider schema.
    // Check decoded text in full, including any suffix outside the UI limit.
    private static readonly Regex UnsafeText = new(
        @"[\p{Cf}<>@{}\[\]$=~^|\x60/\\]|\w\(|\b(?:javascript|vbscript|data|mailto|file|https?|ftp|res|user)\s*:|" +
        @"\w\.\p{L}{2,}|\b(?:curl|wget|javascript|powershell|sudo|base64|download|AKIA[A-Z0-9]{16})\b|" +
        @"\b(?:bash|zsh|sh|cmd|python3?|ruby|node|rm|chmod)\s+-|\b(?:\d{1,3}\.){3}\d{1,3}\b|" +
        @"\b(?:gh[pousr]_|github_pat_|sk-)[a-z0-9_-]{8,}|-----BEGIN|(?:auth(?:orization)?|bearer|password|token|secret|api[_-]?key)\s*:|" +
        @"\bbearer\s+\w{8,}|\b(?:eval|exec|require|load|print|alert|fetch|function|func)\s*\(",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public static string? TryRepair(string json, bool allowMature, out DesignIssue issue)
    {
        issue = DesignIssue.Format;
        if (string.IsNullOrEmpty(json)) return Reject(DesignIssue.Missing, out issue);
        try
        {
            if (json.Length > Limit || Utf8.GetByteCount(json) > Limit)
                return Reject(DesignIssue.OutputSize, out issue);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 6, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("complexity", out _) ||
                root.TryGetProperty("tuning", out _)) return null;
            if (root.TryGetProperty("monetization", out _)) return Reject(DesignIssue.Offer, out issue);
            var d = root.Deserialize<PrototypeDesign>(Options);
            if (d is null || d.Power is null || d.Rules is null || d.Weather is null || d.Surface is null ||
                d.Physics is null || d.ArtStyle is null || d.SaveMode is null || d.Features is null ||
                d.Activities is null || d.Cues is null || d.Challenges is null)
                return null;

            // Validate the original vocabulary before removing anything.
            // In particular, Create normally supplies a ship on water for sail.
            if (!PrototypeGame.Mechanics.Contains(d.Mechanic) || !PrototypeGame.Themes.Contains(d.Theme) ||
                !PrototypeGame.Avatars.Contains(d.Avatar) || !PrototypeGame.Twists.Contains(d.Twist) ||
                !PrototypeGame.WeatherOptions.Contains(d.Weather) || !PrototypeGame.Surfaces.Contains(d.Surface) ||
                !PrototypeGame.Fields.Contains(d.Physics) || !PrototypeGame.ArtStyles.Contains(d.ArtStyle) ||
                !PrototypeGame.SaveModes.Contains(d.SaveMode) || d.Pace is < 1 or > 5 || d.Target is < 3 or > 10)
                return Reject(DesignIssue.Invalid, out issue);
            if (!PrototypeGame.Powers.Contains(d.Power) || d.Rules.Length < 2 || !Known(d.Rules, PrototypeGame.Rules) ||
                !Known(d.Challenges, PrototypeGame.Challenges))
                return Reject(DesignIssue.Rules, out issue);
            if (!Known(d.Activities, PrototypeGame.Activities)) return Reject(DesignIssue.Activities, out issue);
            if (!Known(d.Features, PrototypeGame.Features)) return Reject(DesignIssue.Features, out issue);
            if (d.Cues.Length > 6 || d.Cues.Any(cue => cue is null || !PrototypeGame.Species.Contains(cue.Species) ||
                !PrototypeGame.Behaviors.Contains(cue.Behavior) || cue.Count is < 6 or > 48 || cue.Agility is < 1 or > 10 ||
                cue.Cohesion is < 1 or > 10 || cue.Separation is < 1 or > 10))
                return Reject(DesignIssue.Cues, out issue);

            bool fight = d.Activities.Contains("fight"), boss = d.Features.Contains("boss");
            if (!allowMature && (fight || boss || d.Mechanic == "duel"))
                return Reject(DesignIssue.Audience, out issue);
            if ((fight || boss) && d.Mechanic != "expedition")
                return Reject(boss ? DesignIssue.Features : DesignIssue.Activities, out issue);

            issue = DesignIssue.Invalid;
            var title = Fit(d.Title, 36, allowMature, ref issue);
            if (title is null) return null;
            var genre = Fit(d.Genre, 36, allowMature, ref issue);
            if (genre is null) return null;
            var pitch = Fit(d.Pitch, 160, allowMature, ref issue);
            if (pitch is null) return null;
            var cues = new List<PrototypeCue>();
            foreach (var cue in d.Cues)
            {
                var name = Fit(cue.Name, 28, allowMature, ref issue, DesignIssue.Cues);
                if (name is null) return null;
                cues.Add(cue with { Name = name });
            }

            var accent = d.Accent.Trim();
            if (!accent.StartsWith('#')) accent = "#" + accent;
            if (accent.Length == 4) accent = $"#{accent[1]}{accent[1]}{accent[2]}{accent[2]}{accent[3]}{accent[3]}";
            if (accent.Length != 7 || !accent.Skip(1).All(char.IsAsciiHexDigit))
                return Reject(DesignIssue.Accent, out issue);
            if (accent != d.Accent) issue = DesignIssue.Accent;

            var rules = d.Rules.Distinct().ToList();
            var challenges = d.Challenges.Distinct().ToArray();
            var activities = d.Activities.Distinct().ToList();
            var features = d.Features.Distinct().ToList();
            if (rules.Count != d.Rules.Length || challenges.Length != d.Challenges.Length) issue = DesignIssue.Rules;
            if (activities.Count != d.Activities.Length) issue = DesignIssue.Activities;
            if (features.Count != d.Features.Length) issue = DesignIssue.Features;
            if (rules.Count == 1) rules.Add(rules[0] == "battery" ? "combo" : "battery");

            if (d.Mechanic == "expedition")
            {
                if (features.Remove("ghost")) issue = DesignIssue.Features;
                if (!activities.Contains("run") || activities.Count < 3) issue = DesignIssue.Activities;
                if (!activities.Contains("run")) activities.Insert(0, "run");
                void Require(string activity)
                {
                    if (!activities.Contains(activity)) activities.Add(activity);
                }
                var count = activities.Count;
                if (boss) Require("fight");
                if (features.Contains("inventory")) Require("gather");
                if (features.Contains("vehicles")) Require("sail");
                if (features.Any(f => f is "liquid" or "tides") && !activities.Any(a => a is "swim" or "sail"))
                    Require("swim");
                if (activities.Count != count) issue = DesignIssue.Features;
                if (activities.Count < 3) Require("gather");
                if (activities.Count < 3) Require("dash");
            }
            else
            {
                if (activities.Count > 0) issue = DesignIssue.Activities;
                activities.Clear();
                if (features.RemoveAll(f => f is not ("rewind" or "highlights") && !(f == "ghost" && d.Mechanic == "race")) > 0)
                    issue = DesignIssue.Features;
            }

            if (issue == DesignIssue.Invalid) return null;
            var repaired = d with
            {
                Title = title, Genre = genre, Pitch = pitch, Accent = accent, Rules = [.. rules],
                Activities = [.. activities], Features = [.. features], Challenges = challenges, Cues = [.. cues],
                Surface = activities.Any(a => a is "swim" or "sail") ? "water" : d.Surface
            };
            var result = JsonSerializer.Serialize(repaired, Options);
            if (Utf8.GetByteCount(result) > Limit) return Reject(DesignIssue.OutputSize, out issue);
            var manifest = PrototypeGame.Create(CheckId, 0, result);
            if (!allowMature && GameAudience.RequiresOptIn(CheckId, manifest.GetRawText()))
                return Reject(DesignIssue.Audience, out issue);
            return result;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or
            InvalidOperationException or RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static bool Known(string[] entries, IReadOnlyList<string> allowed) =>
        entries.Length <= allowed.Count && entries.All(allowed.Contains);

    private static string? Reject(DesignIssue failure, out DesignIssue issue)
    {
        issue = failure;
        return null;
    }

    private static string? Fit(string value, int limit, bool allowMature, ref DesignIssue issue, DesignIssue field = DesignIssue.Text)
    {
        if (value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            return Reject(field, out issue);
        var clean = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var normalized = clean.Normalize(NormalizationForm.FormKC);
        if (clean.Length == 0 || UnsafeText.IsMatch(normalized))
            return Reject(field, out issue);
        if (clean != value) issue = field;
        if (clean.Length <= limit) return clean;

        // Only shorten ordinary prose at a word boundary. Check each single
        // word and pair so a negative request ("no combat") cannot mask a
        // restricted term in the part omitted from the final family check.
        if (clean.Length > limit * 2) return Reject(field, out issue);
        var words = normalized.Split(' ');
        for (int i = 0; i < words.Length; i++)
            if (GameAudience.NeedsPermission(words[i]) ||
                (i > 0 && GameAudience.NeedsPermission(words[i - 1] + " " + words[i])))
                return Reject(allowMature ? field : DesignIssue.Audience, out issue);
        int cut = clean.LastIndexOf(' ', limit);
        if (cut < limit / 2) return Reject(field, out issue);
        issue = field;
        var prefix = clean[..cut].TrimEnd(',', ':', ';', '-', '–', '—');
        if (limit == 160)
        {
            // Prefer a complete sentence over a dangling part of the next one.
            int sentence = prefix.LastIndexOfAny(['.', '!', '?', '。', '！', '？']);
            if (sentence >= limit * 3 / 4) return prefix[..(sentence + 1)];
            if (sentence != prefix.Length - 1 && prefix.Length < limit) return prefix + "…";
        }
        return prefix;
    }
}
