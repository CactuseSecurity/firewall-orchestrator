namespace FWO.DeviceAutoDiscovery
{
    /// <summary>Indicates that discovery data could not be compared with the stored managements.</summary>
    public sealed class DiscoveryProcessingException : Exception
    {
        /// <summary>Creates a discovery processing failure while retaining its original cause.</summary>
        /// <param name="message">Description of the failed comparison.</param>
        /// <param name="innerException">The error that interrupted comparison.</param>
        public DiscoveryProcessingException(string message, Exception innerException) : base(message, innerException) { }
    }
}
