using System.Collections;
using NUnit.Framework;
using FWO.Services;
using FWO.Data;
using NetTools;
using FWO.Basics;
using System.Net;
using NSubstitute;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using System.Reflection;
using FWO.Test.Tools.CustomAssert;
using FWO.Test.Mocks;

namespace FWO.Test
{
    [TestFixture]
    public class NetworkZoneServiceTest
    {
        private static readonly IPAddressRange[] kDummyInternetZoneRanges = [IpOperations.GetIPAdressRange("8.8.8.0/24")];

        [Test]
        public void DescribeChanges_ListsEveryKindOfChange()
        {
            NetworkZoneService.AdditionsDeletions changes = new();
            changes.IpRangesToAdd.Add(NetTools.IPAddressRange.Parse("10.0.0.0/24"));
            changes.IpRangesToDelete.Add(NetTools.IPAddressRange.Parse("10.0.1.0/24"));
            changes.SubzonesToAdd.Add(new NetworkZone { Id = 1, Name = "A" });
            changes.SubzonesToDelete.Add(new NetworkZone { Id = 2, Name = "B" });
            changes.SourceZonesToAdd.Add(new NetworkZone { Id = 3, Name = "C" });
            changes.SourceZonesToDelete.Add(new NetworkZone { Id = 4, Name = "D" });
            changes.DestinationZonesToAdd.Add(new NetworkZone { Id = 5, Name = "E" });
            changes.DestinationZonesToDelete.Add(new NetworkZone { Id = 6, Name = "F" });

            Assert.Multiple(() =>
            {
                Assert.That(NetworkZoneService.DescribeChanges(changes), Is.EqualTo("added ip ranges [10.0.0.0/24]; removed ip ranges [10.0.1.0/24]; "
                    + "added subzones [A (id=1)]; removed subzones [B (id=2)]; allowed sources [C (id=3)]; disallowed sources [D (id=4)]; "
                    + "allowed destinations [E (id=5)]; disallowed destinations [F (id=6)]"));
                Assert.That(NetworkZoneService.DescribeChanges(new()), Is.EqualTo("no changed ranges, subzones or communication"));
            });
        }

        [Test]
        public void CalculateInternetZone_BasicZonesWithoutOverlaps_InternetZoneCalculatedCorrectly()
        {
            // Arrange

            NetworkZone internetZone = new();

            NetworkZone networkZoneOne = new();

            networkZoneOne.IPRanges =
            [
                IpOperations.GetIPAdressRange("0.0.0.0/3"),
                IpOperations.GetIPAdressRange("64.0.0.0/3")

            ];

            NetworkZone networkZoneTwo = new();

            networkZoneTwo.IPRanges =
            [
                IpOperations.GetIPAdressRange("128.0.0.0/3"),
                IpOperations.GetIPAdressRange("192.0.0.0/3")

            ];

            List<NetworkZone> definedAndExcludedZones =
            [
                networkZoneOne,
                networkZoneTwo
            ];

            IPAddressRange[] expectedInternetZone =
            [
                IpOperations.GetIPAdressRange("32.0.0.0/3"),
                IpOperations.GetIPAdressRange("96.0.0.0/3"),
                IpOperations.GetIPAdressRange("160.0.0.0/3"),
                IpOperations.GetIPAdressRange("224.0.0.0/3"),
            ];

            // Act

            NetworkZoneService.CalculateInternetZone(internetZone, definedAndExcludedZones, []);


            // Assert
            Assert.
                That(internetZone.IPRanges,
                Is.EqualTo(expectedInternetZone)
                .Using<IPAddressRange>((a, b) => a.ToString() == b.ToString()));
        }

