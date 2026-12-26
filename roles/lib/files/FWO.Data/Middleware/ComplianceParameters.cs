namespace FWO.Data.Middleware
{
    /// <summary>
    /// Parameters of the compliance report request.
    /// </summary>
    public class ComplianceReportParameters
    {
        /// <summary>
        /// Ids of the managements to report. Each id must exist, be visible to the caller and be relevant for the
        /// compliance check, otherwise the request is rejected. Duplicate ids are ignored.
        /// Defaults to an empty list, which reports all managements visible to the caller and relevant for the compliance check.
        /// </summary>
        public List<int> ManagementIds { get; set; } = [];
    }

    public class ImportMatrixParameters
    {
        public string FileName { get; set; } = "";
        public string Data { get; set; } = "";
        /// <summary>
        /// Not used any more: the audit log names the caller of the request's JWT. Kept so that existing clients keep working.
        /// </summary>
        public string UserName { get; set; } = "";
        /// <summary>
        /// Not used any more: the audit log names the caller of the request's JWT. Kept so that existing clients keep working.
        /// </summary>
        public string UserDn { get; set; } = "";
    }
}
