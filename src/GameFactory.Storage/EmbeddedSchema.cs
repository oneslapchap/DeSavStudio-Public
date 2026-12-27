namespace GameFactory.Storage;

internal static class EmbeddedSchema
{
    // Load only compiled resources from the owning assembly, regardless of the working directory.
    internal static string Read<T>(string name)
    {
        var owner = typeof(T);
        using var stream = owner.Assembly.GetManifestResourceStream(owner, name)
            ?? throw new InvalidOperationException($"Missing embedded schema {owner.Namespace}.{name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
