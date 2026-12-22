using System;
using System.Collections.Generic;
using System.Collections;
using System.Linq;
using System.Net;
using System.Reflection;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Middleware.Server;
using Novell.Directory.Ldap;
using NUnit.Framework;
using NUnit.Framework.Legacy;


namespace FWO.Test
{
    [TestFixture]
    internal class AppDataImportTest
    {
        private static readonly string[] kExpectedAppSupportGroupIdentifiers = ["app-support"];
        private static readonly string[] kExpectedAppSupportGroupDns =
        [
            "cn=app-support,ou=groups,dc=example,dc=com"
        ];
        private static readonly string[] kExpectedMissingUserIdentifiers = ["missing.user", "missing.user"];
        private static readonly string[] kExpectedGroupOnlyResponsibleDns =
        [
            "cn=group1,ou=groups,dc=example,dc=com"
        ];
        private static readonly string[] kExpectedMainAndSupportIdentifiers = ["main.user", "support.user"];
        private static readonly string[] kExpectedSupportingResponsibleDns =
        [
            "cn=support.user,ou=users,dc=example,dc=com",
            "cn=group1,ou=groups,dc=example,dc=com"
        ];
        private static readonly int[] kExpectedCheckedOwnerIds = [36];
        private static readonly string[] kExpectedHandledUserDnsMixedUserOrGroup =
        [
            "cn=user-or-group,ou=mixed,dc=example,dc=com"
        ];
        private static readonly string[] kExpectedHandledUserDnsUserOneAndTwo =
        [
            "cn=user1,ou=users,dc=example,dc=com",
            "cn=user2,ou=users,dc=example,dc=com"
        ];
        private static readonly string[] kExpectedExistingRoles = ["roleA", "roleB"];
        private static readonly string[] kExpectedSupportRoles = ["supportRole"];
        private static readonly string[] kExpectedMainRoles = ["mainRole"];
        private static readonly int[] kExpectedParsedKeys = [1, 2];
        private static readonly string[] kExpectedSupportingRoles = ["roleA", "roleB"];

        [SetUp]
        public void Initialize()
        {
            // No setup required for these tests
        }

