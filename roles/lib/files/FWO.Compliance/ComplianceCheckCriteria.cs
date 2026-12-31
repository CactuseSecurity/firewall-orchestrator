using FWO.Basics;
using FWO.Basics.Enums;
using FWO.Data;
using FWO.Services.Triviality;
using FWO.Ui.Display;
using NetTools;

namespace FWO.Compliance
{
    /// <summary>
    /// Evaluates the single criteria of a compliance policy for one rule.
    /// </summary>
    public partial class ComplianceCheck
    {
        /// <summary>
        /// Checks whether a rule can be assessed, i.e. contains only evaluable network objects.
        /// </summary>
        /// <param name="rule">Rule that is currently under test.</param>
        /// <param name="resolvedSources">Fully resolved source objects.</param>
        /// <param name="resolvedDestinations">Fully resolved destination objects.</param>
        /// <param name="criterion">Compliance criterion for assessability.</param>
        /// <returns>True if the rule can be assessed, otherwise false.</returns>
        public Task<bool> CheckAssessability(Rule rule, List<NetworkObject> resolvedSources, List<NetworkObject> resolvedDestinations, ComplianceCriterion criterion)
        {
            bool isAssessable = true;

            // If treated as part of internet zone dynamic and domain objects are irrelevant for the assessability check.

            resolvedSources = TryFilterDynamicAndDomainObjects(resolvedSources);
            resolvedDestinations = TryFilterDynamicAndDomainObjects(resolvedDestinations);

            // Check only accept rules for assessability.

            if (rule.Action == RuleActions.Accept)
            {
                foreach (NetworkObject networkObject in resolvedSources.Concat(resolvedDestinations))
                {
                    // Get assessability issue type if existing.

                    AssessabilityIssue? assessabilityIssue = TryGetAssessabilityIssue(networkObject);

                    if (assessabilityIssue != null)
                    {
                        // Create check result object.

                        ComplianceCheckResult complianceCheckResult;

                        if (resolvedSources.Contains(networkObject))
                        {
                            complianceCheckResult = new(rule, ComplianceViolationType.NotAssessable)
                            {
                                Source = networkObject
                            };
                        }
                        else
                        {
                            complianceCheckResult = new(rule, ComplianceViolationType.NotAssessable)
                            {
                                Destination = networkObject
                            };
                        }

                        complianceCheckResult.AssessabilityIssue = assessabilityIssue;
                        complianceCheckResult.Criterion = criterion;

                        // Create violation.

                        CreateViolation(ComplianceViolationType.NotAssessable, rule, complianceCheckResult);
                        isAssessable = false;
                    }
                }
            }

            return Task.FromResult(isAssessable);
        }

        /// <summary>
        /// Evaluates a rule against all configured compliance criteria.
        /// </summary>
        /// <param name="rule">Rule whose compliance should be checked.</param>
        /// <param name="criteria">Set of criteria derived from the policy.</param>
        /// <returns>True if the rule is compliant with every criterion.</returns>
        public async Task<bool> CheckRuleCompliance(Rule rule, IEnumerable<ComplianceCriterion> criteria, RuleBidirectionalDuplicateIndex? duplicateIndex = null)
        {
            bool ruleIsCompliant = true;

            if (rule.Action == RuleActions.Accept)
            {
                // Resolve network locations

                NetworkLocation[] networkLocations = rule.Froms.Concat(rule.Tos).ToArray();
                List<NetworkLocation> resolvedNetworkLocations = RuleDisplayBase.GetResolvedNetworkLocations(networkLocations);

                List<NetworkObject> resolvedSources = RuleDisplayBase
                    .GetResolvedNetworkLocations(rule.Froms)
                    .Select(from => from.Object)
                    .ToList();

                List<NetworkObject> resolvedDestinations = RuleDisplayBase
                    .GetResolvedNetworkLocations(rule.Tos)
                    .Select(to => to.Object)
                    .ToList();

                foreach (ComplianceCriterion criterion in criteria)
                {
                    ruleIsCompliant &= await CheckCriterionFailClosed(rule, criterion, resolvedSources, resolvedDestinations, duplicateIndex);
                }
            }

            return ruleIsCompliant;
        }

