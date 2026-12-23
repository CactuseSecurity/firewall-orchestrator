using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Basics.Comparer;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;
using NetTools;

namespace FWO.Services
{
    public class NetworkZoneService
    {
        /// <summary>
        /// Stable identifier for the auto-calculated Internet zone and imported Internet-zone placeholder.
        /// </summary>
        public const string kAutoCalculatedInternetZoneIdString = "AUTO_CALCULATED_ZONE_INTERNET";

        /// <summary>
        /// Stable identifier for the auto-calculated Undefined-internal zone.
        /// </summary>
        public const string kAutoCalculatedUndefinedInternalZoneIdString = "AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL";

        public List<NetworkZone> NetworkZones { get; set; } = [];

        public delegate void ZoneAddEventArgs();
        public delegate void ZoneModificationEventArgs(NetworkZone networkZone);
        public event ZoneModificationEventArgs? OnEditZone;
        public event ZoneModificationEventArgs? OnDeleteZone;

        public struct AdditionsDeletions
        {
            public List<NetworkZone> SourceZonesToAdd = [];
            public List<NetworkZone> SourceZonesToDelete = [];
            public List<NetworkZone> DestinationZonesToAdd = [];
            public List<NetworkZone> DestinationZonesToDelete = [];
            public List<NetworkZone> SubzonesToAdd = [];
            public List<NetworkZone> SubzonesToDelete = [];
            public List<IPAddressRange> IpRangesToDelete = [];
            public List<IPAddressRange> IpRangesToAdd = [];

            public AdditionsDeletions() { }
        }

        public void InvokeOnEditZone(NetworkZone networkZone)
        {
            OnEditZone?.Invoke(networkZone);
        }

        public void InvokeOnDeleteZone(NetworkZone networkZone)
        {
            OnDeleteZone?.Invoke(networkZone);
        }

        /// <summary>
        /// Display the IP address range in CIDR notation if possible and it is not a single IP address
        /// otherwise display it in the format "first_ip-last_ip".
        /// </summary>
        /// <param name="ipAddressRange"></param>
        /// <returns>IP address range in CIDR / first-last notation</returns>
        public static string DisplayIpRange(IPAddressRange ipAddressRange)
        {
            try
            {
                int prefixLength = ipAddressRange.GetPrefixLength();
                if (prefixLength != 32)
                {
                    return ipAddressRange.ToCidrString();
                }
            }
            catch (FormatException)
            {
                Log.WriteDebug("DisplayIpRange", $"Display as CIDR not possible, so display as range");
            }
            return ipAddressRange.ToString();
        }

        /// <summary>
        /// Describes the changed ip ranges, subzones and allowed communication of a zone for the audit log.
        /// </summary>
        /// <param name="changes">The additions and deletions of the zone.</param>
        /// <returns>The changes, or "no changed ranges, subzones or communication" if there are none.</returns>
        public static string DescribeChanges(AdditionsDeletions changes)
        {
            List<string> descriptions = [];
            AddDescription(descriptions, "added ip ranges", changes.IpRangesToAdd.Select(DisplayIpRange));
            AddDescription(descriptions, "removed ip ranges", changes.IpRangesToDelete.Select(DisplayIpRange));
            AddDescription(descriptions, "added subzones", changes.SubzonesToAdd.Select(DisplayZone));
            AddDescription(descriptions, "removed subzones", changes.SubzonesToDelete.Select(DisplayZone));
            AddDescription(descriptions, "allowed sources", changes.SourceZonesToAdd.Select(DisplayZone));
            AddDescription(descriptions, "disallowed sources", changes.SourceZonesToDelete.Select(DisplayZone));
            AddDescription(descriptions, "allowed destinations", changes.DestinationZonesToAdd.Select(DisplayZone));
            AddDescription(descriptions, "disallowed destinations", changes.DestinationZonesToDelete.Select(DisplayZone));
            return descriptions.Count > 0 ? string.Join("; ", descriptions) : "no changed ranges, subzones or communication";
        }

        /// <summary>
        /// Names a zone with its id for the audit log.
        /// </summary>
        public static string DisplayZone(NetworkZone zone)
        {
            return $"{zone.Name} (id={zone.Id})";
        }

