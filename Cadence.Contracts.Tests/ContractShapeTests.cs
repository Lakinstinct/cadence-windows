using System.Reflection;
using System.Text.Json;
using Cadence.Contracts;
using Xunit;

namespace Cadence.Contracts.Tests;

/// <summary>
/// The contract is the one thing both halves bind to, so its shape is tested rather than trusted: a closed set that
/// drifts, a call that disappears, or a DTO that cannot be serialised is caught here, on any machine, before either the
/// bridge or a screen is written.
/// </summary>
public class ContractShapeTests
{
    [Fact]
    public void DayStates_AreTheTwentyThreeOfTheSpec_InRankOrder()
    {
        var expected = new[]
        {
            DayState.StoreProblem, DayState.Paused, DayState.Sealed, DayState.EditedAfterWrapUp,
            DayState.YesterdayOpen, DayState.ClosedUnsealed, DayState.Leave, DayState.Sick, DayState.Holiday,
            DayState.Weekend, DayState.FirstRun, DayState.FirstSync, DayState.Learning, DayState.SourceBehind,
            DayState.OnCall, DayState.WrapUpDue, DayState.NothingLogged, DayState.PlanSettled, DayState.Morning,
            DayState.Planned, DayState.InRhythm, DayState.MoreThanUsual, DayState.FewerThanUsual,
        };
        Assert.Equal(expected, Enum.GetValues<DayState>());
        Assert.Equal(23, Enum.GetValues<DayState>().Length);
    }

    [Fact]
    public void ErrorKinds_AreTheEightFailureCards()
    {
        Assert.Equal(8, Enum.GetValues<CadenceErrorKind>().Length);
        Assert.Equal(
            new[] { "Missing", "Busy", "NewerSchema", "Denied", "DiskFull", "Corrupt", "Invalid", "Other" },
            Enum.GetNames<CadenceErrorKind>());
    }

    [Fact]
    public void Insights_AreNineChapters_InTheOrderTheyAreShown()
    {
        Assert.Equal(
            new[] { "Plan", "Streak", "Consistency", "Delivery", "Reviews", "Beyond", "Slipped", "DayShape", "Ai" },
            Enum.GetNames<InsightsChapter>());
        Assert.Equal(9, Enum.GetValues<ChartKind>().Length);
    }

