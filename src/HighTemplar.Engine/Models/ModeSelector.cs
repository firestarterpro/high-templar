using System.Text.RegularExpressions;

namespace HighTemplar.Engine;

public enum PreferenceKind { Vocabulary = 0, Replacement = 1, Formatting = 2, AppMode = 3 }
public enum LearningLevel { Off, Low, Medium, High }

public sealed record Preference(Guid Id, PreferenceKind Kind, string Input, string Value, string Scope, int Count, bool Pinned)
{
    public bool Active => Pinned || Count >= 2;
}

/// <summary>Port of the prototype's learning and preference logic (State.Observe, Relevant), without persistence concerns.</summary>
public sealed class PreferenceBook(IEnumerable<Preference>? initial = null)
{
    readonly List<Preference> items = [.. initial ?? []];
    public LearningLevel Learning { get; set; } = LearningLevel.High;
    public IReadOnlyList<Preference> Items => items;

    public IEnumerable<Preference> Relevant(string app, PreferenceKind kind) => items
        .Where(p => p.Kind == kind && p.Active && (p.Scope == "" || p.Scope == app))
        .OrderByDescending(p => p.Scope.Length > 0).ThenByDescending(p => p.Pinned).ThenByDescending(p => p.Count);

    public void Observe(PreferenceKind kind, string input, string value, string scope, bool teach = false)
    {
        if (Learning == LearningLevel.Off || (!teach && Learning == LearningLevel.Low)) return;
        input = input.Trim(); value = value.Trim();
        if (value.Length is 0 or > 150 || input.Length > 150) return;
        int index = items.FindIndex(p => p.Kind == kind && p.Scope == scope &&
            p.Input.Equals(input, StringComparison.OrdinalIgnoreCase) && p.Value.Equals(value, StringComparison.OrdinalIgnoreCase));
        int weight = Learning == LearningLevel.High && kind is PreferenceKind.Replacement or PreferenceKind.AppMode ? 2 : 1;
        if (index < 0)
        {
            if (items.Count < 500) items.Add(new(Guid.NewGuid(), kind, input, value, scope, weight, teach));
        }
        else
        {
            var p = items[index];
            items[index] = p with { Count = Math.Min(p.Count + weight, 100), Pinned = p.Pinned || teach };
        }
    }

    public void ObserveSpeech(string raw, string app)
    {
        if (Learning != LearningLevel.High) return;
        foreach (string term in Regex.Matches(raw, @"\b[A-Z]{2,10}\b|\b[A-Za-z][a-z0-9]+(?:[A-Z][a-z0-9]+)+\b").Select(m => m.Value).Distinct().Take(12))
            Observe(PreferenceKind.Vocabulary, "", term, app);
        foreach (string phrase in Regex.Matches(raw, @"\b[A-Z][a-z]+ [A-Z][a-z]+\b").Select(m => m.Value).Distinct().Take(5))
            Observe(PreferenceKind.Vocabulary, "", phrase, app);
    }

    public void ObserveCorrection(string original, string edited, string app)
    {
        var before = original.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var after = edited.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int first = 0;
        while (first < Math.Min(before.Length, after.Length) && before[first] == after[first]) first++;
        int end = 0;
        while (end < Math.Min(before.Length, after.Length) - first && before[^(end + 1)] == after[^(end + 1)]) end++;
        int removed = before.Length - first - end, added = after.Length - first - end;
        if (removed is > 0 and <= 4 && added is > 0 and <= 4)
            Observe(PreferenceKind.Replacement, string.Join(" ", before.Skip(first).Take(removed)),
                string.Join(" ", after.Skip(first).Take(added)), app);
    }
}

public static class ModeSelector
{
    /// <summary>Port of the prototype's State.Select.</summary>
    public static DictationMode Select(string raw, DictationMode current, bool auto, PreferenceBook? book = null, string app = "")
    {
        if (!auto) return current;
        if (Regex.IsMatch(raw, @"\b(in layman.s terms|plain english)\b", RegexOptions.IgnoreCase)) return DictationMode.PlainEnglish;
        if (Regex.IsMatch(raw, @"^\s*(build|write|draft|create) (me )?a prompt\b", RegexOptions.IgnoreCase)) return DictationMode.PromptBuilder;
        var choices = book?.Relevant(app, PreferenceKind.AppMode).ToList() ?? [];
        if (choices.Count > 0 && (choices.Count == 1 || choices[0].Pinned != choices[1].Pinned ||
            choices[0].Scope != choices[1].Scope || choices[0].Count > choices[1].Count) &&
            Enum.TryParse<DictationMode>(choices[0].Value, out var mode)) return mode;
        if (Regex.IsMatch(raw, @"\b(stack trace|pull request|git commit|unit test|function signature)\b", RegexOptions.IgnoreCase))
            return DictationMode.Coding;
        return current;
    }

    /// <summary>Provider instruction text per mode (carried over from the prototype's Groq.Instruction).</summary>
    public static string Instruction(DictationMode mode) => mode switch
    {
        DictationMode.Clean => "Fix punctuation, filler words and obvious spoken self-corrections.",
        DictationMode.Shorthand => "Use brief notes or bullets.",
        DictationMode.PlainEnglish => "Use everyday words and explain essential jargon.",
        DictationMode.Formal => "Use professional phrasing appropriate to the audience.",
        DictationMode.Coding => "Preserve identifiers, paths, commands, literals and technical terminology exactly.",
        DictationMode.LlmLowUsage => "Compress aggressively. Retain every requirement and exact literal.",
        DictationMode.PromptBuilder => "Organize the goal, context, constraints and expected output when present.",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), "Raw mode has no rewrite instruction.")
    };
}