        /// <summary>
        /// Evaluates a single criterion for a rule. The check fails closed: if the criterion throws, the rule is
        /// non-compliant, a not-assessable violation names the criterion, and the caller still evaluates the
        /// remaining criteria.
        /// </summary>
        /// <param name="rule">Rule under test.</param>
        /// <param name="criterion">Criterion to evaluate.</param>
        /// <param name="resolvedSources">Resolved source objects.</param>
        /// <param name="resolvedDestinations">Resolved destination objects.</param>
        /// <param name="duplicateIndex">Optional index for reverse-direction duplicate checks.</param>
        /// <returns>True if the rule is compliant with the criterion.</returns>
        private async Task<bool> CheckCriterionFailClosed(Rule rule, ComplianceCriterion criterion, List<NetworkObject> resolvedSources, List<NetworkObject> resolvedDestinations, RuleBidirectionalDuplicateIndex? duplicateIndex)
        {
            try
            {
                switch (criterion.CriterionType)
                {
                    case nameof(CriterionType.Assessability):
                        return await CheckAssessability(rule, resolvedSources, resolvedDestinations, criterion);
                    case nameof(CriterionType.Matrix):
                        return CheckMatrixCompliance(rule, criterion, resolvedSources, resolvedDestinations);
                    case nameof(CriterionType.ForbiddenService):
                        return CheckForForbiddenService(rule, criterion, await _ipProtocolCatalog.Value);
                    case nameof(CriterionType.MinimumCIDRLength):
                    case nameof(CriterionType.ForbidZonesAsSource):
                    case nameof(CriterionType.ForbidZonesAsDestination):
                    case nameof(CriterionType.ForbidBidirectionalDuplicate):
                        return CheckTrivialityCriterion(rule, criterion, duplicateIndex);
                    default:
                        return true;
                }
            }
            catch (Exception exception)
            {
                Logger.TryWriteError("Compliance Check", $"Criterion {criterion.Id} ({criterion.Name}) could not be evaluated for rule {rule.Id}: {exception.GetType().Name}", true);
                CreateCriterionNotEvaluatedViolation(rule, criterion, kCriterionCheckFailedText);
                return false;
            }
        }

        /// <summary>
        /// Compliance check used in current UI implementation.
        /// </summary>
        /// <param name="sourceIpRange">Source range provided by the UI.</param>
        /// <param name="destinationIpRange">Destination range provided by the UI.</param>
        /// <param name="networkZones">Network zones to test against the provided ranges.</param>
        /// <returns>List of forbidden communications found by the matrix check.</returns>
        public List<(NetworkZone, NetworkZone)> CheckIpRangeInputCompliance(IPAddressRange? sourceIpRange, IPAddressRange? destinationIpRange, List<NetworkZone> networkZones)
        {
            NetworkZones = networkZones;
            List<(NetworkZone, NetworkZone)> forbiddenCommunicationsOutput = [];

            if (sourceIpRange != null && destinationIpRange != null)
            {
                CheckMatrixCompliance
                (
                    [sourceIpRange],
                    [destinationIpRange],
                    out forbiddenCommunicationsOutput
                );
            }

            return forbiddenCommunicationsOutput;
        }

