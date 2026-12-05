namespace HighTemplar.Windows.Targets;

/// <summary>What integrity comparison concluded about sending input to a process.</summary>
public sealed record IntegrityAssessment(bool TargetElevated, bool CanSendInput, string Evidence);

/// <summary>UIPI: input and UIA writes from a lower integrity process to a higher one are blocked by Windows.</summary>
public static class IntegrityComparer
{
    public const int Low = 0x1000, Medium = 0x2000, MediumPlus = 0x2100, High = 0x3000, System = 0x4000;

    public static IntegrityAssessment Assess(int? targetRid, bool accessDenied, int ourRid)
    {
        if (targetRid is null)
        {
            // OpenProcessToken refused: a medium process cannot read the token of an elevated one. Treat as elevated, say it is inferred.
            return accessDenied
                ? new(true, ourRid >= High, "Process token could not be read (access denied); treated as elevated.")
                : new(false, true, "Integrity level unknown; assumed same as ours.");
        }
        int t = targetRid.Value;
        bool elevated = t >= High;
        bool canSend = ourRid >= t;
        return new(elevated, canSend, $"Target integrity 0x{t:X} versus ours 0x{ourRid:X}.");
    }

    public static string Name(int rid) => rid switch
    {
        >= System => "System",
        >= High => "High",
        >= MediumPlus => "MediumPlus",
        >= Medium => "Medium",
        _ => "Low"
    };
}
