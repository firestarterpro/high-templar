using System.Text;

namespace HighTemplar.Engine;

public enum PromptTarget { Research, Coding, Agent }

public sealed record PromptRequest(
    string Spoken,
    PromptTarget Target,
    ProjectMatch Project,
    ResearchPreset Preset,
    IReadOnlyList<ContextItem> Context,
    ResearchResult? Research,
    TargetInfo Destination,
    int TokenBudget = 1_500);

public sealed record BuiltPrompt(string Text, int EstimatedTokens, IReadOnlyList<string> SectionsIncluded, IReadOnlyList<string> Warnings,
    bool ContextWithheld, bool ResearchRun);

/// <summary>Turns speech, project context and requested research into a structured prompt. A model-backed builder implements the same interface.</summary>
public interface IPromptBuilder
{
    Task<BuiltPrompt> BuildAsync(PromptRequest request, CancellationToken ct);
}

/// <summary>
/// Deterministic builder: no network, no model. The spoken request is never altered, context is sorted by priority and cut to
/// the budget, secrets in context are masked, and nothing is added for a protected destination.
/// </summary>
public sealed class RulePromptBuilder : IPromptBuilder
{
    public Task<BuiltPrompt> BuildAsync(PromptRequest r, CancellationToken ct) => Task.FromResult(Build(r));

    public static BuiltPrompt Build(PromptRequest r)
    {
        var warnings = new List<string>();
        var sections = new List<string>();
        var sb = new StringBuilder();
        int budget = Math.Max(200, r.TokenBudget);

        bool withhold = r.Destination.IsProtectedField;
        if (withhold) warnings.Add("Context withheld: the destination is a protected field.");

        sb.AppendLine("## Task");
        sb.AppendLine(r.Spoken.Trim());
        sections.Add("task");
        sb.AppendLine();
        sb.AppendLine("## Role and output");
        sb.AppendLine(r.Target switch
        {
            PromptTarget.Coding => "You are working in the project's code. Make the smallest correct change, keep existing conventions, list files touched, and say what was and was not tested.",
            PromptTarget.Agent => "You are an autonomous agent. State your plan first, work in small reversible steps, and stop to ask when a step is destructive or ambiguous.",
            _ => "Answer with a short conclusion first, then the evidence. Separate verified facts from inference, and name anything you could not check."
        });
        sections.Add("role");

        int used = Text.Tokens(sb.ToString());

        if (!withhold && r.Project.Found)
        {
            sb.AppendLine();
            sb.AppendLine("## Project");
            sb.AppendLine($"{r.Project.Project!.Name} (recognized by {r.Project.Kind}, confidence {r.Project.Confidence:0.00})");
            sections.Add("project");
            used = Text.Tokens(sb.ToString());
        }

        if (!withhold)
        {
            var kept = new List<string>();
            foreach (var item in r.Context.OrderByDescending(c => c.Priority).ThenBy(c => c.Text.Length))
            {
                string text = item.Kind == ContextKind.Clipboard ? ClipboardGuard.Prepare(item.Text, 500).Text : item.Text;
                int cost = Text.Tokens(text) + 1;
                if (used + cost > budget) { warnings.Add("Context cut to fit the budget."); break; }
                kept.Add($"- ({item.Source}) {text}");
                used += cost;
            }
            if (kept.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## Context");
                foreach (string k in kept) sb.AppendLine(k);
                sections.Add("context");
            }
        }

        bool researchRun = false;
        if (r.Preset.Sources != ResearchSources.None)
        {
            sb.AppendLine();
            sb.AppendLine($"## Research ({r.Preset.Label})");
            sb.AppendLine(r.Preset.Instruction);
            sections.Add("research");
            if (r.Research is { } res)
            {
                researchRun = res.Findings.Count > 0;
                foreach (var f in res.Findings)
                {
                    string line = $"- [{f.Source}] {f.Title} {f.Url}: {f.Summary}";
                    if (used + Text.Tokens(line) > budget + 400) { warnings.Add("Research findings cut to fit the budget."); break; }
                    sb.AppendLine(line); used += Text.Tokens(line);
                }
                if (res.Unavailable != ResearchSources.None)
                {
                    sb.AppendLine($"Not retrieved (no source available): {res.Unavailable}. Do not assume what they say.");
                    warnings.Add($"Research not run for: {res.Unavailable}.");
                }
            }
            else
            {
                sb.AppendLine("No research was retrieved for this prompt. Search these sources yourself and cite what you find.");
                warnings.Add("Research not run.");
            }
        }

        string text2 = sb.ToString().TrimEnd();
        return new(text2, Text.Tokens(text2), sections, warnings, withhold, researchRun);
    }
}