        [Test]
        public void CalculateInternetZone_BasicZonesWithOverlaps_InternetZoneCalculatedCorrectly()
        {
            // Arrange

            NetworkZone internetZone = new();

            NetworkZone networkZoneOne = new();

            networkZoneOne.IPRanges =
            [
                IpOperations.GetIPAdressRange("0.0.0.0/3"),
                IpOperations.GetIPAdressRange("64.0.0.0/3")

            ];

            NetworkZone networkZoneTwo = new();

            networkZoneTwo.IPRanges =
            [
                IpOperations.GetIPAdressRange("128.0.0.0/3"),
                IpOperations.GetIPAdressRange("192.0.0.0/3")

            ];

            NetworkZone overlaps = new();

            overlaps.IPRanges =
            [
                new IPAddressRange(IPAddress.Parse("31.255.255.255"), IPAddress.Parse("32.0.0.0")),
                new IPAddressRange(IPAddress.Parse("63.255.255.255"), IPAddress.Parse("64.0.0.0")),
                new IPAddressRange(IPAddress.Parse("191.255.255.255"), IPAddress.Parse("224.0.0.0")),
            ];

            List<NetworkZone> definedAndExcludedZones =
            [
                networkZoneOne,
                networkZoneTwo,
                overlaps
            ];

            IPAddressRange[] expectedInternetZone = new IPAddressRange[]
            {
                new IPAddressRange(IPAddress.Parse("32.0.0.1"), IPAddress.Parse("63.255.255.254")),
                IpOperations.GetIPAdressRange("96.0.0.0/3"),
                new IPAddressRange(IPAddress.Parse("160.0.0.0"), IPAddress.Parse("191.255.255.254")),
                new IPAddressRange(IPAddress.Parse("224.0.0.1"), IPAddress.Parse("255.255.255.255")),
            };

            // Act

            NetworkZoneService.CalculateInternetZone(internetZone, definedAndExcludedZones, []);


            // Assert
            Assert.
                That(internetZone.IPRanges,
                Is.EqualTo(expectedInternetZone)
                .Using<IPAddressRange>((a, b) => a.ToString() == b.ToString()));


        }

        [Test]
        public void CalculateUndefinedInternalZone_NoDefinedZones_internalZoneIpRangesEqualsConfiguredRanges()
        {
            // Arrange

            NetworkZone internalZone = new();
            List<IPAddressRange> internalZoneRanges =
            [
                // Private address space

                IpOperations.GetIPAdressRange("10.0.0.0/8"),        // RFC 1918
                IpOperations.GetIPAdressRange("172.16.0.0/12"),     // RFC 1918
                IpOperations.GetIPAdressRange("192.168.0.0/16"),    // RFC 1918

                // Loopback, local

                IpOperations.GetIPAdressRange("0.0.0.0/8"),         // "This network" — IANA Special-Purpose (RFC 6890)
                IpOperations.GetIPAdressRange("127.0.0.0/8"),       // Loopback (RFC 1122)
                IpOperations.GetIPAdressRange("169.254.0.0/16"),    // Link-local (APIPA) (RFC 3927)

                
                // Multicast / Broadcast

                IpOperations.GetIPAdressRange("224.0.0.0/4"),       // Multicast (RFC 5771)
                IpOperations.GetIPAdressRange("240.0.0.0/4"),       // Reserved for future use (RFC 6890)
                IpOperations.GetIPAdressRange("255.255.255.255/32"),// Limited broadcast (RFC 919 / RFC 922) 

                // Documentation / samples

                IpOperations.GetIPAdressRange("192.0.2.0/24"),      // TEST-NET-1 (documentation) (RFC 5737)
                IpOperations.GetIPAdressRange("198.51.100.0/24"),   // TEST-NET-2 (documentation) (RFC 5737)
                IpOperations.GetIPAdressRange("203.0.113.0/24"),    // TEST-NET-3 (documentation) (RFC 5737)

                // Div (benchmarking, broadcast, multicast, special purpose, etc)

                IpOperations.GetIPAdressRange("100.64.0.0/10"),     // Shared address space (Carrier-Grade NAT) (RFC 6598)
                IpOperations.GetIPAdressRange("192.0.0.0/24"),      // IETF Protocol Assignments (RFC 6890)
                IpOperations.GetIPAdressRange("198.18.0.0/15"),     // Benchmark testing of inter-network devices — (RFC 2544 / RFC 6815)
                IpOperations.GetIPAdressRange("192.88.99.0/24"),    // 6to4 Relay Anycast (deprecated; should not be routed) (RFC 7526)


            ];
            List<NetworkZone> definedZones = [];
            IPAddressRange[] expectedinternalZone = internalZoneRanges
                                                        .Where(range => !range.ToString().Equals("255.255.255.255")) // Only disjoint ranges. 255.255.255.255/32 is in 240.0.0.0/4.
                                                        .ToArray();

            // Act

            NetworkZoneService.CalculateUndefinedInternalZone(internalZone, internalZoneRanges, definedZones);

            // Assert

            Assert.
                That(internalZone.IPRanges,
                Is.EqualTo(expectedinternalZone)
                .Using<IPAddressRange>((a, b) => a.ToString() == b.ToString()));


        }