        [Test]
        public void BuildOwnerResponsibles_UsesSortOrderKeyPositions()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-A",
                ExtAppId = "APP-1",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] = ["cn=user1,dc=example,dc=com"],
                    ["2"] = ["cn=group1,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(result.Exists(r => r.Dn == "cn=user1,dc=example,dc=com" && r.ResponsibleTypeId == 1), Is.True);
            Assert.That(result.Exists(r => r.Dn == "cn=group1,dc=example,dc=com" && r.ResponsibleTypeId == 2), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_MapsNumericKeysBySortOrderPosition()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2,
                ["Escalation"] = 3
            });
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 1 },
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 2 },
                new OwnerResponsibleType { Id = 3, Name = "Escalation", SortOrder = 3 }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-A1",
                ExtAppId = "APP-1A",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] = ["cn=first,dc=example,dc=com"],
                    ["2"] = ["cn=second,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(result.Exists(r => r.Dn == "cn=first,dc=example,dc=com" && r.ResponsibleTypeId == 2), Is.True);
            Assert.That(result.Exists(r => r.Dn == "cn=second,dc=example,dc=com" && r.ResponsibleTypeId == 1), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_MapsNonSequentialNumericKeysByOrder()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2
            });
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 1 },
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 2 }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-A2",
                ExtAppId = "APP-1B",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["10"] = ["cn=first,dc=example,dc=com"],
                    ["20"] = ["cn=second,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(result.Exists(r => r.Dn == "cn=first,dc=example,dc=com" && r.ResponsibleTypeId == 2), Is.True);
            Assert.That(result.Exists(r => r.Dn == "cn=second,dc=example,dc=com" && r.ResponsibleTypeId == 1), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_MapsOnlyActiveTypesByOrder()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2
            });
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 1, Active = false },
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 2, Active = true }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-A2-ActiveOnly",
                ExtAppId = "APP-1B-2",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] = ["cn=first,dc=example,dc=com"],
                    ["2"] = ["cn=second,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result.Exists(r => r.Dn == "cn=first,dc=example,dc=com" && r.ResponsibleTypeId == 2), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_OmitsWholeOwnerWhenAnyKeyIsNonNumeric()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2,
                ["Escalation"] = 3
            });
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 1 },
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 2 },
                new OwnerResponsibleType { Id = 3, Name = "Escalation", SortOrder = 3 }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-A3",
                ExtAppId = "APP-1C",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["10"] = ["cn=first,dc=example,dc=com"],
                    ["x"] = ["cn=invalid,dc=example,dc=com"],
                    ["20"] = ["cn=second,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Is.Empty);
        }

        [Test]
        public void BuildOwnerResponsibles_SkipsUnknownKeysAndContinues()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Known"] = 7
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-B",
                ExtAppId = "APP-2",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["99"] = ["cn=ignored,dc=example,dc=com"],
                    ["1"] = ["cn=kept,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Dn, Is.EqualTo("cn=kept,dc=example,dc=com"));
            Assert.That(result[0].ResponsibleTypeId, Is.EqualTo(7));
        }

        [Test]
        public void BuildOwnerResponsibles_DeduplicatesPerTypeAndDnAndTrims()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-C",
                ExtAppId = "APP-3",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] =
                    [
                        " cn=user1,dc=example,dc=com ",
                        "cn=user1,dc=example,dc=com",
                        "   "
                    ]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].Dn, Is.EqualTo("cn=user1,dc=example,dc=com"));
            Assert.That(result[0].ResponsibleTypeId, Is.EqualTo(1));
        }

        [Test]
        public void BuildOwnerResponsibles_FallsBackToLegacyWhenResponsiblesMissing()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2,
                ["Escalation"] = 3
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-D",
                ExtAppId = "APP-4",
                MainUser = "cn=main,dc=example,dc=com",
                Responsibles = null
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result.Exists(r => r.Dn == "cn=main,dc=example,dc=com" && r.ResponsibleTypeId == 1), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_DoesNotUseLegacyWhenResponsiblesPresentButEmpty()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-E",
                ExtAppId = "APP-5",
                MainUser = "cn=main,dc=example,dc=com",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] = []
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result.Exists(r => r.Dn == "cn=main,dc=example,dc=com" && r.ResponsibleTypeId == 1), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_UsesLegacyWhenResponsiblesDictionaryIsEmpty()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-E2",
                ExtAppId = "APP-5-2",
                MainUser = "cn=main,dc=example,dc=com",
                Responsibles = []
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result.Exists(r => r.Dn == "cn=main,dc=example,dc=com" && r.ResponsibleTypeId == 1), Is.True);
        }

        [Test]
        public void BuildOwnerResponsibles_LegacySkipsInactiveTypes()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 1, Active = false },
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 2, Active = true },
                new OwnerResponsibleType { Id = 3, Name = "Escalation", SortOrder = 3, Active = false }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-E3",
                ExtAppId = "APP-5-3",
                MainUser = "cn=main,dc=example,dc=com",
                Responsibles = []
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Is.Empty);
        }

        [Test]
        public void BuildOwnerResponsibles_UsesTrimmedNumericKey()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-F",
                ExtAppId = "APP-6",
                Responsibles = new Dictionary<string, List<string>>
                {
                    [" 1 "] = ["cn=user1,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(1));
            Assert.That(result[0].ResponsibleTypeId, Is.EqualTo(1));
        }

        [Test]
        public void BuildOwnerResponsibles_KeepsSameDnAcrossDifferentTypes()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1,
                ["Supporting"] = 2
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-G",
                ExtAppId = "APP-7",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] = ["cn=user1,dc=example,dc=com"],
                    ["2"] = ["cn=user1,dc=example,dc=com"]
                }
            };

            List<OwnerResponsible> result = InvokeBuildOwnerResponsibles(import, incomingApp);

            Assert.That(result, Has.Count.EqualTo(2));
            Assert.That(result.Exists(r => r.ResponsibleTypeId == 1), Is.True);
            Assert.That(result.Exists(r => r.ResponsibleTypeId == 2), Is.True);
        }

        [Test]
        public void TryResolveOwnerLifeCycleStateId_ReturnsTrueAndNullForEmptyState()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Active"] = 10
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-L1",
                ExtAppId = "APP-L1",
                OwnerLifecycleState = "   "
            };

            (bool ok, int? id) = InvokeTryResolveOwnerLifeCycleStateId(import, incomingApp);

            Assert.That(ok, Is.True);
            Assert.That(id, Is.Null);
        }

        [Test]
        public void TryResolveOwnerLifeCycleStateId_ResolvesKnownState_CaseInsensitiveAndTrimmed()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Active"] = 10,
                ["Frozen"] = 20
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-L2",
                ExtAppId = "APP-L2",
                OwnerLifecycleState = "  frozen  "
            };

            (bool ok, int? id) = InvokeTryResolveOwnerLifeCycleStateId(import, incomingApp);

            Assert.That(ok, Is.True);
            Assert.That(id, Is.EqualTo(20));
        }

        [Test]
        public void TryResolveOwnerLifeCycleStateId_ReturnsFalseForUnknownState()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Active"] = 10
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-L3",
                ExtAppId = "APP-L3",
                OwnerLifecycleState = "UnknownState"
            };

            (bool ok, int? id) = InvokeTryResolveOwnerLifeCycleStateId(import, incomingApp);

            Assert.That(ok, Is.False);
            Assert.That(id, Is.Null);
        }

        [Test]
        public void ParseRolesWithImport_ParsesLegacyArrayIntoSupportingType()
        {
            Dictionary<int, List<string>> parsed = InvokeParseRolesWithImport("[\"roleA\",\"roleB\"]");

            Assert.That(parsed.Keys, Is.EquivalentTo(new[] { GlobalConst.kOwnerResponsibleTypeSupporting }));
            Assert.That(parsed[GlobalConst.kOwnerResponsibleTypeSupporting], Is.EquivalentTo(kExpectedSupportingRoles));
        }

        [Test]
        public void ParseRolesWithImport_ParsesTypeMappingAndSkipsInvalidKeys()
        {
            Dictionary<int, List<string>> parsed = InvokeParseRolesWithImport("{\"1\":[\"mainRole\"],\"x\":[\"ignored\"],\"2\":[\"supportRole\"]}");

            Assert.That(parsed.Keys, Is.EquivalentTo(kExpectedParsedKeys));
            Assert.That(parsed[1], Is.EquivalentTo(kExpectedMainRoles));
            Assert.That(parsed[2], Is.EquivalentTo(kExpectedSupportRoles));
        }

        [Test]
        public void ParseRolesWithImport_DropsRolesBeyondOwnerScope()
        {
            Dictionary<int, List<string>> parsed = AppDataImport.ParseRolesWithImport(
                "{\"1\":[\"admin\",\"modeller\",\"auditor\"],\"2\":[\"reporter-viewall\",\"reporter\"]}");

            Assert.That(parsed[1], Is.EqualTo(new List<string> { Roles.Modeller }));
            Assert.That(parsed[2], Is.EqualTo(new List<string> { Roles.Reporter }));
        }

        [Test]
        public void ParseRolesWithImport_ReturnsEmptyForWhitespaceInput()
        {
            Dictionary<int, List<string>> parsed = InvokeParseRolesWithImport("   ");

            Assert.That(parsed, Is.Empty);
        }

        [Test]
        public async Task ApplyRolesToResponsibles_Skips_WhenNoRolesConfiguredForType()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1
            });
            SetInternalLdap(import, null);
            List<OwnerResponsible> responsibles =
            [
                new() { Dn = "cn=user1,dc=example,dc=com", ResponsibleTypeId = 1 }
            ];
            Dictionary<int, List<string>> rolesByType = new()
            {
                [2] = ["anyRole"]
            };

            await Assert.DoesNotThrowAsync(async () => await InvokeApplyRolesToResponsibles(import, responsibles, rolesByType));
        }

        [Test]
        public async Task ApplyRolesToResponsibles_Skips_WhenFilteringRemovesAllRoles()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1
            });
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 1, Active = true, AllowModelling = false, AllowRecertification = false }
            ]);
            SetInternalLdap(import, null);
            List<OwnerResponsible> responsibles =
            [
                new() { Dn = "cn=user2,dc=example,dc=com", ResponsibleTypeId = 1 }
            ];
            Dictionary<int, List<string>> rolesByType = new()
            {
                [1] = [Roles.Modeller, Roles.Recertifier]
            };

            await Assert.DoesNotThrowAsync(async () => await InvokeApplyRolesToResponsibles(import, responsibles, rolesByType));
        }

        [Test]
        public async Task ApplyRolesToResponsibles_CallsUpdateRoles_WhenFilteredRolesRemain()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Main"] = 1
            });
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 1, Active = true, AllowModelling = false, AllowRecertification = false }
            ]);
            SetInternalLdap(import, null);
            List<OwnerResponsible> responsibles =
            [
                new() { Dn = "cn=user3,dc=example,dc=com", ResponsibleTypeId = 1 }
            ];
            Dictionary<int, List<string>> rolesByType = new()
            {
                [1] = ["ReadOnlyRole"]
            };

            await Assert.ThrowsAsync<NullReferenceException>(async () => await InvokeApplyRolesToResponsibles(import, responsibles, rolesByType));
        }

        [Test]
        public void GetRolesForType_ReturnsConfiguredRoles_AndEmptyWhenMissing()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            SetRolesByType(import, new Dictionary<int, List<string>>
            {
                [7] = ["roleA", "roleB"]
            });

            List<string> existing = InvokeGetRolesForType(import, 7);
            List<string> missing = InvokeGetRolesForType(import, 8);

            Assert.That(existing, Is.EquivalentTo(kExpectedExistingRoles));
            Assert.That(missing, Is.Empty);
        }

        [Test]
        public void IsResponsibleTypeActive_ReturnsTrueOnlyForActiveType()
        {
            AppDataImport import = CreateImportWithTypeMap(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 1, Name = "Main", SortOrder = 1, Active = true },
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 2, Active = false }
            ]);

            bool active = InvokeIsResponsibleTypeActive(import, 1);
            bool inactive = InvokeIsResponsibleTypeActive(import, 2);
            bool missing = InvokeIsResponsibleTypeActive(import, 3);

            Assert.That(active, Is.True);
            Assert.That(inactive, Is.False);
            Assert.That(missing, Is.False);
        }

        [Test]
        public async Task AddAllResponsiblesToUiUser_IgnoresWhitespaceAndDuplicates_WhenNoLdapsConfigured()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetConnectedLdaps(import, []);
            List<OwnerResponsible> responsibles =
            [
                new() { Dn = "cn=user1,dc=example,dc=com" },
                new() { Dn = " cn=user1,dc=example,dc=com " },
                new() { Dn = "   " },
                new() { Dn = "" }
            ];

            await Assert.DoesNotThrowAsync(async () => await InvokeAddAllResponsiblesToUiUser(import, responsibles));
        }

        [Test]
        public async Task AddResponsibleDnToUiUser_DoesNothing_WhenNoConnectedLdaps()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetConnectedLdaps(import, []);
            HashSet<string> handledUserDns = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> handledGroupDnsByLdap = new(StringComparer.OrdinalIgnoreCase);

            await InvokeAddResponsibleDnToUiUser(import, "cn=group1,dc=example,dc=com", handledUserDns, handledGroupDnsByLdap);

            Assert.That(handledUserDns, Is.Empty);
            Assert.That(handledGroupDnsByLdap, Is.Empty);
        }

        [Test]
        public async Task AddResponsibleDnToUiUser_SkipsGroupProcessing_WhenGroupKeyAlreadyHandled()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetConnectedLdaps(import,
            [
                new Ldap
                {
                    Id = 5,
                    UserSearchPath = "ou=users,dc=example,dc=com"
                }
            ]);
            HashSet<string> handledUserDns = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> handledGroupDnsByLdap = new(StringComparer.OrdinalIgnoreCase)
            {
                "5|cn=group1,dc=example,dc=com"
            };

            await InvokeAddResponsibleDnToUiUser(import, "cn=group1,dc=example,dc=com", handledUserDns, handledGroupDnsByLdap);

            Assert.That(handledUserDns, Is.Empty);
            Assert.That(handledGroupDnsByLdap.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task AddResponsibleDnToUiUser_ImportsUsersFromGroupDn_OutsideConfiguredGroupPath()
        {
            ResolverTestAppDataImport import = new(
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, UiUser>(StringComparer.OrdinalIgnoreCase)
                {
                    ["cn=user1,ou=users,dc=example,dc=com"] = new() { Dn = "cn=user1,ou=users,dc=example,dc=com", Name = "user1" },
                    ["cn=user2,ou=users,dc=example,dc=com"] = new() { Dn = "cn=user2,ou=users,dc=example,dc=com", Name = "user2" }
                },
                new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["cn=group1,ou=external-groups,dc=example,dc=com"] =
                    [
                        "cn=user1,ou=users,dc=example,dc=com",
                        "cn=user2,ou=users,dc=example,dc=com"
                    ]
                });
            SetConnectedLdaps(import,
            [
                new Ldap
                {
                    Id = 5,
                    GroupSearchPath = "ou=internal-groups,dc=example,dc=com"
                }
            ]);
            HashSet<string> handledUserDns = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> handledGroupDnsByLdap = new(StringComparer.OrdinalIgnoreCase);

            await InvokeAddResponsibleDnToUiUser(import, "cn=group1,ou=external-groups,dc=example,dc=com", handledUserDns, handledGroupDnsByLdap);

            Assert.That(handledGroupDnsByLdap.Contains("5|cn=group1,ou=external-groups,dc=example,dc=com"), Is.True);
            Assert.That(handledUserDns, Is.EquivalentTo(kExpectedHandledUserDnsUserOneAndTwo));
        }

        [Test]
        public async Task AddResponsibleDnToUiUser_TriesDnAsUserBeforeResolvingGroupMembers()
        {
            ResolverTestAppDataImport import = new(
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, UiUser>(StringComparer.OrdinalIgnoreCase)
                {
                    ["cn=user-or-group,ou=mixed,dc=example,dc=com"] = new() { Dn = "cn=user-or-group,ou=mixed,dc=example,dc=com", Name = "mixedUser" }
                },
                new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["cn=user-or-group,ou=mixed,dc=example,dc=com"] =
                    [
                        "cn=group-member,ou=users,dc=example,dc=com"
                    ]
                });
            SetConnectedLdaps(import,
            [
                new Ldap
                {
                    Id = 5,
                    GroupSearchPath = "ou=groups,dc=example,dc=com"
                }
            ]);
            HashSet<string> handledUserDns = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> handledGroupDnsByLdap = new(StringComparer.OrdinalIgnoreCase);

            await InvokeAddResponsibleDnToUiUser(import, "cn=user-or-group,ou=mixed,dc=example,dc=com", handledUserDns, handledGroupDnsByLdap);

            Assert.That(handledUserDns, Is.EquivalentTo(kExpectedHandledUserDnsMixedUserOrGroup));
            Assert.That(handledGroupDnsByLdap, Is.Empty);
        }

        /// <summary>
        /// Writing responsibles to uiuser only serves later email resolution. When the API
        /// drops out there, the remaining responsibles must still be tried and the app must
        /// not be reported as failed, which would also skip its recertification setup.
        /// </summary>
        [Test]
        public async Task AddAllResponsiblesToUiUser_WhenUpsertCannotReachApi_ContinuesWithRemainingResponsibles()
        {
            UnreachableUpsertApiConnection apiConnection = new();
            ResolverTestAppDataImport import = new(
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, UiUser>(StringComparer.OrdinalIgnoreCase)
                {
                    ["cn=user1,ou=users,dc=example,dc=com"] = new() { Dn = "cn=user1,ou=users,dc=example,dc=com", Name = "user1" },
                    ["cn=user2,ou=users,dc=example,dc=com"] = new() { Dn = "cn=user2,ou=users,dc=example,dc=com", Name = "user2" }
                },
                apiConnection: apiConnection);
            List<OwnerResponsible> responsibles =
            [
                new() { Dn = "cn=user1,ou=users,dc=example,dc=com" },
                new() { Dn = "cn=user2,ou=users,dc=example,dc=com" }
            ];

            await InvokeAddAllResponsiblesToUiUser(import, responsibles);

            Assert.That(apiConnection.UpsertCount, Is.EqualTo(2));
        }

        [Test]
        public async Task ConvertLdapToUiUser_ReturnsNull_WhenNoUserSearchPathMatchesDn()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetConnectedLdaps(import,
            [
                new Ldap
                {
                    Id = 7,
                    UserSearchPath = "ou=users,dc=example,dc=com"
                }
            ]);

            UiUser? uiUser = await InvokeConvertLdapToUiUser(import, "cn=user3,ou=other,dc=example,dc=com");

            Assert.That(uiUser, Is.Null);
        }

        [Test]
        public async Task ConvertLdapToUiUser_MapsDirectoryUserAndGlobalTenant()
        {
            const string userDn = "uid=user1,ou=users,dc=example,dc=com";
            RecordingLdapClient ldapClient = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(userDn,
                    new LdapAttribute("uid", "user1"),
                    new LdapAttribute("givenName", "Test"),
                    new LdapAttribute("sn", "User"),
                    new LdapAttribute("mail", "user1@example.test"))
            };
            TestableLdap ldap = new(ldapClient)
            {
                Id = 7,
                UserSearchPath = "ou=users,dc=example,dc=com",
                GlobalTenantName = "tenant-a"
            };
            TenantQueryApiConnection apiConnection = new();
            using AppDataImport import = new(apiConnection, new GlobalConfig());
            SetConnectedLdaps(import, [ldap]);

            UiUser? uiUser = await InvokeConvertLdapToUiUser(import, userDn);

            Assert.That(uiUser, Is.Not.Null);
            Assert.That(uiUser!.Name, Is.EqualTo("user1"));
            Assert.That(uiUser.Email, Is.EqualTo("user1@example.test"));
            Assert.That(uiUser.Tenant?.Id, Is.EqualTo(12));
            Assert.That(apiConnection.TenantLookups, Is.EqualTo(1));
        }

        [Test]
        public async Task DeriveTenantFromLdap_UsesDefaultAndTenantLevel()
        {
            TenantQueryApiConnection apiConnection = new();
            using AppDataImport import = new(apiConnection, new GlobalConfig());
            MethodInfo derive = typeof(AppDataImport).GetMethod("DeriveTenantFromLdap", BindingFlags.NonPublic | BindingFlags.Instance)!;
            LdapEntry user = LdapTestSupport.CreateEntry("uid=user1,ou=tenant-a,ou=users,dc=example,dc=com");

            Tenant defaultTenant = await (Task<Tenant>)derive.Invoke(import, [new Ldap(), user])!;
            Tenant derivedTenant = await (Task<Tenant>)derive.Invoke(import, [new Ldap { TenantLevel = 1 }, user])!;

            Assert.That(defaultTenant.Id, Is.EqualTo(GlobalConst.kTenant0Id));
            Assert.That(derivedTenant.Id, Is.EqualTo(12));
            Assert.That(apiConnection.TenantLookups, Is.EqualTo(1));
        }

        private sealed class TenantQueryApiConnection : JobTestApiConnectionBase
        {
            public int TenantLookups { get; private set; }

            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, QueryChunkingOptions? chunkingOptions)
            {
                if (query == AuthQueries.getTenantId)
                {
                    TenantLookups++;
                    return Task.FromResult((QueryResponseType)(object)new[] { new Tenant { Id = 12 } });
                }
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }

        [Test]
        public async Task Run_InitializesActiveResponsibleTypesAndLifecycleStates()
        {
            ImportInitializationApiConnection apiConnection = new();
            SimulatedGlobalConfig config = new() { ImportAppDataPath = "[]", ModNamingConvention = "{}" };
            using AppDataImport import = new(apiConnection, config);

            List<string> failures = await import.Run();

            Assert.That(failures, Is.Empty);
            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnerResponsibleTypes));
            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnerLifeCycleStates));
            Assert.That(InvokeIsResponsibleTypeActive(import, 7), Is.True);
            Assert.That(InvokeTryResolveOwnerLifeCycleStateId(import, new ModellingImportAppData { OwnerLifecycleState = "active" }).id, Is.EqualTo(9));
        }

        [Test]
        public async Task ImportSingleSource_RecordsMissingFileAsFailure()
        {
            ImportInitializationApiConnection apiConnection = new();
            using AppDataImport import = new(apiConnection, new SimulatedGlobalConfig());
            List<string> failures = [];
            string missingFile = Path.Combine(Path.GetTempPath(), $"missing-app-import-{Guid.NewGuid():N}.json");
            MethodInfo method = typeof(AppDataImport).GetMethod("ImportSingleSource", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await (Task)method.Invoke(import, [missingFile, failures, new OwnerChangeImportTracker(apiConnection), CancellationToken.None])!;

            Assert.That(failures, Is.EqualTo((string[])[missingFile]));
            Assert.That(apiConnection.Queries, Does.Contain(MonitorQueries.addDataImportLogEntry));
        }

        [Test]
        public async Task ImportApps_LogsFailedAppWithoutDeactivatingOtherSources()
        {
            ImportInitializationApiConnection apiConnection = new();
            using AppDataImport import = new(apiConnection, new SimulatedGlobalConfig());
            SetImportedApps(import, [new ModellingImportAppData
            {
                Name = "Unknown lifecycle", ExtAppId = "app-1", OwnerLifecycleState = "missing"
            }]);
            MethodInfo method = typeof(AppDataImport).GetMethod("ImportApps", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await (Task)method.Invoke(import, ["apps.json", new OwnerChangeImportTracker(apiConnection), CancellationToken.None])!;

            Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnersWithNetworks));
            Assert.That(apiConnection.Queries.Count(query => query == MonitorQueries.addDataImportLogEntry), Is.EqualTo(2));
            Assert.That(apiConnection.Queries, Does.Not.Contain(OwnerQueries.deactivateOwner));
        }

        [Test]
        public async Task NormalizeImportedUserReferences_KeepsNullResponsibles()
        {
            using AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());

            ModellingImportAppData result = await InvokeNormalizeImportedUserReferences(import,
                new ModellingImportAppData { Name = "app", ExtAppId = "app-1", Responsibles = null });

            Assert.That(result.Responsibles, Is.Null);
        }

        [Test]
        public void BuildResponsiblesByKey_SkipsBlankDns()
        {
            MethodInfo method = typeof(AppDataImport).GetMethod("BuildResponsiblesByKey", BindingFlags.NonPublic | BindingFlags.Static)!;
            Dictionary<string, OwnerResponsible> result = (Dictionary<string, OwnerResponsible>)method.Invoke(null,
                [new List<OwnerResponsible> { new() { Dn = "" }, new() { Dn = "cn=user,dc=example,dc=com" } }])!;

            Assert.That(result, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ResolveImportedIdentifiers_VisitsConfiguredLdap()
        {
            RecordingLdapClient ldapClient = new();
            TestableLdap ldap = new(ldapClient)
            {
                Id = 7,
                UserSearchPath = "",
                GroupSearchPath = "ou=groups,dc=example,dc=com"
            };
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetConnectedLdaps(import, [ldap]);

            string? userDn = await import.ResolveUserIdentifier("missing");
            string? groupDn = await import.ResolveGroupIdentifier("missing");

            Assert.That(userDn, Is.Null);
            Assert.That(groupDn, Is.Null);
        }

        [Test]
        public async Task UpdateRoles_AddsMissingRoleAndRemoveRoleUsesSameDn()
        {
            const string userDn = "uid=user1,ou=users,dc=example,dc=com";
            const string roleDn = "cn=modeller,ou=roles,dc=example,dc=com";
            RecordingLdapClient ldapClient = new()
            {
                ReadResult = LdapTestSupport.CreateEntry(roleDn)
            };
            TestableLdap ldap = new(ldapClient)
            {
                RoleSearchPath = "ou=roles,dc=example,dc=com"
            };
            using AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetInternalLdap(import, ldap);
            MethodInfo update = typeof(AppDataImport).GetMethod("UpdateRoles", BindingFlags.NonPublic | BindingFlags.Instance)!;
            MethodInfo remove = typeof(AppDataImport).GetMethod("RemoveRoleFromDn", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await (Task)update.Invoke(import, [userDn, new List<string> { "modeller" }])!;
            await (Task)remove.Invoke(import, [userDn, "modeller"])!;

            Assert.That(ldapClient.ReadCalls, Does.Contain(roleDn));
            Assert.That(ldapClient.ModifyCalls, Has.Count.EqualTo(1));
        }

        private sealed class ImportInitializationApiConnection : JobTestApiConnectionBase
        {
            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, QueryChunkingOptions? chunkingOptions)
            {
                object? response = query switch
                {
                    string q when q == AuthQueries.getLdapConnections => new List<Ldap>
                    {
                        new() { Id = 1, UserSearchPath = "dc=fworch,dc=internal", GroupSearchPath = "ou=groups,dc=fworch,dc=internal" }
                    },
                    string q when q == OwnerQueries.getOwnerResponsibleTypes => new List<OwnerResponsibleType>
                    {
                        new() { Id = 7, Name = "Main", Active = true }, new() { Id = 8, Name = "Inactive", Active = false }
                    },
                    string q when q == OwnerQueries.getOwnerLifeCycleStates => new List<OwnerLifeCycleState>
                    {
                        new() { Id = 9, Name = "active", ActiveState = true }
                    },
                    string q when q == MonitorQueries.addDataImportLogEntry => new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = 1 }] },
                    _ => null
                };
                return response == null ? ReturnEmptyOrDefault<QueryResponseType>() : Task.FromResult((QueryResponseType)response);
            }
        }

        [Test]
        public async Task ResolveImportedUserIdentifierToDn_ReturnsNullWithoutLdaps()
        {
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());

            string? resolvedDn = await import.ResolveUserIdentifier("user-a");

            Assert.That(resolvedDn, Is.Null);
        }

        [Test]
        public async Task ResolveImportedUserIdentifierToDn_ResolvesOnlyAUniqueExactMatch()
        {
            RecordingLdapClient uniqueClient = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(LdapTestSupport.CreateEntry("uid=user-a,ou=users,dc=example,dc=com"))
            };
            RecordingLdapClient ambiguousClient = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(
                    LdapTestSupport.CreateEntry("uid=user-a,ou=users,dc=example,dc=com"),
                    LdapTestSupport.CreateEntry("uid=user-a2,ou=users,dc=example,dc=com"))
            };

            string? uniqueDn = await CreateResolverWithDirectory(uniqueClient).ResolveUserIdentifier("user-a");
            string? ambiguousDn = await CreateResolverWithDirectory(ambiguousClient).ResolveUserIdentifier("user-a");

            Assert.Multiple(() =>
            {
                Assert.That(uniqueDn, Is.EqualTo("uid=user-a,ou=users,dc=example,dc=com"));
                Assert.That(uniqueClient.SearchCalls.Single().Filter, Does.Contain("uid=user-a)").And.Not.Contain("*"));
                Assert.That(ambiguousDn, Is.Null);
            });
        }

        [TestCase("*")]
        [TestCase("adm*")]
        public async Task ResolveImportedResponsibleIdentifierToDn_RefusesWildcards(string identifier)
        {
            RecordingLdapClient client = new()
            {
                SearchResults = LdapTestSupport.CreateSearchResults(LdapTestSupport.CreateEntry("uid=admin,ou=users,dc=example,dc=com"))
            };
            BaseResolverTestAppDataImport import = CreateResolverWithDirectory(client);

            string? resolvedDn = await import.ResolveResponsibleIdentifier(identifier);

            Assert.Multiple(() =>
            {
                Assert.That(resolvedDn, Is.Null);
                Assert.That(client.SearchCalls, Is.Empty);
            });
        }

        private static BaseResolverTestAppDataImport CreateResolverWithDirectory(RecordingLdapClient ldapClient)
        {
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            TestableLdap ldap = new(ldapClient)
            {
                Id = kDirectoryLdapId,
                Type = (int)LdapType.OpenLdap,
                UserSearchPath = "ou=users,dc=example,dc=com",
                GroupSearchPath = "ou=groups,dc=example,dc=com"
            };
            SetConnectedLdaps(import, [ldap]);
            return import;
        }

        [Test]
        public async Task ResolveImportedGroupIdentifierToDn_ReturnsNullWithoutLdaps()
        {
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());

            string? resolvedDn = await import.ResolveGroupIdentifier("group-a");

            Assert.That(resolvedDn, Is.Null);
        }

        [Test]
        public async Task ResolveImportedResponsibleIdentifierToDn_ReturnsNullWithoutLdaps()
        {
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());

            string? resolvedDn = await import.ResolveResponsibleIdentifier("mixed-a");

            Assert.That(resolvedDn, Is.Null);
        }

        [Test]
        public async Task ResolveImportedUiUser_ReturnsNullWithoutLdaps()
        {
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());

            UiUser? resolvedUser = await import.ResolveUiUser("cn=user,dc=example,dc=com");

            Assert.That(resolvedUser, Is.Null);
        }

        [Test]
        public async Task ResolveImportedGroupMembers_ReturnsEmptyForEmptyGroupDn()
        {
            BaseResolverTestAppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());

            List<string> resolvedMembers = await import.ResolveGroupMembers(new Ldap(), "");

            Assert.That(resolvedMembers, Is.Empty);
        }

        [Test]
        public async Task DeactivateMissingApps_DeactivatesOnlyActiveAppsFromSameSourceThatAreMissingInImport()
        {
            AppDataImportFlowTestApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            OwnerChangeImportTracker tracker = new(apiConn);
            List<FwoOwner> existingApps =
            [
                new() { Id = 1, ExtAppId = "APP-1", ImportSource = "SRC-A", Active = true },
                new() { Id = 2, ExtAppId = "APP-2", ImportSource = "SRC-A", Active = true },
                new() { Id = 3, ExtAppId = "APP-3", ImportSource = "SRC-A", Active = false },
                new() { Id = 4, ExtAppId = "APP-4", ImportSource = "SRC-B", Active = true }
            ];
            List<ModellingImportAppData> importedApps =
            [
                new() { Name = "Imported2", ExtAppId = "APP-2", ImportSource = "SRC-A" }
            ];

            (int deleted, int failed) = await InvokeDeactivateMissingApps(import, "SRC-A", existingApps, importedApps, tracker);

            Assert.That(deleted, Is.EqualTo(1));
            Assert.That(failed, Is.EqualTo(0));
            Assert.That(apiConn.DeactivateOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task DeactivateMissingApps_CountsFailures_WhenDeactivateThrows()
        {
            AppDataImportFlowTestApiConn apiConn = new();
            apiConn.FailDeactivateOwnerIds.Add(2);
            AppDataImport import = new(apiConn, new GlobalConfig());
            OwnerChangeImportTracker tracker = new(apiConn);
            List<FwoOwner> existingApps =
            [
                new() { Id = 1, ExtAppId = "APP-1", ImportSource = "SRC-A", Active = true },
                new() { Id = 2, ExtAppId = "APP-2", ImportSource = "SRC-A", Active = true }
            ];

            (int deleted, int failed) = await InvokeDeactivateMissingApps(import, "SRC-A", existingApps, [], tracker);

            Assert.That(deleted, Is.EqualTo(1));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(apiConn.DeactivateOwnerCalls, Is.EqualTo(2));
            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task ImportAppServers_AddsMissingServerAndMarksStaleExistingServerDeleted()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(50, "SRC-SRV")] =
            [
                new ModellingAppServer
                {
                    Id = 900,
                    AppId = 50,
                    Name = "stale",
                    Ip = "10.0.0.9/32",
                    IpEnd = "10.0.0.9/32",
                    ImportSource = "SRC-SRV",
                    CustomType = 0,
                    IsDeleted = false
                }
            ];
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-50",
                ImportSource = "SRC-SRV",
                AppServers =
                [
                    new() { Name = "new-server", Ip = "10.0.0.1/32", IpEnd = "" }
                ]
            };

            await InvokeImportAppServers(import, incomingApp, 50);

            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastNewAppServerIpEnd, Is.EqualTo("10.0.0.1/32"));
            Assert.That(apiConn.SetAppServerDeletedStates, Does.Contain((900L, true)));
            Assert.That(apiConn.AddHistoryEntryCalls, Is.EqualTo(2));
        }

        private static readonly List<long> kClosedProdLabel = [1L];
        private static readonly List<ModellingImportLabel> kStageTestLabels = [new() { Key = "Stage", Value = "Test" }];
        private static readonly List<ModellingImportLabel> kNoLabels = [];
        private static readonly List<ModellingImportLabel> kStageProdLabels = [new() { Key = "Stage", Value = "Prod" }];
        private static readonly List<(long, long, long)> kTestLabelOnExistingServer = [(910, 2, 55)];
        private static readonly List<(long, long, long)> kTestLabelOnNewServer = [(777, 2, 55)];
        private static readonly List<char> kOwnerChangeOnly = [ChangelogActionType.CHANGE];

        private static (AppDataImportSaveAppApiConn apiConn, AppDataImport import) BuildLabelledServerImport(int appId, bool deleted = false)
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(appId, "SRC-SRV")] =
            [
                new ModellingAppServer
                {
                    Id = 910,
                    AppId = appId,
                    Name = "labelled",
                    Ip = "10.0.1.1/32",
                    IpEnd = "10.0.1.1/32",
                    ImportSource = "SRC-SRV",
                    CustomType = 0,
                    IsDeleted = deleted
                }
            ];
            apiConn.LabelIdsByKeyValue[("Stage", "Prod")] = 1;
            apiConn.LabelIdsByKeyValue[("Stage", "Test")] = 2;
            apiConn.ActiveOwnerNetworkLabels.Add(new OwnerNetworkLabel { OwnerNetworkId = 910, LabelId = 1 });
            return (apiConn, import);
        }

        private static ModellingImportAppData BuildLabelledApp(List<ModellingImportLabel>? labels, string ip = "10.0.1.1/32")
        {
            return new()
            {
                Name = "App-60",
                ExtAppId = "APP-60",
                ImportSource = "SRC-SRV",
                AppServers = [new() { Name = "labelled", Ip = ip, IpEnd = ip, Labels = labels }]
            };
        }

        [Test]
        public async Task ImportAppServers_ReplacesChangedLabelsOfExistingServer()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(60);

            await InvokeImportAppServers(import, BuildLabelledApp(kStageTestLabels), 60);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.RemovedOwnerNetworkLabels, Has.Count.EqualTo(1));
                Assert.That(apiConn.RemovedOwnerNetworkLabels[0].ownerNetworkId, Is.EqualTo(910));
                Assert.That(apiConn.RemovedOwnerNetworkLabels[0].labelIds, Is.EqualTo(kClosedProdLabel));
                Assert.That(apiConn.RemovedOwnerNetworkLabels[0].eventId, Is.EqualTo(55));
                Assert.That(apiConn.AddedOwnerNetworkLabels, Is.EqualTo(kTestLabelOnExistingServer));
                Assert.That(apiConn.AddLabelChangeEventCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task ImportAppServers_LeavesLabelsUntouchedWithoutLabelsField()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(61);

            await InvokeImportAppServers(import, BuildLabelledApp(null), 61);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.RemovedOwnerNetworkLabels, Is.Empty);
                Assert.That(apiConn.AddedOwnerNetworkLabels, Is.Empty);
                Assert.That(apiConn.AddLabelChangeEventCalls, Is.EqualTo(0));
            });
        }

        [Test]
        public async Task ImportAppServers_RemovesAllLabelsForEmptyLabelList()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(62);

            await InvokeImportAppServers(import, BuildLabelledApp(kNoLabels), 62);

            Assert.That(apiConn.RemovedOwnerNetworkLabels.Select(removal => removal.labelIds).Single(), Is.EqualTo(kClosedProdLabel));
            Assert.That(apiConn.AddedOwnerNetworkLabels, Is.Empty);
        }

        [Test]
        public async Task ImportAppServers_ClosesLabelsOfDeletedServerAndLabelsNewServer()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(63);

            await InvokeImportAppServers(import, BuildLabelledApp(kStageTestLabels, "10.0.1.2/32"), 63);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.SetAppServerDeletedStates, Does.Contain((910L, true)));
                Assert.That(apiConn.RemovedOwnerNetworkLabels.Select(removal => removal.ownerNetworkId).Single(), Is.EqualTo(910));
                Assert.That(apiConn.AddedOwnerNetworkLabels, Is.EqualTo(kTestLabelOnNewServer));
                Assert.That(apiConn.AddLabelChangeEventCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task ImportAppServers_ReappliesLabelsOfReactivatedServer()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(64, deleted: true);
            apiConn.ActiveOwnerNetworkLabels.Clear();

            await InvokeImportAppServers(import, BuildLabelledApp(kStageTestLabels), 64);

            Assert.That(apiConn.SetAppServerDeletedStates, Does.Contain((910L, false)));
            Assert.That(apiConn.AddedOwnerNetworkLabels, Is.EqualTo(kTestLabelOnExistingServer));
        }

        [Test]
        public async Task AddOwnerChangeIfNeeded_LogsChange_WhenOnlyLabelsChanged()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(65);
            ModellingImportAppData incomingApp = BuildLabelledApp(kStageTestLabels);
            FwoOwner existingApp = new() { Id = 65, Name = "App-60", ExtAppId = "APP-60", Active = true };
            await InvokeImportAppServers(import, incomingApp, 65);

            await InvokeAddOwnerChangeIfNeeded(import, existingApp, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(apiConn.ChangelogActions, Is.EqualTo(kOwnerChangeOnly));
        }

        [Test]
        public async Task AddOwnerChangeIfNeeded_LogsNoChange_WhenLabelsAreUnchanged()
        {
            (AppDataImportSaveAppApiConn apiConn, AppDataImport import) = BuildLabelledServerImport(66);
            ModellingImportAppData incomingApp = BuildLabelledApp(kStageProdLabels);
            FwoOwner existingApp = new() { Id = 66, Name = "App-60", ExtAppId = "APP-60", Active = true };
            await InvokeImportAppServers(import, incomingApp, 66);

            await InvokeAddOwnerChangeIfNeeded(import, existingApp, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(apiConn.ChangelogActions, Is.Empty);
            Assert.That(apiConn.AddLabelChangeEventCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task ImportAppServers_ReactivatesDeletedExistingServerAndDoesNotCreateNewServer()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(51, "SRC-SRV")] =
            [
                new ModellingAppServer
                {
                    Id = 901,
                    AppId = 51,
                    Name = "existing",
                    Ip = "10.0.0.1/32",
                    IpEnd = "10.0.0.1/32",
                    ImportSource = "SRC-SRV",
                    CustomType = 0,
                    IsDeleted = true
                }
            ];
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-51",
                ImportSource = "SRC-SRV",
                AppServers =
                [
                    new() { Name = "existing", Ip = "10.0.0.1/32", IpEnd = "" }
                ]
            };

            await InvokeImportAppServers(import, incomingApp, 51);

            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(0));
            Assert.That(apiConn.SetAppServerDeletedStates, Does.Contain((901L, false)));
            Assert.That(apiConn.AddHistoryEntryCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task ImportAppServers_UpdatesExistingServerNameAndMissingType()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(52, "SRC-SRV")] =
            [
                new ModellingAppServer
                {
                    Id = 902,
                    AppId = 52,
                    Name = "old-name",
                    Ip = "10.0.0.1/32",
                    IpEnd = "10.0.0.1/32",
                    ImportSource = "SRC-SRV",
                    CustomType = null,
                    IsDeleted = false
                }
            ];
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-52",
                ImportSource = "SRC-SRV",
                AppServers =
                [
                    new() { Name = "new-name", Ip = "10.0.0.1/32", IpEnd = "" }
                ]
            };

            await InvokeImportAppServers(import, incomingApp, 52);

            Assert.That(apiConn.SetAppServerNameCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastSetAppServerName, Is.EqualTo((902L, "new-name")));
            Assert.That(apiConn.SetAppServerTypeCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastSetAppServerType, Is.EqualTo((902L, 0)));
            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(0));
            Assert.That(apiConn.AddHistoryEntryCalls, Is.EqualTo(2));
        }

        private const string kDnsName = "app-srv-1";
        private const string kFileName = "name-from-file";
        private const string kDnsTestImportSource = "SRC-DNS";
        private static readonly List<FwoOwner> kNoExistingApps = [];

        private static ModellingImportAppData BuildNewAppWithServer(string ip)
        {
            return new()
            {
                Name = "App-Dns",
                ExtAppId = "APP-DNS",
                ImportSource = kDnsTestImportSource,
                AppServers = [new() { Name = kFileName, Ip = ip, IpEnd = "" }]
            };
        }

        [Test]
        public async Task SaveApp_NewApp_NamesAppServerFromDns_WhenDnsLookupIsOn()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            List<IPAddress> lookedUpAddresses = [];
            AppDataImport import = new(apiConn, new GlobalConfig { DnsLookup = true }, address =>
            {
                lookedUpAddresses.Add(address);
                return Task.FromResult(kDnsName);
            });
            SetUserConfig(import, new SimulatedUserConfig());
            SetExistingApps(import, kNoExistingApps);

            bool imported = await InvokeSaveApp(import, BuildNewAppWithServer("10.0.0.1/32"), new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastNewAppServerName, Is.EqualTo(kDnsName));
            Assert.That(apiConn.LastNewAppServerIpEnd, Is.EqualTo("10.0.0.1/32"));
            Assert.That(lookedUpAddresses, Has.Count.EqualTo(1));
            Assert.That(lookedUpAddresses[0], Is.EqualTo(IPAddress.Parse("10.0.0.1")));
        }

        [Test]
        public async Task SaveApp_NewApp_KeepsFileName_WhenDnsLookupIsOff()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            int lookups = 0;
            AppDataImport import = new(apiConn, new GlobalConfig { DnsLookup = false }, _ =>
            {
                ++lookups;
                return Task.FromResult(kDnsName);
            });
            SetUserConfig(import, new SimulatedUserConfig());
            SetExistingApps(import, kNoExistingApps);

            bool imported = await InvokeSaveApp(import, BuildNewAppWithServer("10.0.0.1/32"), new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewAppServerName, Is.EqualTo(kFileName));
            Assert.That(apiConn.LastNewAppServerIpEnd, Is.EqualTo("10.0.0.1/32"));
            Assert.That(lookups, Is.EqualTo(0));
        }

        [Test]
        public async Task SaveApp_NewApp_KeepsFileName_WhenIpIsNotResolvable()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig { DnsLookup = true }, _ => Task.FromResult(""));
            SetUserConfig(import, new SimulatedUserConfig());
            SetExistingApps(import, kNoExistingApps);

            bool imported = await InvokeSaveApp(import, BuildNewAppWithServer("10.0.0.1/32"), new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewAppServerName, Is.EqualTo(kFileName));
        }

        [Test]
        public async Task ImportAppServers_NamesNewServerOfExistingAppFromDns_WhenDnsLookupIsOn()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig { DnsLookup = true }, _ => Task.FromResult(kDnsName));
            SetUserConfig(import, new SimulatedUserConfig());

            await InvokeImportAppServers(import, BuildNewAppWithServer("10.0.0.2/32"), 53);

            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastNewAppServerName, Is.EqualTo(kDnsName));
        }

        [Test]
        public async Task SaveApp_NewApp_KeepsFileNameAndLogsError_WhenDnsLookupFails()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig { DnsLookup = true },
                _ => throw new InvalidOperationException("Simulated dns failure."));
            SetUserConfig(import, new SimulatedUserConfig());
            SetExistingApps(import, kNoExistingApps);

            bool imported = await InvokeSaveApp(import, BuildNewAppWithServer("10.0.0.1/32"), new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastNewAppServerName, Is.EqualTo(kFileName));
            Assert.That(apiConn.LogEntryDescriptions,
                Does.Contain($"App Server name {kFileName} could not be set according to naming conventions."));
        }

        [Test]
        public async Task ImportAppServers_ContinuesWithNextServer_WhenIpIsInvalid()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(54, kDnsTestImportSource)] = BuildExistingAppServer(54, "deleted-srv", isDeleted: true, customType: 0);
            ModellingImportAppData incomingApp = BuildNewAppWithServer("no-ip");
            incomingApp.AppServers.Add(new() { Name = "valid-srv", Ip = "10.0.0.2/32", IpEnd = "" });

            await InvokeImportAppServers(import, incomingApp, 54);

            Assert.That(apiConn.LogEntryDescriptions, Does.Contain($"App Server {kFileName} could not be processed."));
            Assert.That(apiConn.NewAppServerCalls, Is.EqualTo(1));
            Assert.That(apiConn.LastNewAppServerName, Is.EqualTo("valid-srv"));
        }

        [Test]
        public async Task ImportAppServers_StopsServer_WhenReactivationFails()
        {
            AppDataImportSaveAppApiConn apiConn = new() { FailingQueries = { ModellingQueries.setAppServerDeletedState } };
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(55, kDnsTestImportSource)] = BuildExistingAppServer(55, kFileName, isDeleted: true, customType: 0);

            await InvokeImportAppServers(import, BuildNewAppWithServer("10.0.0.1/32"), 55);

            Assert.That(apiConn.LogEntryDescriptions, Does.Contain($"App Server {kFileName} could not be reactivated."));
            Assert.That(apiConn.SetAppServerTypeCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task ImportAppServers_StopsServer_WhenNameUpdateFails()
        {
            AppDataImportSaveAppApiConn apiConn = new() { FailingQueries = { ModellingQueries.setAppServerName } };
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(56, kDnsTestImportSource)] = BuildExistingAppServer(56, "old-name", isDeleted: false, customType: null);

            await InvokeImportAppServers(import, BuildNewAppWithServer("10.0.0.1/32"), 56);

            Assert.That(apiConn.LogEntryDescriptions, Does.Contain($"Name of App Server old-name could not be set to {kFileName}."));
            Assert.That(apiConn.SetAppServerTypeCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task ImportAppServers_ReportsFailure_WhenTypeUpdateFails()
        {
            AppDataImportSaveAppApiConn apiConn = new() { FailingQueries = { ModellingQueries.setAppServerType } };
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetUserConfig(import, new SimulatedUserConfig());
            apiConn.AppServersByOwner[(57, kDnsTestImportSource)] = BuildExistingAppServer(57, kFileName, isDeleted: false, customType: null);

            await InvokeImportAppServers(import, BuildNewAppWithServer("10.0.0.1/32"), 57);

            Assert.That(apiConn.LogEntryDescriptions, Does.Contain($"Type of App Server {kFileName} could not be set."));
            Assert.That(apiConn.SetAppServerNameCalls, Is.EqualTo(0));
        }

        private static List<ModellingAppServer> BuildExistingAppServer(int appId, string name, bool isDeleted, int? customType)
        {
            return
            [
                new ModellingAppServer
                {
                    Id = 900 + appId,
                    AppId = appId,
                    Name = name,
                    Ip = "10.0.0.1/32",
                    IpEnd = "10.0.0.1/32",
                    ImportSource = kDnsTestImportSource,
                    CustomType = customType,
                    IsDeleted = isDeleted
                }
            ];
        }

        [Test]
        public void CheckResponsibles_ReturnsInsertAndDelete_WhenSyncEnabled()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetOwnerDataImportSyncUsers(import, true);
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = "cn=keep,dc=example,dc=com", ResponsibleTypeId = 1 },
                new() { Dn = "cn=delete,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];
            List<OwnerResponsible> incomingResponsibles =
            [
                new() { Dn = "cn=keep,dc=example,dc=com", ResponsibleTypeId = 1 },
                new() { Dn = "cn=insert,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];

            (List<OwnerResponsible> toInsert, List<OwnerResponsible> toDelete) =
                InvokeCheckResponsibles(import, existingResponsibles, incomingResponsibles);

            Assert.That(toInsert, Has.Count.EqualTo(1));
            Assert.That(toInsert[0].Dn, Is.EqualTo("cn=insert,dc=example,dc=com"));
            Assert.That(toInsert[0].ResponsibleTypeId, Is.EqualTo(2));
            Assert.That(toDelete, Has.Count.EqualTo(1));
            Assert.That(toDelete[0].Dn, Is.EqualTo("cn=delete,dc=example,dc=com"));
            Assert.That(toDelete[0].ResponsibleTypeId, Is.EqualTo(2));
        }

        [Test]
        public void CheckResponsibles_TreatsNormalizedDnsAsUnchanged()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetOwnerDataImportSyncUsers(import, true);
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = @"CN=User\, Example,OU=Users,DC=Example,DC=COM", ResponsibleTypeId = 1 }
            ];
            List<OwnerResponsible> incomingResponsibles =
            [
                new() { Dn = @"cn=User\2C Example,ou=users,dc=example,dc=com", ResponsibleTypeId = 1 }
            ];

            (List<OwnerResponsible> toInsert, List<OwnerResponsible> toDelete) =
                InvokeCheckResponsibles(import, existingResponsibles, incomingResponsibles);

            Assert.That(toInsert, Is.Empty);
            Assert.That(toDelete, Is.Empty);
        }

        [Test]
        public void CheckResponsibles_ReturnsInsertOnly_WhenSyncDisabled()
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            SetOwnerDataImportSyncUsers(import, false);
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = "cn=delete,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];
            List<OwnerResponsible> incomingResponsibles =
            [
                new() { Dn = "cn=insert,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];

            (List<OwnerResponsible> toInsert, List<OwnerResponsible> toDelete) =
                InvokeCheckResponsibles(import, existingResponsibles, incomingResponsibles);

            Assert.That(toInsert, Has.Count.EqualTo(1));
            Assert.That(toInsert[0].Dn, Is.EqualTo("cn=insert,dc=example,dc=com"));
            Assert.That(toDelete, Is.Empty);
        }

        [Test]
        public async Task UpdateOwnerResponsibles_CallsInsertAndDelete_WhenSyncEnabled()
        {
            AppDataImportResponsiblesApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerDataImportSyncUsers(import, true);
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = "cn=keep,dc=example,dc=com", ResponsibleTypeId = 1 },
                new() { Dn = "cn=delete,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];
            List<OwnerResponsible> incomingResponsibles =
            [
                new() { Dn = "cn=keep,dc=example,dc=com", ResponsibleTypeId = 1 },
                new() { Dn = "cn=insert,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];

            await InvokeUpdateOwnerResponsibles(import, 123, incomingResponsibles, existingResponsibles);

            Assert.That(apiConn.DeleteSpecificOwnerResponsiblesCalls, Is.EqualTo(1));
            Assert.That(apiConn.NewOwnerResponsiblesCalls, Is.EqualTo(1));
            Assert.That(apiConn.Deleted, Has.Count.EqualTo(1));
            Assert.That(apiConn.Deleted[0], Is.EqualTo((123, "cn=delete,dc=example,dc=com", 2)));
            Assert.That(apiConn.Inserted, Has.Count.EqualTo(1));
            Assert.That(apiConn.Inserted[0], Is.EqualTo((123, "cn=insert,dc=example,dc=com", 2)));
        }

        [Test]
        public async Task UpdateOwnerResponsibles_RemovesMappedRoles_ForDeletedResponsibles()
        {
            AppDataImportResponsiblesApiConn apiConn = new();
            RoleRemovalTrackingImport import = new(apiConn);
            SetOwnerDataImportSyncUsers(import, true);
            SetResponsibleTypes(import,
            [
                new OwnerResponsibleType { Id = 2, Name = "Supporting", SortOrder = 2, Active = true, AllowModelling = false, AllowRecertification = false }
            ]);
            SetRolesByType(import, new Dictionary<int, List<string>>
            {
                [2] = ["ReadOnlyRole"]
            });
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = "cn=delete,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];

            await InvokeUpdateOwnerResponsibles(import, 123, [], existingResponsibles);

            Assert.That(import.RemovedRoleAssignments, Is.EqualTo(new[]
            {
                ("cn=delete,dc=example,dc=com", "ReadOnlyRole")
            }));
        }

        [Test]
        public async Task UpdateOwnerResponsibles_DoesNothing_WhenNoChanges()
        {
            AppDataImportResponsiblesApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerDataImportSyncUsers(import, true);
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = "cn=keep,dc=example,dc=com", ResponsibleTypeId = 1 }
            ];
            List<OwnerResponsible> incomingResponsibles =
            [
                new() { Dn = "cn=keep,dc=example,dc=com", ResponsibleTypeId = 1 }
            ];

            await InvokeUpdateOwnerResponsibles(import, 123, incomingResponsibles, existingResponsibles);

            Assert.That(apiConn.DeleteSpecificOwnerResponsiblesCalls, Is.EqualTo(0));
            Assert.That(apiConn.NewOwnerResponsiblesCalls, Is.EqualTo(0));
            Assert.That(apiConn.Deleted, Is.Empty);
            Assert.That(apiConn.Inserted, Is.Empty);
        }

        [Test]
        public async Task UpdateOwnerResponsibles_InsertsOnly_WhenSyncDisabled()
        {
            AppDataImportResponsiblesApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerDataImportSyncUsers(import, false);
            List<OwnerResponsible> existingResponsibles =
            [
                new() { Dn = "cn=delete,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];
            List<OwnerResponsible> incomingResponsibles =
            [
                new() { Dn = "cn=insert,dc=example,dc=com", ResponsibleTypeId = 2 }
            ];

            await InvokeUpdateOwnerResponsibles(import, 123, incomingResponsibles, existingResponsibles);

            Assert.That(apiConn.DeleteSpecificOwnerResponsiblesCalls, Is.EqualTo(0));
            Assert.That(apiConn.NewOwnerResponsiblesCalls, Is.EqualTo(1));
            Assert.That(apiConn.Deleted, Is.Empty);
            Assert.That(apiConn.Inserted, Has.Count.EqualTo(1));
            Assert.That(apiConn.Inserted[0], Is.EqualTo((123, "cn=insert,dc=example,dc=com", 2)));
        }

        [Test]
        public async Task SaveApp_DoesNotImport_WhenOwnerLifecycleStateIsUnknown()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Active"] = 10
            });
            SetExistingApps(import, []);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-L4",
                ExtAppId = "APP-L4",
                ImportSource = "SRC-L4",
                OwnerLifecycleState = "UnknownLifecycle"
            };
            OwnerChangeImportTracker tracker = new(apiConn);

            bool imported = await InvokeSaveApp(import, incomingApp, tracker);

            Assert.That(imported, Is.False);
            Assert.That(apiConn.NewOwnerCalls, Is.EqualTo(0));
            Assert.That(apiConn.UpdateOwnerCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task AddOwnerLifeCycleStateActiveChangeIfNeeded_LogsReactivate_WhenLifecycleStateChangesToActive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            FwoOwner existingApp = new() { Id = 7, OwnerLifeCycleStateId = 11 };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerLifeCycleStateActiveChangeIfNeeded(import, existingApp, 10, "SRC-7", tracker);

            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.ChangelogActions, Is.EqualTo(new[] { ChangelogActionType.REACTIVATE }));
        }

        [Test]
        public async Task SaveApp_SetsDecommDate_WhenLifecycleStateChangesToInactive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetHasImmediateAppDecommNotificationForImport(import, true);
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Inactive"] = 11
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 30, Name = "App-30", ExtAppId = "APP-30", OwnerLifeCycleStateId = 10 }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-30",
                ExtAppId = "APP-30",
                ImportSource = "SRC-30",
                OwnerLifecycleState = "Inactive"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastUpdateOwnerDecommDate, Is.Not.Null);
        }

        [Test]
        public async Task SaveApp_DoesNotCheckActiveRules_WhenImmediateAppDecommNotificationIsMissing()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetHasImmediateAppDecommNotificationForImport(import, false);
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Inactive"] = 11
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 35, Name = "App-35", ExtAppId = "APP-35", OwnerLifeCycleStateId = 10 }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-35",
                ExtAppId = "APP-35",
                ImportSource = "SRC-35",
                OwnerLifecycleState = "Inactive"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(import.CheckedOwners, Is.Empty);
        }

        [Test]
        public async Task SaveApp_ChecksActiveRules_WhenImmediateAppDecommNotificationExists()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetHasImmediateAppDecommNotificationForImport(import, true);
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Inactive"] = 11
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 36, Name = "App-36", ExtAppId = "APP-36", OwnerLifeCycleStateId = 10 }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-36",
                ExtAppId = "APP-36",
                ImportSource = "SRC-36",
                OwnerLifecycleState = "Inactive"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(import.CheckedOwners.Select(owner => owner.Id), Is.EqualTo(kExpectedCheckedOwnerIds));
        }

        [Test]
        public async Task SaveApp_SetsDecommDate_WhenNewOwnerStartsInactive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Inactive"] = 11
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [11] = false
            });
            SetExistingApps(import, []);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-32",
                ExtAppId = "APP-32",
                ImportSource = "SRC-32",
                OwnerLifecycleState = "Inactive"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewOwnerDecommDate, Is.Not.Null);
        }

        [Test]
        public async Task SaveApp_ForwardsAdditionalInformationToOwnerMutations()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetExistingApps(import, []);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-Info",
                ExtAppId = "APP-INFO",
                ImportSource = "SRC-INFO",
                AdditionalInformation = new Dictionary<string, string>
                {
                    ["cost_center"] = "4711",
                    ["owner_type"] = "shared"
                }
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewOwnerAdditionalInfo, Is.Not.Null);
            Assert.That(apiConn.LastNewOwnerAdditionalInfo, Is.EqualTo(incomingApp.AdditionalInformation));
        }

        [Test]
        public async Task SaveApp_NewActiveOwner_PersistsRecertActiveAndInitializesRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.OwnersAndRules };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.OwnersAndRules });
            SetExistingApps(import, []);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-Recert",
                ExtAppId = "APP-RECERT",
                ImportSource = "SRC-RECERT",
                RecertActive = true,
                RecertInterval = 30
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewOwnerRecertActive, Is.True);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(1));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task SaveApp_ExistingActiveOwner_StillEnsuresInitialRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.OwnersAndRules };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.OwnersAndRules });
            SetExistingApps(import,
            [
                new() { Id = 44, Name = "App-44", ExtAppId = "APP-44", RecertActive = true }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-44",
                ExtAppId = "APP-44",
                ImportSource = "SRC-44",
                RecertActive = true
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(1));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task SaveApp_NewInactiveOwner_PersistsRecertInactiveAndDoesNotInitializeRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.OwnersAndRules };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.OwnersAndRules });
            SetExistingApps(import, []);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-NoRecert",
                ExtAppId = "APP-NO-RECERT",
                ImportSource = "SRC-NO-RECERT",
                RecertActive = false
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewOwnerRecertActive, Is.False);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(0));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(0));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task SaveApp_NewActiveOwner_InRuleByRuleMode_DoesNotInitializeOwnerRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.RuleByRule };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.RuleByRule });
            SetExistingApps(import, []);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-RuleRecert",
                ExtAppId = "APP-RULE-RECERT",
                ImportSource = "SRC-RULE-RECERT",
                RecertActive = true
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastNewOwnerRecertActive, Is.True);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(0));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(0));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task SaveApp_ExistingInactiveOwnerImportedActive_PersistsRecertActiveAndInitializesRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.OwnersAndRules };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.OwnersAndRules });
            SetExistingApps(import,
            [
                new() { Id = 45, Name = "App-45", ExtAppId = "APP-45", RecertActive = false }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-45",
                ExtAppId = "APP-45",
                ImportSource = "SRC-45",
                RecertActive = true
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastUpdateOwnerRecertActive, Is.True);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(1));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task SaveApp_ActiveOwnerWithExistingInitialRecert_DoesNotCreateDuplicateInitialRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new()
            {
                ExistingInitialOwnerRecerts =
                [
                    new OwnerRecertification { Id = 555, OwnerId = 46, Recertified = false }
                ]
            };
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.OwnersAndRules };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.OwnersAndRules });
            SetExistingApps(import,
            [
                new() { Id = 46, Name = "App-46", ExtAppId = "APP-46", RecertActive = true }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-46",
                ExtAppId = "APP-46",
                ImportSource = "SRC-46",
                RecertActive = true
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(1));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(0));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task SaveApp_ActiveOwnerWithExistingRealRecert_DoesNotCreateInitialRecert()
        {
            AppDataImportSaveAppApiConn apiConn = new()
            {
                ExistingInitialOwnerRecerts =
                [
                    new OwnerRecertification { Id = 556, OwnerId = 47, Recertified = true }
                ]
            };
            GlobalConfig globalConfig = new() { RecertificationMode = RecertificationMode.OwnersAndRules };
            AppDataImport import = new(apiConn, globalConfig);
            SetUserConfig(import, new SimulatedUserConfig { RecertificationMode = RecertificationMode.OwnersAndRules });
            SetExistingApps(import,
            [
                new() { Id = 47, Name = "App-47", ExtAppId = "APP-47", RecertActive = true }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-47",
                ExtAppId = "APP-47",
                ImportSource = "SRC-47",
                RecertActive = true
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.GetOwnerRecertCalls, Is.EqualTo(1));
            Assert.That(apiConn.RecertifyOwnerCalls, Is.EqualTo(0));
            Assert.That(apiConn.SetOwnerLastRecertCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task SaveApp_ClearsDecommDate_WhenLifecycleStateChangesToActive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Active"] = 10
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 31, Name = "App-31", ExtAppId = "APP-31", OwnerLifeCycleStateId = 11, DecommDate = DateTime.UtcNow.AddDays(-1) }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-31",
                ExtAppId = "APP-31",
                ImportSource = "SRC-31",
                OwnerLifecycleState = "Active"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastUpdateOwnerDecommDate, Is.Null);
        }

        [Test]
        public async Task SaveApp_SetsDecommDate_WhenOwnerStaysInactiveButDateWasMissing()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Inactive"] = 11
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 33, Name = "App-33", ExtAppId = "APP-33", OwnerLifeCycleStateId = 11, DecommDate = null }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-33",
                ExtAppId = "APP-33",
                ImportSource = "SRC-33",
                OwnerLifecycleState = "Inactive"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastUpdateOwnerDecommDate, Is.Not.Null);
        }

        [Test]
        public async Task SaveApp_SetsDecommDate_WhenPreviousLifecycleStateWasMissingAndNewStateIsInactive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Inactive"] = 11
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 34, Name = "App-34", ExtAppId = "APP-34", OwnerLifeCycleStateId = null, DecommDate = null }
            ]);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-34",
                ExtAppId = "APP-34",
                ImportSource = "SRC-34",
                OwnerLifecycleState = "Inactive"
            };

            bool imported = await InvokeSaveApp(import, incomingApp, new OwnerChangeImportTracker(apiConn));

            Assert.That(imported, Is.True);
            Assert.That(apiConn.LastUpdateOwnerDecommDate, Is.Not.Null);
        }

        [Test]
        public async Task AddOwnerLifeCycleStateActiveChangeIfNeeded_LogsDeactivate_WhenLifecycleStateChangesToInactive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetHasImmediateAppDecommNotificationForImport(import, true);
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            FwoOwner existingApp = new() { Id = 8, OwnerLifeCycleStateId = 10 };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerLifeCycleStateActiveChangeIfNeeded(import, existingApp, 11, "SRC-8", tracker);

            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.ChangelogActions, Is.EqualTo(new[] { ChangelogActionType.DEACTIVATE }));
            Assert.That(import.CheckedOwners, Has.Count.EqualTo(1));
            Assert.That(import.CheckedOwners[0].Id, Is.EqualTo(8));
        }

        [Test]
        public async Task AddOwnerLifeCycleStateActiveChangeIfNeeded_DoesNotLog_WhenActiveStateDoesNotChange()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [12] = true
            });
            FwoOwner existingApp = new() { Id = 9, OwnerLifeCycleStateId = 10 };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerLifeCycleStateActiveChangeIfNeeded(import, existingApp, 12, "SRC-9", tracker);

            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(0));
        }

        [Test]
        public async Task AddOwnerLifeCycleStateActiveChangeIfNeeded_DoesNotCheckActiveRules_WhenLifecycleStateChangesToActive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            TestAppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            FwoOwner existingApp = new() { Id = 10, OwnerLifeCycleStateId = 11 };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerLifeCycleStateActiveChangeIfNeeded(import, existingApp, 10, "SRC-10", tracker);

            Assert.That(import.CheckedOwners, Is.Empty);
        }

        [Test]
        public async Task AddOwnerChangeIfNeeded_LogsChange_WhenAppServersChanged()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetExistingAppServers(import,
            [
                new ModellingAppServer
                {
                    Id = 100,
                    AppId = 19,
                    Name = "server-old",
                    Ip = "10.0.0.1/32",
                    IpEnd = "10.0.0.1/32",
                    ImportSource = "SRC-19",
                    IsDeleted = false
                }
            ]);
            FwoOwner existingApp = new() { Id = 19, Name = "App-19", ExtAppId = "APP-19" };
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-19",
                ExtAppId = "APP-19",
                ImportSource = "SRC-19",
                AppServers =
                [
                    new ModellingImportAppServer
                    {
                        Name = "server-new",
                        Ip = "10.0.0.2/32",
                        IpEnd = "10.0.0.2/32"
                    }
                ]
            };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerChangeIfNeeded(import, existingApp, incomingApp, tracker);

            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.ChangelogActions, Is.EqualTo(new[] { ChangelogActionType.CHANGE }));
        }

        [Test]
        public async Task AddOwnerChangeIfNeeded_LogsChange_WhenInactiveOwnerIsFoundAgainInImport()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetExistingAppServers(import, []);
            FwoOwner existingApp = new() { Id = 21, Name = "App-21", ExtAppId = "APP-21", Active = false };
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-21",
                ExtAppId = "APP-21",
                ImportSource = "SRC-21"
            };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerChangeIfNeeded(import, existingApp, incomingApp, tracker);

            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(1));
            Assert.That(apiConn.ChangelogActions, Is.EqualTo(new[] { ChangelogActionType.CHANGE }));
        }

        /// <summary>
        /// A renamed app gets another App label if the App label values contain the name, so its rules have to follow by an
        /// owner change; with the default format (app id only) a rename is no change of the App label.
        /// </summary>
        [TestCase("{name} ({id})", 1)]
        [TestCase("{id}", 0)]
        public async Task AddOwnerChangeIfNeeded_LogsChange_WhenARenameChangesTheAppLabel(string appLabelValueFormat, int expectedChanges)
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig { AppLabelValueFormat = appLabelValueFormat });
            SetExistingAppServers(import, []);
            FwoOwner existingApp = new() { Id = 22, Name = "Billing", ExtAppId = "APP-22", Active = true };
            ModellingImportAppData incomingApp = new() { Name = "Invoicing", ExtAppId = "APP-22", ImportSource = "SRC-22" };
            OwnerChangeImportTracker tracker = new(apiConn);

            await InvokeAddOwnerChangeIfNeeded(import, existingApp, incomingApp, tracker);

            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(expectedChanges));
        }

        [Test]
        public async Task SaveApp_LogsChangeAndReactivate_WhenAppServersChangeAndLifecycleStateBecomesActive()
        {
            AppDataImportSaveAppApiConn apiConn = new();
            AppDataImport import = new(apiConn, new GlobalConfig());
            SetOwnerLifeCycleMap(import, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Active"] = 10
            });
            SetOwnerLifeCycleActiveMap(import, new Dictionary<int, bool>
            {
                [10] = true,
                [11] = false
            });
            SetExistingApps(import,
            [
                new() { Id = 20, Name = "App-20", ExtAppId = "APP-20", OwnerLifeCycleStateId = 11 }
            ]);
            apiConn.AppServersByOwner[(20, "SRC-20")] =
            [
                new ModellingAppServer
                {
                    Id = 200,
                    AppId = 20,
                    Name = "server-old",
                    Ip = "10.0.0.1/32",
                    IpEnd = "10.0.0.1/32",
                    ImportSource = "SRC-20",
                    IsDeleted = false
                }
            ];
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-20",
                ExtAppId = "APP-20",
                ImportSource = "SRC-20",
                OwnerLifecycleState = "Active",
                AppServers =
                [
                    new ModellingImportAppServer
                    {
                        Name = "server-new",
                        Ip = "10.0.0.2/32",
                        IpEnd = "10.0.0.2/32"
                    }
                ]
            };
            OwnerChangeImportTracker tracker = new(apiConn);

            bool imported = await InvokeSaveApp(import, incomingApp, tracker);

            Assert.That(imported, Is.True);
            Assert.That(apiConn.UpdateChangelogOwnerCalls, Is.EqualTo(2));
            Assert.That(apiConn.ChangelogActions, Is.EqualTo(new[] { ChangelogActionType.CHANGE, ChangelogActionType.REACTIVATE }));
        }

        [Test]
        public async Task NormalizeImportedUserReferences_ResolvesPlainUserIds_AndKeepsDns()
        {
            ResolverTestAppDataImport import = new(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["main.user"] = "cn=main.user,ou=users,dc=example,dc=com",
                ["support.user"] = "cn=support.user,ou=users,dc=example,dc=com"
            });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-Resolve",
                ExtAppId = "APP-RESOLVE",
                MainUser = " main.user ",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] =
                    [
                        "support.user",
                        "cn=group1,ou=groups,dc=example,dc=com"
                    ]
                }
            };

            ModellingImportAppData normalizedApp = await InvokeNormalizeImportedUserReferences(import, incomingApp);

            Assert.That(normalizedApp.MainUser, Is.EqualTo("cn=main.user,ou=users,dc=example,dc=com"));
            Assert.That(normalizedApp.Responsibles?["1"], Is.EquivalentTo(kExpectedSupportingResponsibleDns));
            Assert.That(import.ResolvedIdentifiers, Is.EqualTo(kExpectedMainAndSupportIdentifiers));
        }

        [Test]
        public async Task NormalizeImportedUserReferences_DropsUnresolvablePlainUserIds()
        {
            ResolverTestAppDataImport import = new(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase));
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-Unresolved",
                ExtAppId = "APP-UNRESOLVED",
                MainUser = "missing.user",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["1"] =
                    [
                        "missing.user",
                        "cn=group1,ou=groups,dc=example,dc=com"
                    ]
                }
            };

            ModellingImportAppData normalizedApp = await InvokeNormalizeImportedUserReferences(import, incomingApp);

            Assert.That(normalizedApp.MainUser, Is.Null);
            Assert.That(normalizedApp.Responsibles?["1"], Is.EqualTo(kExpectedGroupOnlyResponsibleDns));
            Assert.That(import.ResolvedIdentifiers, Is.EqualTo(kExpectedMissingUserIdentifiers));
        }

        private static readonly List<string> kExistingGroupDn = ["cn=group1,ou=groups,dc=example,dc=com"];
        private const string kDirectoryUserDn = "cn=user1,ou=users,dc=example,dc=com";
        private const int kDirectoryLdapId = 7;
        private static readonly List<string> kDirectoryUserDnList = [kDirectoryUserDn];
        private static readonly List<string> kForgedAndExistingDns =
            ["cn=forged.admin,ou=users,dc=example,dc=com", "cn=group1,ou=groups,dc=example,dc=com"];

        /// <summary>
        /// A directory that cannot be asked must fail the app, so that it keeps its responsibles and their roles,
        /// instead of dropping the imported dn as if its entry were gone.
        /// </summary>
        [Test]
        public async Task NormalizeImportedUserReferences_FailsWhenDirectoryCannotBeRead()
        {
            RecordingLdapClient ldapClient = new() { ReadException = new LdapException("busy", LdapException.Busy, null) };
            AppDataImport import = CreateImportWithDirectory(ldapClient);

            await Assert.ThrowsAsync<LdapException>(async () => await InvokeNormalizeImportedUserReferences(import, CreateAppWithDirectoryUser()));
        }

        /// <summary>
        /// The real directory check keeps a dn whose entry exists and drops one the directory does not know.
        /// </summary>
        [Test]
        public async Task NormalizeImportedUserReferences_ChecksDnsAgainstDirectory()
        {
            RecordingLdapClient existingClient = new();
            existingClient.ReadResultsByDn[kDirectoryUserDn] = LdapTestSupport.CreateEntry(kDirectoryUserDn);
            RecordingLdapClient missingClient = new() { ReadException = new LdapException("no such object", LdapException.NoSuchObject, null) };

            ModellingImportAppData keptApp = await InvokeNormalizeImportedUserReferences(CreateImportWithDirectory(existingClient), CreateAppWithDirectoryUser());
            ModellingImportAppData droppedApp = await InvokeNormalizeImportedUserReferences(CreateImportWithDirectory(missingClient), CreateAppWithDirectoryUser());

            Assert.Multiple(() =>
            {
                Assert.That(keptApp.MainUser, Is.EqualTo(kDirectoryUserDn));
                Assert.That(keptApp.Responsibles?["1"], Is.EqualTo(kDirectoryUserDnList));
                Assert.That(droppedApp.MainUser, Is.Null);
                Assert.That(droppedApp.Responsibles?["1"], Is.Empty);
            });
        }

        private static AppDataImport CreateImportWithDirectory(RecordingLdapClient ldapClient)
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            TestableLdap ldap = new(ldapClient)
            {
                Id = kDirectoryLdapId,
                UserSearchPath = "ou=users,dc=example,dc=com"
            };
            List<Ldap> connectedLdaps = [ldap];
            SetConnectedLdaps(import, connectedLdaps);
            return import;
        }

        private static ModellingImportAppData CreateAppWithDirectoryUser()
        {
            return new()
            {
                Name = "App-Directory",
                ExtAppId = "APP-DIRECTORY",
                MainUser = kDirectoryUserDn,
                Responsibles = new Dictionary<string, List<string>> { ["1"] = [.. kDirectoryUserDnList] }
            };
        }

        /// <summary>
        /// An imported dn receives workflow roles only if it names an existing directory entry
        /// (GHSA-6g84, fwo-middleware-server-apistartupprobe-002).
        /// </summary>
        [Test]
        public async Task NormalizeImportedUserReferences_DropsDnsWithoutDirectoryEntry()
        {
            ResolverTestAppDataImport import = new(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
                existingDns: kExistingGroupDn);
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-Forged",
                ExtAppId = "APP-FORGED",
                MainUser = "cn=forged.admin,ou=users,dc=example,dc=com",
                Responsibles = new Dictionary<string, List<string>> { ["1"] = [.. kForgedAndExistingDns] }
            };

            ModellingImportAppData normalizedApp = await InvokeNormalizeImportedUserReferences(import, incomingApp);

            Assert.Multiple(() =>
            {
                Assert.That(normalizedApp.MainUser, Is.Null);
                Assert.That(normalizedApp.Responsibles?["1"], Is.EqualTo(kExistingGroupDn));
                Assert.That(import.CheckedDns, Has.Count.EqualTo(3));
            });
        }

        [Test]
        public async Task NormalizeImportedUserReferences_ResolvesPlainGroupNamesToGroupDns()
        {
            ResolverTestAppDataImport import = new(
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
                null,
                null,
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["app-support"] = "cn=app-support,ou=groups,dc=example,dc=com"
                });
            ModellingImportAppData incomingApp = new()
            {
                Name = "App-GroupResolve",
                ExtAppId = "APP-GROUP-RESOLVE",
                Responsibles = new Dictionary<string, List<string>>
                {
                    ["2"] = ["app-support"]
                }
            };

            ModellingImportAppData normalizedApp = await InvokeNormalizeImportedUserReferences(import, incomingApp);

            Assert.That(normalizedApp.Responsibles?["2"], Is.EqualTo(kExpectedAppSupportGroupDns));
            Assert.That(import.ResolvedGroupIdentifiers, Is.EqualTo(kExpectedAppSupportGroupIdentifiers));
        }

        private static AppDataImport CreateImportWithTypeMap(Dictionary<string, int> typeMap)
        {
            AppDataImport import = new(new SimulatedApiConnection(), new GlobalConfig());
            FieldInfo field = typeof(AppDataImport).GetField("ownerResponsibleTypeIdByName", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ownerResponsibleTypeIdByName field not found.");
            field.SetValue(import, typeMap);
            SetResponsibleTypes(import, [.. typeMap.Select(entry => new OwnerResponsibleType
            {
                Id = entry.Value,
                Name = entry.Key,
                SortOrder = entry.Value
            })]);
            return import;
        }

        private static void SetResponsibleTypes(AppDataImport import, IEnumerable<OwnerResponsibleType> responsibleTypes)
        {
            Dictionary<int, OwnerResponsibleType> byId = responsibleTypes.ToDictionary(type => type.Id, type => type);
            FieldInfo field = typeof(AppDataImport).GetField("ownerResponsibleTypeById", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ownerResponsibleTypeById field not found.");
            field.SetValue(import, byId);
        }

        private static void SetOwnerLifeCycleMap(AppDataImport import, Dictionary<string, int> stateMap)
        {
            FieldInfo field = typeof(AppDataImport).GetField("ownerLifeCycleStateIdsByName", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ownerLifeCycleStateIdsByName field not found.");
            field.SetValue(import, stateMap);
        }

        private static void SetOwnerLifeCycleActiveMap(AppDataImport import, Dictionary<int, bool> stateMap)
        {
            FieldInfo field = typeof(AppDataImport).GetField("ownerLifeCycleStateActiveById", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ownerLifeCycleStateActiveById field not found.");
            field.SetValue(import, stateMap);
        }

        private static void SetOwnerDataImportSyncUsers(AppDataImport import, bool syncUsers)
        {
            FieldInfo field = typeof(DataImportBase).GetField("globalConfig", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("globalConfig field not found.");
            GlobalConfig globalConfig = (GlobalConfig)field.GetValue(import)!;
            globalConfig.OwnerDataImportSyncUsers = syncUsers;
        }

        private static void SetUserConfig(AppDataImport import, UserConfig userConfig)
        {
            FieldInfo field = typeof(AppDataImport).GetField("userConfig", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("userConfig field not found.");
            field.SetValue(import, userConfig);
        }

        private static void SetRolesByType(AppDataImport import, Dictionary<int, List<string>> rolesByType)
        {
            FieldInfo field = typeof(AppDataImport).GetField("rolesToSetByType", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("rolesToSetByType field not found.");
            field.SetValue(import, rolesByType);
        }

        private static void SetInternalLdap(AppDataImport import, Ldap? ldap)
        {
            FieldInfo field = typeof(AppDataImport).GetField("internalLdap", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("internalLdap field not found.");
            field.SetValue(import, ldap);
        }

        private static void SetConnectedLdaps(AppDataImport import, List<Ldap> ldaps)
        {
            FieldInfo field = typeof(AppDataImport).GetField("connectedLdaps", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("connectedLdaps field not found.");
            field.SetValue(import, ldaps);
        }

        private static void SetHasImmediateAppDecommNotificationForImport(AppDataImport import, bool value)
        {
            FieldInfo field = typeof(AppDataImport).GetField("hasImmediateAppDecommNotificationForImport", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("hasImmediateAppDecommNotificationForImport field not found.");
            field.SetValue(import, value);
        }

        private static List<OwnerResponsible> InvokeBuildOwnerResponsibles(AppDataImport import, ModellingImportAppData incomingApp)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "BuildOwnerResponsibles",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("BuildOwnerResponsibles helper not found.");
            return (List<OwnerResponsible>)method.Invoke(import, [incomingApp])!;
        }

        private static (bool ok, int? id) InvokeTryResolveOwnerLifeCycleStateId(AppDataImport import, ModellingImportAppData incomingApp)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "TryResolveOwnerLifeCycleStateId",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("TryResolveOwnerLifeCycleStateId helper not found.");

            object?[] args = [incomingApp, null];
            bool ok = (bool)method.Invoke(import, args)!;
            return (ok, (int?)args[1]);
        }

        private static Dictionary<int, List<string>> InvokeParseRolesWithImport(string rolesJson)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "ParseRolesWithImport",
                BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("ParseRolesWithImport helper not found.");
            return (Dictionary<int, List<string>>)method.Invoke(null, [rolesJson])!;
        }

        private static async Task InvokeApplyRolesToResponsibles(
            AppDataImport import,
            List<OwnerResponsible> responsibles,
            Dictionary<int, List<string>> rolesByType)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "ApplyRolesToResponsibles",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ApplyRolesToResponsibles helper not found.");
            await (Task)method.Invoke(import, [responsibles, rolesByType])!;
        }

        private static bool InvokeIsResponsibleTypeActive(AppDataImport import, int typeId)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "IsResponsibleTypeActive",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("IsResponsibleTypeActive helper not found.");
            return (bool)method.Invoke(import, [typeId])!;
        }

        private static List<string> InvokeGetRolesForType(AppDataImport import, int typeId)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "GetRolesForType",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("GetRolesForType helper not found.");
            return (List<string>)method.Invoke(import, [typeId])!;
        }

        private static async Task InvokeAddAllResponsiblesToUiUser(AppDataImport import, IEnumerable<OwnerResponsible> responsibles)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "AddAllResponsiblesToUiUser",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("AddAllResponsiblesToUiUser helper not found.");
            await (Task)method.Invoke(import, [responsibles])!;
        }

        private static async Task InvokeAddResponsibleDnToUiUser(
            AppDataImport import,
            string responsibleDn,
            HashSet<string> handledUserDns,
            HashSet<string> handledGroupDnsByLdap)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "AddResponsibleDnToUiUser",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("AddResponsibleDnToUiUser helper not found.");
            await (Task)method.Invoke(import, [responsibleDn, handledUserDns, handledGroupDnsByLdap])!;
        }

        private static async Task<UiUser?> InvokeConvertLdapToUiUser(AppDataImport import, string userDn)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "ConvertLdapToUiUser",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ConvertLdapToUiUser helper not found.");
            return await (Task<UiUser?>)method.Invoke(import, [userDn])!;
        }

        private static async Task<bool> InvokeSaveApp(AppDataImport import, ModellingImportAppData incomingApp, OwnerChangeImportTracker tracker)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "SaveApp",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("SaveApp helper not found.");
            return await (Task<bool>)method.Invoke(import, [incomingApp, tracker])!;
        }

        private static async Task InvokeImportAppServers(AppDataImport import, ModellingImportAppData incomingApp, int appId)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "ImportAppServers",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ImportAppServers helper not found.");
            await (Task)method.Invoke(import, [incomingApp, appId])!;
        }

        private static async Task InvokeAddOwnerLifeCycleStateActiveChangeIfNeeded(
            AppDataImport import,
            FwoOwner existingApp,
            int? ownerLifeCycleStateId,
            string? importSource,
            OwnerChangeImportTracker tracker)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "AddOwnerLifeCycleStateActiveChangeIfNeeded",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("AddOwnerLifeCycleStateActiveChangeIfNeeded helper not found.");
            await (Task)method.Invoke(import, [existingApp, ownerLifeCycleStateId, importSource, tracker])!;
        }

        private static async Task InvokeAddOwnerChangeIfNeeded(
            AppDataImport import,
            FwoOwner existingApp,
            ModellingImportAppData incomingApp,
            OwnerChangeImportTracker tracker)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "AddOwnerChangeIfNeeded",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("AddOwnerChangeIfNeeded helper not found.");
            await (Task)method.Invoke(import, [existingApp, incomingApp, tracker])!;
        }

        private static async Task<ModellingImportAppData> InvokeNormalizeImportedUserReferences(AppDataImport import, ModellingImportAppData incomingApp)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "NormalizeImportedUserReferences",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("NormalizeImportedUserReferences helper not found.");
            return await (Task<ModellingImportAppData>)method.Invoke(import, [incomingApp])!;
        }

        private static async Task<(int deleted, int failed)> InvokeDeactivateMissingApps(
            AppDataImport import,
            string importSource,
            IEnumerable<FwoOwner> existingApps,
            List<ModellingImportAppData> importedApps,
            OwnerChangeImportTracker tracker)
        {
            SetExistingApps(import, existingApps.ToList());
            SetImportedApps(import, importedApps);
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "DeactivateMissingApps",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("DeactivateMissingApps helper not found.");
            return ((int deleted, int failed))await (Task<(int deleted, int failed)>)method.Invoke(import, [importSource, tracker])!;
        }

        private static async Task InvokeUpdateOwnerResponsibles(
            AppDataImport import,
            int ownerId,
            List<OwnerResponsible> responsibles,
            List<OwnerResponsible> existingResponsibles)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "UpdateOwnerResponsibles",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("UpdateOwnerResponsibles helper not found.");
            await (Task)method.Invoke(import, [ownerId, responsibles, existingResponsibles])!;
        }

        private static (List<OwnerResponsible> toInsert, List<OwnerResponsible> toDelete) InvokeCheckResponsibles(
            AppDataImport import,
            List<OwnerResponsible> existingResponsibles,
            List<OwnerResponsible> incomingResponsibles)
        {
            MethodInfo method = typeof(AppDataImport).GetMethod(
                "CheckResponsibles",
                BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("CheckResponsibles helper not found.");
            object result = method.Invoke(import, [existingResponsibles, incomingResponsibles])!;

            Type resultType = result.GetType();
            List<OwnerResponsible> toInsert = (List<OwnerResponsible>)(resultType.GetField("Item1")?.GetValue(result)
                ?? throw new InvalidOperationException("CheckResponsibles result Item1 not found."));
            List<OwnerResponsible> toDelete = (List<OwnerResponsible>)(resultType.GetField("Item2")?.GetValue(result)
                ?? throw new InvalidOperationException("CheckResponsibles result Item2 not found."));

            return (toInsert, toDelete);
        }

        private static void SetImportedApps(AppDataImport import, List<ModellingImportAppData> importedApps)
        {
            FieldInfo field = typeof(AppDataImport).GetField("ImportedApps", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ImportedApps field not found.");
            field.SetValue(import, importedApps);
        }

        private static void SetExistingApps(AppDataImport import, List<FwoOwner> existingApps)
        {
            FieldInfo field = typeof(AppDataImport).GetField("ExistingApps", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ExistingApps field not found.");
            field.SetValue(import, existingApps);
        }

        private static void SetExistingAppServers(AppDataImport import, List<ModellingAppServer> existingAppServers)
        {
            FieldInfo field = typeof(AppDataImport).GetField("ExistingAppServers", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("ExistingAppServers field not found.");
            field.SetValue(import, existingAppServers);
        }

        private sealed class AppDataImportFlowTestApiConn : SimulatedApiConnection
        {
            public int GetOwnersCalls { get; private set; }
            public int DeactivateOwnerCalls { get; private set; }
            public int UpdateChangelogOwnerCalls { get; private set; }
            public HashSet<int> FailDeactivateOwnerIds { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == OwnerQueries.getOwners)
                {
                    ++GetOwnersCalls;
                    return Task.FromResult((QueryResponseType)(object)new List<FwoOwner>());
                }

                if (query == OwnerQueries.deactivateOwner)
                {
                    ++DeactivateOwnerCalls;
                    int ownerId = GetAnonymousInt(variables, "id");
                    if (FailDeactivateOwnerIds.Contains(ownerId))
                    {
                        throw new InvalidOperationException($"Deactivate failed for owner {ownerId}.");
                    }
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewId = ownerId }]
                    });
                }

                if (query == ImportQueries.addImportForOwner)
                {
                    return Task.FromResult((QueryResponseType)(object)new InsertImportControl
                    {
                        Returning =
                        [
                            new ImportControl { ControlId = 123 }
                        ]
                    });
                }

                if (query == OwnerQueries.updateChangelogOwner)
                {
                    ++UpdateChangelogOwnerCalls;
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                if (query == MonitorQueries.addDataImportLogEntry)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewId = 1 }]
                    });
                }

                throw new NotImplementedException($"Query not implemented in test api: {query}");
            }

            private static int GetAnonymousInt(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return 0;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return 0;
                }
                object? value = property.GetValue(variables);
                return value is int intValue ? intValue : 0;
            }
        }

        private sealed class AppDataImportResponsiblesApiConn : SimulatedApiConnection
        {
            public int NewOwnerResponsiblesCalls { get; private set; }
            public int DeleteSpecificOwnerResponsiblesCalls { get; private set; }
            public List<(int ownerId, string dn, int responsibleType)> Inserted { get; } = [];
            public List<(int ownerId, string dn, int responsibleType)> Deleted { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == OwnerQueries.newOwnerResponsibles)
                {
                    ++NewOwnerResponsiblesCalls;
                    if (variables != null)
                    {
                        object? objects = GetAnonymousValue(variables, "responsibles");
                        if (objects is IEnumerable enumerable)
                        {
                            foreach (object entry in enumerable)
                            {
                                Inserted.Add((
                                    GetAnonymousInt(entry, "owner_id"),
                                    GetAnonymousString(entry, "dn"),
                                    GetAnonymousInt(entry, "responsible_type")));
                            }
                        }
                    }
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                if (query == OwnerQueries.deleteSpecificOwnerResponsibles)
                {
                    ++DeleteSpecificOwnerResponsiblesCalls;
                    int ownerId = GetAnonymousInt(variables, "ownerId");
                    object? objects = GetAnonymousValue(variables, "objects");
                    if (objects is IEnumerable enumerable)
                    {
                        foreach (object entry in enumerable)
                        {
                            object? dnObject = GetAnonymousValue(entry, "dn");
                            object? typeObject = GetAnonymousValue(entry, "responsible_type");
                            Deleted.Add((
                                ownerId,
                                GetAnonymousString(dnObject, "_eq"),
                                GetAnonymousInt(typeObject, "_eq")));
                        }
                    }
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                throw new NotImplementedException($"Query not implemented in responsibles test api: {query}");
            }

            private static int GetAnonymousInt(object? variables, string propertyName)
            {
                object? value = GetAnonymousValue(variables, propertyName);
                return value is int intValue ? intValue : 0;
            }

            private static string GetAnonymousString(object? variables, string propertyName)
            {
                object? value = GetAnonymousValue(variables, propertyName);
                return value as string ?? "";
            }

            private static object? GetAnonymousValue(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return null;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                return property?.GetValue(variables);
            }
        }

        private sealed class AppDataImportSaveAppApiConn : SimulatedApiConnection
        {
            public int NewOwnerCalls { get; private set; }
            public int UpdateOwnerCalls { get; private set; }
            public int UpdateChangelogOwnerCalls { get; private set; }
            public List<char> ChangelogActions { get; } = [];
            public Dictionary<(int ownerId, string importSource), List<ModellingAppServer>> AppServersByOwner { get; } = [];
            public DateTime? LastNewOwnerDecommDate { get; private set; }
            public DateTime? LastUpdateOwnerDecommDate { get; private set; }
            public Dictionary<string, string>? LastNewOwnerAdditionalInfo { get; private set; }
            public Dictionary<string, string>? LastUpdateOwnerAdditionalInfo { get; private set; }
            public bool? LastNewOwnerRecertActive { get; private set; }
            public bool? LastUpdateOwnerRecertActive { get; private set; }
            public int GetOwnerRecertCalls { get; private set; }
            public int RecertifyOwnerCalls { get; private set; }
            public int SetOwnerLastRecertCalls { get; private set; }
            public List<OwnerRecertification> ExistingInitialOwnerRecerts { get; init; } = [];
            public int NewAppServerCalls { get; private set; }
            public int SetAppServerNameCalls { get; private set; }
            public int SetAppServerTypeCalls { get; private set; }
            public int AddHistoryEntryCalls { get; private set; }
            public string? LastNewAppServerIpEnd { get; private set; }
            public string? LastNewAppServerName { get; private set; }
            public (long id, string name)? LastSetAppServerName { get; private set; }
            public (long id, int customType)? LastSetAppServerType { get; private set; }
            public List<(long id, bool deleted)> SetAppServerDeletedStates { get; } = [];
            public List<OwnerNetworkLabel> ActiveOwnerNetworkLabels { get; } = [];
            public Dictionary<(string key, string value), long> LabelIdsByKeyValue { get; } = [];
            public List<(long ownerNetworkId, long labelId, long eventId)> AddedOwnerNetworkLabels { get; } = [];
            public List<(long ownerNetworkId, List<long> labelIds, long eventId)> RemovedOwnerNetworkLabels { get; } = [];
            public int AddLabelChangeEventCalls { get; private set; }
            public HashSet<string> FailingQueries { get; init; } = [];
            public List<string> LogEntryDescriptions { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (FailingQueries.Contains(query))
                {
                    throw new InvalidOperationException("Simulated api failure.");
                }

                if (query == OwnerQueries.newOwner)
                {
                    ++NewOwnerCalls;
                    LastNewOwnerDecommDate = GetAnonymousDate(variables, "decommDate");
                    LastNewOwnerAdditionalInfo = GetAnonymousStringDictionary(variables, "additionalInfo");
                    LastNewOwnerRecertActive = GetAnonymousBool(variables, "recertActive");
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewId = 1 }]
                    });
                }

                if (query == OwnerQueries.updateOwner)
                {
                    ++UpdateOwnerCalls;
                    LastUpdateOwnerDecommDate = GetAnonymousDate(variables, "decommDate");
                    LastUpdateOwnerAdditionalInfo = GetAnonymousStringDictionary(variables, "additionalInfo");
                    LastUpdateOwnerRecertActive = GetAnonymousBool(variables, "recertActive");
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewId = 1 }]
                    });
                }

                if (query == OwnerQueries.updateChangelogOwner)
                {
                    ++UpdateChangelogOwnerCalls;
                    char? action = GetAnonymousChar(variables, "change_action");
                    if (action.HasValue)
                    {
                        ChangelogActions.Add(action.Value);
                    }
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                if (query == ModellingQueries.getAppServersBySource)
                {
                    int ownerId = GetAnonymousInt(variables, "appId");
                    string importSource = GetAnonymousString(variables, "importSource");
                    List<ModellingAppServer> appServers = AppServersByOwner.TryGetValue((ownerId, importSource), out List<ModellingAppServer>? value)
                        ? value
                        : [];
                    return Task.FromResult((QueryResponseType)(object)appServers);
                }

                if (query == ModellingQueries.getAppServersByIp)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<ModellingAppServer>());
                }

                if (query == ModellingQueries.newAppServer)
                {
                    ++NewAppServerCalls;
                    LastNewAppServerIpEnd = GetAnonymousString(variables, "ipEnd");
                    LastNewAppServerName = GetAnonymousString(variables, "name");
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = 777 }]
                    });
                }

                if (query == ModellingQueries.setAppServerDeletedState)
                {
                    SetAppServerDeletedStates.Add((GetAnonymousLong(variables, "id"), GetAnonymousBool(variables, "deleted") ?? false));
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = GetAnonymousLong(variables, "id") }]
                    });
                }

                if (query == ModellingQueries.setAppServerName)
                {
                    ++SetAppServerNameCalls;
                    LastSetAppServerName = (GetAnonymousLong(variables, "id"), GetAnonymousString(variables, "newName"));
                    return Task.FromResult((QueryResponseType)(object)new ReturnId
                    {
                        UpdatedIdLong = GetAnonymousLong(variables, "id")
                    });
                }

                if (query == ModellingQueries.setAppServerType)
                {
                    ++SetAppServerTypeCalls;
                    LastSetAppServerType = (GetAnonymousLong(variables, "id"), GetAnonymousInt(variables, "customType"));
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = GetAnonymousLong(variables, "id") }]
                    });
                }

                if (query == ModellingQueries.addHistoryEntry)
                {
                    ++AddHistoryEntryCalls;
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewId = 1 }]
                    });
                }

                if (query == ImportQueries.addImportForOwner)
                {
                    return Task.FromResult((QueryResponseType)(object)new InsertImportControl
                    {
                        Returning =
                        [
                            new ImportControl { ControlId = 123 }
                        ]
                    });
                }

                if (query == MonitorQueries.addDataImportLogEntry)
                {
                    LogEntryDescriptions.Add(GetAnonymousString(variables, "description"));
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewId = 1 }]
                    });
                }

                if (query == RecertQueries.getOwnerRecert)
                {
                    ++GetOwnerRecertCalls;
                    return Task.FromResult((QueryResponseType)(object)ExistingInitialOwnerRecerts);
                }

                if (query == RecertQueries.recertifyOwner)
                {
                    ++RecertifyOwnerCalls;
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = 1234 }]
                    });
                }

                if (query == OwnerQueries.setOwnerLastRecert)
                {
                    ++SetOwnerLastRecertCalls;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId
                    {
                        UpdatedId = GetAnonymousInt(variables, "id")
                    });
                }

                if (TryAnswerLabelQuery(query, variables, out object? labelAnswer))
                {
                    return Task.FromResult((QueryResponseType)labelAnswer!);
                }

                throw new NotImplementedException($"Query not implemented in save-app test api: {query}");
            }

            private bool TryAnswerLabelQuery(string query, object? variables, out object? answer)
            {
                answer = null;
                if (query == LabellingQueries.getLabelKeys)
                {
                    answer = new List<LabelKey>();
                }
                else if (query == LabellingQueries.getOwnerNetworkLabels)
                {
                    List<long> ids = [.. (IEnumerable<long>)GetAnonymousValue(variables, "ownerNetworkIds")!];
                    answer = ActiveOwnerNetworkLabels.Where(label => ids.Contains(label.OwnerNetworkId)).ToList();
                }
                else if (query == LabellingQueries.upsertImportedLabels || query == LabellingQueries.addOwnerNetworkLabels
                    || query == LabellingQueries.removeOwnerNetworkLabels)
                {
                    RecordLabelChange(query, variables);
                    answer = new ReturnId { AffectedRows = 1 };
                }
                else if (query == LabellingQueries.getLabelIds)
                {
                    answer = LabelIdsByKeyValue.Select(label => new LabelValue
                    {
                        Id = label.Value,
                        Value = label.Key.value,
                        Key = new LabelKey { Name = label.Key.key }
                    }).ToList();
                }
                else if (query == LabellingQueries.addLabelChangeEvent)
                {
                    ++AddLabelChangeEventCalls;
                    answer = new ReturnId { Id = 55 };
                }
                return answer != null;
            }

            private void RecordLabelChange(string query, object? variables)
            {
                if (query == LabellingQueries.upsertImportedLabels)
                {
                    foreach (object labelKey in (IEnumerable)GetAnonymousValue(variables, "labelKeys")!)
                    {
                        string keyName = (string)GetAnonymousValue(labelKey, "key_name")!;
                        foreach (object labelValue in (IEnumerable)GetAnonymousValue(GetAnonymousValue(labelKey, "label_values"), "data")!)
                        {
                            LabelIdsByKeyValue.TryAdd((keyName, (string)GetAnonymousValue(labelValue, "value")!), 1000 + LabelIdsByKeyValue.Count);
                        }
                    }
                }
                else if (query == LabellingQueries.addOwnerNetworkLabels)
                {
                    foreach (object label in (IEnumerable)GetAnonymousValue(variables, "labels")!)
                    {
                        AddedOwnerNetworkLabels.Add((GetAnonymousLong(label, "owner_network_id"), GetAnonymousLong(label, "label_id"), GetAnonymousLong(label, "created_event_id")));
                    }
                }
                else if (query == LabellingQueries.removeOwnerNetworkLabels)
                {
                    List<long> labelIds = [.. (IEnumerable<long>)GetAnonymousValue(variables, "labelIds")!];
                    RemovedOwnerNetworkLabels.Add((GetAnonymousLong(variables, "ownerNetworkId"), labelIds, GetAnonymousLong(variables, "removedEventId")));
                }
            }

            private static object? GetAnonymousValue(object? variables, string propertyName)
            {
                return variables?.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(variables);
            }

            private static bool? GetAnonymousBool(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return null;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return null;
                }
                object? value = property.GetValue(variables);
                return value as bool? ?? (value is bool boolValue ? boolValue : null);
            }

            private static char? GetAnonymousChar(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return null;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return null;
                }
                object? value = property.GetValue(variables);
                return value is char charValue ? charValue : null;
            }

            private static int GetAnonymousInt(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return 0;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return 0;
                }
                object? value = property.GetValue(variables);
                return value is int intValue ? intValue : 0;
            }

            private static long GetAnonymousLong(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return 0;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return 0;
                }
                object? value = property.GetValue(variables);
                return value switch
                {
                    long longValue => longValue,
                    int intValue => intValue,
                    _ => 0
                };
            }

            private static DateTime? GetAnonymousDate(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return null;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return null;
                }
                object? value = property.GetValue(variables);
                return value is DateOnly day ? day.ToDateTime(TimeOnly.MinValue) : null;
            }

            private static string GetAnonymousString(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return "";
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return "";
                }
                object? value = property.GetValue(variables);
                return value as string ?? "";
            }

            private static Dictionary<string, string>? GetAnonymousStringDictionary(object? variables, string propertyName)
            {
                if (variables == null)
                {
                    return null;
                }
                PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    return null;
                }
                object? value = property.GetValue(variables);
                return value as Dictionary<string, string>;
            }
        }

        private sealed class TestAppDataImport(ApiConnection apiConnection, GlobalConfig globalConfig) : AppDataImport(apiConnection, globalConfig)
        {
            public List<FwoOwner> CheckedOwners { get; } = [];

            protected override Task CheckActiveRulesSync(FwoOwner owner)
            {
                CheckedOwners.Add(new FwoOwner(owner) { OwnerLifeCycleStateId = owner.OwnerLifeCycleStateId });
                return Task.CompletedTask;
            }
        }

        private sealed class BaseResolverTestAppDataImport : AppDataImport
        {
            public BaseResolverTestAppDataImport(ApiConnection apiConnection, GlobalConfig globalConfig)
                : base(apiConnection, globalConfig)
            {
            }

            public Task<string?> ResolveUserIdentifier(string userIdentifier)
            {
                return ResolveImportedUserIdentifierToDn(userIdentifier);
            }

            public Task<string?> ResolveGroupIdentifier(string groupIdentifier)
            {
                return ResolveImportedGroupIdentifierToDn(groupIdentifier);
            }

            public Task<string?> ResolveResponsibleIdentifier(string identifier)
            {
                return ResolveImportedResponsibleIdentifierToDn(identifier);
            }

            public Task<UiUser?> ResolveUiUser(string responsibleDn)
            {
                return ResolveImportedUiUser(responsibleDn);
            }

            public Task<List<string>> ResolveGroupMembers(Ldap ldap, string groupDn)
            {
                return ResolveImportedGroupMembers(ldap, groupDn);
            }
        }

        private sealed class UnreachableUpsertApiConnection : SimulatedApiConnection
        {
            public int UpsertCount { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == AuthQueries.getUserByDn)
                {
                    return Task.FromResult((QueryResponseType)(object)Array.Empty<UiUser>());
                }

                if (query == AuthQueries.upsertUiUser)
                {
                    ++UpsertCount;
                    throw new HttpRequestException("connection reset by peer");
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        private sealed class ResolverTestAppDataImport : AppDataImport
        {
            private readonly Dictionary<string, string?> resolutions;
            private readonly Dictionary<string, UiUser> uiUsersByDn;
            private readonly Dictionary<string, List<string>> groupMembersByDn;
            private readonly Dictionary<string, string?> groupResolutions;
            private readonly HashSet<string>? existingDns;
            public List<string> ResolvedIdentifiers { get; } = [];
            public List<string> CheckedDns { get; } = [];
            public List<string> ResolvedGroupIdentifiers { get; } = [];

            public ResolverTestAppDataImport(
                Dictionary<string, string?> resolutions,
                Dictionary<string, UiUser>? uiUsersByDn = null,
                Dictionary<string, List<string>>? groupMembersByDn = null,
                Dictionary<string, string?>? groupResolutions = null,
                ApiConnection? apiConnection = null,
                IEnumerable<string>? existingDns = null)
                : base(apiConnection ?? new SimulatedApiConnection(), new GlobalConfig())
            {
                // null: every imported dn names an existing directory entry
                this.existingDns = existingDns == null ? null : new HashSet<string>(existingDns, StringComparer.OrdinalIgnoreCase);
                this.resolutions = resolutions;
                this.uiUsersByDn = uiUsersByDn ?? new(StringComparer.OrdinalIgnoreCase);
                this.groupMembersByDn = groupMembersByDn ?? new(StringComparer.OrdinalIgnoreCase);
                this.groupResolutions = groupResolutions ?? new(StringComparer.OrdinalIgnoreCase);
            }

            protected override Task<string?> ResolveImportedUserIdentifierToDn(string userIdentifier)
            {
                ResolvedIdentifiers.Add(userIdentifier);
                return Task.FromResult(resolutions.TryGetValue(userIdentifier, out string? resolvedDn) ? resolvedDn : null);
            }

            protected override Task<UiUser?> ResolveImportedUiUser(string responsibleDn)
            {
                return Task.FromResult(uiUsersByDn.TryGetValue(responsibleDn, out UiUser? uiUser) ? uiUser : null);
            }

            protected override Task<List<string>> ResolveImportedGroupMembers(Ldap ldap, string groupDn)
            {
                return Task.FromResult(groupMembersByDn.TryGetValue(groupDn, out List<string>? members) ? members : []);
            }

            protected override Task<string?> ResolveImportedDistinguishedName(string distinguishedName)
            {
                CheckedDns.Add(distinguishedName);
                return Task.FromResult(existingDns == null || existingDns.Contains(distinguishedName) ? distinguishedName : null);
            }

            protected override Task<string?> ResolveImportedGroupIdentifierToDn(string groupIdentifier)
            {
                ResolvedGroupIdentifiers.Add(groupIdentifier);
                return Task.FromResult(groupResolutions.TryGetValue(groupIdentifier, out string? resolvedDn) ? resolvedDn : null);
            }
        }

        private sealed class RoleRemovalTrackingImport : AppDataImport
        {
            public List<(string dn, string role)> RemovedRoleAssignments { get; } = [];

            public RoleRemovalTrackingImport(ApiConnection apiConnection)
                : base(apiConnection, new GlobalConfig())
            {
            }

            protected override Task RemoveRoleFromDn(string dn, string role)
            {
                RemovedRoleAssignments.Add((dn, role));
                return Task.CompletedTask;
            }
        }
    }
}