    [Fact]
    public void EveryCallCarriesAnId()
    {
        var requestTypes = typeof(CadenceRequest).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(CadenceRequest)) && !t.IsAbstract)
            .ToList();
        Assert.NotEmpty(requestTypes);
        foreach (var type in requestTypes)
        {
            var withId = type.GetConstructors().Any(c => c.GetParameters().FirstOrDefault()?.ParameterType == typeof(string));
            Assert.True(withId, $"{type.Name} has no constructor taking the request id first");
            var idProperty = type.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(idProperty);
            Assert.Equal(typeof(string), idProperty!.PropertyType);
        }
    }

    [Fact]
    public void TheBridgeSurfaceIsFixed()
    {
        var methods = typeof(ICadenceBridge).GetMethods();
        // One Cancel, one change stream, and the calls. A new call must be a deliberate edit of this number: this went
        // from 53 to 54 when Recap's hub was added, because the hub is one call to the core rather than five, and a
        // deliberate edit is exactly what this pin is for. 54 to 56 when F-064's export and deletion were added, both of
        // which are one call each.
        Assert.Equal(56, methods.Length);
        Assert.Contains(methods, m => m.Name == nameof(ICadenceBridge.Cancel) && m.GetParameters().Length == 1);
        Assert.Contains(methods, m => m.Name == nameof(ICadenceBridge.WatchChangesAsync));
        // No call returns a bare task, and none returns a DTO without the result wrapper. The change stream is the one
        // exception: it is an enumerable of events, it never throws, and a broken store simply ends it, with the day's
        // own read reporting why.
        foreach (var method in methods.Where(m => m.ReturnType.IsGenericType && m.Name != nameof(ICadenceBridge.WatchChangesAsync)))
        {
            var inner = method.ReturnType.GetGenericArguments()[0];
            Assert.True(
                inner.IsGenericType && inner.GetGenericTypeDefinition() == typeof(CadenceResult<>),
                $"{method.Name} returns {inner.Name}, not a CadenceResult");
        }
    }

    [Fact]
    public void AFailureIsNeverAnExceptionAndNeverANullPayload()
    {
        var failed = CadenceResult<int>.Fail(CadenceError.Timeout(CadenceCalls.ProofExport));
        Assert.False(failed.IsOk);
        Assert.Equal(0, failed.Value);
        Assert.Equal(CadenceErrorKind.Busy, failed.Error!.Kind);
        Assert.Contains("timeout: proof.export", failed.Error.Detail);
        Assert.Throws<InvalidOperationException>(() => failed.ValueOrThrow());

        var ok = CadenceResult<int>.Ok(7);
        Assert.True(ok.IsOk);
        Assert.Null(ok.Error);
        Assert.Equal(7, ok.ValueOrThrow());
        Assert.Equal("7", ok.Map(v => v.ToString()).Value);
    }

    [Fact]
    public void Timeouts_AreTheTwoTheContractNames()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), CadenceTimeouts.Default);
        Assert.Equal(TimeSpan.FromSeconds(60), CadenceTimeouts.Long);
    }

    [Fact]
    public void ADayRoundTripsThroughJson_WithItsStoryAndContext()
    {
        var day = new DayStateDto(
            new DateOnly(2026, 10, 29),
            DayKind.Workday,
            null,
            new OnCallRangeDto(DateTimeOffset.Parse("2026-10-29T00:00:00+05:30"), DateTimeOffset.Parse("2026-10-30T00:00:00+05:30")),
            DateTimeOffset.Parse("2026-10-29T09:41:00+05:30"),
            null,
            new[]
            {
                new PlanTaskDto("t1", new DateOnly(2026, 10, 29), 0, "Ship the retry budget", Origin.SelfReported, TaskStatus.Open),
            },
            new DayRingDto(1, 0, 0, 0, new[] { TaskStatus.Open }),
            new StreakDto(19, new DateOnly(2026, 10, 28)),
            new DayStoryDto(DayState.InRhythm, "coral", "Right in your rhythm.", "8 items logged.", "2 of 5 planned done, 8 items logged"),
            new DayContextDto(
                Array.Empty<EntryDto>(),
                Array.Empty<PresenceSpanDto>(),
                new GenAiDayDto(4, null, "claude-code"),
                new RhythmDto(20, 5, 9, 6, 8),
                Array.Empty<FindingDto>(),
                DateTimeOffset.Parse("2026-10-29T09:41:00+05:30"),
                null,
                new WeekSealsDto(new[] { new DateOnly(2026, 10, 26) }, new DateOnly(2026, 10, 26), 5, 1),
                0));

        var json = JsonSerializer.Serialize(day);
        var back = JsonSerializer.Deserialize<DayStateDto>(json);

        Assert.NotNull(back);
        // The same document comes back, which is what the bridge, a log line and the snapshot harness need.
        Assert.Equal(json, JsonSerializer.Serialize(back));
        Assert.Equal(new DateOnly(2026, 10, 29), back!.Date);
        Assert.Equal(DayState.InRhythm, back.Story.State);
        Assert.Equal(19, back.Streak!.SealedWorkdays);
        Assert.Single(back.Tasks);
        Assert.Equal("Ship the retry budget", back.Tasks[0].Title);
        Assert.Equal(6, back.Context!.Rhythm!.UsualByNowLow);
    }

    [Fact]
    public void CollectionsCompareByReference_SoAViewModelTreatsEveryDtoAsNew()
    {
        // A record with a collection compares that collection by reference, so two equal-looking days are not equal. This
        // is deliberate: with a coalesced change stream there is no need to diff, and a view model that assumed value
        // equality would silently skip a redraw. The test exists so nobody relies on the opposite.
        var a = new DayRingDto(1, 0, 0, 0, new[] { TaskStatus.Open });
        var b = new DayRingDto(1, 0, 0, 0, new[] { TaskStatus.Open });
        Assert.NotEqual(a, b);
        Assert.Equal(a with { Beads = a.Beads }, a);
    }

    [Fact]
    public void AChangeEventCarriesItsSequence()
    {
        var json = JsonSerializer.Serialize(new ChangeEvent(ChangeType.StoreChanged, 42, DateTimeOffset.Parse("2026-10-29T18:12:00+05:30")));
        var back = JsonSerializer.Deserialize<ChangeEvent>(json);
        Assert.Equal(42, back!.Seq);
        Assert.Equal(ChangeType.StoreChanged, back.Type);
    }
}
