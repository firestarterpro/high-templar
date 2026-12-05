using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinClipboardTests
{
    static ClipboardAccess Make(FakeClipboardNative n, Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(n, delay ?? ((_, _) => Task.CompletedTask));

    [Fact]
    public void A_failed_SetClipboardData_frees_the_memory_exactly_once_and_does_not_throw()
    {
        var n = new FakeClipboardNative { FailingFormats = [13] };
        Assert.False(Make(n).TryWrite("hello"));
        Assert.Single(n.Allocated);
        Assert.Equal(n.Allocated, n.Freed);
        Assert.Equal(1, n.CloseCalls);
    }

    [Fact]
    public void A_failed_GlobalLock_never_empties_the_users_clipboard_and_does_not_leak()
    {
        var n = new FakeClipboardNative { LockOk = false };
        Assert.False(Make(n).TryWrite("hello"));
        Assert.Equal(0, n.EmptyCalls);
        Assert.Equal(0, n.OpenCalls);
        Assert.Equal(n.Allocated, n.Freed);
    }

    [Fact]
    public void A_throwing_copy_into_the_block_is_contained_and_frees_it()
    {
        var n = new FakeClipboardNative { WriteTextThrows = true };
        Assert.False(Make(n).TryWrite("hello"));
        Assert.Equal(0, n.EmptyCalls);
        Assert.Equal(n.Allocated, n.Freed);
    }

    [Fact]
    public void A_failed_allocation_leaves_the_clipboard_untouched()
    {
        var n = new FakeClipboardNative { AllocOk = false };
        Assert.False(Make(n).TryWrite("hello"));
        Assert.Equal(0, n.OpenCalls);
        Assert.Equal(0, n.EmptyCalls);
    }

    [Fact]
    public void A_failed_EmptyClipboard_frees_the_block_and_closes_the_clipboard()
    {
        var n = new FakeClipboardNative { EmptyOk = false };
        Assert.False(Make(n).TryWrite("hello"));
        Assert.Equal(n.Allocated, n.Freed);
        Assert.Equal(1, n.CloseCalls);
    }

    [Fact]
    public async Task A_clipboard_that_never_opens_frees_the_block_after_the_bounded_retries()
    {
        var n = new FakeClipboardNative { OpenOk = false };
        var waits = new List<TimeSpan>();
        var c = Make(n, (d, _) => { waits.Add(d); return Task.CompletedTask; });
        Assert.False(await c.TryWriteAsync("hello"));
        Assert.Equal(10, n.OpenCalls);
        Assert.Equal(9, waits.Count); // no sleep after the last failed attempt
        Assert.Equal(TimeSpan.FromMilliseconds(15), waits[0]);
        Assert.Equal(n.Allocated, n.Freed);
        Assert.Equal(0, n.EmptyCalls);
    }

    [Fact]
    public async Task The_async_write_waits_without_blocking_its_caller()
    {
        var n = new FakeClipboardNative { OpenOk = false };
        var gate = new TaskCompletionSource();
        var c = Make(n, (_, _) => gate.Task);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var pending = c.TryWriteAsync("hello");
        Assert.True(sw.ElapsedMilliseconds < 200);
        Assert.False(pending.IsCompleted); // parked on the (fake) delay, the thread is free
        Assert.Empty(n.Freed);
        n.OpenOk = true;
        gate.SetResult();
        Assert.True(await pending);
        Assert.Empty(n.Freed); // ownership passed to the system
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_the_clipboard_frees_the_block()
    {
        var n = new FakeClipboardNative { OpenOk = false };
        using var cts = new CancellationTokenSource();
        var c = Make(n, (_, ct) => Task.Delay(Timeout.Infinite, ct));
        var pending = c.TryWriteAsync("hello", true, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(n.Allocated, n.Freed);
    }

    [Fact]
    public void Dictated_text_is_excluded_from_history_and_the_cloud_clipboard()
    {
        var n = new FakeClipboardNative();
        Assert.True(Make(n).TryWrite("secret words"));
        uint history = n.Registered[ClipboardAccess.CanIncludeInHistoryFormat];
        uint cloud = n.Registered[ClipboardAccess.CanUploadToCloudFormat];
        uint monitor = n.Registered[ClipboardAccess.ExcludeFromMonitorFormat];
        Assert.Equal(0u, n.Dwords[n.SetFormats[history]]);
        Assert.Equal(0u, n.Dwords[n.SetFormats[cloud]]);
        Assert.Equal(1u, n.Dwords[n.SetFormats[monitor]]);
        Assert.Equal("secret words", n.Stored);
        Assert.Empty(n.Freed); // everything handed to the system
        Assert.Equal(1, n.CloseCalls);
    }

    [Fact]
    public void A_caller_can_opt_out_of_exclusion()
    {
        var n = new FakeClipboardNative();
        Assert.True(Make(n).TryWrite("plain", excludeFromHistory: false));
        Assert.Equal([13u], n.SetFormats.Keys.ToList());
    }

    [Fact]
    public void A_marker_that_cannot_be_set_does_not_fail_the_write_and_is_not_leaked()
    {
        var n = new FakeClipboardNative();
        var c = Make(n);
        // Register first so we know the id, then make that marker fail.
        uint cloud = n.RegisterFormat(ClipboardAccess.CanUploadToCloudFormat);
        n.FailingFormats.Add(cloud);
        Assert.True(c.TryWrite("x"));
        Assert.Single(n.Freed);
        Assert.Contains(13u, n.SetFormats.Keys);
    }

    [Theory]
    [InlineData(4, true, 0, false)]   // our own plain-text write: text, CF_TEXT, CF_OEMTEXT, CF_LOCALE
    [InlineData(7, true, 3, false)]   // the same plus the three exclusion markers
    [InlineData(7, true, 0, true)]    // genuinely rich content
    [InlineData(1, false, 0, true)]   // no text at all (an image)
    [InlineData(0, false, 0, false)]  // empty clipboard
    [InlineData(3, false, 3, false)]  // only markers
    public void Exclusion_markers_do_not_make_the_clipboard_look_like_rich_content(int count, bool hasText, int markers, bool expected) =>
        Assert.Equal(expected, ClipboardAccess.HasNonText(count, hasText, markers));

    [Fact]
    public void The_non_text_check_reads_format_metadata_only_without_opening_the_clipboard()
    {
        var n = new FakeClipboardNative { FormatCountValue = 7 };
        var c = Make(n);
        Assert.True(c.HasNonTextContent()); // markers not present: 7 formats is rich content
        foreach (var name in new[] { ClipboardAccess.CanIncludeInHistoryFormat, ClipboardAccess.CanUploadToCloudFormat, ClipboardAccess.ExcludeFromMonitorFormat })
            n.AvailableFormats.Add(n.Registered[name]);
        Assert.False(c.HasNonTextContent());
        Assert.Equal(0, n.OpenCalls);
    }

    [Fact]
    public async Task Reading_text_through_the_async_path_closes_the_clipboard()
    {
        var n = new FakeClipboardNative { Stored = "abc" };
        Assert.Equal("abc", await Make(n).TryReadAsync());
        Assert.Equal(1, n.CloseCalls);
    }
}