        [Test]
        public void CalculateUndefinedInternalZone_NoOverlappingDefinedZones_internalZoneIpRangesEqualsConfiguredRanges()
        {
            // Arrange

            NetworkZone internalZone = new();

            List<IPAddressRange> internalZoneRanges =
            [
                IpOperations.GetIPAdressRange("10.0.0.0/8"),        // Private address space — RFC 1918
                IpOperations.GetIPAdressRange("172.16.0.0/12"),     // Private address space — RFC 1918
                IpOperations.GetIPAdressRange("192.168.0.0/16"),    // Private address space — RFC 1918
            ];

            NetworkZone networkZoneOne = new();

            networkZoneOne.IPRanges =
            [
                new IPAddressRange(IPAddress.Parse("0.0.0.0"),   IPAddress.Parse("9.255.255.255")),
                new IPAddressRange(IPAddress.Parse("11.0.0.0"),  IPAddress.Parse("172.15.255.255"))
            ];

            NetworkZone networkZoneTwo = new();

            networkZoneTwo.IPRanges =
            [
                new IPAddressRange(IPAddress.Parse("172.32.0.0"),IPAddress.Parse("192.167.255.255")),
                new IPAddressRange(IPAddress.Parse("192.169.0.0"), IPAddress.Parse("255.255.255.255"))
            ];

            List<NetworkZone> definedZones =
            [
                networkZoneOne,
                networkZoneTwo
            ];

            IPAddressRange[] expectedinternalZone = internalZoneRanges.ToArray();

            // Act

            NetworkZoneService.CalculateUndefinedInternalZone(internalZone, internalZoneRanges, definedZones);

            // Assert

            Assert.
                That(internalZone.IPRanges,
                Is.EqualTo(expectedinternalZone)
                .Using<IPAddressRange>((a, b) => a.ToString() == b.ToString()));


        }

        [Test]
        public void CalculateUndefinedInternalZone_OverlappingDefinedZones_InternalZoneCalculatedCorrectly()
        {
            // Arrange

            NetworkZone internalZone = new();

            List<IPAddressRange> internalZoneRanges =
            [
                IpOperations.GetIPAdressRange("10.0.0.0/8"),        // Private address space — RFC 1918
                IpOperations.GetIPAdressRange("172.16.0.0/12"),     // Private address space — RFC 1918
                IpOperations.GetIPAdressRange("192.168.0.0/16"),    // Private address space — RFC 1918
            ];

            NetworkZone networkZoneOne = new();

            networkZoneOne.IPRanges =
            [
                new IPAddressRange(IPAddress.Parse("0.0.0.0"),  IPAddress.Parse("172.15.255.255"))
            ];

            NetworkZone networkZoneTwo = new();

            networkZoneTwo.IPRanges =
            [
                new IPAddressRange(IPAddress.Parse("172.32.0.0"),IPAddress.Parse("192.167.255.255")),
                new IPAddressRange(IPAddress.Parse("192.169.0.0"), IPAddress.Parse("255.255.255.255"))
            ];

            List<NetworkZone> definedZones =
            [
                networkZoneOne,
                networkZoneTwo
            ];

            IPAddressRange[] expectedinternalZone =
            [
                IpOperations.GetIPAdressRange("172.16.0.0/12"),
                IpOperations.GetIPAdressRange("192.168.0.0/16")
            ];

            // Act

            NetworkZoneService.CalculateUndefinedInternalZone(internalZone, internalZoneRanges, definedZones);

            // Assert

            Assert.
                That(internalZone.IPRanges,
                Is.EqualTo(expectedinternalZone)
                .Using<IPAddressRange>((a, b) => a.ToString() == b.ToString()));
        }

