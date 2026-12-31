using System.Text.Json;
using FWO.Data;

namespace FWO.Ui.Shared
{
    /// <summary>
    /// Analysis of the discovery actions: decides for each action which managements and gateways it changes and adds them
    /// to the managements to display.
    /// </summary>
    public partial class AutoDiscovery
    {
        /// <summary>
        /// Adds the managements and gateways that one discovery action changes to the managements to display.
        /// </summary>
        private async Task AnalyzeAction(ActionItem action, bool singleAlert)
        {
            ActionCode code = Enum.Parse<ActionCode>(action.ActionType ?? throw new InvalidOperationException("Missing Action Type!"));
            if (singleAlert)
            {
                actAlertId = action.AlertId;
                headerText = $"  {userConfig.GetText("alert")}: {action.AlertId}  {userConfig.GetText("action")}: {code.ToString()}";
            }
            switch (code)
            {
                case ActionCode.AddManagement:
                    AnalyzeAddManagement(action);
                    break;
                case ActionCode.ReactivateManagement:
                    AnalyzeReactivateManagement(action);
                    break;
                case ActionCode.DeleteManagement:
                    AnalyzeDeleteManagement(action);
                    break;
                case ActionCode.AddGatewayToNewManagement:
                    await AnalyzeAddGatewayToNewManagement(action);
                    break;
                case ActionCode.AddGatewayToExistingManagement:
                    AnalyzeAddGatewayToExistingManagement(action);
                    break;
                case ActionCode.ReactivateGateway:
                    AnalyzeReactivateGateway(action);
                    break;
                case ActionCode.DeleteGateway:
                    AnalyzeDeleteGateway(action);
                    break;
                case ActionCode.DiscoveryQueryFailed:
                case ActionCode.DiscoveryProcessingFailed:
                    DisplayMessageInUi(null, userConfig.GetText("autodiscovery"),
                        string.Format(userConfig.GetText("autodiscovery_query_failed"),
                            action.Supermanager?.Replace("Supermanagement: ", "", StringComparison.Ordinal), action.JsonData), true);
                    break;
                default:
                    // WaitForTempLoginFailureToPass: nothing to display
                    break;
            }
        }

        /// <summary>
        /// Reads the management or gateway that an action carries as json data.
        /// </summary>
        /// <param name="dataName">Name of the data in the error messages, e.g. "Management".</param>
        private static T DeserializeActionData<T>(ActionItem action, string dataName)
        {
            string jsonData = (action.JsonData ?? throw new JsonException($"Missing {dataName} Data!")).ToString()
                ?? throw new ArgumentException($"Could not convert {dataName} Data to string!");
            return JsonSerializer.Deserialize<T>(jsonData) ?? throw new JsonException($"{dataName} Data not converted!");
        }

        /// <summary>
        /// Shows that the action has already been done, if such messages are to be shown.
        /// </summary>
        private void ShowAlreadyDoneMessage()
        {
            if (showAlreadyDoneMessages)
            {
                DisplayMessageInUi(null, "AutoDiscovery", userConfig.GetText("E7001"), true);
            }
        }

        /// <summary>
        /// Displays the management of an add action, unless it already exists.
        /// </summary>
        private void AnalyzeAddManagement(ActionItem action)
        {
            Management newMgmt = DeserializeActionData<Management>(action, "Management");
            if (checkManagementCreateToBeDone(newMgmt))
            {
                newMgmt.ActionId = action.Number;
                newMgmt.Ignore = false;
                managementsToDisplay.Add(newMgmt);
            }
        }

        /// <summary>
        /// Displays the management of a reactivate action, unless it is already active.
        /// </summary>
        /// <exception cref="KeyNotFoundException">The management no longer exists.</exception>
        private void AnalyzeReactivateManagement(ActionItem action)
        {
            Management reactMgmt = existingManagements.FirstOrDefault(x => x.Id == action.ManagementId) ?? throw new KeyNotFoundException($"Management doesn't exist anymore!");
            if (!reactMgmt.ImportDisabled)
            {
                // already reactivated
                ShowAlreadyDoneMessage();
                return;
            }
            reactMgmt.ActionId = action.Number;
            reactMgmt.Ignore = false;
            managementsToDisplay.Add(reactMgmt);
        }

