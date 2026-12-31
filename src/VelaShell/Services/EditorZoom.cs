using Microsoft.Extensions.Logging;
using VelaShell.Core.Data;
using VelaShell.Core.Logging;

namespace VelaShell.Services;

/// <summary>编辑器正文的本机缩放偏好。UI 线程通知窗口，按顺序保存最终比例。</summary>
internal sealed class EditorZoom(IAppDataStore? store) : IAsyncDisposable
{
    internal sealed record Preference(int Percent);
    private static readonly ILogger Log = AppLog.For("Editor");
    private const string Collection = "editorPreferences";
    private const string Key = "zoom";
    private Task? _load;
    private Task _save = Task.CompletedTask;
    private int _revision;
    internal int Percent { get; private set; } = 100;
    internal event Action? Changed;

    internal Task LoadAsync() => _load ??= ReadAsync();

    private async Task ReadAsync()
    {
        if (store is null) return;
        try
        {
            var saved = await store.GetAsync<Preference>(Collection, Key);
            if (_revision == 0 && saved is { Percent: >= 10 and <= 500 } && saved.Percent % 10 == 0)
            {
                Percent = saved.Percent;
                Changed?.Invoke();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogWarning(ex, "Could not read editor zoom");
        }
    }

    internal void Adjust(int steps)
    {
        int next = Math.Clamp(Percent + Math.Clamp(steps, -50, 50) * 10, 10, 500);
        if (next == Percent) return;
        Percent = next;
        int revision = Interlocked.Increment(ref _revision);
        if (store is not null) _save = SaveAsync(_save, revision, next);
        Changed?.Invoke();
    }

    private async Task SaveAsync(Task previous, int revision, int percent)
    {
        await previous.ConfigureAwait(false);
        if (revision != Volatile.Read(ref _revision)) return;
        try
        {
            await store!.UpsertAsync(Collection, Key, new Preference(percent)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogWarning(ex, "Could not save editor zoom");
        }
    }

    public ValueTask DisposeAsync() => new(_save);
}