        private static void AddDescription(List<string> descriptions, string change, IEnumerable<string> items)
        {
            List<string> changedItems = [.. items];
            if (changedItems.Count > 0)
            {
                descriptions.Add($"{change} [{string.Join(", ", changedItems)}]");
            }
        }

        public static async Task AddZone(NetworkZone networkZone, AdditionsDeletions addDel, ApiConnection apiConnection)
        {
            var variables = new
            {
                superNetworkZoneId = networkZone.Superzone?.Id,
                name = networkZone.Name,
                description = networkZone.Description,
                idString = networkZone.IdString,
                ipRanges = addDel.IpRangesToAdd.ConvertAll(range =>
                    new
                    {
                        ip_range_start = range.Begin.ToString(),
                        ip_range_end = range.End.ToString(),
                        criterion_id = networkZone.CriterionId
                    }
                ),
                communicationSources = addDel.SourceZonesToAdd.ConvertAll(zone =>
                    new
                    {
                        from_network_zone_id = zone.Id,
                        criterion_id = networkZone.CriterionId
                    }
                ),
                communicationDestinations = addDel.DestinationZonesToAdd.ConvertAll(zone =>
                    new
                    {
                        to_network_zone_id = zone.Id,
                        criterion_id = networkZone.CriterionId
                    }
                ),
                subNetworkZones = addDel.SubzonesToAdd.ConvertAll(zone =>
                    new
                    {
                        id = zone.Id
                    }
                ),
                criterionId = networkZone.CriterionId,
                isAutoCalculatedInternetZone = networkZone.IsAutoCalculatedInternetZone,
                isAutoCalculatedUndefinedInternalZone = networkZone.IsAutoCalculatedUndefinedInternalZone
            };

            await apiConnection.SendQueryAsync<dynamic>(NetworkZoneQueries.addNetworkZone, variables);
        }

        public static async Task UpdateZone(NetworkZone networkZone, AdditionsDeletions addDel, ApiConnection apiConnection)
        {
            var addZoneCommunication = addDel.SourceZonesToAdd.ConvertAll(zone =>
                new
                {
                    from_network_zone_id = zone.Id,
                    to_network_zone_id = networkZone.Id,
                    criterion_id = networkZone.CriterionId
                }
            );
            addZoneCommunication.AddRange(addDel.DestinationZonesToAdd.ConvertAll(zone =>
                new
                {
                    from_network_zone_id = networkZone.Id,
                    to_network_zone_id = zone.Id,
                    criterion_id = networkZone.CriterionId
                }
            ));

            var deleteZoneCommunicationExp = addDel.SourceZonesToDelete.ConvertAll(zone =>
                new
                {
                    from_network_zone_id = new { _eq = zone.Id },
                    to_network_zone_id = new { _eq = networkZone.Id },
                    criterion_id = new { _eq = networkZone.CriterionId }
                }
            );
            deleteZoneCommunicationExp.AddRange(addDel.DestinationZonesToDelete.ConvertAll(zone =>
                new
                {
                    from_network_zone_id = new { _eq = networkZone.Id },
                    to_network_zone_id = new { _eq = zone.Id },
                    criterion_id = new { _eq = networkZone.CriterionId }
                }
            ));

            var variables = new
            {
                networkZoneId = networkZone.Id,
                superNetworkZoneId = networkZone.Superzone?.Id,
                name = networkZone.Name,
                description = networkZone.Description,
                addIpRanges = addDel.IpRangesToAdd.ConvertAll(range =>
                    new
                    {
                        network_zone_id = networkZone.Id,
                        ip_range_start = range.Begin.ToString(),
                        ip_range_end = range.End.ToString(),
                        criterion_id = networkZone.CriterionId
                    }
                ),
                deleteIpRangesExp = addDel.IpRangesToDelete.ConvertAll(range =>
                    new
                    {
                        ip_range_start = new { _eq = range.Begin.ToString() },
                        ip_range_end = new { _eq = range.End.ToString() },
                        criterion_id = new { _eq = networkZone.CriterionId }
                    }
                ),
                addSubZonesExp = addDel.SubzonesToAdd.ConvertAll(zone =>
                    new
                    {
                        id = new { _eq = zone.Id }
                    }
                ),
                deleteSubZonesExp = addDel.SubzonesToDelete.ConvertAll(zone =>
                    new
                    {
                        id = new { _eq = zone.Id }
                    }
                ),
                addZoneCommunication,
                deleteZoneCommunicationExp,
                removed = DateTime.UtcNow,
                isAutoCalculatedInternetZone = networkZone.IsAutoCalculatedInternetZone
            };

            await apiConnection.SendQueryAsync<dynamic>(NetworkZoneQueries.updateNetworkZone, variables);
        }