        [Test]
        public async Task AddAutoCalculatedInternetZone_UndefinedInternalZoneNotPersisted_ExcludesInternalRanges()
        {
            // Arrange

            MockApiConnection mock = new();
            ApiConnection apiConnection = mock;
            GlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true,
                AutoCalculateUndefinedInternalZone = false
            };

            mock.Sub
                .SendQueryAsync<List<NetworkZone>>(
                    NetworkZoneQueries.getNetworkZonesForMatrix,
                    Arg.Any<object>())
                .Returns(Task.FromResult(new List<NetworkZone>()));

            // Act

            await NetworkZoneService.AddAutoCalculatedInternetZone(1, apiConnection, globalConfig);

            // Assert

            (string, object) addedInternetZone = mock.SentQueries.Single(query => query.Item1 == NetworkZoneQueries.addNetworkZone);
            IEnumerable addedRanges = (IEnumerable)GetFromGeneric(addedInternetZone.Item2, "ipRanges")!;
            List<IPAddressRange> internetRanges = addedRanges.Cast<object>().Select(range => new IPAddressRange(
                IPAddress.Parse(GetFromGeneric(range, "ip_range_start")!.ToString()!),
                IPAddress.Parse(GetFromGeneric(range, "ip_range_end")!.ToString()!))).ToList();

            Assert.That(internetRanges.Any(range => range.Contains(IPAddress.Parse("10.0.0.1"))), Is.False);
        }

        [Test]
        public async Task AddAutoCalculatedInternetZone_UndefinedInternalZonePersisted_WhenConfigured()
        {
            MockApiConnection mock = new();
            ApiConnection apiConnection = mock;
            GlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true,
                AutoCalculateUndefinedInternalZone = true
            };
            mock.Sub
                .SendQueryAsync<List<NetworkZone>>(
                    NetworkZoneQueries.getNetworkZonesForMatrix,
                    Arg.Any<object>())
                .Returns(Task.FromResult(new List<NetworkZone>()));

            await NetworkZoneService.AddAutoCalculatedInternetZone(1, apiConnection, globalConfig);

            List<(string Query, object Variables)> addedZones = mock.SentQueries
                .Where(query => query.Query == NetworkZoneQueries.addNetworkZone)
                .ToList();

