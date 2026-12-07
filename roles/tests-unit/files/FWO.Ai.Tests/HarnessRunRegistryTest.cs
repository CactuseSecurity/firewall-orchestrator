using FWO.Ai.Harness.Agent;
using FWO.Ai.Harness.Hosting;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the registry of the runs going on: users stop only their own runs, a run id is used once per user at a time, a
/// run is removed with its registration, and run ids are checked.
/// </summary>
[TestFixture]
[Parallelizable]
internal class HarnessRunRegistryTest
{
    private const string kUserKey = "dn:uid=reporter,ou=users,dc=fworch,dc=internal";
    private const string kOtherUserKey = "dn:uid=modeller,ou=users,dc=fworch,dc=internal";
    private const string kRunId = "run_0123456789abcdef";
    private const string kOtherRunId = "run_fedcba9876543210";
    private const int kLongGraceSeconds = 60;

    private static readonly TimeSpan kLongGrace = TimeSpan.FromSeconds(kLongGraceSeconds);
    private static readonly List<string?> kInvalidRunIds = [null, "", "   ", new string('r', RunRegistry.kMaxRunIdLength + 1), "run\r\nX-Injected: 1"];

    /// <summary>
    /// Verifies that the user of a run can stop it.
    /// </summary>
    [Test]
    public void TryRequestStop_OfOwnRun_StopsIt()
    {
        RunRegistry registry = new();
        using RunStop runStop = new(kLongGrace);
        using IDisposable? registration = registry.TryRegister(kUserKey, kRunId, runStop);

        bool stopped = registry.TryRequestStop(kUserKey, kRunId);

        Assert.That(registration, Is.Not.Null);
        Assert.That(stopped, Is.True);
        Assert.That(runStop.IsStopRequested, Is.True);
    }

    /// <summary>
    /// Verifies that another user cannot stop a run, also with its run id, and that an unknown run id stops nothing.
    /// </summary>
    [Test]
    public void TryRequestStop_OfOtherUsersOrUnknownRun_StopsNothing()
    {
        RunRegistry registry = new();
        using RunStop runStop = new(kLongGrace);
        using IDisposable? registration = registry.TryRegister(kUserKey, kRunId, runStop);

        bool stoppedByOtherUser = registry.TryRequestStop(kOtherUserKey, kRunId);
        bool stoppedUnknownRun = registry.TryRequestStop(kUserKey, kOtherRunId);

        Assert.That(stoppedByOtherUser, Is.False);
        Assert.That(stoppedUnknownRun, Is.False);
        Assert.That(runStop.IsStopRequested, Is.False);
    }

    /// <summary>
    /// Verifies that a user cannot register a second run with the same run id while the first is going on, but another
    /// user can.
    /// </summary>
    [Test]
    public void TryRegister_SameRunIdTwice_RefusesTheSecondOfTheSameUser()
    {
        RunRegistry registry = new();
        using RunStop firstStop = new(kLongGrace);
        using RunStop secondStop = new(kLongGrace);
        using RunStop otherUserStop = new(kLongGrace);
        using IDisposable? first = registry.TryRegister(kUserKey, kRunId, firstStop);

        IDisposable? second = registry.TryRegister(kUserKey, kRunId, secondStop);
        using IDisposable? otherUser = registry.TryRegister(kOtherUserKey, kRunId, otherUserStop);

        Assert.That(second, Is.Null);
        Assert.That(otherUser, Is.Not.Null);
        Assert.That(registry.Count, Is.EqualTo(2));
    }

    /// <summary>
    /// Verifies that disposing the registration removes the run, so that it can no longer be stopped and its run id can
    /// be used again.
    /// </summary>
    [Test]
    public void Registration_Disposed_RemovesTheRun()
    {
        RunRegistry registry = new();
        using RunStop runStop = new(kLongGrace);
        IDisposable? registration = registry.TryRegister(kUserKey, kRunId, runStop);

        registration?.Dispose();
        registration?.Dispose();

        Assert.That(registry.Count, Is.Zero);
        Assert.That(registry.TryRequestStop(kUserKey, kRunId), Is.False);
        using IDisposable? newRegistration = registry.TryRegister(kUserKey, kRunId, runStop);
        Assert.That(newRegistration, Is.Not.Null);
    }

    /// <summary>
    /// Verifies that blank, too long and control character run ids are not valid, and that registering one is refused.
    /// </summary>
    [Test]
    public void IsValidRunId_RefusesBlankTooLongAndControlCharacters()
    {
        RunRegistry registry = new();
        using RunStop runStop = new(kLongGrace);

        Assert.That(RunRegistry.IsValidRunId(kRunId), Is.True);
        Assert.That(RunRegistry.IsValidRunId(new string('r', RunRegistry.kMaxRunIdLength)), Is.True);
        Assert.That(kInvalidRunIds.Select(RunRegistry.IsValidRunId), Is.All.False);
        Assert.Throws<ArgumentException>(() => registry.TryRegister(kUserKey, "", runStop));
        Assert.Throws<ArgumentNullException>(() => registry.TryRegister(null!, kRunId, runStop));
        Assert.Throws<ArgumentNullException>(() => registry.TryRegister(kUserKey, kRunId, null!));
    }
}