        public static async Task RemoveZone(NetworkZone networkZone, ApiConnection apiConnection)
        {
            var deleteZoneCommunicationExp = networkZone.AllowedCommunicationSources.ToList().ConvertAll(zone =>
                new
                {
                    from_network_zone_id = new { _eq = zone.Id },
                    to_network_zone_id = new { _eq = networkZone.Id }
                }
            );
            deleteZoneCommunicationExp.AddRange(networkZone.AllowedCommunicationDestinations.ToList().ConvertAll(zone =>
                new
                {
                    from_network_zone_id = new { _eq = networkZone.Id },
                    to_network_zone_id = new { _eq = zone.Id }
                }
            ));
            var variables = new
            {
                deleteZoneCommunicationExp,
                deleteIpRangesExp = networkZone.IPRanges.ToList().ConvertAll(range =>
                    new
                    {
                        ip_range_start = new { _eq = range.Begin.ToString() },
                        ip_range_end = new { _eq = range.End.ToString() }
                    }
                ),
                id = networkZone.Id,
                removed = DateTime.UtcNow
            };
            await apiConnection.SendQueryAsync<dynamic>(NetworkZoneQueries.removeNetworkZone, variables);
        }

        /// <summary>
        /// Adds the auto-calculated Internet zone to a matrix that has none yet, e.g. a matrix created before auto-calculation was enabled.
        /// Recalculates all special zones, see <see cref="UpdateSpecialZones"/>.
        /// </summary>
        public static async Task AddAutoCalculatedInternetZone(int matrixId, ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            if (globalConfig.AutoCalculateInternetZone)
            {
                await UpdateSpecialZones(matrixId, apiConnection, globalConfig);
            }
        }

        /// <summary>
        /// Recalculates the auto-calculated zones of a matrix from its explicitly defined zones and the private ranges enabled in the settings.
        /// Each special zone is handled on its own flag: an enabled zone is created or updated in place, keeping its id and its communications,
        /// a disabled zone is removed. A legacy placeholder with the reserved internet id string is adopted as internet zone.
        /// </summary>
        /// <param name="matrixId">Compliance matrix identifier.</param>
        /// <param name="apiConnection">API connection used to read and persist the zones.</param>
        /// <param name="globalConfig">Global configuration with the auto-calculation flags and the private ranges.</param>
        public static async Task UpdateSpecialZones(int matrixId, ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            List<NetworkZone> existingZones = await apiConnection.SendQueryAsync<List<NetworkZone>>(
                NetworkZoneQueries.getNetworkZonesForMatrix, new { criterionId = matrixId });

            NetworkZone? oldUndefinedInternalZone = existingZones.Find(zone => zone.IsAutoCalculatedUndefinedInternalZone);
            // also adopts a legacy placeholder imported with the reserved id string but without the flag
            NetworkZone? oldInternetZone = existingZones.Find(zone =>
                zone.IsAutoCalculatedInternetZone || zone.IdString == kAutoCalculatedInternetZoneIdString);
            List<NetworkZone> definedZones = [.. existingZones.Where(zone => zone != oldUndefinedInternalZone && zone != oldInternetZone)];
            List<IPAddressRange> privateRanges = GetInternalZoneRanges(globalConfig);

            if (globalConfig.AutoCalculateUndefinedInternalZone)
            {
                NetworkZone undefinedInternalZone = NewUndefinedInternalZone(matrixId);
                CalculateUndefinedInternalZone(undefinedInternalZone, privateRanges, definedZones);
                await AddOrUpdateSpecialZone(oldUndefinedInternalZone, undefinedInternalZone, apiConnection);
            }
            else if (oldUndefinedInternalZone != null)
            {
                await RemoveZone(oldUndefinedInternalZone, apiConnection);
            }

            if (globalConfig.AutoCalculateInternetZone)
            {
                NetworkZone internetZone = NewInternetZone(matrixId);
                CalculateInternetZone(internetZone, definedZones, privateRanges);
                await AddOrUpdateSpecialZone(oldInternetZone, internetZone, apiConnection);
            }
            else if (oldInternetZone?.IsAutoCalculatedInternetZone == true)
            {
                await RemoveZone(oldInternetZone, apiConnection);
            }
        }

