using System.Collections.Generic;
using WaylithMinds.Narrative;
using Xunit;

namespace WaylithMinds.Tests;

public class LlmSchedulerTests
{
    private const int Hour = 2500;
    private const double Ultrafast = 900;

    private static LlmRequest Request(LlmPriority priority, string kind, int tick, int staleTicks, params int[] pawns)
    {
        return new LlmRequest { Priority = priority, Kind = kind, Tick = tick, StaleTicks = staleTicks, Pawns = pawns.Length == 0 ? null : pawns };
    }

    [Fact]
    public void TakesManualThenEventThenConversationThenNightly()
    {
        var scheduler = new LlmScheduler();
        LlmRequest nightly = Request(LlmPriority.Nightly, LlmRequest.KindReflection, 0, 12 * Hour, 1);
        LlmRequest talk = Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 2, 3);
        LlmRequest manual = Request(LlmPriority.Manual, LlmRequest.KindReflection, 0, 0, 4);
        LlmRequest arrival = Request(LlmPriority.Event, LlmRequest.KindReflection, 0, 12 * Hour, 5);
        foreach (LlmRequest request in new[] { nightly, talk, manual, arrival })
        {
            scheduler.Add(request);
        }
        var dropped = new List<LlmRequest>();
        Assert.Same(manual, scheduler.Take(0, dropped));
        Assert.Same(arrival, scheduler.Take(0, dropped));
        Assert.Same(talk, scheduler.Take(0, dropped));
        Assert.Same(nightly, scheduler.Take(0, dropped));
        Assert.Empty(dropped);
    }

    [Fact]
    public void ShedsATalkWhoseMeasuredWaitOutrunsItsDeadlineAtUltrafast()
    {
        var scheduler = new LlmScheduler { Workers = 1, TicksPerSecond = Ultrafast };
        scheduler.Observe(LlmRequest.KindReflection, 4000, 0);
        scheduler.Observe(LlmRequest.KindConversation, 1500, 0);
        for (int pawn = 0; pawn < 10; pawn++)
        {
            scheduler.Add(Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 100 + pawn));
        }
        LlmRequest late = Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 7, 8);
        Assert.Equal(LlmAdmit.Shed, scheduler.Admit(late));
        scheduler.TicksPerSecond = 60;
        Assert.Equal(LlmAdmit.Admitted, scheduler.Admit(late));
    }

    [Fact]
    public void NightlyReflectionsQueuedBehindDoNotShedATalk()
    {
        var scheduler = new LlmScheduler { Workers = 1, TicksPerSecond = Ultrafast };
        scheduler.Observe(LlmRequest.KindReflection, 5000, 0);
        scheduler.Observe(LlmRequest.KindConversation, 1500, 0);
        for (int pawn = 0; pawn < 12; pawn++)
        {
            scheduler.Add(Request(LlmPriority.Nightly, LlmRequest.KindReflection, 0, 12 * Hour, pawn));
        }
        Assert.Equal(LlmAdmit.Admitted, scheduler.Admit(Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 50, 51)));
        Assert.Equal(LlmAdmit.Shed, scheduler.Admit(Request(LlmPriority.Nightly, LlmRequest.KindReflection, 0, 12 * Hour, 60)));
    }

    [Fact]
    public void ManualAndUnmeasuredRequestsAreNeverShed()
    {
        var scheduler = new LlmScheduler { Workers = 1, TicksPerSecond = Ultrafast };
        for (int pawn = 0; pawn < 50; pawn++)
        {
            scheduler.Add(Request(LlmPriority.Nightly, LlmRequest.KindReflection, 0, 12 * Hour, pawn));
        }
        Assert.Equal(LlmAdmit.Admitted, scheduler.Admit(Request(LlmPriority.Nightly, LlmRequest.KindReflection, 0, 12 * Hour, 99)));
        scheduler.Observe(LlmRequest.KindReflection, 5000, 0);
        Assert.Equal(LlmAdmit.Admitted, scheduler.Admit(Request(LlmPriority.Manual, LlmRequest.KindReflection, 0, 0, 98)));
    }

    [Fact]
    public void CoalescesATalkForAPawnAlreadyWaitingToTalk()
    {
        var scheduler = new LlmScheduler();
        scheduler.Add(Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 1, 2));
        Assert.Equal(LlmAdmit.Coalesced, scheduler.Admit(Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 2, 3)));
        Assert.Equal(LlmAdmit.Admitted, scheduler.Admit(Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 4, 5)));
    }

    [Fact]
    public void DropsStaleAndCancelledRequestsInsteadOfSendingThem()
    {
        var scheduler = new LlmScheduler { TicksPerSecond = Ultrafast };
        scheduler.Observe(LlmRequest.KindConversation, 2000, 0);
        LlmRequest old = Request(LlmPriority.Conversation, LlmRequest.KindConversation, 0, 3 * Hour, 1, 2);
        LlmRequest gone = Request(LlmPriority.Nightly, LlmRequest.KindReflection, 9000, 12 * Hour, 3);
        gone.Cancelled = true;
        LlmRequest fresh = Request(LlmPriority.Nightly, LlmRequest.KindReflection, 9000, 12 * Hour, 4);
        LlmRequest manual = Request(LlmPriority.Manual, LlmRequest.KindReflection, 0, 0, 5);
        foreach (LlmRequest request in new[] { old, gone, fresh })
        {
            scheduler.Add(request);
        }
        var dropped = new List<LlmRequest>();
        Assert.Same(fresh, scheduler.Take(3 * Hour + 100, dropped));
        Assert.Equal(new[] { gone, old }, dropped);
        scheduler.Add(manual);
        dropped.Clear();
        Assert.Same(manual, scheduler.Take(100 * Hour, dropped));
        Assert.Empty(dropped);
    }
}
