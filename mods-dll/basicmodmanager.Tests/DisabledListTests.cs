using Xunit;

namespace BasicModManager.Tests;

public sealed class DisabledListTests
{
    [Fact]
    public void DisableAddsOneVersionEntryAndIsIdempotent()
    {
        List<string> entries = ["other@1.0.0"];
        Assert.True(DisabledList.Disable(entries, "abc", "1.2.0"));
        Assert.False(DisabledList.Disable(entries, "abc", "1.2.0"));
        Assert.Equal(["other@1.0.0", "abc@1.2.0"], entries);
    }

    [Fact]
    public void DisableLeavesABareIdAlone()
    {
        List<string> entries = ["abc"];
        Assert.False(DisabledList.Disable(entries, "abc", "1.2.0"));
        Assert.Equal(["abc"], entries);
    }

    [Fact]
    public void DisableTreatsAnotherVersionAsADifferentZip()
    {
        List<string> entries = ["abc@1.0.0"];
        Assert.True(DisabledList.Disable(entries, "abc", "1.2.0"));
        Assert.Equal(["abc@1.0.0", "abc@1.2.0"], entries);
    }

    [Fact]
    public void EnableRemovesBareStaleAndDuplicateEntriesOnly()
    {
        List<string> entries = ["abc", "abc@1.0.0", "abcd@1.0.0", "abcd", "abc@0.9.0", "xabc@1.0.0", "abc@1.0.0", "ABC@1.0.0", "Abc"];
        Assert.True(DisabledList.Enable(entries, "abc"));
        Assert.Equal(["abcd@1.0.0", "abcd", "xabc@1.0.0", "ABC@1.0.0", "Abc"], entries);
        Assert.False(DisabledList.Enable(entries, "abc"));
    }

    [Fact]
    public void APrefixIdIsNotDisabledByALongerOne()
    {
        string[] entries = ["abcd", "abcd@1.0.0"];
        Assert.False(DisabledList.Disables(entries, "abc", "1.0.0"));
        Assert.False(DisabledList.Mentions(entries, "abc"));
        Assert.True(DisabledList.Mentions(entries, "abcd"));
    }

    [Fact]
    public void MatchingIsOrdinalLikeTheLoader()
    {
        string[] entries = ["ABC@1.0.0", "Abc"];
        Assert.False(DisabledList.Disables(entries, "abc", "1.0.0"));
        Assert.False(DisabledList.Mentions(entries, "abc"));
    }

    [Fact]
    public void NullEntriesAreIgnored()
    {
        List<string> entries = [null!, "abc@1.0.0"];
        Assert.True(DisabledList.Disables(entries, "abc", "1.0.0"));
        Assert.True(DisabledList.Enable(entries, "abc"));
        Assert.Equal([null!], entries);
    }

    [Fact]
    public void ApplySavesOnceOnlyAfterAChange()
    {
        var saves = 0;
        List<string>? live = null;
        bool? Edit(Func<List<string>, bool> edit) =>
            DisabledList.Apply(() => true, () => live, list => { live = list; saves++; }, edit);

        Assert.True(Edit(list => DisabledList.Disable(list, "abc", "1.0.0")));
        Assert.Equal(["abc@1.0.0"], live);
        Assert.False(Edit(list => DisabledList.Disable(list, "abc", "1.0.0")));
        Assert.Equal(1, saves);
    }

    [Fact]
    public void ApplyChecksAccessBeforeReading()
    {
        var read = false;
        Assert.Null(DisabledList.Apply(() => false, () => { read = true; return []; }, _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException()));
        Assert.False(read);
    }

    [Theory]
    [InlineData(DisabledList.EditBusy, "The server was busy, so nothing was changed. Try again.")]
    [InlineData(DisabledList.PermissionBusy, "The server didn’t confirm permission in time.")]
    public async Task AWaitThatGivesUpReportsItsCallersMessage(string busy, string expected)
    {
        var queued = new List<Action>();
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            DisabledList.OnGameThread(queued.Add, () => true, TimeSpan.FromMilliseconds(10), busy));
        Assert.Equal(expected, error.Message);
    }
}