        /// <summary>
        /// Persists a calculated special zone. A new zone is added with its ranges. An existing zone keeps its id and its
        /// communications, only the ranges that differ are exchanged.
        /// </summary>
        private static async Task AddOrUpdateSpecialZone(NetworkZone? existingZone, NetworkZone calculatedZone, ApiConnection apiConnection)
        {
            if (existingZone == null)
            {
                await AddZone(calculatedZone, new AdditionsDeletions { IpRangesToAdd = [.. calculatedZone.IPRanges] }, apiConnection);
                return;
            }
            AdditionsDeletions addDel = new()
            {
                IpRangesToAdd = [.. calculatedZone.IPRanges.Except(existingZone.IPRanges)],
                IpRangesToDelete = [.. existingZone.IPRanges.Except(calculatedZone.IPRanges)]
            };
            existingZone.IsAutoCalculatedInternetZone = calculatedZone.IsAutoCalculatedInternetZone;   // flags a legacy placeholder
            await UpdateZone(existingZone, addDel, apiConnection);
        }

        /// <summary>
        /// Creates the unsaved Undefined-internal zone object of a matrix, without ranges.
        /// </summary>
        private static NetworkZone NewUndefinedInternalZone(int matrixId)
        {
            return new()
            {
                IdString = kAutoCalculatedUndefinedInternalZoneIdString,
                Name = "Auto-calculated Undefined-internal Zone",
                IsAutoCalculatedUndefinedInternalZone = true,
                CriterionId = matrixId,
            };
        }

        /// <summary>
        /// Creates the unsaved Internet zone object of a matrix, without ranges.
        /// </summary>
        private static NetworkZone NewInternetZone(int matrixId)
        {
            return new()
            {
                IdString = kAutoCalculatedInternetZoneIdString,
                Name = "Auto-calculated Internet Zone",
                IsAutoCalculatedInternetZone = true,
                CriterionId = matrixId,
            };
        }

        /// <summary>
        /// Calculates the Internet zone: the IPv4 address space minus the ranges of the defined zones and the private ranges.
        /// </summary>
        /// <param name="internetZone">Zone whose ranges are replaced by the result.</param>
        /// <param name="excludedZones">Explicitly defined zones, without the auto-calculated special zones.</param>
        /// <param name="privateRanges">Private address ranges enabled in the settings.</param>
        public static void CalculateInternetZone(NetworkZone internetZone, List<NetworkZone> excludedZones, List<IPAddressRange> privateRanges)
        {
            IPAddressRange fullRangeIPv4 = IPAddressRange.Parse("0.0.0.0/0");
            List<IPAddressRange> excludedRanges = ParseNetworkZoneToListOfRanges(excludedZones, false);
            excludedRanges.AddRange(privateRanges);
            excludedRanges.Sort(new IPAddressRangeComparer());
            internetZone.IPRanges = [.. fullRangeIPv4.Subtract(excludedRanges)];
        }

