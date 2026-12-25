using System.Text.RegularExpressions;
using VelaShell.Core.Data;
using VelaShell.Core.Models;
using VelaShell.Core.OutputRules;
using VelaShell.Core.Resources;
using VelaShell.Terminal.Rendering;

namespace VelaShell.ViewModels;

internal sealed record WordColorConnection(Guid Id, string Title, List<OutputRule> Rules)
{
    public override string ToString() => Title;
}

// 旧版选区按原文保存名称，同时保存转义后的匹配式。其余规则来自输出规则页，保留正则语义。
internal sealed record TextColorDraft(Guid? ProfileId, OutputRule? Original, string Text,
    int? Foreground, int? Background, TerminalTabViewModel? Tab = null)
{
    internal Guid RuleId { get; } = Original?.Id ?? Guid.NewGuid();
    internal bool IsRegex => Original is not null && !IsLiteral(Original);

    internal static bool IsLiteral(OutputRule rule) =>
        rule.CaseSensitive && !string.IsNullOrWhiteSpace(rule.Name) && rule.Pattern == Regex.Escape(rule.Name);

    internal static TextColorDraft Edit(Guid? profile, OutputRule rule, TerminalTabViewModel? tab = null) =>
        new(profile, rule.Clone(), IsLiteral(rule) ? rule.Name : rule.Pattern, rule.Foreground, rule.Background, tab);
}

