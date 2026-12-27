using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GameFactory.Catalog;

public sealed record ComponentPin(string Id, string Version)
{
    public override string ToString() => $"{Id}@{Version}";
}

public sealed record ComponentCandidate(ComponentPin Pin, string Name, string Description,
    IReadOnlyList<ComponentPin> Dependencies, IReadOnlyList<string> Tags);

public sealed record ComponentReview(string Reviewer, string Evidence, bool RegressionPassed);

public sealed record ComponentEntry(ComponentCandidate Candidate, ComponentReview? Review)
{
    [JsonIgnore]
    public ComponentPin Pin => Candidate.Pin;
    [JsonIgnore]
    public bool IsTrusted => Review is { RegressionPassed: true };
}

public sealed class ComponentCatalog
{
    private const int MaximumEntries = 512;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false
    };
    private static readonly Regex IdPattern = new(@"^[a-z][a-z0-9-]{0,62}\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionPattern = new(@"^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\z",
        RegexOptions.CultureInvariant);
    private readonly string path;
    private readonly string lockPath;

    public ComponentCatalog(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var directory = Directory.CreateDirectory(dataDirectory);
        path = Path.Combine(directory.FullName, "components.json");
        lockPath = Path.Combine(directory.FullName, "components.lock");
    }

    public ComponentEntry Stage(ComponentCandidate candidate)
    {
        Validate(candidate);
        candidate = candidate with { Dependencies = candidate.Dependencies.ToArray(), Tags = candidate.Tags.ToArray() };
        using var guard = Acquire();
        var entries = Read();
        if (entries.Any(item => item.Pin == candidate.Pin))
        {
            throw new InvalidOperationException($"Component version {candidate.Pin} already exists and is immutable.");
        }
        if (entries.Count >= MaximumEntries)
        {
            throw new InvalidOperationException("The local component catalog is full.");
        }
        var pending = new ComponentEntry(candidate, null);
        entries.Add(pending);
        Write(entries);
        return pending;
    }

    public ComponentEntry Promote(ComponentPin pin, ComponentReview review)
    {
        ValidatePin(pin);
        ArgumentNullException.ThrowIfNull(review);
        CheckText(review.Reviewer, 120, nameof(review.Reviewer));
        CheckText(review.Evidence, 2048, nameof(review.Evidence));
        if (!review.RegressionPassed)
        {
            throw new InvalidOperationException("A passing regression review is required for promotion.");
        }

        using var guard = Acquire();
        var entries = Read();
        var index = entries.FindIndex(item => item.Pin == pin);
        if (index < 0)
        {
            throw new InvalidOperationException($"Component version {pin} is missing.");
        }
        if (entries[index].IsTrusted)
        {
            throw new InvalidOperationException($"Component version {pin} has already been promoted.");
        }
        var closure = Resolve(entries, [pin], includeUnreviewed: true);
        if (closure.Any(entry => entry.Pin != pin && !entry.IsTrusted))
        {
            throw new InvalidOperationException("Promote all required dependency versions before this candidate.");
        }
        var promoted = entries[index] with { Review = review };
        entries[index] = promoted;
        Write(entries);
        return promoted;
    }

    public IReadOnlyList<ComponentEntry> Search(string? query = null, bool includeUnreviewed = false)
    {
        using var guard = Acquire();
        return Read()
            .Where(item => includeUnreviewed || item.IsTrusted)
            .Where(item => string.IsNullOrWhiteSpace(query) || Matches(item, query.Trim()))
            .OrderBy(item => item.Pin.Id, StringComparer.Ordinal)
            .ThenByDescending(item => Version.Parse(item.Pin.Version))
            .ToArray();
    }

    public IReadOnlyList<ComponentEntry> Resolve(IEnumerable<ComponentPin> roots, bool includeUnreviewed = false)
    {
        ArgumentNullException.ThrowIfNull(roots);
        using var guard = Acquire();
        return Resolve(Read(), roots, includeUnreviewed);
    }

    private static bool Matches(ComponentEntry entry, string query) =>
        entry.Pin.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
        entry.Candidate.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        entry.Candidate.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        entry.Candidate.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<ComponentEntry> Resolve(IReadOnlyList<ComponentEntry> entries,
        IEnumerable<ComponentPin> roots, bool includeUnreviewed)
    {
        var index = entries.ToDictionary(item => item.Pin);
        var pinned = new Dictionary<string, ComponentPin>(StringComparer.Ordinal);
        var active = new HashSet<ComponentPin>();
        var loaded = new HashSet<ComponentPin>();
        var ordered = new List<ComponentEntry>();
        var requested = roots.ToArray();
        foreach (var root in requested)
        {
            ValidatePin(root);
        }
        foreach (var root in requested.OrderBy(pin => pin.Id, StringComparer.Ordinal).ThenBy(pin => pin.Version, StringComparer.Ordinal))
        {
            Visit(root);
        }
        return ordered.ToArray();

        void Visit(ComponentPin pin)
        {
            ValidatePin(pin);
            if (active.Contains(pin))
            {
                throw new InvalidOperationException($"Dependency cycle includes {pin}.");
            }
            if (pinned.TryGetValue(pin.Id, out var previous) && previous != pin)
            {
                throw new InvalidOperationException($"Incompatible exact component versions: {previous} and {pin}.");
            }
            if (loaded.Contains(pin))
            {
                return;
            }
            if (!index.TryGetValue(pin, out var entry))
            {
                throw new InvalidOperationException($"Required component version {pin} is missing.");
            }
            if (!includeUnreviewed && !entry.IsTrusted)
            {
                throw new InvalidOperationException($"Component version {pin} still needs a passing review.");
            }

            pinned[pin.Id] = pin;
            active.Add(pin);
            foreach (var dependency in entry.Candidate.Dependencies.OrderBy(item => item.Id, StringComparer.Ordinal))
            {
                Visit(dependency);
            }
            active.Remove(pin);
            loaded.Add(pin);
            ordered.Add(entry);
        }
    }

    private FileStream Acquire()
    {
        var wait = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (wait.Elapsed < TimeSpan.FromSeconds(2))
            {
                Thread.Sleep(20);
            }
        }
    }

    private List<ComponentEntry> Read()
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var input = File.OpenRead(path);
        if (input.Length > 4_000_000)
        {
            throw new InvalidDataException("The component catalog exceeds the local size limit.");
        }
        var entries = JsonSerializer.Deserialize<List<ComponentEntry>>(input, JsonOptions)
            ?? throw new InvalidDataException("The component catalog is empty or malformed.");
        if (entries.Count > MaximumEntries)
        {
            throw new InvalidDataException("The component catalog exceeds its entry limit.");
        }
        var pins = new HashSet<ComponentPin>();
        foreach (var entry in entries)
        {
            Validate(entry.Candidate);
            if (!pins.Add(entry.Pin))
            {
                throw new InvalidDataException($"Duplicate persisted component version {entry.Pin}.");
            }
            if (entry.Review is { } review)
            {
                CheckText(review.Reviewer, 120, nameof(review.Reviewer));
                CheckText(review.Evidence, 2048, nameof(review.Evidence));
            }
        }
        return entries;
    }

    private void Write(List<ComponentEntry> entries)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, entries, JsonOptions);
                if (output.Length > 4_000_000)
                {
                    throw new InvalidOperationException("The component catalog exceeds the local size limit.");
                }
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void Validate(ComponentCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ValidatePin(candidate.Pin);
        CheckText(candidate.Name, 120, nameof(candidate.Name));
        CheckText(candidate.Description, 1000, nameof(candidate.Description));
        if (candidate.Dependencies is null || candidate.Dependencies.Count > 32 ||
            candidate.Tags is null || candidate.Tags.Count > 16)
        {
            throw new ArgumentException("Candidate dependency or tag limits exceeded.", nameof(candidate));
        }
        var dependencies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dependency in candidate.Dependencies)
        {
            ValidatePin(dependency);
            if (!dependencies.Add(dependency.Id))
            {
                throw new ArgumentException($"Candidate has multiple pins for dependency {dependency.Id}.", nameof(candidate));
            }
        }
        foreach (var tag in candidate.Tags)
        {
            CheckText(tag, 64, nameof(candidate.Tags));
        }
    }

    private static void ValidatePin(ComponentPin pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (pin.Id is null || !IdPattern.IsMatch(pin.Id) || pin.Version is null || !VersionPattern.IsMatch(pin.Version))
        {
            throw new ArgumentException("Use a lowercase component ID and an exact major.minor.patch version.", nameof(pin));
        }
    }

    private static void CheckText(string text, int limit, string parameter)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > limit)
        {
            throw new ArgumentException($"Enter non-empty text of no more than {limit} characters.", parameter);
        }
    }
}
