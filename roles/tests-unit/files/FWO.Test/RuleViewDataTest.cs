using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using FWO.Services.RuleTreeBuilder;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report.Data.ViewData;
using FWO.Report;
using FWO.Ui.Display;
using FWO.Config.Api;

namespace FWO.Test
{
    [TestFixture]
    internal class RuleViewDataTest
    {
        [Test]
        public void ExtractCustomFieldValue_NoMatchingKey_ReturnsDefault()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-1':'abc'}"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"field-3\"]", out var errorMessage);

            Assert.That(result, Is.Null);
            Assert.That(errorMessage, Is.Null);
        }

        [Test]
        public void ExtractCustomFieldValue_EmptyCustomFields_ReturnsDefault()
        {
            var rule = new Rule
            {
                CustomFields = ""
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\"]", out var errorMessage);

            Assert.That(result, Is.Null);
            Assert.That(errorMessage, Is.Null);
        }

        [Test]
        public void GetFromCustomField_KeyOne_ReturnsCorrectValue()
        {
            Rule rule = new Rule
            {
                CustomFields = "{'field-2':'Change123','field-3':'Ado456'}"
            };

            string result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"Datum-Regelpruefung\"]", out _) ?? "";

            Assert.That("Change123".Equals(result));
        }

        [Test]
        public void GetFromCustomField_KeyTwo_ReturnsCorrectValue()
        {
            Rule rule = new Rule
            {
                CustomFields = "{'ChangeID':'Change123','AdoIT':'Ado456'}"
            };

            string result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"ChangeID\"]", out _) ?? "";

            Assert.That("Change123".Equals(result));
        }

        [Test]
        public void GetFromCustomField_Example_ReturnsCorrectValue()
        {
            Rule rule = new Rule
            {
                CustomFields = "{'AdoIT': \"Infr-AdoIT:X\", 'Datum-Regelpruefung': 'dd.mm.yyyy'}"
            };

            string resultDatumRegelpruefung = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"Datum-Regelpruefung\"]", out _) ?? "";
            string resultAdoItId = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-3\",\"AdoIT\"]", out _) ?? "";

            Assert.That("dd.mm.yyyy".Equals(resultDatumRegelpruefung));
            Assert.That("Infr-AdoIT:X".Equals(resultAdoItId));
        }

        [Test]
        public void RuleViewData_UsesConfiguredChangeIdCustomFieldKeys()
        {
            GlobalConfig globalConfig = new SimulatedGlobalConfig
            {
                CustomFieldChangeIdKey = "[\"ticket-id\",\"legacy-id\"]"
            };
            UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
            NatRuleDisplayHtml ruleDisplay = new(userConfig);
            Rule rule = new()
            {
                CustomFields = "{'legacy-id':'CHG-42','field-2':'ignored'}"
            };

            RuleViewData viewData = new(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.ChangeID, Is.EqualTo("CHG-42"));
        }

        [Test]
        public void RuleViewData_UsesLegacyChangeIdKeyWithoutExposingOtherCustomFields()
        {
            GlobalConfig globalConfig = new SimulatedGlobalConfig
            {
                CustomFieldChangeIdKey = "Datum-Regelpruefung"
            };
            UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
            NatRuleDisplayHtml ruleDisplay = new(userConfig);
            Rule rule = new()
            {
                CustomFields = "{'Datum-Regelpruefung':'CHG-7','secret-field':'internal-data'}"
            };

            RuleViewData viewData = new(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.ChangeID, Is.EqualTo("CHG-7"));
        }

        [Test]
        public void RuleViewData_ResolvesChangeIdRegardlessOfCustomFieldCasing()
        {
            GlobalConfig globalConfig = new SimulatedGlobalConfig
            {
                CustomFieldChangeIdKey = "[\"ChangeID\"]"
            };
            UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
            NatRuleDisplayHtml ruleDisplay = new(userConfig);
            Rule rule = new()
            {
                CustomFields = "{'changeid':'CHG-77'}"
            };

            RuleViewData viewData = new(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.ChangeID, Is.EqualTo("CHG-77"));
        }

        [Test]
        public void RuleViewData_UsesDefaultChangeIdCustomFieldKeys()
        {
            UserConfig userConfig = new();
            NatRuleDisplayHtml ruleDisplay = new(userConfig);
            Rule rule = new()
            {
                CustomFields = "{'ChangeID':'CHG-99'}"
            };

            RuleViewData viewData = new(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.ChangeID, Is.EqualTo("CHG-99"));
        }

        [Test]
        public void ExtractCustomFieldValue_InvalidJson_ReturnsDefaultAndErrorMessage()
        {
            var rule = new Rule
            {
                CustomFields = "{ invalid json }"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\"]", out string? errorMessage);

            Assert.That(result, Is.Null);
            Assert.That(errorMessage, Is.Not.Null);
            Assert.That(errorMessage, Does.Contain("Error"));
        }

        [Test]
        public void ExtractCustomFieldValue_InvalidKeysJson_ReturnsDefaultWithoutExposingRuleData()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-2':'abc','secret-field':'internal-data'}"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",]", out var errorMessage);

            // an unreadable key setting is a config problem and must never surface rule data
            Assert.That(result, Is.Null);
            Assert.That(errorMessage, Is.Null);
        }

        [Test]
        public void ExtractCustomFieldValue_InvalidValueType_SkipsKeyAndReturnsFallback()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-2':'not-a-json-object'}"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<int>(rule, "[\"field-2\"]", out string? errorMessage);

            Assert.That(result, Is.EqualTo(0));
            Assert.That(errorMessage, Is.Not.Null);
        }

        [Test]
        public void ExtractCustomFieldValue_InvalidPrimary_UsesFallback()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-2':'invalid', 'Datum-Regelpruefung':'Change123'}"
            };
            _ = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"Datum-Regelpruefung\"]", out var errorMessage);

            Assert.That(errorMessage, Is.Null);
        }

        [Test]
        public void ExtractCustomFieldValue_NullPrimary_UsesFallback()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-2':null, 'Datum-Regelpruefung':'Change123'}"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"Datum-Regelpruefung\"]", out var errorMessage);

            Assert.That(errorMessage, Is.Null);
            Assert.That("Change123".Equals(result));
        }

        [Test]
        public void ExtractCustomFieldValue_EmptyPrimaryUsesFallback()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-2':'', 'Datum-Regelpruefung':'Change123'}"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"Datum-Regelpruefung\"]", out _);

            Assert.That(result, Is.EqualTo("Change123"));
        }

        [Test]
        public void ExtractCustomFieldValue_NullPrimaryUsesFallback()
        {
            var rule = new Rule
            {
                CustomFields = "{'field-2':null, 'Datum-Regelpruefung':'Change123'}"
            };

            var result = CustomFieldResolver.ExtractCustomFieldValue<string>(rule, "[\"field-2\",\"Datum-Regelpruefung\"]", out var errorMessage);
            Assert.That(result, Is.EqualTo("Change123"));
            Assert.That(errorMessage, Is.Null);
        }


        [Test]
        public void RuleViewData_UnresolvedObjectsFallbackEncodesRuleText()
        {
            Rule rule = new()
            {
                Source = "<img src=x onerror=alert(1)>,a\"b",
                Destination = "<b title='x'>dst</b>"
            };

            RuleViewData viewData = new(rule, new NatRuleDisplayHtml(new UserConfig()), OutputLocation.report, true);

            Assert.Multiple(() =>
            {
                Assert.That(viewData.Source, Does.Not.Contain("<img"));
                Assert.That(viewData.Source, Does.Contain("&lt;img src=x onerror=alert(1)&gt;"));
                Assert.That(viewData.Source, Does.Not.Contain("a\"b"));
                Assert.That(viewData.Destination, Does.Not.Contain("<b"));
                Assert.That(viewData.Destination, Does.Not.Contain("'x'"));
            });
        }

        [Test]
        public void RuleViewData_LastModified_UsesRemovedImportStartTime()
        {
            Rule rule = new Rule
            {
                RemovedImport = new ImportControl { StartTime = new DateTime(2023, 04, 05) }
            };

            UserConfig userConfig = new UserConfig();
            NatRuleDisplayHtml ruleDisplay = new NatRuleDisplayHtml(userConfig);
            RuleViewData viewData = new RuleViewData(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.LastModified, Is.EqualTo("2023-04-05"));
        }

        [Test]
        public void RuleViewData_LastModified_UsesCreatedWhenNoRemovedImport()
        {
            Rule rule = new Rule
            {
                Metadata = new RuleMetadata
                {
                    CreatedImport = new ImportControl { StartTime = new DateTime(2023, 01, 10) }
                }
            };

            UserConfig userConfig = new UserConfig();
            NatRuleDisplayHtml ruleDisplay = new NatRuleDisplayHtml(userConfig);
            RuleViewData viewData = new RuleViewData(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.LastModified, Is.EqualTo("2023-01-10"));
        }

        [Test]
        public void RuleViewData_LastModified_UsesRuleCreateWhenNoRemovedImport()
        {
            Rule rule = new Rule
            {
                CreatedImport = new ImportControl { StartTime = new DateTime(2023, 02, 15) },
                Metadata = new RuleMetadata
                {
                    CreatedImport = new ImportControl { StartTime = new DateTime(2023, 01, 10) }
                }
            };

            UserConfig userConfig = new UserConfig();
            NatRuleDisplayHtml ruleDisplay = new NatRuleDisplayHtml(userConfig);
            RuleViewData viewData = new RuleViewData(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.LastModified, Is.EqualTo("2023-02-15"));
        }

        [Test]
        public void DisplayRuleTime_UsesFirstTimeObjectWithEndTime()
        {
            Rule rule = new Rule
            {
                RuleTimes =
                [
                    new RuleTime { TimeObj = new TimeObject { EndTime = null } },
                    new RuleTime { TimeObj = new TimeObject { EndTime = new DateTime(2026, 01, 02, 03, 04, 05, DateTimeKind.Utc) } },
                    new RuleTime { TimeObj = new TimeObject { EndTime = new DateTime(2030, 06, 07, 08, 09, 10) } }
                ]
            };

            UserConfig userConfig = new UserConfig();
            RuleDisplayHtml ruleDisplay = new RuleDisplayHtml(userConfig);

            Assert.That(ruleDisplay.DisplayRuleTime(rule), Is.EqualTo("2026-01-02 03:04:05 +00:00"));
        }

        [Test]
        public void DisplayRuleTime_ReturnsEmpty_WhenNoTimeObjectHasEndTime()
        {
            Rule rule = new Rule
            {
                RuleTimes =
                [
                    new RuleTime { TimeObj = null },
                    new RuleTime { TimeObj = new TimeObject { EndTime = null } }
                ]
            };

            UserConfig userConfig = new UserConfig();
            RuleDisplayHtml ruleDisplay = new RuleDisplayHtml(userConfig);

            Assert.That(ruleDisplay.DisplayRuleTime(rule), Is.EqualTo(""));
        }

        [TestCase("gw-a", "Gateway A")]
        [TestCase("gw-a | gw-unknown", "Gateway A | gw-unknown")]
        [TestCase("gw-unknown", "gw-unknown")]
        public void RuleViewData_ResolvesInstallOnToDeviceNames(string installOn, string expectedInstallOn)
        {
            Rule rule = new() { InstallOn = installOn };
            List<Device> devices = [new Device { Uid = "gw-a", Name = "Gateway A" }];
            NatRuleDisplayHtml ruleDisplay = new(new UserConfig());

            RuleViewData viewData = new(rule, ruleDisplay, OutputLocation.report, true, devices);

            Assert.That(viewData.InstallOn, Is.EqualTo(expectedInstallOn));
        }

        [Test]
        public void RuleViewData_SetsRuleTime_FromDisplayRuleTime()
        {
            Rule rule = new Rule
            {
                RuleTimes =
                [
                    new RuleTime { TimeObj = new TimeObject { EndTime = new DateTime(2026, 12, 24, 11, 22, 33, DateTimeKind.Utc) } }
                ]
            };

            UserConfig userConfig = new UserConfig();
            NatRuleDisplayHtml ruleDisplay = new NatRuleDisplayHtml(userConfig);
            RuleViewData viewData = new RuleViewData(rule, ruleDisplay, OutputLocation.report, true);

            Assert.That(viewData.RuleTime, Is.EqualTo("2026-12-24 11:22:33 +00:00"));
        }
    }
}
