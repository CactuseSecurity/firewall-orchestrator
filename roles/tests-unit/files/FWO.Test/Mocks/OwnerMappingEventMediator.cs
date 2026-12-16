using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Outcome a <see cref="OwnerMappingEventMediator"/> reports for a published rule owner mapping request.
    /// </summary>
    internal enum MediatorOutcome
    {
        Success,
        Failure,
        Exception,
        Pending
    }

    /// <summary>
    /// Event mediator completing a published rule owner mapping request with a configured outcome instead of
    /// running the mapping, and recording the subscribed handler and the unsubscriptions.
    /// </summary>
    internal sealed class OwnerMappingEventMediator : IEventMediator
    {
        public MediatorOutcome Outcome { get; set; } = MediatorOutcome.Success;
        public Action<UpdateRuleOwnerMappingEvent>? Handler { get; private set; }
        public UpdateRuleOwnerMappingEventArgs? LastArgs { get; private set; }
        public int PublishCount { get; private set; }
        public List<string> UnsubscribedNames { get; } = [];

        /// <summary>
        /// Records the handler when it handles rule owner mapping events; other subscriptions are ignored.
        /// </summary>
        public void Subscribe<TEvent>(string name, Action<TEvent> handler) where TEvent : class, IEvent
        {
            // subscriptions to other event types must not discard the recorded owner mapping handler
            if (handler is Action<UpdateRuleOwnerMappingEvent> ownerMappingHandler)
            {
                Handler = ownerMappingHandler;
            }
        }

        /// <summary>
        /// Counts the publication and, for a rule owner mapping event, records its arguments and completes its
        /// request with the configured <see cref="Outcome"/> instead of running the mapping.
        /// </summary>
        public void Publish<TEvent>(string name, TEvent @event) where TEvent : class, IEvent
        {
            PublishCount++;
            if (@event is not UpdateRuleOwnerMappingEvent ownerMappingEvent)
            {
                return;
            }
            LastArgs = ownerMappingEvent.EventArgs;
            TaskCompletionSource<bool>? completion = LastArgs.Completion;
            switch (Outcome)
            {
                case MediatorOutcome.Success:
                    completion?.SetResult(true);
                    break;
                case MediatorOutcome.Failure:
                    completion?.SetResult(false);
                    break;
                case MediatorOutcome.Exception:
                    completion?.SetException(new InvalidOperationException("rebuild failed"));
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// Records the name of the removed subscription and reports it as removed.
        /// </summary>
        public bool Unsubscribe<TEvent>(string name) where TEvent : class, IEvent
        {
            UnsubscribedNames.Add(name);
            return true;
        }
    }
}
