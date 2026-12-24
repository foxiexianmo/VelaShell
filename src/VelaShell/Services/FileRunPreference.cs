using Microsoft.Extensions.Logging;
using VelaShell.Core.Data;
using VelaShell.Core.Logging;

namespace VelaShell.Services;

/// <summary>每个已保存连接共享一个实例。UI 线程更新，按用户操作顺序落盘。</summary>
internal sealed class FileRunPreference(IAppDataStore store, Guid profileId)
{
    private const string Collection = "fileRunPreferences";
    private static readonly ILogger Log = AppLog.For("FileBrowser");
    private readonly string _key = profileId.ToString("N");
    private sealed record State(bool Sudo);

    public bool Enabled { get; private set; }
    public event Action<bool>? Changed;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public static async Task<FileRunPreference> LoadAsync(IAppDataStore store, Guid profileId)
    {
        var preference = new FileRunPreference(store, profileId);
        try
        {
            State? state = await store.GetAsync<State>(Collection, preference._key);
            preference.Enabled = state?.Sudo == true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogWarning(ex, "Read run preference for {ProfileId} failed", profileId);
        }
        return preference;
    }

    public void Set(bool enabled)
    {
        Enabled = enabled;
        Pending = SaveAsync(Pending, enabled);
        Changed?.Invoke(enabled);
    }

    private async Task SaveAsync(Task previous, bool enabled)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await store.UpsertAsync(Collection, _key, new State(enabled)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.LogWarning(ex, "Save run preference for {ProfileKey} failed", _key);
        }
    }
}
