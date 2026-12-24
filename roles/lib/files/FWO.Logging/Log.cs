using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Text;
using FWO.Basics;
using FWO.Basics.Interfaces;

namespace FWO.Logging
{
    public static class Log
    {
        /// <summary>
        /// Maximum number of characters of the text of one audit entry. rsyslog cuts messages at 8 KB by default; the limit
        /// leaves room for title, user and DN, and for characters that take two bytes.
        /// </summary>
        public const int kMaxAuditTextLength = 3500;

        private const string lockDirEnvVar = "FWO_LOG_LOCK_DIR";
        private const string defaultLockDir = "/var/fworch/lock";

        private static readonly SemaphoreSlim semaphore = new(1, 1);
        private const long kForcedLockReleaseMilliseconds = 10_000;
        private static readonly Random random = new();

        /// <summary>
        /// Path of the lock file used to coordinate log file swapping with external processes.
        /// The directory can be overridden via the FWO_LOG_LOCK_DIR environment variable
        /// (e.g. on test hosts where /var/fworch/lock does not exist).
        /// </summary>
        public static string LockFilePath { get; } = Path.Combine(
            ResolveLockDir(),
            $"{Assembly.GetEntryAssembly()?.GetName().Name}_log.lock");

        private static string ResolveLockDir()
        {
            string? configuredLockDir = Environment.GetEnvironmentVariable(lockDirEnvVar);
            return string.IsNullOrWhiteSpace(configuredLockDir) ? defaultLockDir : configuredLockDir;
        }

        static Log()
        {
            Task.Factory.StartNew(async () =>
            {
                // log switch - log file locking
                LockFileState lockState = new();

                while (true)
                {
                    try
                    {
                        await HandleLockFile(lockState);
                    }
                    catch (Exception)
                    {
                        // errors of the lock file cannot be logged, as logging itself depends on it - retry
                    }
                    await Task.Delay(1000);
                }
            }, TaskCreationOptions.LongRunning);
        }

        /// <summary>
        /// Reads the lock file once and reacts to the state written by the log swap process.
        /// </summary>
        private static async Task HandleLockFile(LockFileState lockState)
        {
            using FileStream file = await GetFile(LockFilePath);
            using StreamReader reader = new(file);
            string lockFileContent = (await reader.ReadToEndAsync()).Trim();

            // Forcefully release lock after timeout
            if (lockState.OwnedByExternal && lockState.Stopwatch.ElapsedMilliseconds > kForcedLockReleaseMilliseconds)
            {
                using StreamWriter writer = new(file);
                await writer.WriteLineAsync("FORCEFULLY RELEASED");
                lockState.Release();
            }
            // GRANTED - lock was granted by us, request it if not already done (in case of restart with log already granted)
            else if (lockFileContent.EndsWith("GRANTED"))
            {
                lockState.Acquire();
            }
            // REQUESTED - lock was requested by log swap process
            else if (lockFileContent.EndsWith("REQUESTED"))
            {
                lockState.Acquire();
                using StreamWriter writer = new(file);
                await writer.WriteLineAsync("GRANTED");
            }
            // RELEASED - lock was released by log swap process, only release lock if it was formerly requested by us
            else if (lockFileContent.EndsWith("RELEASED") && lockState.OwnedByExternal)
            {
                lockState.Release();
            }
        }

        /// <summary>
        /// Tracks whether the log swap process currently owns the log, and since when.
        /// </summary>
        private sealed class LockFileState
        {
            public bool OwnedByExternal { get; private set; }
            public Stopwatch Stopwatch { get; } = new();

            /// <summary>
            /// Takes the log semaphore for the log swap process, unless it already owns it.
            /// </summary>
            public void Acquire()
            {
                if (!OwnedByExternal)
                {
                    semaphore.Wait();
                    Stopwatch.Restart();
                    OwnedByExternal = true;
                }
            }

            /// <summary>
            /// Gives the log semaphore back.
            /// </summary>
            public void Release()
            {
                Stopwatch.Reset();
                semaphore.Release();
                OwnedByExternal = false;
            }
        }

        private static async Task<FileStream> GetFile(string path)
        {
            while (true)
            {
                try
                {
                    return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception)
                {
                    // errors of the lock file cannot be logged, as logging itself depends on it - retry
                }
                await Task.Delay(random.Next(100));
            }
        }

