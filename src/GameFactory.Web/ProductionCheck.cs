using GameFactory.Core;
using GameFactory.Library;
using GameFactory.Repositories;
using GameFactory.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace GameFactory.Web;

// A reproducible offline vertical slice. Exercise the same authoring, review,
// history and packaging paths as a production job. No design provider or repository client.
internal static class ProductionCheck
{
    internal static async Task Build(string root, string data, ToolRegistry tools, string database, CancellationToken ct)
    {
        const string id = "prototype-4344c6bc197e4185bb0613634c8f73db-0";
        const string key = "studio-signal-below-v1";
        var ledger = new ToolSpendLedger(data);
        var review = new ProductionReview(root,data,tools,ledger,NullLogger<ProductionReview>.Instance);
        var library = new ReviewedLibrary(new SqliteGameLibrary(database),review);
        var saved = (await library.ReadAsync()).Versions.SingleOrDefault(x => x.Id == key);
        if (saved != null)
        {
            Console.WriteLine("Rechecking the existing version.");
            await review.Inspect(saved,null,ct,true);
        }
        else
        {
            using var trace = new ProductionTrace(ledger,id,key);
            var idea = new PrototypeDesign("Signal Below", "Reef exploration",
                "Follow the shoal to find the lost signals. Pulse to break through jellyfish, or save your charge for deep water.",
                "harvest","reef","bot","calm",3,7,"#76E7D2","guard",["combo","recovery"],"clear","water","tide",[],[],
                [new("Through the fan coral","fish","guide",14,7,9,6),new("Crosscurrent","fish","shelter",18,8,7,7),
                new("A light below","fish","follow",20,7,8,6)],["highlights"],"checkpoints","natural",Complexity:5,VisualDetail:2);
            var game = new PrototypeGame(1,id,4717,"3d",0,idea,Platform:GamePlatform.Desktop);
            var baseline = new GameVersion(key,id,idea.Title,game.ToJson(),null,DateTimeOffset.UtcNow);
            var pilot = await PlaytestHistory.TestAllAsync(root,data,baseline,ct);
            if (pilot.Rounds.Any(r => r.Status != "win")) throw new InvalidDataException("The initial dive must be playable.");
            game = game with { Design = idea with { VisualDetail = 5, ScoreEffect = "ripples" } };
            game = await PrototypeArtwork.AttachAsync(game,root,Console.WriteLine,ct);
            if (game.Mesh == null) throw new InvalidDataException("Check the Blender installation.");
            var art = baseline with { Manifest = game.ToJson() };
            await PlaytestHistory.TestAllAsync(root,data,art,ct);
            var first = await review.Compare(baseline,art,ct);
            if (!first.Keep || review.Visuals(art) is not { Passed:true, ChangedPercent: > 0 })
                throw new InvalidDataException("The first visual pass failed. " + first.Feedback);
            Console.WriteLine(first.Feedback);
            foreach (var area in new[] { ProductionAreas.Music, ProductionAreas.Music, ProductionAreas.Music,
                ProductionAreas.Animation, ProductionAreas.Animation, ProductionAreas.Interface, ProductionAreas.Performance })
                game = ProductionAreas.Improve(game,area,area == ProductionAreas.Music ? "distinct deeper sounds" : "");
            game = game with { StoryLines = ["Mira · My beacon went quiet over the reef. Can you follow the glow?",
                "Mira · That pulse is answering us. It’s moving with the shoal!",
                "Mira · The young rays are carrying the lights home."] };
            var candidate = baseline with { Manifest = game.ToJson() };
            await PlaytestHistory.TestAllAsync(root,data,candidate,ct);
            var final = await review.Compare(art,candidate,ct);
            if (!final.Keep || review.Visuals(candidate) is not { Passed:true })
                throw new InvalidDataException("The polished dive regressed. " + final.Feedback);
            Console.WriteLine(final.Feedback);
            await library.SaveVersionAsync(candidate);
            await review.Drain(library,ct);
            saved = (await library.ReadAsync()).VisibleVersions.Single(v => v.Id == key);
        }
        var report = review.Last(saved);
        var recording = review.Visuals(saved);
        var used = ledger.List(id,1000,key);
        foreach (var group in used.GroupBy(entry => entry.Tool))
            Console.WriteLine($"{group.Key} · {group.Count()} receipts · {group.Sum(item => item.Duration.TotalMilliseconds):0} ms");
        if (report is not { Complete:true, CommerciallyReady:false } || report.Rounds.Any(x => x.Status != "win") ||
            recording is not { Passed:true, Recording:not null, Screenshots.Length:3, MeanVolumeDb:not null } ||
            used.Any(u => u.CostCents != 0) || new[] { "Godot","Blender","ImageMagick","FFmpeg","Python","meshoptimizer" }
                .Except(used.Select(x => x.Tool),StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("Incomplete execution evidence. " + string.Join(" ",report?.Weaknesses ?? []));
        var destination = Path.Combine(data,"showcase",Guid.NewGuid().ToString("N"));
        var package = new StandalonePackage(root).Build(saved);
        foreach (var (name,bytes) in package)
        {
            var file = Path.GetFullPath(name,destination);
            if (!file.StartsWith(destination + Path.DirectorySeparatorChar,StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected file in package.");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file,bytes,ct);
        }
        Console.WriteLine($"PRODUCTION_PIPELINE_PASS {saved.Id} {recording.Summary} · {recording.MeanVolumeDb:0.0} dBFS");
        Console.WriteLine(destination);
        Console.WriteLine(recording.Directory);
    }
}
