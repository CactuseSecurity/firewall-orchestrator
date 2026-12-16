using FWO.Basics.Interfaces;
using Newtonsoft.Json;
using System.Text.Json.Serialization;


namespace FWO.Data
{

    [Newtonsoft.Json.JsonConverter(typeof(ComplianceViolationConverter))]
    public class ComplianceViolation : ComplianceViolationBase, IComplianceViolation
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public int Id { get; set; } = 0;

        public ComplianceViolationType Type { get; set; } = ComplianceViolationType.None;

        public ComplianceViolation()
        {

        }

        public ComplianceViolation(int id, ComplianceViolationBase baseObj)
        {
            Id = id;
            RuleId = baseObj.RuleId;
            RuleUid = baseObj.RuleUid;
            MgmtUid = baseObj.MgmtUid;
            FoundDate = baseObj.FoundDate;
            RemovedDate = baseObj.RemovedDate;
            Details = baseObj.Details;
            RiskScore = baseObj.RiskScore;
            PolicyId = baseObj.PolicyId;
            CriterionId = baseObj.CriterionId;
            Criterion = baseObj.Criterion;
            ViolationType = baseObj.ViolationType;
        }


        /// <summary>
        /// Parses the persisted violation type. Returns None when nothing was persisted, in which case the
        /// type has to be derived from the criterion.
        /// </summary>
        /// <param name="violationType">Persisted violation type name.</param>
        public static ComplianceViolationType ParsePersistedViolationType(string? violationType)
        {
            if (string.IsNullOrWhiteSpace(violationType)
                || !Enum.TryParse(violationType, out ComplianceViolationType parsedType)
                || !Enum.IsDefined(parsedType))
            {
                return ComplianceViolationType.None;
            }

            return parsedType;
        }

        public ComplianceViolationType ParseViolationType(ComplianceCriterion? criterion)
        {
            if (criterion == null)
            {
                return ComplianceViolationType.None;
            }

            switch (criterion.CriterionType)
            {
                case "Matrix":
                    return ComplianceViolationType.MatrixViolation;

                case "Assessability":
                    return ComplianceViolationType.NotAssessable;

                case "ForbiddenService":
                    return ComplianceViolationType.ServiceViolation;

                case "MinimumCIDRLength":
                    return ComplianceViolationType.MinimumCIDRLengthViolation;

                case "ForbidZonesAsSource":
                    return ComplianceViolationType.ZoneObjectSourceViolation;

                case "ForbidZonesAsDestination":
                    return ComplianceViolationType.ZoneObjectDestinationViolation;

                case "ForbidBidirectionalDuplicate":
                    return ComplianceViolationType.BidirectionalDuplicateViolation;

                default:
                    return ComplianceViolationType.None;
            }
        }
    }

    /// <summary>
    /// Insertable base class for compliance violations.
    /// This class is used to insert new compliance violations into the database.
    /// </summary>
    public class ComplianceViolationBase
    {
        [JsonProperty("rule_id"), JsonPropertyName("rule_id")]
        public int RuleId { get; set; }
        [JsonProperty("rule_uid"), JsonPropertyName("rule_uid")]
        public string RuleUid { get; set; } = "";
        [JsonProperty("mgmt_uid"), JsonPropertyName("mgmt_uid")]
        public string MgmtUid { get; set; } = "";
        [JsonProperty("found_date"), JsonPropertyName("found_date")]
        public DateTime FoundDate { get; set; } = DateTime.UtcNow;
        [JsonProperty("removed_date"), JsonPropertyName("removed_date")]
        public DateTime? RemovedDate { get; set; } = null;
        [JsonProperty("details"), JsonPropertyName("details")]
        public string Details { get; set; } = "";
        [JsonProperty("risk_score"), JsonPropertyName("risk_score")]
        public long RiskScore { get; set; }
        [JsonProperty("policy_id"), JsonPropertyName("policy_id")]
        public int PolicyId { get; set; }
        [JsonProperty("criterion_id"), JsonPropertyName("criterion_id")]
        public int CriterionId { get; set; }
        [JsonProperty("criterion"), JsonPropertyName("criterion")]
        public ComplianceCriterion? Criterion { get; set; }

        [JsonProperty("is_initial"), JsonPropertyName("is_initial")]
        public bool IsInitial { get; set; }

        /// <summary>
        /// Name of the violation type as recorded by the compliance check. It is persisted because the type
        /// cannot always be derived from the criterion: a criterion that could not be evaluated for an
        /// address family is recorded as NotAssessable.
        /// </summary>
        [JsonProperty("violation_type"), JsonPropertyName("violation_type")]
        public string? ViolationType { get; set; }

        public static ComplianceViolationBase CreateBase(ComplianceViolation violation, bool isInitial)
        {
            return new()
            {
                RuleId = violation.RuleId,
                RuleUid = violation.RuleUid,
                MgmtUid = violation.MgmtUid,
                FoundDate = violation.FoundDate,
                RemovedDate = violation.RemovedDate,
                Details = violation.Details,
                RiskScore = violation.RiskScore,
                PolicyId = violation.PolicyId,
                CriterionId = violation.CriterionId,
                Criterion = violation.Criterion,
                IsInitial = isInitial,
                ViolationType = violation.Type == ComplianceViolationType.None ? null : violation.Type.ToString()
            };

        }
    }
}