internal sealed class WordColorsViewModel(ISessionRepository? sessions, ISettingsService? settings,
    Func<SessionProfile, Task<bool>> opensTerminal, Func<TerminalColorScheme> theme)
{
    private readonly SemaphoreSlim _edits = new(1, 1);
    internal event Action<Guid, Guid>? HighlightSaved;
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

    private async Task<Guid?> SavedProfileAsync(TerminalTabViewModel tab)
    {
        if (settings is null || sessions is null || tab.LocalShell is not null || tab.Profile is not { } profile)
            return null;
        var saved = await sessions.GetSessionAsync(profile.Id);
        return saved?.Id;
    }

    internal async Task<TextColorDraft> SelectionAsync(TerminalTabViewModel tab, string text)
    {
        var profile = await SavedProfileAsync(tab);
        var rules = tab.TemporaryWordColors;
        if (profile.HasValue)
        {
            var snapshot = await settings!.GetSnapshotAsync();
            rules = snapshot.TerminalBehavior.OutputRules;
        }
        var existing = rules.FirstOrDefault(r => r.Name == text && TextColorDraft.IsLiteral(r)
            && (profile is null || Matches(r, profile.Value)));
        return existing is null ? new(profile, null, text, null, null, tab)
            : TextColorDraft.Edit(profile, existing, tab);
    }

    private async Task<bool> IsTerminalAsync(Guid profileId)
    {
        if (sessions is null || settings is null) return false;
        var profile = await sessions.GetSessionAsync(profileId);
        return profile?.Id == profileId && await opensTerminal(profile);
    }

    private static string Stale => Strings.Get("TextColor_Changed");

    internal async Task<string?> SaveAsync(TextColorDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Text) || draft.Text.Contains('\n') || draft.Text.Contains('\r'))
            return Strings.Get("TextColor_InvalidText");
        if (draft.Text.Length > OutputRuleLimits.MaxPatternLength)
            return Strings.Format("OutRule_ErrPatternTooLong", OutputRuleLimits.MaxPatternLength);
        if (draft.Foreground is < 0 or > OutputRuleLimits.MaxPaletteIndex
            || draft.Background is < 0 or > OutputRuleLimits.MaxPaletteIndex)
            return Strings.Get("Workbench_ColorError");

        await _edits.WaitAsync();
        try
        {
            Guid? profile = draft.ProfileId;
            if (profile is { } id)
            {
                if (draft.Tab is { } source && (source.Profile?.Id != id || source.LocalShell is not null)) return Stale;
                if (!await IsTerminalAsync(id)) return Stale;
            }
            else if (draft.Tab is null || await SavedProfileAsync(draft.Tab) is not null) return Stale;
            var current = settings is null ? new AppSettings()
                : profile is null ? await settings.GetSnapshotAsync() : await settings.GetSettingsAsync();
            var saved = current.TerminalBehavior.OutputRules;
            var rules = profile.HasValue ? saved : draft.Tab!.TemporaryWordColors;
            bool InScope(OutputRule r) => profile is null || Matches(r, profile.Value);
            int position = rules.FindIndex(r => r.Id == draft.RuleId && InScope(r));
            if (draft.Original is { } original)
            {
                if (position < 0 || !SameContent(rules[position], original)) return Stale;
            }
            else if (saved.Count + (profile is null ? rules.Count : 0) >= OutputRuleLimits.MaxRules)
                return Strings.Format("OutRule_LimitReached", OutputRuleLimits.MaxRules);

            var rule = position >= 0 ? rules[position].Clone() : new OutputRule
            {
                Id = draft.RuleId, CaseSensitive = true,
                Scope = profile.HasValue ? OutputRuleScopes.Profile : OutputRuleScopes.Global, ScopeId = profile
            };
            if (!draft.IsRegex)
            {
                if (draft.Text != draft.Original?.Name && rules.Any(r => r.Id != draft.RuleId && InScope(r)
                        && r.Name == draft.Text && TextColorDraft.IsLiteral(r)))
                    return Strings.Get("TextColor_Duplicate");
                rule.Name = draft.Text;
            }
            rule.Pattern = draft.IsRegex ? draft.Text : Regex.Escape(draft.Text);
            rule.Foreground = draft.Foreground;
            rule.Background = draft.Background;
            if (position >= 0 && !draft.IsRegex && !rule.Bold && rule.Foreground is null && rule.Background is null)
            {
                // 清除普通文本的最后一项颜色，避免留下无样式的空记录。
                rules.RemoveAt(position);
            }
            else
            {
                var validation = OutputRuleCompiler.Validate(rule);
                if (!validation.IsValid) return validation.Describe();
                if (position < 0) rules.Insert(0, rule);
                else rules[position] = rule;
            }
            if (profile.HasValue)
            {
                await settings!.SaveSettingsAsync(current);
                // 选区与工具窗口共用这个通知，新增后也能在已打开的树中定位。
                HighlightSaved?.Invoke(profile.Value, rule.Id);
            }
            if (draft.Tab is { } tab) MainWindowViewModel.ApplyWordColors(tab, current);
            return null;
        }
        finally { _edits.Release(); }
    }

    private static bool SameContent(OutputRule current, OutputRule original) =>
        current.Id == original.Id && current.Pattern == original.Pattern && current.Name == original.Name &&
        current.CaseSensitive == original.CaseSensitive && current.Enabled == original.Enabled &&
        current.Foreground == original.Foreground && current.Background == original.Background && current.Bold == original.Bold;

    internal async Task<string?> DeleteAsync(WordColorConnection group, OutputRule? item)
    {
        await _edits.WaitAsync();
        try
        {
            if (!await IsTerminalAsync(group.Id)) return Stale;
            var current = await settings!.GetSettingsAsync();
            var rules = current.TerminalBehavior.OutputRules;
            // 批量删除只作用于确认时看到的规则，不能顺带删掉确认期间新建或改动的项。
            var matches = rules.Where(r => Matches(r, group.Id) && (item is null || r.Id == item.Id)).ToList();
            List<OutputRule> expected = item is null ? group.Rules : [item];
            if (matches.Count == 0 || matches.Count != expected.Count ||
                !expected.All(old => matches.Any(r => SameContent(r, old)))) return Stale;
            rules.RemoveAll(matches.Contains);
            await settings.SaveSettingsAsync(current);
            return null;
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