        /// <summary>
        /// Performs the matrix compliance check for a rule by mapping resolved objects to zones.
        /// </summary>
        /// <param name="rule">Rule under test.</param>
        /// <param name="criterion">Matrix criterion.</param>
        /// <param name="resolvedSources">Resolved source objects.</param>
        /// <param name="resolvedDestinations">Resolved destination objects.</param>
        private bool CheckMatrixCompliance(Rule rule, ComplianceCriterion criterion, List<NetworkObject> resolvedSources, List<NetworkObject> resolvedDestinations)
        {
            List<NetworkZone> networkZones = GetNetworkZonesForCriterion(criterion);

            List<(NetworkObject networkObject, List<IPAddressRange> ipRanges)> froms = GetNetworkObjectsWithIpRanges(resolvedSources, out List<NetworkObject> unparseableSources);
            List<(NetworkObject networkObject, List<IPAddressRange> ipRanges)> tos = GetNetworkObjectsWithIpRanges(resolvedDestinations, out List<NetworkObject> unparseableDestinations);

            List<(NetworkObject networkObject, List<NetworkZone> networkZones)> sourceZones = MapZonesToNetworkObjects(froms, networkZones, out List<NetworkObject> notAssessableSources);
            List<(NetworkObject networkObject, List<NetworkZone> networkZones)> destinationZones = MapZonesToNetworkObjects(tos, networkZones, out List<NetworkObject> notAssessableDestinations);

            // Objects of an address family that no zone of this criterion covers, and objects whose IP cannot be
            // parsed, cannot be compared against the matrix at all. They are reported as not assessable, while
            // every object that could be assigned to a zone is still checked below.
            bool ruleIsCompliant = CreateZoneAssessabilityViolations(rule, criterion, notAssessableSources, notAssessableDestinations);
            ruleIsCompliant &= CreateZoneAssessabilityViolations(rule, criterion, unparseableSources, unparseableDestinations, AssessabilityIssue.InvalidIp);

            Dictionary<NetworkZone, List<NetworkObject>> sourceObjectsByZone = MapObjectsByZone(sourceZones);
            Dictionary<NetworkZone, List<NetworkObject>> destinationObjectsByZone = MapObjectsByZone(destinationZones);

            foreach ((NetworkZone sourceZone, List<NetworkObject> sourceObjects) in sourceObjectsByZone)
            {
                foreach ((NetworkZone destinationZone, List<NetworkObject> destinationObjects) in destinationObjectsByZone)
                {
                    if (!sourceZone.CommunicationAllowedTo(destinationZone))
                    {
                        ruleIsCompliant = false;
                        string sourceObjectsString = string.Join(", ", sourceObjects.Select(GetNwObjectString).Distinct());
                        string destinationObjectsString = string.Join(", ", destinationObjects.Select(GetNwObjectString).Distinct());

                        string details = $"{_userConfig.GetText("H5839")}: {sourceZone.Name} ({sourceObjectsString}) -> {destinationZone.Name} ({destinationObjectsString})";

                        ComplianceCheckResult complianceCheckResult = new(rule, ComplianceViolationType.MatrixViolation)
                        {
                            Criterion = criterion,
                            SourceZone = sourceZone,
                            DestinationZone = destinationZone
                        };

                        CreateViolation(ComplianceViolationType.MatrixViolation, rule, complianceCheckResult, details);
                    }
                }
            }

            return ruleIsCompliant;
        }

