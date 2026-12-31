namespace FWO.Services.RulePositioning;

/// <summary>
/// Context of one logical workflow operation that calculates rule positions, e.g. one promotion that creates several
/// implementation tasks, or one retry run of a ticket. It gives all calculations of the operation one common time
/// limit and lets them share reads and results, so that the same rulebase graph is neither read nor evaluated twice.
/// </summary>
/// <remarks>
/// Shared work runs to its end even if the caller that started it stops waiting, because the API queries cannot be
/// cancelled yet (#6058). A later caller of the same operation then joins the running work instead of starting it again.
/// Work that failed or was cancelled itself is dropped, so a later caller starts it anew.
/// </remarks>
public static class RulePositioningOperationScope
{
    /// <summary>Operation-local state.</summary>
    private static readonly AsyncLocal<OperationState?> kCurrent = new();

    /// <summary>Whether a scope is active for the current flow.</summary>
    public static bool IsActive => kCurrent.Value != null;

    /// <summary>
    /// Begins or joins an operation scope. Nested workflow actions share the outermost scope.
    /// </summary>
    /// <returns>The lease that ends the scope when the outermost lease is disposed.</returns>
    public static IDisposable Begin()
    {
        OperationState state = kCurrent.Value ?? new OperationState();
        kCurrent.Value = state;
        state.Depth++;
        return new ScopeLease(state);
    }

    /// <summary>
    /// Returns the token that is cancelled when the positioning time of the operation is used up. The time limit starts
    /// with the first call; later calls of the same operation get the same token, whatever limit they pass.
    /// </summary>
    /// <param name="timeLimit">Time the whole operation may spend on rule positioning.</param>
    /// <exception cref="InvalidOperationException">No scope is active.</exception>
    public static CancellationToken GetDeadline(TimeSpan timeLimit)
    {
        OperationState state = kCurrent.Value
            ?? throw new InvalidOperationException("The rule positioning time limit requires an active operation scope.");
        lock (state)
        {
            if (state.Deadline == null)
            {
                state.Deadline = new CancellationTokenSource(timeLimit);
            }
            return state.Deadline.Token;
        }
    }

    /// <summary>
    /// Runs work once per key and operation and lets every caller of the operation wait for the same result.
    /// </summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="key">Value-equal key of the work, e.g. a tuple of a kind name and identifiers.</param>
    /// <param name="work">The work. Inside a scope it gets no cancellation, as it is shared; outside it gets the caller's token.</param>
    /// <param name="cancellationToken">Stops the caller's wait, not the shared work.</param>
    public static async Task<T> ShareAsync<T>(object key, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();
        OperationState? state = kCurrent.Value;
        if (state == null)
        {
            return await work(cancellationToken).WaitAsync(cancellationToken);
        }

        Task<object?> sharedWork;
        lock (state.SharedWork)
        {
            if (!state.SharedWork.TryGetValue(key, out sharedWork!))
            {
                sharedWork = RunBoxedAsync(work);
                state.SharedWork[key] = sharedWork;
            }
        }

        try
        {
            return (T)(await sharedWork.WaitAsync(cancellationToken))!;
        }
        catch when (sharedWork.IsFaulted || sharedWork.IsCanceled)
        {
            DropFailedWork(state, key, sharedWork);
            throw;
        }
    }

    /// <summary>Starts the shared work without a cancellation token and boxes its result.</summary>
    private static async Task<object?> RunBoxedAsync<T>(Func<CancellationToken, Task<T>> work)
    {
        return await work(CancellationToken.None);
    }

    /// <summary>Removes failed work so that a later caller of the operation starts it again.</summary>
    private static void DropFailedWork(OperationState state, object key, Task<object?> failedWork)
    {
        lock (state.SharedWork)
        {
            if (state.SharedWork.TryGetValue(key, out Task<object?>? cached) && ReferenceEquals(cached, failedWork))
            {
                state.SharedWork.Remove(key);
            }
        }
    }

    /// <summary>Mutable operation-local state shared by nested leases.</summary>
    private sealed class OperationState
    {
        /// <summary>Gets or sets the nesting depth of the scope.</summary>
        internal int Depth { get; set; }

        /// <summary>Gets or sets the time limit of the operation, started by the first positioning call.</summary>
        internal CancellationTokenSource? Deadline { get; set; }

        /// <summary>Gets the shared work by key.</summary>
        internal Dictionary<object, Task<object?>> SharedWork { get; } = [];
    }

    /// <summary>Releases one nested lease of the scope.</summary>
    private sealed class ScopeLease(OperationState state) : IDisposable
    {
        private bool disposed;

        /// <inheritdoc />
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            state.Depth--;
            if (state.Depth == 0 && ReferenceEquals(kCurrent.Value, state))
            {
                kCurrent.Value = null;
                state.Deadline?.Dispose();
            }
        }
    }
}