        [Conditional("DEBUG")]
        public static void WriteDebug(string Title, string Text, [CallerMemberName] string callerName = "", [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            WriteLog("Debug", Title, Text, callerFile, callerLineNumber, ConsoleColor.White);
        }

        public static void WriteInfo(string Title, string Text, [CallerMemberName] string callerName = "", [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            WriteLog("Info", Title, Text, callerFile, callerLineNumber, ConsoleColor.Cyan);
        }

        public static void WriteWarning(string Title, string Text, [CallerMemberName] string callerName = "", [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            WriteLog("Warning", Title, Text, callerFile, callerLineNumber, ConsoleColor.DarkYellow);
        }

        public static void WriteError(string Title, string? Text = null, Exception? Error = null, string? User = null, string? Role = null, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            string DisplayText =
                (User != null ? $"User: {User}, " : "") +
                (Role != null ? $"Role: {Role}, " : "") +
                (Text != null ? $"{Text}" : "") +
                (Error != null ?
                "\n ---\n" +
                $"Exception thrown: \n {Error}"
                : "");

            WriteLog("Error", Title, DisplayText, callerFile, callerLineNumber, ConsoleColor.Red);
        }

        public static void WriteError(string Title, string Text, bool LogStackTrace, [CallerMemberName] string callerName = "", [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            string DisplayText =
                (Text != null ?
                $"{Text}"
                : "") +
                (LogStackTrace ?
                "\n ---\n" +
                $"Stack Trace: \n {Environment.StackTrace}"
                : "");

            WriteLog("Error", Title, DisplayText, callerFile, callerLineNumber, ConsoleColor.Red);
        }

        /// <summary>
        /// Writes an audit log entry with the specified title and text.
        /// Optionally appends a separator line to the log entry.
        /// </summary>
        /// <param name="Title">The title of the audit log entry.</param>
        /// <param name="Text">The content of the audit log entry.</param>
        /// <param name="WithSeparatorLine">Whether to append a separator line to the log entry. Default is true.</param>
        /// <param name="callerName">The name of the calling method (automatically supplied).</param>
        /// <param name="callerFile">The file path of the calling method (automatically supplied).</param>
        /// <param name="callerLineNumber">The line number in the source file at which the method is called (automatically supplied).</param>
        public static void WriteAudit(string Title, string Text, bool WithSeparatorLine = true, [CallerMemberName] string callerName = "", [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            if (WithSeparatorLine)
            {
                Text += $"{Environment.NewLine}----{Environment.NewLine}";
            }

            WriteLog("Audit", Title, Text, callerFile, callerLineNumber, ConsoleColor.Yellow);
        }

        /// <summary>
        /// Writes an audit log entry with the specified title, text, user name, and user distinguished name (DN).
        /// Optionally appends a separator line to the log entry. A text longer than <see cref="kMaxAuditTextLength"/> is
        /// written as several numbered entries that all name the user, because syslog cuts off the end of long messages.
        /// </summary>
        /// <param name="Title">The title of the audit log entry.</param>
        /// <param name="Text">The content of the audit log entry.</param>
        /// <param name="UserName">The name of the user performing the action.</param>
        /// <param name="UserDN">The distinguished name (DN) of the user.</param>
        /// <param name="WithSeparatorLine">Whether to append a separator line to the log entry. Default is true.</param>
        /// <param name="callerFile">The file path of the calling method (automatically supplied).</param>
        /// <param name="callerLineNumber">The line number in the source file at which the method is called (automatically supplied).</param>
        public static void WriteAudit(string Title, string Text, string UserName, string UserDN, bool WithSeparatorLine = true, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLineNumber = 0)
        {
            string suffix = string.IsNullOrEmpty(UserName) ? "" : $" by User: {UserName}";
            if (!string.IsNullOrEmpty(UserDN))
            {
                suffix += $" (DN: {UserDN})";
            }
            if (WithSeparatorLine)
            {
                suffix += $"{Environment.NewLine}----{Environment.NewLine}";
            }

            List<string> parts = SplitAuditText(Text);
            for (int index = 0; index < parts.Count; index++)
            {
                string partNumber = parts.Count > 1 ? $"(part {index + 1}/{parts.Count}) " : "";
                WriteLog("Audit", Title, $"{partNumber}{parts[index]}{suffix}", callerFile, callerLineNumber, ConsoleColor.Yellow);
            }
        }

        /// <summary>
        /// Splits a text into parts of at most <see cref="kMaxAuditTextLength"/> characters, after a space where possible.
        /// </summary>
        private static List<string> SplitAuditText(string text)
        {
            List<string> parts = [];
            int start = 0;
            while (text.Length - start > kMaxAuditTextLength)
            {
                int lastSpace = text.LastIndexOf(' ', start + kMaxAuditTextLength - 1, kMaxAuditTextLength);
                int length = lastSpace > start ? lastSpace - start + 1 : kMaxAuditTextLength;
                if (char.IsHighSurrogate(text[start + length - 1]))
                {
                    length--;
                }
                parts.Add(text.Substring(start, length));
                start += length;
            }
            parts.Add(text[start..]);
            return parts;
        }

        private static void WriteLog(string LogType, string Title, string Text, string Path, int Line, ConsoleColor? ForegroundColor = null, ConsoleColor? BackgroundColor = null)
        {
            string File = Path.Split('\\', '/').Last(); // do not show the full file path, just the basename
            WriteInColor($"{DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz")} {LogType} - {Title} ({File} in line {Line}), {Text}", ForegroundColor, BackgroundColor);
        }

        public static void WriteAlert(string Title, string Text)
        {
            // fixed format to be further processed (e.g. splunk)
            WriteInColor($"FWORCHAlert - {Title}, {Text}");
        }

        /// <summary>
        /// Writes a line to the console in the given colors. A failing console write is swallowed
        /// and the log semaphore is always released, so one broken write can neither break the
        /// caller nor block every later log call of the process.
        /// </summary>
        private static void WriteInColor(string Text, ConsoleColor? ForegroundColor = null, ConsoleColor? BackgroundColor = null)
        {
            semaphore.Wait();
            try
            {
                try
                {
                    if (ForegroundColor != null)
                        Console.ForegroundColor = (ConsoleColor)ForegroundColor;
                    if (BackgroundColor != null)
                        Console.BackgroundColor = (ConsoleColor)BackgroundColor;
                    Console.Out.WriteLine(SanitizeForLogOutput(Text)); // TODO: async method ?
                }
                finally
                {
                    Console.ResetColor();
                }
            }
            catch (Exception)
            {
                // a failing log write (e.g. stdout temporarily not writable) must never break the caller
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Preserves meaningful punctuation in log messages while removing invisible control
        /// and format characters that can break parsing or obfuscate terminal output.
        /// </summary>
        private static string SanitizeForLogOutput(string text)
        {
            StringBuilder sanitizedText = new(text.Length);
            bool previousCharacterWasSpace = false;

            foreach (char currentCharacter in text)
            {
                if (char.IsWhiteSpace(currentCharacter) && currentCharacter != ' ')
                {
                    if (!previousCharacterWasSpace)
                    {
                        sanitizedText.Append(' ');
                        previousCharacterWasSpace = true;
                    }
                }
                else if (IsVisibleLogCharacter(currentCharacter))
                {
                    sanitizedText.Append(currentCharacter);
                    previousCharacterWasSpace = currentCharacter == ' ';
                }
            }

            return sanitizedText.ToString().Trim();
        }

        /// <summary>
        /// Writes a value as a JSON string (with quotes) that can be restored from the log: quotes, backslashes and every
        /// character the log output would drop or replace (<see cref="SanitizeForLogOutput"/>) are escaped, all other
        /// characters stay readable. Use it for values that must not get lost, e.g. replaced names in the audit log.
        /// </summary>
        public static string Quote(string? value)
        {
            StringBuilder quotedValue = new("\"");
            foreach (char currentCharacter in value ?? "")
            {
                if (currentCharacter is '"' or '\\')
                {
                    quotedValue.Append('\\').Append(currentCharacter);
                }
                else if (currentCharacter == ' ' || (!char.IsWhiteSpace(currentCharacter) && IsVisibleLogCharacter(currentCharacter)))
                {
                    quotedValue.Append(currentCharacter);
                }
                else
                {
                    quotedValue.Append(CultureInfo.InvariantCulture, $"\\u{(int)currentCharacter:X4}");
                }
            }
            return quotedValue.Append('"').ToString();
        }

        private static bool IsVisibleLogCharacter(char currentCharacter)
        {
            UnicodeCategory characterCategory = char.GetUnicodeCategory(currentCharacter);
            return characterCategory != UnicodeCategory.Control
                && characterCategory != UnicodeCategory.Format
                && characterCategory != UnicodeCategory.LineSeparator
                && characterCategory != UnicodeCategory.ParagraphSeparator
                && characterCategory != UnicodeCategory.Surrogate
                && characterCategory != UnicodeCategory.PrivateUse
                && characterCategory != UnicodeCategory.OtherNotAssigned;
        }

        public static void TryWriteLog(LogType logType, string title, string text, bool condition)
        {
            if (condition)
            {
                switch (logType)
                {
                    case LogType.Debug:
                        WriteDebug(title, text);
                        break;
                    case LogType.Info:
                        WriteInfo(title, text);
                        break;
                    case LogType.Warning:
                        WriteWarning(title, text);
                        break;
                    case LogType.Error:
                        WriteError(title, text);
                        break;
                    case LogType.Audit:
                        WriteAudit(title, text);
                        break;
                }
            }
        }
    }
}