        /// <summary>
        /// Executes rule-level criteria that are modeled as triviality checks.
        /// </summary>
        /// <param name="rule">Rule under test.</param>
        /// <param name="criterion">Criterion to execute.</param>
        /// <param name="duplicateIndex">Optional index for reverse-direction duplicate checks.</param>
        private bool CheckTrivialityCriterion(Rule rule, ComplianceCriterion criterion, RuleBidirectionalDuplicateIndex? duplicateIndex)
        {
            TrivialityCheckResult result;
            ComplianceViolationType violationType;

            switch (criterion.CriterionType)
            {
                case nameof(CriterionType.MinimumCIDRLength):
                    if (!int.TryParse(criterion.Content, out int minPrefixLength) || minPrefixLength < 0 || minPrefixLength > 32)
                    {
                        Logger.TryWriteError("Compliance Check", $"Criterion {criterion.Id} ({criterion.Name}) has invalid content '{criterion.Content}' for {criterion.CriterionType}.", true);
                        CreateCriterionNotEvaluatedViolation(rule, criterion, kCriterionInvalidContentText);
                        return false;
                    }

                    result = _ruleTrivialityEvaluator.EvaluateMinimumCIDRLengthCriterion(rule, minPrefixLength);
                    violationType = ComplianceViolationType.MinimumCIDRLengthViolation;
                    break;

                case nameof(CriterionType.ForbidZonesAsSource):
                    if (!TryGetNonEmptyCriterionContent(criterion, out string sourceObjectToken))
                    {
                        CreateCriterionNotEvaluatedViolation(rule, criterion, kCriterionInvalidContentText);
                        return false;
                    }

                    result = _ruleTrivialityEvaluator.EvaluateForbidNamesAsSourceCriterion(rule, sourceObjectToken);
                    violationType = ComplianceViolationType.ZoneObjectSourceViolation;
                    break;

                case nameof(CriterionType.ForbidZonesAsDestination):
                    if (!TryGetNonEmptyCriterionContent(criterion, out string destinationObjectToken))
                    {
                        CreateCriterionNotEvaluatedViolation(rule, criterion, kCriterionInvalidContentText);
                        return false;
                    }

                    result = _ruleTrivialityEvaluator.EvaluateForbidNamesAsDestinationCriterion(rule, destinationObjectToken);
                    violationType = ComplianceViolationType.ZoneObjectDestinationViolation;
                    break;

                case nameof(CriterionType.ForbidBidirectionalDuplicate):
                    if (duplicateIndex == null)
                    {
                        Logger.TryWriteError("Compliance Check", $"Criterion {criterion.Id} ({criterion.Name}) requires a duplicate index, but none was provided.", true);
                        CreateCriterionNotEvaluatedViolation(rule, criterion, kCriterionCheckFailedText);
                        return false;
                    }

                    result = _ruleTrivialityEvaluator.EvaluateForbidBidirectionalDuplicateCriterion(rule, duplicateIndex);
                    violationType = ComplianceViolationType.BidirectionalDuplicateViolation;
                    break;

                default:
                    return true;
            }

            if (result.IsTrivial)
            {
                return true;
            }

            CreateTrivialityViolations(rule, criterion, result, violationType);
            return false;
        }

        /// <summary>
        /// Checks two IP range sets against the network zone matrix.
        /// </summary>
        /// <param name="source">Source ranges.</param>
        /// <param name="destination">Destination ranges.</param>
        /// <param name="forbiddenCommunication">Output list of forbidden zone combinations.</param>
        private bool CheckMatrixCompliance(List<IPAddressRange> source, List<IPAddressRange> destination, out List<(NetworkZone, NetworkZone)> forbiddenCommunication)
        {
            // Determine all matching source zones
            List<NetworkZone> sourceZones = DetermineZones(source);

            // Determine all matching destination zones
            List<NetworkZone> destinationZones = DetermineZones(destination);

            forbiddenCommunication = [];

            foreach (NetworkZone sourceZone in sourceZones)
            {
                foreach (NetworkZone destinationZone in destinationZones.Where(d => !sourceZone.CommunicationAllowedTo(d)))
                {
                    forbiddenCommunication.Add((sourceZone, destinationZone));
                }
            }

            return forbiddenCommunication.Count == 0;
        }

