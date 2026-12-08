using FWO.Logging;

namespace FWO.Api.Client
{
    public abstract class ApiConnection : IDisposable
    {
        // 0 until the first call of Dispose, then 1; an int so that Interlocked can set it atomically
        private int disposed;

        public event EventHandler<string>? OnAuthHeaderChanged;
        public event EventHandler<string>? OnExecutionModeChanged;

        public Basics.Interfaces.ILogger Logger = new Logger();

        protected List<ApiSubscription> subscriptions = [];
        protected readonly object subscriptionsLock = new();

        protected void InvokeOnAuthHeaderChanged(object? sender, string newAuthHeader)
        {
            OnAuthHeaderChanged?.Invoke(sender, newAuthHeader);
        }

        protected void InvokeOnExecutionModeChanged(object? sender, string executionMode)
        {
            OnExecutionModeChanged?.Invoke(sender, executionMode);
        }

        public abstract void SetAuthHeader(string jwt);

        public abstract Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct);

        public abstract void SetRole(string role);

        public virtual void SetExecutionMode(System.Security.Claims.ClaimsPrincipal user, string role) { }

        public virtual string GetExecutionMode()
        {
            return "";
        }

        public virtual string GetActRole()
        {
            return "";
        }

        public virtual void SetAmbientRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) { }

        /// <summary>
        /// Chooses the role to use when a request does not set one explicitly, from the roles the provider
        /// accepts at the time of each request.
        /// </summary>
        /// <param name="user">The authenticated user and their roles.</param>
        /// <param name="targetRoleListProvider">Returns the roles accepted for the current context, e.g. the current page.</param>
        public virtual void SetAmbientRoleProvider(System.Security.Claims.ClaimsPrincipal user, Func<List<string>> targetRoleListProvider) { }

        public abstract void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList);

        public abstract void SwitchBack();

        public async Task RunWithRole(string role, Func<Task> action)
        {
            SetRole(role);
            try
            {
                await action();
            }
            finally
            {
                SwitchBack();
            }
        }

        public async Task<TResult> RunWithRole<TResult>(string role, Func<Task<TResult>> action)
        {
            SetRole(role);
            try
            {
                return await action();
            }
            finally
            {
                SwitchBack();
            }
        }

        public async Task RunWithBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList, Func<Task> action)
        {
            SetBestRole(user, targetRoleList);
            try
            {
                await action();
            }
            finally
            {
                SwitchBack();
            }
        }

        public async Task<TResult> RunWithBestRole<TResult>(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList, Func<Task<TResult>> action)
        {
            SetBestRole(user, targetRoleList);
            try
            {
                return await action();
            }
            finally
            {
                SwitchBack();
            }
        }

        /// <summary>
        /// Sends an API call and returns the deserialized result or throws on errors.
        /// </summary>
        public abstract Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null);

        /// <summary>
        /// Sends an API call and returns a non-throwing response wrapper containing data or errors.
        /// </summary>
        public abstract Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null);

        public abstract GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler,
            GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null);

        /// <summary>
        /// Releases the resources of the connection on the first call and does nothing on later calls, also when
        /// called concurrently. Derived connections release their resources in <see cref="DisposeResources"/>, not in an override of this method.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>, false when called from the finalizer.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            DisposeResources(disposing);
        }

        /// <summary>
        /// Releases the resources of the derived connection. Called at most once per instance.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>, false when called from the finalizer.</param>
        protected abstract void DisposeResources(bool disposing);

        public abstract void DisposeSubscriptions<T>();

        ~ApiConnection()
        {
            Dispose(false);
        }

        /// <summary>
        /// Releases the resources of the connection. Later calls do nothing.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
    }
}
