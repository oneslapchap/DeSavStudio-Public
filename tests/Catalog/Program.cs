using GameFactory.Catalog;

var scratch = Directory.CreateTempSubdirectory("desav-m6-components-");
try
{
    ComponentCatalog catalog = new(scratch.FullName);
    ComponentPin old = new("lifecycle", "1.0.0");
    ComponentPin updated = new("lifecycle", "1.1.0");
    ComponentPin game = new("lantern-input", "1.0.0");
    ComponentPin newGame = new("lantern-input", "1.1.0");
    ComponentReview passing = new("Local reviewer", "Regression fixture passed", true);
    ComponentReview failing = passing with { RegressionPassed = false };

    Check(catalog.Search("lifecycle").Count == 0, "search before staging");
    Check(!catalog.Stage(Component(old)).IsTrusted, "new versions unreviewed");
    Check(catalog.Search("lifecycle").Count == 0, "unreviewed excluded from trusted search");
    Check(catalog.Search("LIFECYCLE", includeUnreviewed: true).Single().Pin == old, "case-insensitive draft search");
    Expect<InvalidOperationException>(() => catalog.Resolve([old]), "passing review");
    Expect<InvalidOperationException>(() => catalog.Promote(old, failing), "passing regression");
    Expect<InvalidOperationException>(() => catalog.Stage(Component(old)), "immutable");

    catalog.Stage(Component(game, old));
    Expect<InvalidOperationException>(() => catalog.Promote(game, passing), "dependency versions");
    catalog.Promote(old, passing);
    catalog.Promote(game, passing);
    Check(catalog.Resolve([game]).Select(entry => entry.Pin).SequenceEqual([old, game]), "dependency-first resolution");

    catalog.Stage(Component(updated));
    catalog.Stage(Component(newGame, updated));
    catalog.Promote(updated, passing);
    catalog.Promote(newGame, passing);
    catalog = new(scratch.FullName);
    Check(catalog.Search("lifecycle").Select(entry => entry.Pin).SequenceEqual([updated, old]), "newest trusted first after reload");
    Check(catalog.Resolve([game]).Select(entry => entry.Pin).SequenceEqual([old, game]), "original exact lock unchanged");
    Check(catalog.Resolve([newGame]).Select(entry => entry.Pin).SequenceEqual([updated, newGame]), "candidate upgrade closure");
    Expect<InvalidOperationException>(() => catalog.Resolve([game, updated]), "Incompatible exact component versions");

    ComponentPin cycleA = new("cycle-a", "1.0.0");
    ComponentPin cycleB = new("cycle-b", "1.0.0");
    catalog.Stage(Component(cycleA, cycleB));
    catalog.Stage(Component(cycleB, cycleA));
    Expect<InvalidOperationException>(() => catalog.Promote(cycleA, passing), "cycle");
    Check(catalog.Search("cycle-", includeUnreviewed: true).Count(entry => !entry.IsTrusted) == 2,
        "neither cycle candidate was promoted");
    Expect<InvalidOperationException>(() => catalog.Resolve([new ComponentPin("missing", "1.0.0")]), "missing");
    Expect<ArgumentException>(() => catalog.Stage(Component(new ComponentPin("../code", "1.0.0"))), "lowercase component ID");
    Expect<ArgumentException>(() => catalog.Stage(Component(new ComponentPin("floating", "1.x"))), "exact major.minor.patch");
    Expect<ArgumentException>(() => catalog.Stage(Component(new ComponentPin("new-line\n", "1.0.0"))), "lowercase component ID");
    await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() =>
        new ComponentCatalog(scratch.FullName).Stage(Component(new ComponentPin($"concurrent-{index}", "1.0.0"))))));
    Check(catalog.Search("concurrent", includeUnreviewed: true).Count == 8, "concurrent staging keeps every candidate");
    Console.WriteLine("CATALOG_TEST_PASS search candidate_review exact_locks dependencies cycle conflict restart concurrent");
}
finally
{
    scratch.Delete(recursive: true);
}

static ComponentCandidate Component(ComponentPin pin, params ComponentPin[] dependencies) =>
    new(pin, pin.Id, "Local registry fixture", dependencies, ["fixture"]);

static void Check(bool success, string check)
{
    if (!success)
    {
        throw new Exception($"Catalog assertion failed: {check}");
    }
}

static void Expect<T>(Action action, string message) where T : Exception
{
    try
    {
        action();
        throw new Exception($"Expected {typeof(T).Name}: {message}");
    }
    catch (T error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase))
    {
    }
}
