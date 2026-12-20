using VoltManager.WindowsHarness;

namespace VoltManager.Tests;

public sealed class RestoreSequenceTests
{
    private readonly object _oldView = new(), _oldCore = new(), _view = new(), _core = new();
    private RestoreSequence Start(bool legacy)
    {
        var row = new RestoreSequence(_oldView, _oldCore, legacy);
        row.Observe("disposed", _oldView, null);
        row.Close(true);
        row.Start();
        return row;
    }
    private void Enter(RestoreSequence row, bool legacy)
    {
        row.Observe("mapped", null, null);
        row.Observe(legacy ? "legacy" : "modern", null, null);
        row.Observe(legacy ? "no-request" : "hard-request", null, null);
        row.Observe("created", _view, null);
        row.Observe("wired", _view, _core);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void EitherActualRequestKindCanEstablishTheSameOwnershipWithoutAnyReadyMarker(bool legacy)
    {
        var row = Start(legacy);
        Enter(row, legacy);
        Assert.True(row.Started && row.Disposed && row.HardClosed && row.SingleMappedEntry && row.Ordered);
        Assert.Equal(legacy ? "legacy" : "modern", row.SelectedPath);
        Assert.True(row.OneOwnedReplacement && row.Owns(_view, _core));
        Assert.False(row.Owns(_view, _oldCore));
    }

    [Theory, InlineData("mapped"), InlineData("legacy"), InlineData("no-request"), InlineData("created"), InlineData("wired")]
    public void RepeatedInputPathOrReplacementNeverProducesUsabilityEvidence(string duplicate)
    {
        var row = Start(true);
        Enter(row, true);
        row.Observe(duplicate, _view, _core);
        Assert.NotNull(row.Error);
        Assert.False(row.Ordered);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void WrongActualCoordinatorRequestRejectsTheRowEvenIfTheChosenBranchLookedRight(bool legacy)
    {
        var row = Start(legacy);
        row.Observe("mapped", null, null);
        row.Observe(legacy ? "legacy" : "modern", null, null);
        row.Observe(legacy ? "hard-request" : "no-request", null, null);
        row.Observe("created", _view, null);
        row.Observe("wired", _view, _core);
        Assert.False(row.Ordered);
        Assert.NotNull(row.Error);
    }

    [Theory, InlineData("old-view"), InlineData("old-core"), InlineData("wrong-view"), InlineData("wrong-owner")]
    public void TheFirstNewCoreMustBelongToTheFirstNewControlAndOriginalOwner(string caseName)
    {
        var row = Start(true);
        row.Observe("mapped", null, null);
        row.Observe("legacy", null, null);
        row.Observe("no-request", null, null);
        row.Observe("created", caseName == "old-view" ? _oldView : _view, null);
        row.Observe("wired", caseName == "wrong-view" ? new object() : _view,
            caseName == "old-core" ? _oldCore : _core, caseName != "wrong-owner");
        Assert.False(row.Ordered);
        Assert.NotNull(row.Error);
    }

    [Theory, InlineData(false, true), InlineData(true, false)]
    public void AnUnprovenDisposalOrVisibleUnrevokedGenerationMustNotStartAnEntry(bool disposed, bool revoked)
    {
        var row = new RestoreSequence(_oldView, _oldCore, false);
        if (disposed) row.Observe("disposed", _oldView, null);
        row.Close(revoked);
        row.Start();
        Assert.False(row.Started || row.HardClosed || row.Ordered);
        Assert.NotNull(row.Error);
    }
}
