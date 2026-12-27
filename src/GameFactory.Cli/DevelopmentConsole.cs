#if DEBUG
internal static class DevelopmentConsole
{
    public static int Run(string[] args)
    {
        if (args is not ["ads", "OFF" or "TEST", ..])
        {
            throw new ArgumentException("Usage: console ads OFF|TEST [complete:ID|cancel:ID|timeout:ID ...]");
        }

        var rewards = new HashSet<string>(StringComparer.Ordinal);
        var handled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in args.Skip(2))
        {
            var fields = input.Split(':', 2);
            if (fields.Length != 2 || string.IsNullOrWhiteSpace(fields[1]) ||
                fields[0] is not ("complete" or "cancel" or "timeout"))
            {
                throw new ArgumentException("Invalid simulated event.");
            }
            if (args[1] == "TEST" && handled.Add(fields[1]) && fields[0] == "complete")
            {
                rewards.Add(fields[1]);
            }
        }
        Console.WriteLine($"ads={args[1]} rewards={rewards.Count} sdk_requests=0");
        return 0;
    }
}
#endif