        /// <summary>
        /// Displays the management of a delete action, marked for deletion, unless it is already deleted. A management
        /// that still has gateways waits for their deletion.
        /// </summary>
        private void AnalyzeDeleteManagement(ActionItem action)
        {
            Management? mgmtToDelete = existingManagements.FirstOrDefault(x => x.Id == action.ManagementId);
            if (mgmtToDelete == null)
            {
                // already deleted
                ShowAlreadyDoneMessage();
                return;
            }
            mgmtToDelete.ActionId = action.Number;
            mgmtToDelete.Delete = true;
            mgmtToDelete.Ignore = false;
            if (mgmtToDelete.Devices.Length > 0)
            {
                mgmtToDelete.AwaitDevice = true;
                if (action.AlertId != null)
                {
                    refAlertText = userConfig.GetText("E7003");
                }
            }
            managementsToDisplay.Add(mgmtToDelete);
        }

        /// <summary>
        /// Adds the gateway of an add action for a new management to the last displayed management. Without one, the
        /// gateway goes to the management that the referenced alert created; if that is not known, a message names the
        /// missing management or alert.
        /// </summary>
        private async Task AnalyzeAddGatewayToNewManagement(ActionItem action)
        {
            Device newGateway = DeserializeActionData<Device>(action, "Gateway");
            newGateway.Delete = false;
            newGateway.Relevant = true;
            newGateway.ActionId = action.Number;
            newGateway.AwaitMgmt = true;
            Management? lastMgmt = managementsToDisplay.LastOrDefault();
            if (lastMgmt != null)
            {
                appendDevToManagement(newGateway, ref lastMgmt);
                return;
            }
            if (action.RefAlertId == null)
            {
                // without a referenced alert there is no alert to name, only the missing management
                refAlertText = userConfig.GetText("E7004");
                return;
            }
            int mgmtId = await getResultFromAlert(action.RefAlertId);
            if (mgmtId == 0)
            {
                refAlertText = userConfig.GetText("E7002") + action.RefAlertId;
                return;
            }
            // action from referenced alert has been done
            Management? exMgmt = existingManagements.FirstOrDefault(x => x.Id == mgmtId);
            if (exMgmt != null)
            {
                appendDevToManagement(newGateway, ref exMgmt);
                exMgmt.Ignore = true;
                managementsToDisplay.Add(exMgmt);
            }
        }

        /// <summary>
        /// Adds the gateway of an add action for an existing management to its management, unless it already exists.
        /// </summary>
        private void AnalyzeAddGatewayToExistingManagement(ActionItem action)
        {
            Device newGatewayToEx = DeserializeActionData<Device>(action, "Gateway");
            if (checkGatewayCreateToBeDone(newGatewayToEx))
            {
                appendToRightManagement(newGatewayToEx, action);
            }
        }

        /// <summary>
        /// Adds the gateway of a reactivate action to its management, unless it is already active.
        /// </summary>
        /// <exception cref="KeyNotFoundException">The gateway no longer exists.</exception>
        private void AnalyzeReactivateGateway(ActionItem action)
        {
            Device gatewayToReact = existingDevices.FirstOrDefault(x => x.Id == action.DeviceId) ?? throw new KeyNotFoundException($"Gateway doesn't exist anymore!");
            if (gatewayToReact.ImportDisabled)
            {
                appendToRightManagement(gatewayToReact, action);
            }
            else
            {
                // already reactivated
                ShowAlreadyDoneMessage();
            }
        }

        /// <summary>
        /// Marks the gateway of a delete action for deletion in its displayed management, or displays its existing
        /// management for that.
        /// </summary>
        private void AnalyzeDeleteGateway(ActionItem action)
        {
            Management? mgmtToCut = managementsToDisplay.FirstOrDefault(x => x.Id == action.ManagementId);
            if (mgmtToCut != null)
            {
                markDeviceForDelete(ref mgmtToCut, action);
                return;
            }
            mgmtToCut = existingManagements.FirstOrDefault(x => x.Id == action.ManagementId);
            if (mgmtToCut != null)
            {
                markDeviceForDelete(ref mgmtToCut, action);
                mgmtToCut.Ignore = true;
                managementsToDisplay.Add(mgmtToCut);
            }
        }
    }
}
