using FriendsPlatform.Api.Realtime;

namespace FriendsPlatform.Tests.Realtime;

public sealed class PresenceTrackerTests
{
    [Fact]
    public void ActiveLeaseWinsAndBackgroundAndDisconnectOnlyAffectTheObservedTab()
    {
        var clock = new TestClock();
        var tracker = new PresenceTracker(clock);
        var user = Guid.NewGuid();
        Assert.Equal("offline", tracker.Get(user));
        Assert.Equal("idle", tracker.Observe(user, "phone", false));
        Assert.Equal("active", tracker.Observe(user, "desktop", true));
        Assert.Null(tracker.Observe(user, "phone", false));
        Assert.Equal("idle", tracker.Disconnect(user, "desktop"));
        clock.Now = clock.Now.AddSeconds(71);
        Assert.Equal(new[] { (user, "offline") }, tracker.Expire());
        Assert.Equal("offline", tracker.Get(user));
        Assert.Empty(tracker.Expire());
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
