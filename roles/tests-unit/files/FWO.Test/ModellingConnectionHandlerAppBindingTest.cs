using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Services;
using FWO.Services.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards that the labels of a connection or interface fit the label modelling mode, so that an app owner cannot open
    /// flows between the hosts of all apps, e.g. "OS: Windows" to "OS: Windows": in the app-bound side mode one side is
    /// restricted to the hosts of an app, in the standard mode each label group of the own sides holds the App label of the
    /// current app.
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
        private static readonly LabelValue kOtherOwnApp = Label(5, "App", "APP-2002");
        private const long kDummyAppRoleId = 99;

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

        [Test]
        public void Standard_LabelGroupsWithTheAppLabelOfTheCurrentAppOnBothSides_AreAccepted()
        {
            ModellingConnectionHandler handler = CreateStandardHandler();
            AddGroup(handler, true, kOwnApp, kWeb);
            AddGroup(handler, true, kOwnApp, kWindows);
            AddGroup(handler, false, kOwnApp, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsAppBoundIfLabelled(), Is.True);
                Assert.That(handler.CheckConn(), Is.True);
            });
        }

        [Test]
        public void Standard_AppLabelOfAnotherOwnApp_IsRejected()
        {
            ModellingConnectionHandler handler = CreateStandardHandler();
            AddGroup(handler, true, kOwnApp, kWeb);
            AddGroup(handler, false, kOtherOwnApp, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsAppBoundIfLabelled(), Is.False);
                Assert.That(handler.CheckConn(), Is.False);
            });
        }

        [Test]
        public void Standard_GroupWithoutAppLabel_IsRejectedEvenIfTheOtherSideIsAppBound()
        {
            ModellingConnectionHandler withoutAppLabel = CreateStandardHandler();
            AddGroup(withoutAppLabel, true, kOwnApp, kWeb);
            AddGroup(withoutAppLabel, false, kWindows);
            ModellingConnectionHandler mixedGroups = CreateStandardHandler();
            AddGroup(mixedGroups, true, kOwnApp, kWeb);
            AddGroup(mixedGroups, true, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(withoutAppLabel.IsAppBoundIfLabelled(), Is.False);
                Assert.That(mixedGroups.IsAppBoundIfLabelled(), Is.False);
            });
        }

        [Test]
        public void Standard_AppLabelValueIsRecognizedByTheExternalAppIdInTheConfiguredFormat()
        {
            ModellingConnectionHandler handler = CreateStandardHandler(appLabelValueFormat: "{name} ({id})");
            AddGroup(handler, true, Label(6, "App", "Renamed App (APP-1001)"), kWeb);

            Assert.That(handler.IsAppBoundIfLabelled(), Is.True);
        }

        [Test]
        public void Standard_CommonServicesLabelModellingOffAndInterfaceSides_AreNotChecked()
        {
            ModellingConnectionHandler commonService = CreateStandardHandler(new ModellingConnection { Name = "c", Reason = "r", IsCommonService = true });
            AddGroup(commonService, true, kWindows);
            ModellingConnectionHandler labelsOff = CreateHandler(labelBasedModelling: false, mode: LabelModellingMode.Standard);
            AddGroup(labelsOff, true, kWindows);
            ModellingConnectionHandler usingInterface = CreateStandardHandler(new ModellingConnection { Name = "u", Reason = "r", SrcFromInterface = true });
            AddGroup(usingInterface, true, kOtherOwnApp, kWeb);
            AddGroup(usingInterface, false, kOwnApp, kWindows);

            Assert.Multiple(() =>
            {
                Assert.That(commonService.IsAppBoundIfLabelled(), Is.True);
                Assert.That(labelsOff.IsAppBoundIfLabelled(), Is.True);
                Assert.That(usingInterface.IsAppBoundIfLabelled(), Is.True, "the interface side belongs to the app of the interface");
            });
        }

        [Test]
        public void Standard_ANewGroupStartsWithTheAppLabelWhichStaysWhileTheGroupHoldsOtherLabels()
        {
            ModellingConnectionHandler handler = CreateStandardHandler(selectable: [kOwnApp, kWeb, kWindows]);
            handler.AddLabel(true, -1, kWeb);
            ConnectionLabel appLabel = handler.SrcLabelGroups[0][0];
            bool removableWithWeb = handler.IsRemovable(true, 0, appLabel);
            handler.RemoveLabel(true, 0, appLabel);
            int labelsAfterRefusedRemoval = handler.SrcLabelGroups[0].Count;
            handler.RemoveLabel(true, 0, handler.SrcLabelGroups[0][1]);
            bool removableAlone = handler.IsRemovable(true, 0, appLabel);
            handler.AddLabel(false, -1, kOwnApp);

            Assert.Multiple(() =>
            {
                Assert.That(appLabel.LabelId, Is.EqualTo(kOwnApp.Id));
                Assert.That(removableWithWeb, Is.False);
                Assert.That(labelsAfterRefusedRemoval, Is.EqualTo(2));
                Assert.That(removableAlone, Is.True);
                Assert.That(handler.DstLabelGroups[0].Select(label => label.LabelId), Is.EqualTo(new List<long> { kOwnApp.Id }), "no second App label");
                Assert.That(handler.IsAppBoundIfLabelled(), Is.True);
            });
        }

        [Test]
        public void AppBoundSide_NewGroupGetsNoAppLabelAndEveryLabelIsRemovable()
        {
            ModellingConnectionHandler handler = CreateHandler(selectable: [kOwnApp, kWeb]);
            handler.AddLabel(true, -1, kOwnApp);
            handler.AddLabel(true, 0, kWeb);
            handler.AddLabel(false, -1, kWeb);

            Assert.Multiple(() =>
            {
                Assert.That(handler.DstLabelGroups[0].Select(label => label.LabelId), Is.EqualTo(new List<long> { kWeb.Id }));
                Assert.That(handler.IsRemovable(true, 0, handler.SrcLabelGroups[0][0]), Is.True);
            });
        }

        [Test]
        public void SavedConnection_IsCheckedLikeOnSaving()
        {
            AppLabelOfApp appLabel = new("App", null, "APP-1001");
            ModellingConnection ownApp = Saved([Assigned(kOwnApp, 0), Assigned(kWeb, 0)], [Assigned(kOwnApp, 0)]);
            ModellingConnection otherSideFree = Saved([Assigned(kOwnApp, 0), Assigned(kWeb, 0)], [Assigned(kWindows, 0)]);
            ModellingConnection commonService = Saved([Assigned(kWindows, 0)], [Assigned(kWindows, 0)]);
            commonService.IsCommonService = true;
            ModellingConnection dummyRoleOnly = Saved([Assigned(kWindows, 0)], []);
            dummyRoleOnly.DestinationAppRoles = [new() { Content = new() { Id = kDummyAppRoleId } }];

            Assert.Multiple(() =>
            {
                Assert.That(Fits(ownApp, appLabel, LabelModellingMode.Standard), Is.True);
                Assert.That(Fits(otherSideFree, appLabel, LabelModellingMode.Standard), Is.False);
                Assert.That(Fits(otherSideFree, appLabel, LabelModellingMode.AppBoundSide), Is.True);
                Assert.That(Fits(commonService, appLabel, LabelModellingMode.Standard), Is.True);
                Assert.That(Fits(dummyRoleOnly, appLabel, LabelModellingMode.AppBoundSide), Is.False, "the placeholder app role is no app object");
                Assert.That(Fits(new ModellingConnection(), appLabel, LabelModellingMode.Standard), Is.True);
            });
        }

        private static bool Fits(ModellingConnection conn, AppLabelOfApp appLabel, LabelModellingMode mode) =>
            ModellingConnectionHandler.FitsLabelModellingMode(conn, appLabel, mode, kDummyAppRoleId);

        private static ModellingConnection Saved(List<ConnectionLabel> sourceLabels, List<ConnectionLabel> destinationLabels) =>
            new() { Name = "saved", Reason = "r", SourceLabels = sourceLabels, DestinationLabels = destinationLabels };

        private static ConnectionLabel Assigned(LabelValue label, int andGroup) => new() { LabelId = label.Id, AndGroup = andGroup, Label = label };

        /// <summary>Adds the labels as one new AND-group of the side.</summary>
        private static void AddGroup(ModellingConnectionHandler handler, bool isSource, params LabelValue[] labels)
        {
            handler.AddLabel(isSource, -1, labels[0]);
            int groupIndex = handler.LabelGroups(isSource).Count - 1;
            foreach (LabelValue label in labels.Skip(1))
            {
                handler.AddLabel(isSource, groupIndex, label);
            }
        }

        private static ModellingConnectionHandler CreateStandardHandler(ModellingConnection? connection = null, string? appLabelValueFormat = null,
            List<LabelValue>? selectable = null) =>
            CreateHandler(connection, mode: LabelModellingMode.Standard, appLabelValueFormat: appLabelValueFormat, selectable: selectable);

        private static ModellingConnectionHandler CreateHandler(ModellingConnection? connection = null, bool labelBasedModelling = true,
            LabelModellingMode mode = LabelModellingMode.AppBoundSide, string? appLabelValueFormat = null, List<LabelValue>? selectable = null)
        {
            connection ??= new ModellingConnection { Name = "conn", Reason = "reason" };
            SimulatedUserConfig userConfig = new()
            {
                LabelBasedModelling = labelBasedModelling,
                AppLabelKey = "App",
                LabelModellingMode = mode,
                AppLabelValueFormat = appLabelValueFormat ?? LabelValueFormat.kDefault
            };
            List<ModellingConnection> connections = [connection];
            ModellingConnectionHandler handler = new(new SimulatedApiConnection(), userConfig, Application, connections, connection, false, false,
                DefaultInit.DoNothing, DefaultInit.DoNothing, true);
            handler.SvcToAdd.Add(new ModellingService { Id = 31, Name = "smb", Port = 445, ProtoId = 6 });
            if (selectable != null)
            {
                handler.SelectableLabels.AddRange(selectable);
            }
            return handler;
        }

        private static LabelValue Label(long id, string key, string value)
        {
            return new() { Id = id, Value = value, Key = new() { Name = key } };
        }
    }
}
