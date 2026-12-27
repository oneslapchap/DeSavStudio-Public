# DeSav Studio

DeSav Studio is a .NET 10 game production dashboard and toolchain. This source distribution includes the Studio libraries, dashboard, CLI, scripts, tests and synthetic specification fixtures.

Build with `dotnet build DeSavStudio.slnx -c Release`. Run the policy checks with `dotnet run --project tests/Policy -c Release`.

Game playback, integration tests that launch Godot, media previews and exports require the separately maintained game runtimes and cleared media. Repository synchronization requires setting DESAV_GAME_REPOS=1 and DESAV_GITHUB_OWNER to the intended GitHub account.