            Assert.Multiple(() =>
            {
                Assert.That(addedZones, Has.Count.EqualTo(2));
                Assert.That(GetFromGeneric(addedZones[0].Variables, "isAutoCalculatedUndefinedInternalZone"), Is.EqualTo(true));
                Assert.That(GetFromGeneric(addedZones[0].Variables, "name"), Is.EqualTo("Auto-calculated Undefined-internal Zone"));
                Assert.That(GetFromGeneric(addedZones[1].Variables, "isAutoCalculatedInternetZone"), Is.EqualTo(true));
            });
        }

        [Test]
        public async Task AddAutoCalculatedInternetZone_AutoCalculationDisabled_SendsNoQueries()
        {
            MockApiConnection mock = new();
            ApiConnection apiConnection = mock;
            GlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = false,
                AutoCalculateUndefinedInternalZone = true
            };

            await NetworkZoneService.AddAutoCalculatedInternetZone(1, apiConnection, globalConfig);

            Assert.Multiple(() =>
            {
                Assert.That(mock.SentQueries, Is.Empty);
                Assert.That(mock.Sub.ReceivedCalls(), Is.Empty);
            });
        }

        [Test]
        public async Task AddAutoCalculatedInternetZone_ExistingDummy_ReplacesDummyRanges()
        {
            MockApiConnection mock = new();
            ApiConnection apiConnection = mock;
            GlobalConfig globalConfig = new()
            {
                AutoCalculateInternetZone = true,
                AutoCalculateUndefinedInternalZone = false
            };
            List<IPAddressRange> dummyRanges =
            [
                IpOperations.GetIPAdressRange("8.8.8.0/24"),
                IpOperations.GetIPAdressRange("10.0.0.0/8")
            ];
            NetworkZone dummyInternetZone = new()
            {
                Id = 1,
                CriterionId = 1,
                IdString = "AUTO_CALCULATED_ZONE_INTERNET",
                Name = "Internet placeholder",
                IPRanges = dummyRanges.ToArray()
            };
            List<NetworkZone> existingZones =
            [
                dummyInternetZone
            ];
            mock.Sub
                .SendQueryAsync<List<NetworkZone>>(
                    NetworkZoneQueries.getNetworkZonesForMatrix,
                    Arg.Any<object>())
                .Returns(Task.FromResult(existingZones));

            await NetworkZoneService.AddAutoCalculatedInternetZone(1, apiConnection, globalConfig);

            (string, object) updatedInternetZone = mock.SentQueries.Single(query => query.Item1 == NetworkZoneQueries.updateNetworkZone);
            IEnumerable addedRanges = (IEnumerable)GetFromGeneric(updatedInternetZone.Item2, "addIpRanges")!;
            IEnumerable deletedRanges = (IEnumerable)GetFromGeneric(updatedInternetZone.Item2, "deleteIpRangesExp")!;
            List<IPAddressRange> calculatedRanges = addedRanges.Cast<object>().Select(range => new IPAddressRange(
                IPAddress.Parse(GetFromGeneric(range, "ip_range_start")!.ToString()!),
                IPAddress.Parse(GetFromGeneric(range, "ip_range_end")!.ToString()!))).ToList();
            IEnumerable<string> deletedRangeStarts = deletedRanges.Cast<object>().Select(range =>
                GetFromGeneric(GetFromGeneric(range, "ip_range_start")!, "_eq")!.ToString()!);

            Assert.Multiple(() =>
            {
                Assert.That(calculatedRanges.Any(range => range.Contains(IPAddress.Parse("8.8.8.8"))), Is.True);
                Assert.That(calculatedRanges.Any(range => range.Contains(IPAddress.Parse("10.0.0.1"))), Is.False);
                Assert.That(deletedRangeStarts, Does.Contain("8.8.8.0"));
            });
        }

        [Test]
        public async Task UpdateSpecialZones_InternetZoneDummyExists_UpdateDummyToInternetZone()
        {
            // Arrange

            MockApiConnection mock = new();
            ApiConnection apiConnection = mock;
            GlobalConfig globalConfig = new GlobalConfig { AutoCalculateInternetZone = true, AutoCalculateUndefinedInternalZone = true };

            List<NetworkZone> predefinedZones = TestDataGenerator.CreateNetworkZones(4, false, false);
            NetworkZone zoneOne = predefinedZones.First();
            NetworkZone internetZoneDummy = predefinedZones.Last();
            internetZoneDummy.IdString = "AUTO_CALCULATED_ZONE_INTERNET";
            internetZoneDummy.AllowedCommunicationDestinations = [zoneOne];
            internetZoneDummy.IPRanges = kDummyInternetZoneRanges;

            mock.Sub
                .SendQueryAsync<List<NetworkZone>>(
                    NetworkZoneQueries.getNetworkZonesForMatrix,
                    Arg.Any<object>())
                .Returns(Task.FromResult(predefinedZones));

            mock.Sub
                .SendQueryAsync<dynamic>(
                    Arg.Is<string>(q => q == NetworkZoneQueries.addNetworkZone),
                    Arg.Any<object>())
                .Returns(ci =>
                {
                    object vars = ci.ArgAt<object>(1);
                    PropertyInfo nameProp = vars.GetType().GetProperty("name")!;
                    string nameValue = nameProp.GetValue(vars)!.ToString()!;

                    if (predefinedZones.Any(zone => zone.Name == nameValue))
                        throw new ArgumentException($"An item with the same key has already been added. Key: {nameValue}");

                    return Task.FromResult((dynamic)new { success = true });
                });

            // Act

            await NetworkZoneService.UpdateSpecialZones(1, apiConnection!, globalConfig);

            // Assert

            Assert.That(mock.SentQueries.Count == 2);

            (string, object) firstSentQuery = mock.SentQueries.ElementAt(0);
            Assert.That(firstSentQuery.Item1 == NetworkZoneQueries.addNetworkZone);
            AssertThatGeneric.PropertyIsTrue(firstSentQuery.Item2, "isAutoCalculatedUndefinedInternalZone");

            (string, object) secondSentQuery = mock.SentQueries.ElementAt(1);
            Assert.That(secondSentQuery.Item1 == NetworkZoneQueries.updateNetworkZone);
            AssertThatGeneric.PropertyIsTrue(secondSentQuery.Item2, "isAutoCalculatedInternetZone");
            AssertThatGeneric.PropertyIsEqual(secondSentQuery.Item2, "networkZoneId", 4);
            IEnumerable addedRanges = (IEnumerable)GetFromGeneric(secondSentQuery.Item2, "addIpRanges")!;
            IEnumerable deletedRanges = (IEnumerable)GetFromGeneric(secondSentQuery.Item2, "deleteIpRangesExp")!;
            List<IPAddressRange> calculatedRanges = addedRanges.Cast<object>().Select(range => new IPAddressRange(
                IPAddress.Parse(GetFromGeneric(range, "ip_range_start")!.ToString()!),
                IPAddress.Parse(GetFromGeneric(range, "ip_range_end")!.ToString()!))).ToList();
            IEnumerable<string> deletedRangeStarts = deletedRanges.Cast<object>().Select(range =>
                GetFromGeneric(GetFromGeneric(range, "ip_range_start")!, "_eq")!.ToString()!);

            Assert.Multiple(() =>
            {
                Assert.That(calculatedRanges.Any(range => range.Contains(IPAddress.Parse("8.8.8.8"))), Is.True);
                Assert.That(deletedRangeStarts, Does.Contain("8.8.8.0"));
            });
        }

        [Test]
        public void CalculateInternetZone_PrivateRanges_AreExcluded()
        {
            NetworkZone internetZone = new();
            List<NetworkZone> definedZones = [new NetworkZone { IPRanges = [IpOperations.GetIPAdressRange("8.8.8.0/24")] }];
            List<IPAddressRange> privateRanges = [IpOperations.GetIPAdressRange("10.0.0.0/8")];

            NetworkZoneService.CalculateInternetZone(internetZone, definedZones, privateRanges);

            Assert.Multiple(() =>
            {
                Assert.That(internetZone.IPRanges.Any(range => range.Contains(IPAddress.Parse("10.0.0.1"))), Is.False);
                Assert.That(internetZone.IPRanges.Any(range => range.Contains(IPAddress.Parse("8.8.8.8"))), Is.False);
                Assert.That(internetZone.IPRanges.Any(range => range.Contains(IPAddress.Parse("9.9.9.9"))), Is.True);
            });
        }

        [Test]
        public async Task UpdateSpecialZones_OnlyUndefinedInternalZoneEnabled_AddsOnlyUndefinedInternalZone()
        {
            MockApiConnection mock = CreateMockReturningZones([]);
            GlobalConfig globalConfig = new() { AutoCalculateInternetZone = false, AutoCalculateUndefinedInternalZone = true };

            await NetworkZoneService.UpdateSpecialZones(1, mock, globalConfig);

            (string Query, object Variables) addedZone = mock.SentQueries.Single();
            List<IPAddressRange> addedRanges = ReadRanges(addedZone.Variables, "ipRanges");
            Assert.Multiple(() =>
            {
                Assert.That(addedZone.Query, Is.EqualTo(NetworkZoneQueries.addNetworkZone));
                Assert.That(GetFromGeneric(addedZone.Variables, "isAutoCalculatedUndefinedInternalZone"), Is.EqualTo(true));
                Assert.That(GetFromGeneric(addedZone.Variables, "isAutoCalculatedInternetZone"), Is.EqualTo(false));
                Assert.That(addedRanges.Any(range => range.Contains(IPAddress.Parse("10.0.0.1"))), Is.True);
            });
        }

        [Test]
        public async Task UpdateSpecialZones_OnlyInternetZoneEnabled_ExcludesPrivateRangesWithoutPersistingUndefinedInternalZone()
        {
            MockApiConnection mock = CreateMockReturningZones([]);
            GlobalConfig globalConfig = new() { AutoCalculateInternetZone = true, AutoCalculateUndefinedInternalZone = false };

            await NetworkZoneService.UpdateSpecialZones(1, mock, globalConfig);

            (string Query, object Variables) addedZone = mock.SentQueries.Single();
            List<IPAddressRange> addedRanges = ReadRanges(addedZone.Variables, "ipRanges");
            Assert.Multiple(() =>
            {
                Assert.That(addedZone.Query, Is.EqualTo(NetworkZoneQueries.addNetworkZone));
                Assert.That(GetFromGeneric(addedZone.Variables, "isAutoCalculatedInternetZone"), Is.EqualTo(true));
                Assert.That(addedRanges.Any(range => range.Contains(IPAddress.Parse("10.0.0.1"))), Is.False);
                Assert.That(addedRanges.Any(range => range.Contains(IPAddress.Parse("8.8.8.8"))), Is.True);
            });
        }

        [Test]
        public async Task UpdateSpecialZones_BothEnabled_AddsBothZones()
        {
            MockApiConnection mock = CreateMockReturningZones([]);
            GlobalConfig globalConfig = new() { AutoCalculateInternetZone = true, AutoCalculateUndefinedInternalZone = true };

            await NetworkZoneService.UpdateSpecialZones(1, mock, globalConfig);

            Assert.Multiple(() =>
            {
                Assert.That(mock.SentQueries.Select(query => query.Query), Is.EqualTo(new List<string> { NetworkZoneQueries.addNetworkZone, NetworkZoneQueries.addNetworkZone }));
                Assert.That(GetFromGeneric(mock.SentQueries[0].Variables, "isAutoCalculatedUndefinedInternalZone"), Is.EqualTo(true));
                Assert.That(GetFromGeneric(mock.SentQueries[1].Variables, "isAutoCalculatedInternetZone"), Is.EqualTo(true));
            });
        }

        [Test]
        public async Task UpdateSpecialZones_BothDisabled_RemovesExistingSpecialZones()
        {
            NetworkZone internetZone = new() { Id = 2, CriterionId = 1, IdString = NetworkZoneService.kAutoCalculatedInternetZoneIdString, IsAutoCalculatedInternetZone = true };
            NetworkZone undefinedInternalZone = new() { Id = 3, CriterionId = 1, IdString = NetworkZoneService.kAutoCalculatedUndefinedInternalZoneIdString, IsAutoCalculatedUndefinedInternalZone = true };
            MockApiConnection mock = CreateMockReturningZones([new NetworkZone { Id = 1, CriterionId = 1 }, internetZone, undefinedInternalZone]);
            GlobalConfig globalConfig = new() { AutoCalculateInternetZone = false, AutoCalculateUndefinedInternalZone = false };

            await NetworkZoneService.UpdateSpecialZones(1, mock, globalConfig);

            Assert.Multiple(() =>
            {
                Assert.That(mock.SentQueries.Select(query => query.Query), Is.EqualTo(new List<string> { NetworkZoneQueries.removeNetworkZone, NetworkZoneQueries.removeNetworkZone }));
                Assert.That(GetFromGeneric(mock.SentQueries[0].Variables, "id"), Is.EqualTo(3));
                Assert.That(GetFromGeneric(mock.SentQueries[1].Variables, "id"), Is.EqualTo(2));
            });
        }

        [Test]
        public async Task UpdateSpecialZones_InternetZoneDisabled_KeepsLegacyPlaceholder()
        {
            NetworkZone placeholder = new() { Id = 2, CriterionId = 1, IdString = NetworkZoneService.kAutoCalculatedInternetZoneIdString, IPRanges = kDummyInternetZoneRanges };
            MockApiConnection mock = CreateMockReturningZones([placeholder]);
            GlobalConfig globalConfig = new() { AutoCalculateInternetZone = false, AutoCalculateUndefinedInternalZone = false };

            await NetworkZoneService.UpdateSpecialZones(1, mock, globalConfig);

            Assert.That(mock.SentQueries, Is.Empty);
        }

        [Test]
        public async Task UpdateSpecialZones_ExistingSpecialZones_UpdatesInPlaceAndKeepsCommunications()
        {
            NetworkZone normalZone = new() { Id = 1, CriterionId = 1, IdString = "normal", IPRanges = [IpOperations.GetIPAdressRange("8.8.8.0/24")] };
            IPAddressRange staleRange = IpOperations.GetIPAdressRange("1.2.3.0/24");
            IPAddressRange keptRange = IpOperations.GetIPAdressRange("10.0.0.0/8");
            NetworkZone undefinedInternalZone = new()
            {
                Id = 3,
                CriterionId = 1,
                IdString = NetworkZoneService.kAutoCalculatedUndefinedInternalZoneIdString,
                IsAutoCalculatedUndefinedInternalZone = true,
                IPRanges = [keptRange, staleRange],
                AllowedCommunicationSources = [normalZone],
                AllowedCommunicationDestinations = [normalZone]
            };
            MockApiConnection mock = CreateMockReturningZones([normalZone, undefinedInternalZone]);
            GlobalConfig globalConfig = new() { AutoCalculateInternetZone = false, AutoCalculateUndefinedInternalZone = true };

            await NetworkZoneService.UpdateSpecialZones(1, mock, globalConfig);

            (string Query, object Variables) update = mock.SentQueries.Single();
            List<IPAddressRange> addedRanges = ReadRanges(update.Variables, "addIpRanges");
            IEnumerable<string> deletedRangeStarts = ((IEnumerable)GetFromGeneric(update.Variables, "deleteIpRangesExp")!).Cast<object>()
                .Select(range => GetFromGeneric(GetFromGeneric(range, "ip_range_start")!, "_eq")!.ToString()!);
            Assert.Multiple(() =>
            {
                Assert.That(update.Query, Is.EqualTo(NetworkZoneQueries.updateNetworkZone));
                Assert.That(GetFromGeneric(update.Variables, "networkZoneId"), Is.EqualTo(3));
                Assert.That(deletedRangeStarts, Is.EqualTo(new List<string> { "1.2.3.0" }));
                Assert.That(addedRanges, Does.Not.Contain(keptRange));
                Assert.That(((IEnumerable)GetFromGeneric(update.Variables, "addZoneCommunication")!).Cast<object>(), Is.Empty);
                Assert.That(((IEnumerable)GetFromGeneric(update.Variables, "deleteZoneCommunicationExp")!).Cast<object>(), Is.Empty);
            });
        }

        private static MockApiConnection CreateMockReturningZones(List<NetworkZone> zones)
        {
            MockApiConnection mock = new();
            mock.Sub
                .SendQueryAsync<List<NetworkZone>>(NetworkZoneQueries.getNetworkZonesForMatrix, Arg.Any<object>())
                .Returns(Task.FromResult(zones));
            return mock;
        }

        private static List<IPAddressRange> ReadRanges(object variables, string propertyName)
        {
            IEnumerable ranges = (IEnumerable)GetFromGeneric(variables, propertyName)!;
            return ranges.Cast<object>().Select(range => new IPAddressRange(
                IPAddress.Parse(GetFromGeneric(range, "ip_range_start")!.ToString()!),
                IPAddress.Parse(GetFromGeneric(range, "ip_range_end")!.ToString()!))).ToList();
        }

        private static object? GetFromGeneric(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o);

    }
}
