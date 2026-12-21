using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The approaches of one arrival share one set of support answers (RoadStairRuns.StretchAnswers.ForAnArrival): inside the
/// scope every approach is handed the same answers, a scope begun inside another keeps the outer one's, and once it ends each
/// approach has its own again; another thread's approaches never see them.
/// </summary>
public sealed class ArrivalAnswersScopeTests
{
    [Fact]
    public void AnArrivalsApproachesShareOneSetOfAnswersOnItsThreadOnly()
    {
        Assert.NotSame(RoadStairRuns.StretchAnswers.ForAnApproach(), RoadStairRuns.StretchAnswers.ForAnApproach());
        RoadStairRuns.StretchAnswers? shared;
        using (RoadStairRuns.StretchAnswers.ForAnArrival())
        {
            shared = RoadStairRuns.StretchAnswers.ForAnApproach();
            Assert.NotNull(shared);
            Assert.Same(shared, RoadStairRuns.StretchAnswers.ForAnApproach());
            using (RoadStairRuns.StretchAnswers.ForAnArrival())
                Assert.Same(shared, RoadStairRuns.StretchAnswers.ForAnApproach());
            Assert.Same(shared, RoadStairRuns.StretchAnswers.ForAnApproach());
            RoadStairRuns.StretchAnswers? other = null;
            var thread = new System.Threading.Thread(() => other = RoadStairRuns.StretchAnswers.ForAnApproach());
            thread.Start();
            thread.Join();
            Assert.NotSame(shared, other);
        }
        Assert.NotSame(shared, RoadStairRuns.StretchAnswers.ForAnApproach());
    }
}
