using FWO.Data;
using FWO.Ui.Pages.Monitoring;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ImportStatusMonitorTest
    {
        [Test]
        public void SetSortPriority_MarksDisabledImport_AsDisabled()
        {
            ImportStatus importStatus = new()
            {
                ImportDisabled = true,
                LastImport =
                [
                    new ImportControl
                    {
                        SuccessfulImport = true,
                        StopTime = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
                    }
                ],
                LastImportAttempt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
            };

            ImportStatusMonitor.SetSortPriority(importStatus, 1, 2, new DateTime(2026, 1, 1, 13, 0, 0, DateTimeKind.Utc));

            Assert.That(importStatus.SortPrio, Is.EqualTo(ImportStatusMonitor.kSortPrioDisabled));
            Assert.That(ImportStatusMonitor.GetTableRowClass(importStatus), Is.EqualTo("background-disabled"));
        }

        [Test]
        public void SetSortPriority_ResetsPreviousPriority_ForHealthyActiveImport()
        {
            ImportStatus importStatus = new()
            {
                ImportDisabled = false,
                SortPrio = ImportStatusMonitor.kSortPrioIssue,
                LastImport =
                [
                    new ImportControl
                    {
                        SuccessfulImport = true,
                        StopTime = new DateTime(2026, 1, 1, 12, 0, 0)
                    }
                ],
                LastImportAttempt = new DateTime(2026, 1, 1, 12, 0, 0)
            };

            ImportStatusMonitor.SetSortPriority(importStatus, 1, 2, new DateTime(2026, 1, 1, 13, 0, 0));

            Assert.That(importStatus.SortPrio, Is.EqualTo(ImportStatusMonitor.kSortPrioOk));
            Assert.That(ImportStatusMonitor.GetTableRowClass(importStatus), Is.Empty);
        }

        [Test]
        public void CountErrorsSinceLastSuccess_CountsOnlyFailuresAfterTheLastSuccess()
        {
            ImportStatus importStatus = new()
            {
                LastSuccessfulImport = [new ImportControl { ControlId = 10 }],
                ErroneousImports = [new ImportControl { ControlId = 12 }, new ImportControl { ControlId = 11 }, new ImportControl { ControlId = 9 }]
            };

            ImportStatusMonitor.CountErrorsSinceLastSuccess(importStatus);

            Assert.Multiple(() =>
            {
                Assert.That(importStatus.ErrorCount, Is.EqualTo(2));
                Assert.That(importStatus.ErrorCountCapped, Is.False);
            });
        }

        [Test]
        public void CountErrorsSinceLastSuccess_WithoutFailures_CountsNothing()
        {
            ImportStatus importStatus = new() { ErrorCount = 5, ErroneousImports = null };

            ImportStatusMonitor.CountErrorsSinceLastSuccess(importStatus);

            Assert.That(importStatus.ErrorCount, Is.Zero);
        }

        [Test]
        public void CountErrorsSinceLastSuccess_MarksTheCountAsCapped_WhenTheQueryLimitIsReached()
        {
            ImportStatus importStatus = new()
            {
                ErroneousImports = Enumerable.Range(1, ImportStatus.kMaxCountedErrors)
                    .Select(id => new ImportControl { ControlId = id }).ToArray()
            };

            ImportStatusMonitor.CountErrorsSinceLastSuccess(importStatus);

            Assert.Multiple(() =>
            {
                Assert.That(importStatus.ErrorCount, Is.EqualTo(ImportStatus.kMaxCountedErrors));
                Assert.That(importStatus.ErrorCountCapped, Is.True);
            });
        }

        [Test]
        public void GetImportStatus_ReadsAtMostTheCountedFailedImports_WithoutTheirErrorTexts()
        {
            // a management that keeps failing records a failed import on every run, so the list must stay bounded
            string query = FWO.Api.Client.Queries.MonitorQueries.getImportStatus;
            int start = query.IndexOf("erroneous_imports:", StringComparison.Ordinal);
            string erroneousImports = query[start..query.IndexOf('}', query.IndexOf('{', query.IndexOf(')', start)))];

            Assert.Multiple(() =>
            {
                Assert.That(erroneousImports, Does.Contain($"limit: {ImportStatus.kMaxCountedErrors}"));
                Assert.That(erroneousImports, Does.Not.Contain("import_errors"));
            });
        }
    }
}
