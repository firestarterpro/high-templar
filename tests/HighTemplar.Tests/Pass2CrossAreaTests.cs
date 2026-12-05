using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.ViewModels;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>Integration seams between the pass-2 areas: protected takes never reach a rewrite provider, and the daily audio cap has a message.</summary>
public class Pass2CrossAreaTests
{
    [Fact]
    public async Task A_take_dictated_into_a_protected_field_is_never_sent_to_the_rewrite_provider()
    {
        var rig = new Rig([]);
        var t = new Transcript { Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = rig.Clock.UtcNow, RawText = "synthetic words", Mode = DictationMode.Clean, ProtectedDestination = true };
        await rig.Store.SaveAsync(t, default);
        int calls = 0;
        rig.Transform.Behavior = (raw, mode) => { calls++; return Task.FromResult(raw); };
        var use = new TranscriptUseCases(new RecentTranscripts(rig.Store), rig.Store, rig.Pipeline, rig.Insertion, rig.Targets, rig.Settings, rig.Clock, rig.Diagnostics);

        var r = await use.RetransformAsync(t.Id, DictationMode.Formal);

        Assert.False(r.Ok);
        Assert.Equal(ReasonCode.TargetProtectedField, r.Reason);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void The_daily_audio_cap_has_its_own_plain_message_with_a_next_step()
    {
        var text = TakeNotices.Describe(new TakeResult(Guid.NewGuid(), Guid.NewGuid(), TakeOutcome.Failed, ReasonCode.DailyCapReached, null, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0));
        Assert.NotNull(text);
        Assert.Contains("cap", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Dictation failed", text);
    }

    [Fact]
    public void The_keep_text_clipboard_explanation_no_longer_promises_a_win_v_copy()
    {
        var d = ClipboardPolicies.Decide(ClipboardPolicy.KeepDictatedText, false, InsertionOutcome.Confirmed);
        Assert.DoesNotContain("may also keep", d.Explanation);
        Assert.Contains("Win+V", d.Explanation);
    }
}
