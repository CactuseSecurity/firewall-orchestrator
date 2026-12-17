using FWO.Services.RulePositioning;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class RulePositioningStepTrackerTest
{
    [Test]
    public async Task Step_WithoutTrackerDoesNothing()
    {
        await Task.Run(() =>
        {
            using IDisposable step = RulePositioningStepTracker.Step("graph read");
            step.Dispose();
        });

        Assert.Pass("A step outside a calculation is ignored.");
    }

    [Test]
    public async Task Step_RecordsTheCurrentStepOfTheCalculation()
    {
        RulePositioningStepTracker tracker = await StartAndRunSteps();

        Assert.Multiple(() =>
        {
            Assert.That(tracker.CurrentStep, Is.EqualTo("layer-guard read"));
            Assert.That(tracker.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.Zero));
        });
    }

    [Test]
    public async Task Start_BeginsAtTheStartStepAndEndsWithItsMethod()
    {
        RulePositioningStepTracker tracker = await Task.Run(() => RulePositioningStepTracker.Start("implementation task 1"));
        string? stepAfterCalculation = null;
        await Task.Run(() =>
        {
            using IDisposable step = RulePositioningStepTracker.Step("graph read");
            stepAfterCalculation = tracker.CurrentStep;
        });

        Assert.That(stepAfterCalculation, Is.EqualTo(RulePositioningStepTracker.kStartStep));
    }

    private static async Task<RulePositioningStepTracker> StartAndRunSteps()
    {
        RulePositioningStepTracker tracker = RulePositioningStepTracker.Start("implementation task 1");
        using (RulePositioningStepTracker.Step("graph read"))
        {
            await Task.Yield();
        }
        IDisposable guardStep = RulePositioningStepTracker.Step("layer-guard read");
        guardStep.Dispose();
        guardStep.Dispose();
        return tracker;
    }
}
