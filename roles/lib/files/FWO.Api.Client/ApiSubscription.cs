using GraphQL.Client.Http;

namespace FWO.Api.Client
{
    public abstract class ApiSubscription : IDisposable
    {
        // 0 until the first call of Dispose, then 1; an int so that Interlocked can set it atomically
        private int _disposed;

        protected internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        internal abstract void Rebind(GraphQLHttpClient graphQlClient);

        /// <summary>
        /// Releases the resources of the subscription on the first call and does nothing on later calls, also when
        /// called concurrently. Derived subscriptions release their resources in <see cref="DisposeResources"/>, not in an override of this method.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            DisposeResources(disposing);
        }

        /// <summary>
        /// Releases the resources of the derived subscription. Called at most once per instance.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
        protected abstract void DisposeResources(bool disposing);

        /// <summary>
        /// Releases the resources of the subscription. Later calls do nothing.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
    }
}
