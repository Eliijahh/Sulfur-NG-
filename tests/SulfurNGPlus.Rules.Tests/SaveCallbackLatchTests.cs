using System;
using System.Collections.Generic;
using SulfurNGPlus.Profiles;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class SaveCallbackLatchTests
{
    private static (NativeWriteLatch Latch, List<bool> CallerResults, Action<bool> NativeCallback) Channel(
        Action<bool>? caller = null)
    {
        var latch = new NativeWriteLatch();
        var forwarded = new List<bool>();
        void Native(bool succeeded)
        {
            latch.Observe(succeeded);
            forwarded.Add(succeeded);
            caller?.Invoke(succeeded);
        }
        return (latch, forwarded, Native);
    }

    [Fact]
    public void A08OkPublishesOneVerifiedGenerationAndLateCallbacksDoNotRepublish()
    {
        var callerResults = new List<bool>();
        var (latch, forwarded, native) = Channel(callerResults.Add);
        int published = 0;
        native(true);
        Assert.True(latch.TryPublish(() => true, () => published++));
        Assert.False(latch.TryPublish(() => true, () => published++));
        native(true); // late callback after completion
        Assert.True(latch.LateCallback);
        Assert.Equal(1, published);
        Assert.Equal(new[] { true, true }, forwarded);
        Assert.Equal(new[] { true, true }, callerResults);
        Assert.Equal(1, latch.Published);
        Assert.True(latch.Completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(false, true)]
    public void A08ErrorBeforeOkNeverPublishesEvenWhenOkFollows(params bool[] sequence)
    {
        var callerResults = new List<bool>();
        var (latch, forwarded, native) = Channel(callerResults.Add);
        int published = 0;
        foreach (bool result in sequence) native(result);
        Assert.False(latch.TryPublish(() => true, () => published++));
        Assert.Equal(0, published);
        Assert.True(latch.Failed);
        Assert.Equal(sequence, forwarded);
        Assert.Equal(sequence, callerResults);
    }

    [Fact]
    public void A08ExplicitErrorSequencesPreserveCallerOrder()
    {
        var callerResults = new List<bool>();
        var (latch, forwarded, native) = Channel(callerResults.Add);
        int published = 0;
        native(false); // NO_SPACE
        native(true);  // native buggy OK after error
        Assert.False(latch.TryPublish(() => true, () => published++));
        Assert.Equal(0, published);
        Assert.Equal(new[] { false, true }, forwarded);
        Assert.Equal(new[] { false, true }, callerResults);
        Assert.Equal(0, latch.Published);
    }

    [Fact]
    public void A08UnknownErrorAndOkSequenceDoesNotPublish()
    {
        var (latch, forwarded, native) = Channel();
        int published = 0;
        native(false); native(false); native(true); // UNKNOWN_ERROR, NO_SPACE, OK
        Assert.False(latch.TryPublish(() => true, () => published++));
        Assert.Equal(0, published);
        Assert.Equal(new[] { false, false, true }, forwarded);
    }

    [Fact]
    public void A08NullCallerCallbackStillPublishesOnVerifiedNativeSuccess()
    {
        var (latch, forwarded, native) = Channel(null);
        int published = 0;
        native(true);
        Assert.True(latch.TryPublish(() => true, () => published++));
        Assert.Equal(1, published);
        Assert.Equal(new[] { true }, forwarded);
        Assert.True(latch.Completed);
    }

    [Fact]
    public void A08UnverifiedFileOrExceptionNeverPublishes()
    {
        var (unverified, _, native) = Channel();
        int published = 0;
        native(true);
        Assert.False(unverified.TryPublish(() => false, () => published++));
        Assert.Equal(0, published);
        Assert.False(unverified.Completed);
        Assert.False(unverified.Failed);

        // Native write throws before invoking its callback; postfix catches/aborts.
        var (exception, _, _) = Channel();
        exception.Abort();
        Assert.False(exception.TryPublish(() => true, () => published++));
        Assert.Equal(0, published);
        Assert.Equal(0, exception.Published);

        // Sidecar write failure is not published.
        var (writeFailure, _, native2) = Channel();
        native2(true);
        Assert.False(writeFailure.TryPublish(() => true, () => throw new System.IO.IOException("disk")));
        Assert.Equal(0, writeFailure.Published);
        Assert.True(writeFailure.Failed);
    }
}
