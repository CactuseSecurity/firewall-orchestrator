using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Services;
using FWO.Services.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards that a connection or interface with labels has a side restricted to the hosts of an app, so that an app owner
    /// cannot open flows between the hosts of all apps, e.g. "OS: Windows" to "OS: Windows".
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingConnectionHandlerAppBindingTest
    {
        private static readonly FwoOwner Application = new() { Id = 1, Name = "App1", ExtAppId = "APP-1001" };
        private static readonly LabelValue kWindows = Label(1, "OS", "Windows");
        private static readonly LabelValue kWeb = Label(2, "Role", "Web");
        private static readonly LabelValue kOwnApp = Label(3, "App", "APP-1001");
        private static readonly LabelValue kLowerCaseApp = Label(4, "app", "APP-1001");

        [Test]
        public void LabelsWithoutApp_OnBothSides_AreRejected()
        {
            ModellingConnectionHandler handler = CreateHandler();
            handler.AddLabel(true, -1, kWindows);
            handler.AddLabel(false, -1, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsAppBoundIfLabelled(), Is.False);
                Assert.That(handler.CheckConn(), Is.False);
            });
        }

        [Test]
        public void LabelGroupWithAppLabel_RestrictsItsSide()
        {
            ModellingConnectionHandler handler = CreateHandler();
            handler.AddLabel(true, -1, kOwnApp);
            handler.AddLabel(true, 0, kWeb);
            handler.AddLabel(false, -1, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsAppBoundIfLabelled(), Is.True);
                Assert.That(handler.CheckConn(), Is.True);
            });
        }

        [Test]
        public void EveryLabelGroupOfTheSide_NeedsTheAppLabel()
        {
            ModellingConnectionHandler handler = CreateHandler();
            handler.AddLabel(true, -1, kOwnApp);
            handler.AddLabel(true, -1, kWeb);
            handler.AddLabel(false, -1, kWindows);

            Assert.That(handler.IsAppBoundIfLabelled(), Is.False);
        }

        [Test]
        public void AppLabelKey_IsComparedExactly()
        {
            ModellingConnectionHandler handler = CreateHandler();
            handler.AddLabel(true, -1, kLowerCaseApp);
            handler.AddLabel(false, -1, kWindows);

            Assert.That(handler.IsAppBoundIfLabelled(), Is.False);
        }

        [Test]
        public void AppServersAndAppRoles_RestrictTheirSide()
        {
            ModellingConnectionHandler withServer = CreateHandler();
            withServer.SrcAppServerToAdd.Add(new ModellingAppServer { Id = 11, Name = "webshop-web01" });
            withServer.AddLabel(false, -1, kWindows);
            ModellingConnectionHandler withRole = CreateHandler();
            withRole.DstAppRolesToAdd.Add(new ModellingAppRole { Id = 12, Name = "AR1001-001" });
            withRole.AddLabel(true, -1, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(withServer.IsAppBoundIfLabelled(), Is.True);
                Assert.That(withRole.IsAppBoundIfLabelled(), Is.True);
            });
        }

        [Test]
        public void AppServerWithLabelGroupWithoutApp_DoesNotRestrictTheSide()
        {
            ModellingConnectionHandler handler = CreateHandler();
            handler.SrcAppServerToAdd.Add(new ModellingAppServer { Id = 11, Name = "webshop-web01" });
            handler.AddLabel(true, -1, kWeb);
            handler.AddLabel(false, -1, kWindows);

            Assert.That(handler.IsAppBoundIfLabelled(), Is.False);
        }

        [Test]
        public void NetworkAreasAndOtherGroups_DoNotRestrictTheSide()
        {
            ModellingConnectionHandler withArea = CreateHandler();
            withArea.SrcAreasToAdd.Add(new ModellingNetworkArea { Id = 21, Name = "NA10" });
            withArea.AddLabel(true, -1, kOwnApp);
            withArea.AddLabel(false, -1, kWindows);
            ModellingConnectionHandler withGroup = CreateHandler();
            withGroup.DstNwGroupsToAdd.Add(new ModellingNwGroup { Id = 22, Name = "all-servers" });
            withGroup.AddLabel(true, -1, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(withArea.IsAppBoundIfLabelled(), Is.False);
                Assert.That(withGroup.IsAppBoundIfLabelled(), Is.False);
            });
        }

        [Test]
        public void ConnectionsWithoutLabels_CommonServicesAndLabelModellingOff_AreNotChecked()
        {
            ModellingConnectionHandler withoutLabels = CreateHandler();
            withoutLabels.SrcAreasToAdd.Add(new ModellingNetworkArea { Id = 21, Name = "NA10" });
            withoutLabels.DstAreasToAdd.Add(new ModellingNetworkArea { Id = 23, Name = "NA20" });
            ModellingConnectionHandler commonService = CreateHandler(new ModellingConnection { Name = "c", Reason = "r", IsCommonService = true });
            commonService.AddLabel(true, -1, kWindows);
            commonService.AddLabel(false, -1, kWindows);
            ModellingConnectionHandler labelsOff = CreateHandler(labelBasedModelling: false);
            labelsOff.AddLabel(true, -1, kWindows);
            labelsOff.AddLabel(false, -1, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(withoutLabels.IsAppBoundIfLabelled(), Is.True);
                Assert.That(commonService.IsAppBoundIfLabelled(), Is.True);
                Assert.That(labelsOff.IsAppBoundIfLabelled(), Is.True);
            });
        }

        [Test]
        public void InterfaceWithLabels_NeedsItsSideRestricted()
        {
            ModellingConnectionHandler openToAll = CreateHandler(new ModellingConnection { Name = "i", Reason = "r", IsInterface = true });
            openToAll.AddLabel(true, -1, kWindows);
            ModellingConnectionHandler ownServers = CreateHandler(new ModellingConnection { Name = "i", Reason = "r", IsInterface = true });
            ownServers.AddLabel(true, -1, kOwnApp);
            ownServers.AddLabel(true, 0, kWeb);

            Assert.Multiple(() =>
            {
                Assert.That(openToAll.IsAppBoundIfLabelled(), Is.False);
                Assert.That(ownServers.IsAppBoundIfLabelled(), Is.True);
            });
        }

        private static ModellingConnectionHandler CreateHandler(ModellingConnection? connection = null, bool labelBasedModelling = true)
        {
            connection ??= new ModellingConnection { Name = "conn", Reason = "reason" };
            SimulatedUserConfig userConfig = new() { LabelBasedModelling = labelBasedModelling, AppLabelKey = "App" };
            List<ModellingConnection> connections = [connection];
            ModellingConnectionHandler handler = new(new SimulatedApiConnection(), userConfig, Application, connections, connection, false, false,
                DefaultInit.DoNothing, DefaultInit.DoNothing, true);
            handler.SvcToAdd.Add(new ModellingService { Id = 31, Name = "smb", Port = 445, ProtoId = 6 });
            return handler;
        }

        private static LabelValue Label(long id, string key, string value)
        {
            return new() { Id = id, Value = value, Key = new() { Name = key } };
        }
    }
}
