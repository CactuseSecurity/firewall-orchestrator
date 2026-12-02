using FWO.Ai.Client;
using FWO.Ai.Client.ReasonChecks;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data.Ai;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Texts, styles and availability of the AI reason check (<c>AiReasonCheck</c> component): verdict badges, the answer
    /// as shown below them and the messages shown when a check cannot be done.
    /// </summary>
    public static class AiReasonCheckDisplay
    {
        /// <summary>Text key of the button starting the check.</summary>
        public const string kCheckButtonTextKey = "ai_check_reason";

        /// <summary>Text key shown while the check is running.</summary>
        public const string kRunningTextKey = "ai_checking";

        /// <summary>Text key of the disclaimer below the answer.</summary>
        public const string kDisclaimerTextKey = "U9048";

        /// <summary>Text key of the message for a blank or too long reason.</summary>
        public const string kInvalidReasonTextKey = "E9032";

        /// <summary>Text key of the message for a run waiting for the approval of a tool call.</summary>
        public const string kInterruptedTextKey = "E9033";

        /// <summary>Text key of the message for a run that ended without an answer.</summary>
        public const string kFailedTextKey = "E9034";

        /// <summary>Text key of the message for a session without a valid access token.</summary>
        public const string kUnauthorizedTextKey = "E9035";

        /// <summary>Text key of the message for too many runs, if the time to wait is known.</summary>
        public const string kRateLimitedRetryTextKey = "E9038";

        /// <summary>Css classes of an alert about a problem the user can solve or wait for.</summary>
        public const string kWarningAlertClass = "alert alert-warning";

        /// <summary>Css classes of an alert about a failure of the AI assistant.</summary>
        public const string kErrorAlertClass = "alert alert-danger";

        private const string kMaxLengthPlaceholder = "@@MAX_LENGTH@@";
        private const string kSecondsPlaceholder = "@@SECONDS@@";
        private const string kUnknownVerdictTextKey = "ai_verdict_unknown";
        private const string kUnknownVerdictClass = "bg-secondary";

        private static readonly Dictionary<ReasonVerdict, string> kVerdictTextKeys = new()
        {
            { ReasonVerdict.Genuine, "ai_verdict_genuine" },
            { ReasonVerdict.Insufficient, "ai_verdict_insufficient" },
            { ReasonVerdict.NotGenuine, "ai_verdict_not_genuine" },
            { ReasonVerdict.Unknown, kUnknownVerdictTextKey }
        };

        private static readonly Dictionary<ReasonVerdict, string> kVerdictClasses = new()
        {
            { ReasonVerdict.Genuine, "bg-success" },
            { ReasonVerdict.Insufficient, "bg-warning text-dark" },
            { ReasonVerdict.NotGenuine, "bg-danger" },
            { ReasonVerdict.Unknown, kUnknownVerdictClass }
        };

        private static readonly Dictionary<AgentClientFailure, string> kFailureTextKeys = new()
        {
            { AgentClientFailure.Unauthorized, kUnauthorizedTextKey },
            { AgentClientFailure.Forbidden, "E9036" },
            { AgentClientFailure.RateLimited, "E9037" },
            { AgentClientFailure.RequestTooLarge, "E9040" },
            { AgentClientFailure.Unavailable, "E9041" },
            { AgentClientFailure.ServerError, "E9042" },
            { AgentClientFailure.Timeout, "E9043" },
            { AgentClientFailure.ProtocolError, "E9044" }
        };

        /// <summary>
        /// Text keys of the error codes the harness sends in the RUN_ERROR of a run that failed for a known reason; any
        /// other failed run shows <see cref="kFailedTextKey"/>.
        /// </summary>
        private static readonly Dictionary<string, string> kRunErrorTextKeys = new()
        {
            { AiRunErrorCodes.kProviderAnswerInvalid, "E9045" }
        };

        /// <summary>
        /// Failures the user can solve or wait for; all others are failures of the AI assistant or its installation.
        /// </summary>
        private static readonly HashSet<AgentClientFailure> kUserSolvableFailures =
        [
            AgentClientFailure.Unauthorized,
            AgentClientFailure.Forbidden,
            AgentClientFailure.RateLimited,
            AgentClientFailure.RequestTooLarge
        ];

        /// <summary>
        /// Returns whether the reason check is offered: it is switched on in the AI settings, allowed there for one of
        /// the roles of the user, and an AI provider is configured. The AI harness refuses runs of the reason check while
        /// it is switched off or not allowed for the roles of the user, whatever the UI shows.
        /// </summary>
        /// <param name="userConfig">Config of the user, holding the global AI settings and the roles of the user</param>
        public static bool IsAvailable(UserConfig userConfig)
        {
            return userConfig.MayUseAiReasonCheck(userConfig.User.Roles) && userConfig.AiProvider != AiProvider.None;
        }

        /// <summary>
        /// Returns the verdict shown as badge above the answer: the verdict of the completed answer, see
        /// <see cref="ReasonVerdictParser.Parse"/>; while the answer is streamed, the verdict of its verdict line as soon as
        /// its first line is complete, else null, so that no badge is shown yet.
        /// </summary>
        /// <param name="answer">Answer received so far</param>
        /// <param name="completed">Whether the run has completed</param>
        public static ReasonVerdict? ShownVerdict(string answer, bool completed)
        {
            if (completed)
            {
                return ReasonVerdictParser.Parse(answer);
            }
            ReasonVerdict lineVerdict = IsFirstLineComplete(answer) ? ReasonVerdictParser.ParseVerdictLine(answer) : ReasonVerdict.Unknown;
            return lineVerdict == ReasonVerdict.Unknown ? null : lineVerdict;
        }

        /// <summary>
        /// Returns the answer as shown below the badge: without its verdict line, which the model writes in English
        /// whatever the language of the answer, while the badge shows the verdict in the language of the user. While the
        /// answer is streamed, its first line is held back until it is complete, so that the verdict line does not show
        /// up while it is being written.
        /// </summary>
        /// <param name="answer">Answer received so far</param>
        /// <param name="completed">Whether the run has completed</param>
        public static string ShownAnswer(string answer, bool completed)
        {
            if (!completed && !IsFirstLineComplete(answer))
            {
                return "";
            }
            return ReasonVerdictParser.RemoveVerdictLine(answer);
        }

        /// <summary>
        /// Tells whether the first line of the answer that is not blank has ended with a line break.
        /// </summary>
        private static bool IsFirstLineComplete(string answer)
        {
            return answer.AsSpan().TrimStart().Contains('\n');
        }

        /// <summary>
        /// Returns the text key of the label of a verdict.
        /// </summary>
        /// <param name="verdict">Verdict of the answer</param>
        public static string VerdictTextKey(ReasonVerdict verdict)
        {
            return kVerdictTextKeys.GetValueOrDefault(verdict, kUnknownVerdictTextKey);
        }

        /// <summary>
        /// Returns the css classes of the badge of a verdict.
        /// </summary>
        /// <param name="verdict">Verdict of the answer</param>
        public static string VerdictCssClass(ReasonVerdict verdict)
        {
            return kVerdictClasses.GetValueOrDefault(verdict, kUnknownVerdictClass);
        }

        /// <summary>
        /// Returns the text key of the message of a failure.
        /// </summary>
        /// <param name="failure">Why the run could not be done</param>
        public static string FailureTextKey(AgentClientFailure failure)
        {
            return kFailureTextKeys.GetValueOrDefault(failure, kFailedTextKey);
        }

        /// <summary>
        /// Returns the text key of the message of a run the harness ended with RUN_ERROR: the message of its error code if
        /// the harness sent a known one (see <see cref="AiRunErrorCodes"/>), else <see cref="kFailedTextKey"/>.
        /// </summary>
        /// <param name="errorCode">Error code of the RUN_ERROR; null if it has none</param>
        public static string RunErrorTextKey(string? errorCode)
        {
            if (errorCode != null && kRunErrorTextKeys.TryGetValue(errorCode, out string? textKey))
            {
                return textKey;
            }
            return kFailedTextKey;
        }

        /// <summary>
        /// Returns whether the user can solve or wait for a failure, which is shown as warning rather than as error.
        /// </summary>
        /// <param name="failure">Why the run could not be done</param>
        public static bool IsUserSolvable(AgentClientFailure failure)
        {
            return kUserSolvableFailures.Contains(failure);
        }

        /// <summary>
        /// Returns the localized message of a failed run, naming the seconds to wait if the AI assistant sent them.
        /// </summary>
        /// <param name="userConfig">Config of the user, for the texts</param>
        /// <param name="exception">The failure of the run</param>
        public static string FailureMessage(UserConfig userConfig, AgentClientException exception)
        {
            if (exception.Failure == AgentClientFailure.RateLimited && exception.RetryAfter is TimeSpan retryAfter)
            {
                int seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
                return userConfig.GetText(kRateLimitedRetryTextKey).Replace(kSecondsPlaceholder, seconds.ToString());
            }
            return userConfig.GetText(FailureTextKey(exception.Failure));
        }

        /// <summary>
        /// Returns the localized message for a reason that is blank or longer than allowed.
        /// </summary>
        /// <param name="userConfig">Config of the user, for the texts</param>
        public static string InvalidReasonMessage(UserConfig userConfig)
        {
            return userConfig.GetText(kInvalidReasonTextKey).Replace(kMaxLengthPlaceholder, ReasonCheckLimits.kMaxReasonLength.ToString());
        }
    }
}
