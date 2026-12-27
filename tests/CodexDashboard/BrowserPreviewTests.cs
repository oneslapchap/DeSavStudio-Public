using System.IO.Compression;
using System.Net;
using GameFactory.Web;

internal static class BrowserPreviewTests
{
    internal static async Task RunAsync()
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new Exception(message);
        }
        var root = Directory.CreateTempSubdirectory("desav-web-test-");
        try
        {
            var folder = root.CreateSubdirectory("playtests");
            var path = Path.Combine(folder.FullName, "game.zip");
            var names = new[] { "index.html", "index.js", "index.pck", "index.wasm", "index.png",
                "index.audio.worklet.js", "index.audio.position.worklet.js", "index.icon.png", "index.apple-touch-icon.png" };
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var name in names)
                {
                    await using var target = zip.CreateEntry(name).Open();
                    await target.WriteAsync("game"u8.ToArray());
                }
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ct = timeout.Token;
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            Uri first;
            await using (var service = new BrowserPreview(root.FullName))
            {
                first = new Uri(await service.OpenAsync(path, ct));
                Check(first.Host == "127.0.0.1" && first.AbsolutePath.Length > 40, "isolated, unguessable preview");
                var requests = await Task.WhenAll(names.Select(name => client.GetStringAsync(new Uri(first, name), ct)));
                Check(requests.All(s => s == "game"), "all subresources have independent streams");
                using var head = await client.SendAsync(new(HttpMethod.Head, new Uri(first, "index.wasm")), ct);
                Check(head.Content.Headers.ContentType?.MediaType == "application/wasm" &&
                    head.Content.Headers.ContentLength == 4 && head.Headers.CacheControl?.NoStore == true, "WASM streaming");
                Check((await client.GetAsync(new Uri(first, "/"), ct)).StatusCode == HttpStatusCode.NotFound, "no listing");
                Check((await client.GetAsync(new Uri(first, "library.sqlite3"), ct)).StatusCode == HttpStatusCode.NotFound, "no files");
                Check((await client.PostAsync(first, null, ct)).StatusCode == HttpStatusCode.MethodNotAllowed, "no mutations");
                foreach (var header in new[] { "Host", "Origin" })
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, first);
                    request.Headers.Add(header, header == "Host" ? "untrusted.invalid" : "http://untrusted.invalid");
                    using var response = await client.SendAsync(request, ct);
                    Check(response.StatusCode == HttpStatusCode.Forbidden, "reject untrusted " + header);
                }
                var newer = await service.OpenAsync(path, ct);
                await service.OpenAsync(path, ct);
                Check((await client.GetAsync(first, ct)).StatusCode == HttpStatusCode.NotFound, "bounded preview retention");
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry("../secret");
                Check(await client.GetStringAsync(newer, ct) == "game", "immutable snapshot");
                try { await service.OpenAsync(path, ct); throw new Exception("accepted unexpected entry"); }
                catch (InvalidDataException) { }
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.GetEntry("../secret")!.Delete();
                var outside = Path.Combine(root.FullName, "unrelated.zip");
                File.Copy(path, outside);
                try { await service.OpenAsync(outside, ct); throw new Exception("accepted unrelated archive"); }
                catch (InvalidDataException) { }
                var link = Path.Combine(folder.FullName, "linked.zip");
                File.CreateSymbolicLink(link, outside);
                try { await service.OpenAsync(link, ct); throw new Exception("accepted link"); }
                catch (InvalidDataException) { }
            }
            await using var restarted = new BrowserPreview(root.FullName);
            var fresh = new Uri(await restarted.OpenAsync(path, ct));
            Check(fresh.Port == first.Port && fresh != first, "stable browser storage with new URL");
            Check(await client.GetStringAsync(fresh, ct) == "game", "restart");
            Console.WriteLine("BROWSER_PREVIEW_PASS isolated loopback, WASM, origin and path checks, immutable snapshots, restart");
        }
        finally { root.Delete(true); }
    }
}
