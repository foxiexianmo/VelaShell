using VelaShell.Core.Data;
using VelaShell.Core.Models;

namespace VelaShell.ViewModels;

internal sealed record WordColorConnection(Guid Id, string Title, List<OutputRule> Rules);

internal sealed class WordColorsViewModel(ISessionRepository? sessions, ISettingsService? settings, Func<SessionProfile, Task<bool>> opensTerminal)
{
    private readonly SemaphoreSlim _edits = new(1, 1);
    public IReadOnlyList<OutputRulePaletteChoice> Palette { get; private set; } = [];

    internal async Task<List<WordColorConnection>> LoadAsync()
    {
        if (sessions is null || settings is null) return [];
        var snapshot = await settings.GetSnapshotAsync();
        var appearance = snapshot.Appearance;
        Palette = OutputRulesViewModel.CreatePalette([.. appearance.AnsiNormal, .. appearance.AnsiBright]);
        var profiles = await sessions.GetAllSessionsAsync();
        var result = new List<WordColorConnection>();
        foreach (var profile in profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!await opensTerminal(profile)) continue;
            var rules = snapshot.TerminalBehavior.OutputRules.Where(rule => Matches(rule, profile.Id));
            result.Add(new(profile.Id, string.IsNullOrWhiteSpace(profile.Name) ? profile.Host : profile.Name,
                [.. rules.Select(rule => rule.Clone())]));
        }
        return result;
    }

    private static bool Matches(OutputRule rule, Guid profileId) =>
        rule.Scope == OutputRuleScopes.Profile && rule.ScopeId == profileId && rule.Action == OutputRuleActions.Highlight;

    internal async Task<bool> ChangeAsync(Guid profileId, Guid ruleId, bool foreground, int? index)
    {
        if (settings is null || index is < 0 or > OutputRuleLimits.MaxPaletteIndex) return false;
        await _edits.WaitAsync();
        try
        {
            // 每次拿可编辑副本，防止覆盖设置页刚改过的表达式、顺序或其它字段。
            var current = await settings.GetSettingsAsync();
            var rule = current.TerminalBehavior.OutputRules.FirstOrDefault(r => r.Id == ruleId && Matches(r, profileId));
            if (rule is null) return false;
            if (foreground) rule.Foreground = index;
            else rule.Background = index;
            await settings.SaveSettingsAsync(current);
            return true;
        }
        finally { _edits.Release(); }
    }
}

public partial class MainWindowViewModel
{
    internal WordColorsViewModel CreateWordColors() => new(_sessionRepository, _settingsService, OpensTerminalAsync);
}
