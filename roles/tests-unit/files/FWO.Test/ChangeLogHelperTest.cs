using FWO.Data;
using FWO.Data.Logging;
using FWO.Services.Logging;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable] // the log is captured by redirecting the process global console output
    internal class ChangeLogHelperTest
    {
        private const string kUserName = "jdoe";
        private const string kUserDn = "uid=jdoe,ou=users,dc=fworch,dc=internal";

        [Test]
        public async Task LogManagerChange_NamesTheActingUser()
        {
            string log = await CaptureLog(() => ChangeLogHelper.LogManagerChange(new ManagementChangeLogRequest
            {
                Family = ChangeLogFamily.Manual,
                Operation = ChangeLogOperation.Update,
                ManagementId = 3,
                ManagementName = "mgmt-a",
                UserId = "7",
                UserName = kUserName,
                UserDn = kUserDn,
                Origin = ChangeLogOrigin.UiSettings
            }));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Audit - Manual Management Update"));
                Assert.That(log, Does.Contain("Management ID: 3; Management Name: mgmt-a"));
                Assert.That(log, Does.Contain($"by User: {kUserName} (DN: {kUserDn})"));
            });
        }

        [Test]
        public async Task LogGatewayChange_NamesTheActingUser()
        {
            string log = await CaptureLog(() => ChangeLogHelper.LogGatewayChange(new GatewayChangeLogRequest
            {
                Family = ChangeLogFamily.Manual,
                Operation = ChangeLogOperation.Delete,
                DeviceId = 9,
                DeviceName = "gw-a",
                ManagementId = 3,
                UserId = "7",
                UserName = kUserName,
                UserDn = kUserDn,
                Origin = ChangeLogOrigin.UiSettings
            }));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Audit - Manual Gateway Delete"));
                Assert.That(log, Does.Contain("Device ID: 9; Device Name: gw-a; Management ID: 3"));
                Assert.That(log, Does.Contain($"by User: {kUserName} (DN: {kUserDn})"));
            });
        }

        [Test]
        public async Task LogMatrixChange_NamesTheActingUser()
        {
            string log = await CaptureLog(() => ChangeLogHelper.LogMatrixChange(new MatrixChangeLogRequest
            {
                Family = ChangeLogFamily.Manual,
                Operation = ChangeLogOperation.Create,
                MatrixId = 4,
                MatrixName = "matrix-a",
                UserId = "7",
                UserName = kUserName,
                UserDn = kUserDn,
                Origin = ChangeLogOrigin.UiSettings
            }));

            Assert.That(log, Does.Contain($"Matrix ID: 4; Matrix Name: matrix-a by User: {kUserName} (DN: {kUserDn})"));
        }

        [Test]
        public async Task LogChange_WithoutUserName_WritesNoUser()
        {
            string log = await CaptureLog(() => ChangeLogHelper.LogMatrixChange(new MatrixChangeLogRequest
            {
                Family = ChangeLogFamily.Manual,
                Operation = ChangeLogOperation.Create,
                MatrixId = 4,
                UserId = "Importer",
                Origin = ChangeLogOrigin.Import
            }));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Audit - Manual Matrix Create"));
                Assert.That(log, Does.Not.Contain("by User:"));
            });
        }

        /// <summary>
        /// Runs the action and returns everything written to the console meanwhile, which includes the log.
        /// </summary>
        private static async Task<string> CaptureLog(Func<Task> action)
        {
            TextWriter originalOut = Console.Out;
            using StringWriter capturedOut = new();
            Console.SetOut(capturedOut);
            try
            {
                await action();
            }
            finally
            {
                Console.SetOut(originalOut);
            }
            return capturedOut.ToString();
        }
    }
}
