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

        public void Subscribe<TEvent>(string name, Action<TEvent> handler) where TEvent : class, IEvent
        {
            // subscriptions to other event types must not discard the recorded owner mapping handler
            if (handler is Action<UpdateRuleOwnerMappingEvent> ownerMappingHandler)
            {
                Handler = ownerMappingHandler;
            }
        }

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

        public bool Unsubscribe<TEvent>(string name) where TEvent : class, IEvent
        {
            UnsubscribedNames.Add(name);
            return true;
        }
    }
}
