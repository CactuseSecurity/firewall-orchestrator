using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics.Enums;
using FWO.Data;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Creates shared GraphQL mutation payloads and persists notifications for UI-side notification editing.
    /// </summary>
    public static class NotificationMutationHelper
    {
        /// <summary>
        /// Persists a new notification and returns the saved copy with the assigned id.
        /// </summary>
        public static async Task<FwoNotification> AddAsync(ApiConnection apiConnection, NotificationClient client, FwoNotification notification)
        {
            object variables = BuildAddVariables(client, notification);
            ReturnIdWrapper response = await apiConnection.SendQueryAsync<ReturnIdWrapper>(NotificationQueries.addNotification, variables);
            return CreatePersistedNotification(client, notification, response.ReturnIds![0].NewId);
        }

        /// <summary>
        /// Persists changes to an existing notification and returns the updated copy.
        /// </summary>
        public static async Task<FwoNotification> UpdateAsync(ApiConnection apiConnection, NotificationClient client, FwoNotification notification)
        {
            object variables = BuildUpdateVariables(notification);
            await apiConnection.SendQueryAsync<ReturnIdWrapper>(NotificationQueries.updateNotification, variables);
            return CreatePersistedNotification(client, notification, notification.Id);
        }

        /// <summary>
        /// Deletes a persisted notification by id.
        /// </summary>
        public static Task DeleteAsync(ApiConnection apiConnection, int notificationId)
        {
            return apiConnection.SendQueryAsync<object>(NotificationQueries.deleteNotification, new { id = notificationId });
        }

        /// <summary>
        /// Builds GraphQL variables for inserting a notification.
        /// </summary>
        private static AddNotificationMutationVariables BuildAddVariables(NotificationClient client, FwoNotification notification)
        {
            return AddNotificationMutationVariables.FromNotification(client, notification);
        }

        /// <summary>
        /// Builds GraphQL variables for updating a notification.
        /// </summary>
        private static UpdateNotificationMutationVariables BuildUpdateVariables(FwoNotification notification)
        {
            return UpdateNotificationMutationVariables.FromNotification(notification);
        }

        /// <summary>
        /// Creates a persisted notification copy with the assigned database id.
        /// </summary>
        private static FwoNotification CreatePersistedNotification(NotificationClient client, FwoNotification notification, int id)
        {
            FwoNotification persistedNotification = Clone(notification);
            persistedNotification.Id = id;
            persistedNotification.NotificationClient = client;
            return persistedNotification;
        }

        /// <summary>
        /// Copies all mutable notification values from source to target while keeping the existing instance.
        /// </summary>
        private static FwoNotification Clone(FwoNotification notification)
        {
            return new FwoNotification
            {
                Id = notification.Id,
                NotificationClient = notification.NotificationClient,
                UserId = notification.UserId,
                OwnerId = notification.OwnerId,
                Channel = notification.Channel,
                Name = notification.Name,
                RecipientTo = notification.RecipientTo,
                EmailAddressTo = notification.EmailAddressTo,
                RecipientCc = notification.RecipientCc,
                EmailAddressCc = notification.EmailAddressCc,
                RecipientBcc = notification.RecipientBcc,
                EmailAddressBcc = notification.EmailAddressBcc,
                EmailSubject = notification.EmailSubject,
                EmailBody = notification.EmailBody,
                ScheduleId = notification.ScheduleId,
                BundleType = notification.BundleType,
                BundleId = notification.BundleId,
                Layout = notification.Layout,
                Deadline = notification.Deadline,
                IntervalBeforeDeadline = notification.IntervalBeforeDeadline,
                OffsetBeforeDeadline = notification.OffsetBeforeDeadline,
                RepeatIntervalAfterDeadline = notification.RepeatIntervalAfterDeadline,
                InitialOffsetAfterDeadline = notification.InitialOffsetAfterDeadline,
                RepeatOffsetAfterDeadline = notification.RepeatOffsetAfterDeadline,
                RepetitionsAfterDeadline = notification.RepetitionsAfterDeadline,
                LastSent = notification.LastSent,
                Logging = notification.Logging,
                Active = notification.Active,
                EmailPriority = notification.EmailPriority
            };
        }

        /// <summary>
        /// Captures the GraphQL mutation variables shared by add and update notification requests.
        /// </summary>
        private record NotificationMutationVariables
        {
            public int? userId { get; init; }

            public string channel { get; init; } = "";

            public string? name { get; init; }

            public string? recipientTo { get; init; }

            public string? emailAddressTo { get; init; }

            public string? recipientCc { get; init; }

            public string? emailAddressCc { get; init; }

            public string? recipientBcc { get; init; }

            public string? emailAddressBcc { get; init; }

            public string? subject { get; init; }

            public string? emailBody { get; init; }

            public int? scheduleId { get; init; }

            public string? bundleType { get; init; }

            public string? bundleId { get; init; }

            public string layout { get; init; } = "";

            public string? deadline { get; init; }

            public int? intervalBeforeDeadline { get; init; }

            public int? offsetBeforeDeadline { get; init; }

            public int? intervalAfterDeadline { get; init; }

            public int? initialOffsetAfterDeadline { get; init; }

            public int? offsetAfterDeadline { get; init; }

            public int? repetitionsAfterDeadline { get; init; }

            public string? logging { get; init; }

            public bool active { get; init; }

            public string emailPriority { get; init; } = nameof(EmailPriority.Normal);

            protected NotificationMutationVariables()
            {
            }

            protected NotificationMutationVariables(NotificationMutationVariables variables)
            {
                userId = variables.userId;
                channel = variables.channel;
                name = variables.name;
                recipientTo = variables.recipientTo;
                emailAddressTo = variables.emailAddressTo;
                recipientCc = variables.recipientCc;
                emailAddressCc = variables.emailAddressCc;
                recipientBcc = variables.recipientBcc;
                emailAddressBcc = variables.emailAddressBcc;
                subject = variables.subject;
                emailBody = variables.emailBody;
                scheduleId = variables.scheduleId;
                bundleType = variables.bundleType;
                bundleId = variables.bundleId;
                layout = variables.layout;
                deadline = variables.deadline;
                intervalBeforeDeadline = variables.intervalBeforeDeadline;
                offsetBeforeDeadline = variables.offsetBeforeDeadline;
                intervalAfterDeadline = variables.intervalAfterDeadline;
                initialOffsetAfterDeadline = variables.initialOffsetAfterDeadline;
                offsetAfterDeadline = variables.offsetAfterDeadline;
                repetitionsAfterDeadline = variables.repetitionsAfterDeadline;
                logging = variables.logging;
                active = variables.active;
                emailPriority = variables.emailPriority;
            }

            public static NotificationMutationVariables Create(FwoNotification notification)
            {
                return new NotificationMutationVariables
                {
                    userId = notification.UserId,
                    channel = notification.Channel.ToString(),
                    name = notification.Name,
                    recipientTo = notification.RecipientTo.ToString(),
                    emailAddressTo = notification.EmailAddressTo,
                    recipientCc = notification.RecipientCc.ToString(),
                    emailAddressCc = notification.EmailAddressCc,
                    recipientBcc = notification.RecipientBcc.ToString(),
                    emailAddressBcc = notification.EmailAddressBcc,
                    subject = notification.EmailSubject,
                    emailBody = notification.EmailBody,
                    scheduleId = notification.ScheduleId,
                    bundleType = notification.BundleType?.ToString(),
                    bundleId = notification.BundleId,
                    layout = notification.Layout.ToString(),
                    deadline = notification.Deadline.ToString(),
                    intervalBeforeDeadline = (int?)notification.IntervalBeforeDeadline,
                    offsetBeforeDeadline = notification.OffsetBeforeDeadline,
                    intervalAfterDeadline = (int?)notification.RepeatIntervalAfterDeadline,
                    initialOffsetAfterDeadline = notification.InitialOffsetAfterDeadline,
                    offsetAfterDeadline = notification.RepeatOffsetAfterDeadline,
                    repetitionsAfterDeadline = notification.RepetitionsAfterDeadline,
                    logging = notification.Logging,
                    active = notification.Active,
                    emailPriority = ToPersistedPriority(notification.EmailPriority)
                };
            }

            /// <summary>
            /// Returns the stored name of a priority; an undefined enum value is sent as Normal,
            /// because the database only accepts the defined priorities.
            /// </summary>
            /// <param name="priority">Priority of the notification.</param>
            /// <returns>Name of the priority to store.</returns>
            private static string ToPersistedPriority(EmailPriority priority)
            {
                return Enum.IsDefined(priority) ? priority.ToString() : nameof(EmailPriority.Normal);
            }
        }

        private sealed record AddNotificationMutationVariables : NotificationMutationVariables
        {
            public string client { get; init; } = "";

            private AddNotificationMutationVariables(NotificationMutationVariables variables, NotificationClient client)
                : base(variables)
            {
                this.client = client.ToString();
            }

            public static AddNotificationMutationVariables FromNotification(NotificationClient client, FwoNotification notification)
            {
                return new AddNotificationMutationVariables(NotificationMutationVariables.Create(notification), client);
            }
        }

        private sealed record UpdateNotificationMutationVariables : NotificationMutationVariables
        {
            public int id { get; init; }

            private UpdateNotificationMutationVariables(NotificationMutationVariables variables, int id)
                : base(variables)
            {
                this.id = id;
            }

            public static UpdateNotificationMutationVariables FromNotification(FwoNotification notification)
            {
                return new UpdateNotificationMutationVariables(NotificationMutationVariables.Create(notification), notification.Id);
            }
        }
    }
}