        /// <summary>
        /// Calculates the Undefined-internal zone: the private ranges minus the ranges of the defined zones.
        /// </summary>
        /// <param name="undefinedInternalZone">Zone whose ranges are replaced by the result.</param>
        /// <param name="internalZoneRanges">Private address ranges enabled in the settings.</param>
        /// <param name="definedZones">Explicitly defined zones; a zone with the reserved internet id string is ignored.</param>
        public static void CalculateUndefinedInternalZone(NetworkZone undefinedInternalZone, List<IPAddressRange> internalZoneRanges, List<NetworkZone> definedZones)
        {
            List<NetworkZone> definedNonInternetZones = definedZones
                .Where(zone => zone.IdString != kAutoCalculatedInternetZoneIdString)
                .ToList();
            List<IPAddressRange> definedZonesRanges = ParseNetworkZoneToListOfRanges(definedNonInternetZones, true);
            List<IPAddressRange> undefinedInternalZoneRanges = [];

            foreach (IPAddressRange range in internalZoneRanges)
            {
                List<IPAddressRange> ranges = range.Subtract(definedZonesRanges);

                foreach (IPAddressRange newRange in ranges)
                {
                    bool add =
                        // Dont add if exactly this range is already in undefinedInternalZoneRanges
                        !undefinedInternalZoneRanges.Any(r => r.Begin.Equals(newRange.Begin) && r.End.Equals(newRange.End))
                        // Dont add if new range is completely within an existing range
                        && !undefinedInternalZoneRanges.Any(r => r.Contains(newRange));

                    if (add)
                    {
                        undefinedInternalZoneRanges.Add(newRange);
                    }
                }

            }

            undefinedInternalZone.IPRanges = undefinedInternalZoneRanges.ToArray();
        }

        private static List<IPAddressRange> ParseNetworkZoneToListOfRanges(List<NetworkZone> networkZones, bool sort)
        {
            List<IPAddressRange> listOfRanges = [];


            // Gather ip ranges from excluded network zone list

            foreach (NetworkZone networkZone in networkZones)
            {
                if (networkZone.IPRanges != null)
                {
                    listOfRanges.AddRange(networkZone.IPRanges);
                }
            }

            // Sort

            if (sort)
            {
                listOfRanges.Sort(new IPAddressRangeComparer());
            }

            return listOfRanges;
        }

        private static List<IPAddressRange> GetInternalZoneRanges(GlobalConfig globalConfig)
        {
            List<IPAddressRange> internalZoneRanges = [];

            TryAddToInternalZone(globalConfig.InternalZoneRange_10_0_0_0_8, IpOperations.GetIPAdressRange("10.0.0.0/8"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_172_16_0_0_12, IpOperations.GetIPAdressRange("172.16.0.0/12"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_192_168_0_0_16, IpOperations.GetIPAdressRange("192.168.0.0/16"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_0_0_0_0_8, IpOperations.GetIPAdressRange("0.0.0.0/8"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_127_0_0_0_8, IpOperations.GetIPAdressRange("127.0.0.0/8"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_169_254_0_0_16, IpOperations.GetIPAdressRange("169.254.0.0/16"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_224_0_0_0_4, IpOperations.GetIPAdressRange("224.0.0.0/4"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_240_0_0_0_4, IpOperations.GetIPAdressRange("240.0.0.0/4"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_255_255_255_255_32, IpOperations.GetIPAdressRange("255.255.255.255/32"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_192_0_2_0_24, IpOperations.GetIPAdressRange("192.0.2.0/24"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_198_51_100_0_24, IpOperations.GetIPAdressRange("198.51.100.0/24"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_203_0_113_0_24, IpOperations.GetIPAdressRange("203.0.113.0/24"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_100_64_0_0_10, IpOperations.GetIPAdressRange("100.64.0.0/10"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_192_0_0_0_24, IpOperations.GetIPAdressRange("192.0.0.0/24"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_192_88_99_0_24, IpOperations.GetIPAdressRange("192.88.99.0/24"), internalZoneRanges);
            TryAddToInternalZone(globalConfig.InternalZoneRange_198_18_0_0_15, IpOperations.GetIPAdressRange("198.18.0.0/15"), internalZoneRanges);

            return internalZoneRanges;
        }

        private static void TryAddToInternalZone(bool configParameter, IPAddressRange range, List<IPAddressRange> internalZoneRanges)
        {
            if (configParameter)
            {
                internalZoneRanges.Add(range);
            }
        }
    }
}
