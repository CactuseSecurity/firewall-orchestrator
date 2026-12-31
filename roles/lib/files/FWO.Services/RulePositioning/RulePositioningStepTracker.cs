using System.Diagnostics;
using FWO.Logging;

namespace FWO.Services.RulePositioning;

/// <summary>
/// Records which step one rule positioning calculation is in and how long its steps take, so that a timeout names the
/// step that was running. Each calculation starts its own tracker; the steps of the calculation flow to it.
/// </summary>
public sealed class RulePositioningStepTracker
{
    /// <summary>Name of the step before the first named step.</summary>
    public const string kStartStep = "start";

    private const string kLogTitle = "Rule positioning";
    private static readonly AsyncLocal<RulePositioningStepTracker?> kCurrent = new();
    private static readonly IDisposable kNoStep = new StepLease(null, "", 0);
    private readonly long startTimestamp = Stopwatch.GetTimestamp();
    private readonly string subject;

    /// <summary>Gets the name of the step that runs or ran last.</summary>
    public string CurrentStep { get; private set; } = kStartStep;

    /// <summary>Gets the time since the calculation started.</summary>
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(startTimestamp);

    private RulePositioningStepTracker(string subject)
    {
        this.subject = subject;
    }

    /// <summary>
    /// Starts the tracker of a calculation for the current flow. Called from the async method of the calculation, so the
    /// tracker ends with it.
    /// </summary>
    /// <param name="subject">What is calculated, used in the log, e.g. "implementation task 417".</param>
    public static RulePositioningStepTracker Start(string subject)
    {
        RulePositioningStepTracker tracker = new(subject);
        kCurrent.Value = tracker;
        return tracker;
    }

    /// <summary>
    /// Enters a named step of the current calculation; disposing the result ends it and logs its duration. Without a
    /// started tracker this does nothing.
    /// </summary>
    /// <param name="name">Name of the step, e.g. "graph read".</param>
    public static IDisposable Step(string name)
    {
        RulePositioningStepTracker? tracker = kCurrent.Value;
        if (tracker == null)
        {
            return kNoStep;
        }
        tracker.CurrentStep = name;
        return new StepLease(tracker, name, Stopwatch.GetTimestamp());
    }

    /// <summary>Ends one step and logs its duration.</summary>
    private sealed class StepLease(RulePositioningStepTracker? tracker, string name, long stepStart) : IDisposable
    {
        private bool disposed;

        /// <inheritdoc />
        public void Dispose()
        {
            if (disposed || tracker == null)
            {
                return;
            }
            disposed = true;
            TimeSpan duration = Stopwatch.GetElapsedTime(stepStart);
            Log.WriteDebug(kLogTitle, $"{tracker.subject}: step '{name}' took {duration.TotalMilliseconds:F0} ms.");
        }
    }
}
