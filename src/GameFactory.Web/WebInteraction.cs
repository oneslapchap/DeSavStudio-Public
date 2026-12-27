using System.Diagnostics;
using GameFactory.Library;
using GameFactory.Repositories;

namespace GameFactory.Web;

internal static class WebInteraction
{
    internal static async Task Check(string root, ToolRegistry tools, GameVersion v, CancellationToken ct)
    {
        if (tools.Find("node") is not { } node || tools.Find("playwright") == null)
            throw new IOException("Install Playwright and Node with --production.");
        var temp = Directory.CreateTempSubdirectory("desav-web-test-");
        try
        {
            var clock = Stopwatch.StartNew();
            var path = await new PortablePlaytestExporter(root,temp.FullName).ExportAsync(v,"web",ct);
            ProductionTrace.Record("Godot",clock.Elapsed,"Web export",new FileInfo(path).Length);
            await using var browser = new BrowserPreview(temp.FullName);
            var preview = await browser.OpenAsync(path,ct);
            var cmd = tools.Command(node,Path.Combine(root,"scripts/toolchain/play-web.mjs"),preview);
            cmd.Environment["HOME"] = temp.FullName;
            cmd.Environment["TMPDIR"] = temp.FullName;
            clock.Restart();
            var output = await ToolRegistry.Run(cmd,70,ct);
            if (output.Trim() != "WEB_INTERACTION_PASS") throw new IOException("Missing browser game signal.");
            ProductionTrace.Record("Playwright",clock.Elapsed,"Chrome canvas and input smoke check");
        }
        finally { temp.Delete(true); }
    }
}
