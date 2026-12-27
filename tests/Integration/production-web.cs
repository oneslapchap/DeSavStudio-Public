#:project ../../src/GameFactory.Web/GameFactory.Web.csproj
#:property AssemblyName=CodexDashboard
#:property PublishAot=false
using GameFactory.Core;
using GameFactory.Web;
var root = Directory.GetCurrentDirectory();
var tools = new ToolRegistry(root);
tools.Configure();
var pilot = DemoGames.Find("lagoon").Version();
var web = PrototypeGame.Read(pilot.Manifest) with { Platform=GamePlatform.Web };
using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
await WebInteraction.Check(root,tools,pilot with { Manifest=web.ToJson() },limit.Token);
Console.WriteLine("WEB_INTERACTION_PASS");