        /// <summary>
        /// Validates whether a rule uses a service forbidden by the given criterion. Port/protocol entries that cannot
        /// be evaluated make the rule not assessable for this criterion; the valid entries are still checked. An invalid
        /// entry never finds a violation, so stored violations that the valid entries no longer find are removed.
        /// </summary>
        /// <param name="rule">Rule that may contain forbidden services.</param>
        /// <param name="criterion">Criterion defining the restricted service set.</param>
        /// <param name="protocolCatalog">Catalog resolving protocol names and numbers.</param>
        private bool CheckForForbiddenService(Rule rule, ComplianceCriterion criterion, IpProtocolCatalog protocolCatalog)
        {
            bool ruleIsCompliant = true;
            ForbiddenServiceContent forbiddenServices = ForbiddenServiceContent.Parse(criterion.Content, protocolCatalog);

            if (forbiddenServices.InvalidEntries.Count > 0)
            {
                LogInvalidForbiddenServiceEntries(criterion, forbiddenServices.InvalidEntries);
                CreateCriterionNotEvaluatedViolation(rule, criterion, kCriterionInvalidContentText, keepStoredViolations: false);
                ruleIsCompliant = false;
            }

            foreach (NetworkService service in GetServicesForForbiddenServiceCheck(rule)
                .Where(service => forbiddenServices.Matches(service, protocolCatalog)))
            {
                ComplianceCheckResult complianceCheckResult = new(rule, ComplianceViolationType.ServiceViolation)
                {
                    Criterion = criterion,
                    Service = service
                };

                CreateViolation(ComplianceViolationType.ServiceViolation, rule, complianceCheckResult);
                ruleIsCompliant = false;
            }

            return ruleIsCompliant;
        }

        /// <summary>
        /// Logs the invalid entries of a forbidden service criterion once per check, not once per rule.
        /// </summary>
        /// <param name="criterion">Criterion with invalid entries.</param>
        /// <param name="invalidEntries">Entries that cannot be evaluated.</param>
        private void LogInvalidForbiddenServiceEntries(ComplianceCriterion criterion, List<string> invalidEntries)
        {
            if (_criteriaWithLoggedInvalidContent.TryAdd(criterion.Id, 0))
            {
                Logger.TryWriteError("Compliance Check", $"Criterion {criterion.Id} ({criterion.Name}) has invalid entries for {criterion.CriterionType}: {string.Join(", ", invalidEntries)}.", true);
            }
        }

        /// <summary>
        /// Collects direct and flattened services that should be evaluated for forbidden-service checks.
        /// </summary>
        /// <param name="rule">Rule whose services should be checked.</param>
        private static List<NetworkService> GetServicesForForbiddenServiceCheck(Rule rule)
        {
            Dictionary<ServiceMatchKey, NetworkService> services = [];

            foreach (NetworkService service in rule.Services.Select(wrapper => wrapper.Content))
            {
                AddForbiddenServiceCandidate(services, service);

                foreach (NetworkService flattenedService in service.ServiceGroupFlats
                    .Where(groupFlat => groupFlat.Object != null)
                    .Select(groupFlat => groupFlat.Object!))
                {
                    AddForbiddenServiceCandidate(services, flattenedService);
                }
            }

            return [.. services.Values];
        }

        /// <summary>
        /// Adds a service candidate if it has not already been seen.
        /// </summary>
        /// <param name="services">Lookup of collected services.</param>
        /// <param name="service">Service to add.</param>
        private static void AddForbiddenServiceCandidate(IDictionary<ServiceMatchKey, NetworkService> services, NetworkService service)
        {
            ServiceMatchKey serviceKey = ServiceMatchKey.FromService(service);

            if (!services.ContainsKey(serviceKey))
            {
                services.Add(serviceKey, service);
            }
        }

        /// <summary>
        /// Returns the trimmed string content for criteria that require a non-empty content field.
        /// </summary>
        /// <param name="criterion">Criterion whose content should be validated.</param>
        /// <param name="content">Validated content.</param>
        private bool TryGetNonEmptyCriterionContent(ComplianceCriterion criterion, out string content)
        {
            content = criterion.Content?.Trim() ?? "";

            if (!string.IsNullOrWhiteSpace(content))
            {
                return true;
            }

            Logger.TryWriteError("Compliance Check", $"Criterion {criterion.Id} ({criterion.Name}) has empty content for {criterion.CriterionType}.", true);
            return false;
        }
    }
}
