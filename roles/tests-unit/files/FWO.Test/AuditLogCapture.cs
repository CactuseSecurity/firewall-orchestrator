namespace FWO.Test
{
    /// <summary>
    /// Captures the log written while an action runs. The log goes to the process global console output, so tests
    /// using it must be marked [NonParallelizable].
    /// </summary>
    internal static class AuditLogCapture
    {
        /// <summary>
        /// Runs the action and returns everything written to the console meanwhile, which includes the log.
        /// </summary>
        public static async Task<string> Capture(Func<Task> action)
        {
            TextWriter originalOut = Console.Out;
            using StringWriter capturedOut = new();
            Console.SetOut(capturedOut);
            try
            {
                await action();
            }
            finally
            {
                Console.SetOut(originalOut);
            }
            return capturedOut.ToString();
        }
    }
}
