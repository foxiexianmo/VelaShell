using System.Text.RegularExpressions;
using VelaShell.Core.Data;
using VelaShell.Core.Models;
using VelaShell.Core.OutputRules;
using VelaShell.Core.Resources;
using VelaShell.Terminal.Rendering;

namespace VelaShell.ViewModels;

internal sealed record WordColorConnection(Guid Id, string Title, List<OutputRule> Rules);

internal sealed class WordColorsViewModel(ISessionRepository? sessions, ISettingsService? settings,
    Func<SessionProfile, Task<bool>> opensTerminal, Func<TerminalColorScheme> theme)
{
    private readonly SemaphoreSlim _edits = new(1, 1);
    public IReadOnlyList<OutputRulePaletteChoice> Palette { get; private set; } = [];

    internal async Task<List<WordColorConnection>> LoadAsync()
    {
        if (sessions is null || settings is null) return [];
        var snapshot = await settings.GetSnapshotAsync();
        Palette = GetPalette(snapshot.Appearance);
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

    internal IReadOnlyList<OutputRulePaletteChoice> GetPalette(AppearanceOptions appearance)
    {
        if (!TerminalColorScheme.FollowsTheme(appearance))
            return OutputRulesViewModel.CreatePalette([.. appearance.AnsiNormal, .. appearance.AnsiBright]);
        var scheme = theme();
        return OutputRulesViewModel.CreatePalette([.. scheme.AnsiNormal, .. scheme.AnsiBright]);
    }

    private static bool Matches(OutputRule rule, Guid profileId) =>
        rule.Scope == OutputRuleScopes.Profile && rule.ScopeId == profileId && rule.Action == OutputRuleActions.Highlight;

    internal async Task<Guid?> SavedProfileAsync(TerminalTabViewModel tab)
    {
        if (settings is null || sessions is null || tab.LocalShell is not null || tab.Profile is not { } profile)
            return null;
        var saved = await sessions.GetSessionAsync(profile.Id);
        return saved?.Id;
    }

    internal async Task<string?> ColorSelectionAsync(TerminalTabViewModel tab, Guid? profile, string text,
        bool foreground, int? index)
    {
        if (index is < 0 or > OutputRuleLimits.MaxPaletteIndex || string.IsNullOrWhiteSpace(text) ||
            text.Contains('\n') || text.Contains('\r')) return Strings.Get("Workbench_SelectOneLine");
        if (text.Length > OutputRuleLimits.MaxPatternLength)
            return Strings.Format("OutRule_ErrPatternTooLong", OutputRuleLimits.MaxPatternLength);
        var pattern = Regex.Escape(text);
        await _edits.WaitAsync();
        try
        {
            if (profile.HasValue && (settings is null || tab.Profile?.Id != profile || await SavedProfileAsync(tab) != profile))
                return Strings.Get("Workbench_ColorError");
            var current = settings is null ? new AppSettings()
                : profile is null ? await settings.GetSnapshotAsync() : await settings.GetSettingsAsync();
            var saved = current.TerminalBehavior.OutputRules;
            var rules = profile is null ? tab.TemporaryWordColors : saved;
            var existing = rules.FirstOrDefault(r => r.Enabled && r.CaseSensitive && r.Pattern == pattern &&
                (profile is null || Matches(r, profile.Value)));
            if ((foreground ? existing?.Foreground : existing?.Background) == index) return null;
            var rule = existing?.Clone() ?? new OutputRule
            {
                Name = text, Pattern = pattern, CaseSensitive = true,
                Scope = profile is null ? OutputRuleScopes.Global : OutputRuleScopes.Profile, ScopeId = profile
            };
            if (foreground) rule.Foreground = index;
            else rule.Background = index;
            if (index is not null)
            {
                var validation = OutputRuleCompiler.Validate(rule);
                if (!validation.IsValid) return validation.Describe();
            }
            if (existing is null)
            {
                if (saved.Count + (profile is null ? rules.Count : 0) >= OutputRuleLimits.MaxRules)
                    return Strings.Format("OutRule_LimitReached", OutputRuleLimits.MaxRules);
                rules.Insert(0, rule);
            }
            else if (profile is null && rule.Foreground is null && rule.Background is null) rules.Remove(existing);
            else rules[rules.IndexOf(existing)] = rule;
            if (profile is not null) await settings!.SaveSettingsAsync(current);
            MainWindowViewModel.ApplyWordColors(tab, current);
            return null;
        }
        finally { _edits.Release(); }
    }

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
    private WordColorsViewModel? _wordColors;
    internal WordColorsViewModel CreateWordColors() =>
        _wordColors ??= new(_sessionRepository, _settingsService, OpensTerminalAsync, () => ActiveUiTheme.Terminal);

    internal IReadOnlyList<OutputRulePaletteChoice> SelectionPalette()
    {
        var appearance = (_latestSettings ?? new AppSettings()).Appearance;
        return CreateWordColors().GetPalette(appearance);
    }

    internal static void ApplyWordColors(TerminalTabViewModel tab, AppSettings settings)
    {
        if (tab.TerminalEmulator.Control is not VelaTerminalControl control) return;
        var saved = settings.TerminalBehavior.OutputRules;
        // 只在当前标签临时合并，不能挤掉已有的自动应答规则。
        var local = tab.TemporaryWordColors.Take(Math.Max(0, OutputRuleLimits.MaxRules - saved.Count));
        control.OutputRules = OutputRuleCompiler.Build([.. local, .. saved], tab.Profile?.Id, tab.Profile?.GroupId);
    }
}
