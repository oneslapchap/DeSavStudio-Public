namespace GameFactory.Core;

internal static class ComponentRegistry
{
    private static readonly Component[] Components =
    [
        new("lifecycle", "1.0.0"),
        new("lantern-input", "1.0.0", "lifecycle"),
        new("moth-flight", "1.0.0", "lantern-input")
    ];

    public static Dictionary<string, string> GetPins() =>
        Components.ToDictionary(component => component.Id, component => component.Version, StringComparer.Ordinal);

    public static void Resolve(Dictionary<string, string>? pins)
    {
        if (pins is null)
            throw new InvalidDataException("Component pins are required.");

        foreach (var (id, version) in pins)
        {
            Component component = Components.FirstOrDefault(entry => entry.Id == id)
                ?? throw new InvalidDataException("The specification includes an unknown component.");
            if (!string.Equals(component.Version, version, StringComparison.Ordinal))
                throw new InvalidDataException($"Unsupported version for component {component.Id}.");
            if (component.Dependency is { } dependency && !pins.ContainsKey(dependency))
                throw new InvalidDataException($"Component {component.Id} requires {dependency}.");
        }

        if (pins.Count != Components.Length)
            throw new InvalidDataException("Lantern Orchard requires all three pinned components.");
    }

    private sealed record Component(string Id, string Version, string? Dependency = null);
}
