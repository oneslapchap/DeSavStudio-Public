using System.Globalization;
using System.Text.Json;
using GameFactory.Library;
using Microsoft.AspNetCore.Components;

namespace GameFactory.Web.Components.Editor;

public partial class LevelEditor
{
    [Inject] private IStudio Studio { get; set; } = default!;

    [Parameter, EditorRequired] public GameVersion Version { get; set; } = default!;
    [Parameter] public EventCallback OnChanged { get; set; }

    private readonly string controlId = $"level-value-{Guid.NewGuid():N}";
    private readonly string ideaId = $"level-idea-{Guid.NewGuid():N}";
    private string? incomingId;
    private long selection;
    private GameVersion? saved;
    private LevelPreview? savedPreview;
    private GameVersion? original;
    private LevelPreview? originalPreview;
    private LevelEditHistory? history;
    private bool busy;
    private string? error;
    private string? status;
    private string idea = "";

    private bool HasChanges => history is not null && savedPreview is not null && history.Value != savedPreview.Value;

    protected override async Task OnParametersSetAsync()
    {
        if (incomingId == Version.Id)
        {
            return;
        }

        var incoming = Version;
        incomingId = incoming.Id;
        long request = ++selection;
        saved = original = null;
        savedPreview = originalPreview = null;
        history = null;
        idea = "";
        error = status = null;
        busy = true;
        try
        {
            var preview = LevelPreview.CheckedRead(incoming.GameId, incoming.Manifest);
            var baseline = incoming.ParentId is null ? incoming : await ReadOriginalAsync(incoming);
            var baselinePreview = LevelPreview.CheckedRead(baseline.GameId, baseline.Manifest);
            if (request == selection)
            {
                original = baseline;
                originalPreview = baselinePreview;
                SetSaved(incoming, preview);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or
            InvalidDataException or IOException or KeyNotFoundException or FormatException)
        {
            if (request == selection)
            {
                error = "The saved level settings could not be opened.";
            }
        }
        finally
        {
            if (request == selection)
            {
                busy = false;
            }
        }
    }

    private async Task<GameVersion> ReadOriginalAsync(GameVersion current)
    {
        var versions = (await Studio.ReadAsync()).Versions.ToDictionary(version => version.Id);
        var visited = new HashSet<string>(StringComparer.Ordinal) { current.Id };
        while (current.ParentId is { } parentId)
        {
            if (!visited.Add(parentId) || !versions.TryGetValue(parentId, out var parent) ||
                parent.GameId != current.GameId)
            {
                throw new InvalidDataException("The level version history is incomplete.");
            }

            current = parent;
        }
        return current;
    }

    private void PreviewValue(ChangeEventArgs args)
    {
        if (busy || savedPreview is null || history is null ||
            !int.TryParse(args.Value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
            value < savedPreview.Minimum || value > savedPreview.Maximum)
        {
            return;
        }

        history.Value = value;
    }

    private void CommitValue(ChangeEventArgs args)
    {
        PreviewValue(args);
        if (!busy)
        {
            history?.Commit();
        }
    }

    private void Undo()
    {
        if (!busy)
        {
            history?.Undo();
        }
    }

    private Task ForkAsync() =>
        saved is { } current && history is not null && HasChanges
            ? UpdateVersionAsync(() => Studio.ForkAsync(current.Id, history.Value), "Variant saved.")
            : Task.CompletedTask;

    private Task RestoreAsync() =>
        saved is { } current && original is { } baseline && current.Id != baseline.Id
            ? UpdateVersionAsync(() => Studio.RestoreAsync(current.Id, baseline.Id), "Original settings restored as a new version.")
            : Task.CompletedTask;

    private async Task UpdateVersionAsync(Func<Task<GameVersion>> write, string success)
    {
        await PerformAsync(async request =>
        {
            var version = await write();
            if (request == selection)
            {
                SetSaved(version, LevelPreview.CheckedRead(version.GameId, version.Manifest));
                status = success;
            }
            await RefreshAsync(request);
        }, "The version could not be saved. Your preview is still open.");
    }

    private Task LaunchSavedAsync() => LaunchAsync(saved);
    private Task LaunchOriginalAsync() => LaunchAsync(original);

    private Task LaunchAsync(GameVersion? version) => version is null ? Task.CompletedTask :
        PerformAsync(async request =>
        {
            await Studio.LaunchAsync(version.Id);
            if (request == selection)
            {
                status = "Game launch requested.";
            }
        }, "The game could not be launched from this version.");

    private async Task DraftAsync()
    {
        if (saved is not { } current || string.IsNullOrWhiteSpace(idea))
        {
            return;
        }

        string draft = $"Level edit for {current.Name} (version {current.Id}): {idea.Trim()}";
        await PerformAsync(async request =>
        {
            await Studio.CreateDraftAsync(draft);
            if (request == selection)
            {
                idea = "";
                status = "Level idea saved as a draft for review.";
            }
            await RefreshAsync(request);
        }, "The draft could not be saved. Your idea is still open.");
    }

    private async Task RefreshAsync(long request)
    {
        try
        {
            await OnChanged.InvokeAsync();
        }
        catch
        {
            if (request == selection)
            {
                error = "The change was saved, but the library view could not refresh.";
            }
        }
    }

    private async Task PerformAsync(Func<long, Task> action, string failure)
    {
        if (busy)
        {
            return;
        }

        long request = selection;
        busy = true;
        error = status = null;
        try
        {
            await action(request);
        }
        catch
        {
            if (request == selection)
            {
                error = failure;
            }
        }
        finally
        {
            if (request == selection)
            {
                busy = false;
            }
        }
    }

    private void SetSaved(GameVersion version, LevelPreview preview)
    {
        saved = version;
        savedPreview = preview;
        history = new LevelEditHistory(preview.Value);
    }
}
