using FWO.Data;
using FWO.Ui.Display;
using Microsoft.VisualBasic.FileIO;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Verifies that the zone columns of the rule and change csv exports are one cell each, without quotes around
    /// the single zone names, so that spreadsheets show them like the other multi-value columns.
    /// </summary>
    [TestFixture]
    internal class RuleDisplayCsvTest
    {
        private const string kNextCell = "\"next\"";
        private const string kFormulaZone = "=1+1";
        private static readonly string[] kParsedZoneCells = ["ZONE-A,ZONE-\"B\"", "ZONE-C,ZONE-D", "next"];
        private static readonly string[] kParsedChangedZoneCell = [" deleted: ZONE-A,ZONE-B added: ZONE-A,ZONE-C", "next"];

        [Test]
        public void DisplaySourceZoneCsv_OneZone_IsPlainQuotedCell()
        {
            RuleDisplayCsv display = new(new SimulatedUserConfig());

            string cell = display.DisplaySourceZoneCsv(RuleWithZones(["ZONE-WAN"], []));

            Assert.That(cell, Is.EqualTo("\"ZONE-WAN\","));
        }

        [Test]
        public void DisplayDestinationZoneCsv_SeveralZones_IsOneCellWithCommaSeparatedNames()
        {
            RuleDisplayCsv display = new(new SimulatedUserConfig());

            string cell = display.DisplayDestinationZoneCsv(RuleWithZones([], ["ZONE-CLIENT-VPN", "ZONE-TRANSFER"]));

            Assert.That(cell, Is.EqualTo("\"ZONE-CLIENT-VPN,ZONE-TRANSFER\","));
        }

        [Test]
        public void DisplaySourceZoneCsv_NoZone_IsEmptyCell()
        {
            RuleDisplayCsv display = new(new SimulatedUserConfig());

            string cell = display.DisplaySourceZoneCsv(RuleWithZones([], []));

            Assert.That(cell, Is.EqualTo("\"\","));
        }

        [Test]
        public void ZoneCells_SeveralZonesWithQuoteInName_ParseAsOneFieldEach()
        {
            RuleDisplayCsv display = new(new SimulatedUserConfig());
            Rule rule = RuleWithZones(["ZONE-A", "ZONE-\"B\""], ["ZONE-C", "ZONE-D"]);

            string line = display.DisplaySourceZoneCsv(rule) + display.DisplayDestinationZoneCsv(rule) + kNextCell;
            string[] fields = ParseCsvLine(line);

            Assert.That(fields, Is.EqualTo(kParsedZoneCells));
        }

        [Test]
        public void DisplaySourceZoneCsv_FormulaZoneName_IsNeutralized()
        {
            RuleDisplayCsv display = new(new SimulatedUserConfig());

            Assert.Multiple(() =>
            {
                Assert.That(display.DisplaySourceZoneCsv(RuleWithZones([kFormulaZone], [])), Is.EqualTo("\"'=1+1\","));
                Assert.That(display.DisplayDestinationZoneCsv(RuleWithZones([], [kFormulaZone, "ZONE-B"])), Is.EqualTo("\"'=1+1,ZONE-B\","));
            });
        }

        [Test]
        public void ChangeDisplaySourceZone_FormulaZoneName_IsNeutralized()
        {
            RuleChangeDisplayCsv display = new(new SimulatedUserConfig());
            RuleChange ruleChange = new()
            {
                ChangeAction = 'I',
                NewRule = RuleWithZones([kFormulaZone, "ZONE-B"], [])
            };

            Assert.That(display.DisplaySourceZone(ruleChange), Is.EqualTo("\"'=1+1,ZONE-B\","));
        }

        [Test]
        public void ChangeDisplaySourceZone_ChangedZones_IsOneCellWithoutQuotedNames()
        {
            RuleChangeDisplayCsv display = new(new SimulatedUserConfig());
            RuleChange ruleChange = new()
            {
                ChangeAction = 'C',
                OldRule = RuleWithZones(["ZONE-A", "ZONE-B"], []),
                NewRule = RuleWithZones(["ZONE-A", "ZONE-C"], [])
            };

            string[] fields = ParseCsvLine(display.DisplaySourceZone(ruleChange) + kNextCell);

            Assert.That(fields, Is.EqualTo(kParsedChangedZoneCell));
        }

        [Test]
        public void ChangeDisplayDestinationZone_InsertedRule_IsOneCellWithoutQuotedNames()
        {
            RuleChangeDisplayCsv display = new(new SimulatedUserConfig());
            RuleChange ruleChange = new()
            {
                ChangeAction = 'I',
                NewRule = RuleWithZones([], ["ZONE-C", "ZONE-D"])
            };

            string cell = display.DisplayDestinationZone(ruleChange);

            Assert.That(cell, Is.EqualTo("\"ZONE-C,ZONE-D\","));
        }

        private static Rule RuleWithZones(List<string> sourceZones, List<string> destinationZones)
        {
            return new Rule
            {
                RuleFromZones = [.. sourceZones.Select(name => new ZoneWrapper { Content = new FirewallZone { Name = name } })],
                RuleToZones = [.. destinationZones.Select(name => new ZoneWrapper { Content = new FirewallZone { Name = name } })]
            };
        }

        private static string[] ParseCsvLine(string line)
        {
            using TextFieldParser parser = new(new StringReader(line));
            parser.SetDelimiters(",");
            parser.HasFieldsEnclosedInQuotes = true;
            parser.TrimWhiteSpace = false;
            return parser.ReadFields() ?? [];
        }
    }
}
