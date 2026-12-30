using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Services.Workflow;

namespace FWO.Ui.Services
{
    /// <summary>Callbacks of the host of a <see cref="PlanningImplTaskEditor"/>.</summary>
    public sealed class PlanningImplTaskEditorCallbacks
    {
        /// <summary>Returns the current workflow handler of the host.</summary>
        public Func<WfHandler> WfHandler { get; init; } = () => new();
        /// <summary>Returns the display logic of the implementation tasks, built from the current data of the host.</summary>
        public Func<PlanningImplTaskDisplayLogic> DisplayLogic { get; init; } = () => throw new InvalidOperationException("No display logic configured.");
        /// <summary>Determines whether the user may change an implementation task of a request task.</summary>
        public Func<WfImplTask, WfReqTask, bool> CanEdit { get; init; } = (_, _) => false;
        /// <summary>Saves the changed selected implementation task (<see cref="WfHandler.ActImplTask"/>).</summary>
        public Func<Task> Save { get; init; } = () => Task.CompletedTask;
        /// <summary>Renders the host again, so an opened editor is shown.</summary>
        public Func<Task> Refresh { get; init; } = () => Task.CompletedTask;
        /// <summary>
        /// Returns the device ids of all new tasks, when new implementation tasks are created; set together with
        /// <see cref="SaveNewTaskDevices"/>.
        /// </summary>
        public Func<List<int>> NewTaskDeviceIds { get; init; } = () => [];
        /// <summary>
        /// Replaces the new tasks by one new task per selected gateway, when new implementation tasks are created. If set,
        /// the device editor selects several gateways.
        /// </summary>
        public Func<List<Device>, Task>? SaveNewTaskDevices { get; init; }
        /// <summary>
        /// Returns the management the gateways of the new tasks are restricted to, or null for gateways of any
        /// management; used together with <see cref="SaveNewTaskDevices"/>.
        /// </summary>
        public Func<int?> NewTaskManagementId { get; init; } = () => null;
        /// <summary>
        /// Called after the management of the selected implementation task was changed or cleared in the management
        /// editor, not when a task takes the management of its gateway.
        /// </summary>
        public Action ManagementChanged { get; init; } = () => { };
    }

    /// <summary>
    /// Editor state of the management, device, free text and name of implementation tasks in the planning views: opens
    /// the editor for a task, preselects its current value and applies and saves the edited value.
    /// </summary>
    public sealed class PlanningImplTaskEditor
    {
        private readonly PlanningImplTaskEditorCallbacks callbacks;
        private bool taskSelected;

        /// <summary>Initializes the editor.</summary>
        /// <param name="callbacks">The callbacks of the host.</param>
        public PlanningImplTaskEditor(PlanningImplTaskEditorCallbacks callbacks)
        {
            this.callbacks = callbacks;
        }

        /// <summary>The request task the edited implementation task belongs to.</summary>
        public WfReqTask RequestTask { get; private set; } = new();
        /// <summary>The management preselected in the management editor.</summary>
        public Management? SelectedManagement { get; private set; }
        /// <summary>The device preselected in the device editor.</summary>
        public Device? SelectedDevice { get; private set; }
        /// <summary>The devices preselected in the device editor, when it selects several gateways.</summary>
        public List<Device> SelectedDevices { get; private set; } = [];
        /// <summary>Whether the device editor selects several gateways, one new implementation task per gateway.</summary>
        public bool MultipleDevices => callbacks.SaveNewTaskDevices != null;
        /// <summary>The free text shown in the free-text editor.</summary>
        public string FreeText { get; private set; } = "";
        /// <summary>The name shown in the name editor.</summary>
        public string Name { get; private set; } = "";
        /// <summary>Shows the management editor.</summary>
        public bool DisplayManagementEditor { get; set; }
        /// <summary>Shows the device editor.</summary>
        public bool DisplayDeviceEditor { get; set; }
        /// <summary>Shows the free-text editor.</summary>
        public bool DisplayFreeTextEditor { get; set; }
        /// <summary>Shows the name editor.</summary>
        public bool DisplayNameEditor { get; set; }

        /// <summary>
        /// The managements selectable for the edited implementation task: those not ignored in workflows, and its effective
        /// management.
        /// </summary>
        public List<Management> Managements => callbacks.DisplayLogic().AvailableManagements(callbacks.WfHandler().ActImplTask, RequestTask);

        /// <summary>
        /// The devices selectable for the edited implementation task: those of its effective management, or all devices,
        /// without the gateways ignored in workflows except its own device.
        /// </summary>
        public List<Device> AvailableDevices() => MultipleDevices
            ? callbacks.DisplayLogic().AvailableDevicesOfManagement(callbacks.NewTaskManagementId(), callbacks.NewTaskDeviceIds())
            : callbacks.DisplayLogic().AvailableDevices(callbacks.WfHandler().ActImplTask, RequestTask);

        /// <summary>Opens the management editor, preselecting the effective management of the task.</summary>
        /// <param name="implementationTask">The implementation task.</param>
        /// <param name="requestTask">The request task the implementation task belongs to.</param>
        public Task OpenManagement(WfImplTask implementationTask, WfReqTask requestTask)
        {
            if (!Select(implementationTask, requestTask))
            {
                return Task.CompletedTask;
            }
            int? managementId = callbacks.DisplayLogic().EffectiveManagementId(implementationTask, requestTask);
            SelectedManagement = Managements.FirstOrDefault(management => management.Id == managementId);
            DisplayManagementEditor = true;
            return callbacks.Refresh();
        }

        /// <summary>Opens the device editor, preselecting the device of the task.</summary>
        /// <param name="implementationTask">The implementation task.</param>
        /// <param name="requestTask">The request task the implementation task belongs to.</param>
        public Task OpenDevice(WfImplTask implementationTask, WfReqTask requestTask)
        {
            if (!Select(implementationTask, requestTask))
            {
                return Task.CompletedTask;
            }
            PlanningImplTaskDisplayLogic displayLogic = callbacks.DisplayLogic();
            SelectedDevice = displayLogic.FindDevice(implementationTask.DeviceId);
            SelectedDevices = MultipleDevices
                ? [.. callbacks.NewTaskDeviceIds().Select(deviceId => displayLogic.FindDevice(deviceId)).OfType<Device>()]
                : [];
            DisplayDeviceEditor = true;
            return callbacks.Refresh();
        }

        /// <summary>Opens the free-text editor with the free text of the task.</summary>
        /// <param name="implementationTask">The implementation task.</param>
        /// <param name="requestTask">The request task the implementation task belongs to.</param>
        public Task OpenFreeText(WfImplTask implementationTask, WfReqTask requestTask)
        {
            if (!Select(implementationTask, requestTask))
            {
                return Task.CompletedTask;
            }
            FreeText = implementationTask.FreeText ?? "";
            DisplayFreeTextEditor = true;
            return callbacks.Refresh();
        }

        /// <summary>Opens the name editor with the name of the group, object or time object of the task.</summary>
        /// <param name="implementationTask">The implementation task.</param>
        /// <param name="requestTask">The request task the implementation task belongs to.</param>
        public Task OpenName(WfImplTask implementationTask, WfReqTask requestTask)
        {
            if (!Select(implementationTask, requestTask))
            {
                return Task.CompletedTask;
            }
            Name = PlanningImplTaskDisplayLogic.EditableName(implementationTask, requestTask);
            DisplayNameEditor = true;
            return callbacks.Refresh();
        }

        /// <summary>Sets the management, removing a device of another management, and saves the task.</summary>
        /// <param name="management">The selected management.</param>
        public async Task SaveManagement(Management? management)
        {
            WfImplTask implementationTask = callbacks.WfHandler().ActImplTask;
            bool managementChanged = implementationTask.ManagementId != management?.Id;
            callbacks.DisplayLogic().ApplyManagement(implementationTask, RequestTask, management);
            if (await Save() && managementChanged)
            {
                callbacks.ManagementChanged();
            }
        }

        /// <summary>Sets the device and saves the task; a device of another management is rejected.</summary>
        /// <param name="device">The selected device.</param>
        public async Task SaveDevice(Device? device)
        {
            if (PlanningImplTaskDisplayLogic.ApplyDevice(callbacks.WfHandler().ActImplTask, RequestTask, device))
            {
                await Save();
            }
        }

        /// <summary>
        /// Replaces the new tasks by one new task per selected gateway; gateways outside the management the new tasks are
        /// restricted to are left out.
        /// </summary>
        /// <param name="devices">The selected gateways.</param>
        public async Task SaveDevices(List<Device> devices)
        {
            WfImplTask implementationTask = callbacks.WfHandler().ActImplTask;
            if (!taskSelected || callbacks.SaveNewTaskDevices == null || !callbacks.CanEdit(implementationTask, RequestTask))
            {
                return;
            }
            int? managementId = callbacks.NewTaskManagementId();
            List<Device> compatibleDevices = [.. devices.Where(device => managementId is not int id || device.Management?.Id == id)];
            await callbacks.SaveNewTaskDevices(compatibleDevices);
        }

        /// <summary>Sets the free text and saves the task.</summary>
        /// <param name="freeText">The edited free text.</param>
        public async Task SaveFreeText(string freeText)
        {
            callbacks.WfHandler().ActImplTask.FreeText = freeText;
            await Save();
        }

        /// <summary>Sets the name of the group, object or time object and saves the task.</summary>
        /// <param name="name">The edited name.</param>
        public async Task SaveName(string name)
        {
            WfImplTask implementationTask = callbacks.WfHandler().ActImplTask;
            if (PlanningImplTaskDisplayLogic.IsTimeObjectTask(implementationTask)
                && !KeepsTimeObjectName(implementationTask, name)
                && !await CheckTimeObjectName(implementationTask, name))
            {
                return;
            }
            PlanningImplTaskDisplayLogic.ApplyName(implementationTask, name);
            await Save();
        }

        /// <summary>
        /// Whether the time object keeps the name it has in the planning or had before the requested change. Such a name is
        /// not checked again, as an existing time object may have a longer one than Check Point accepts.
        /// </summary>
        private bool KeepsTimeObjectName(WfImplTask implementationTask, string name) =>
            !string.IsNullOrWhiteSpace(name)
            && (name.Trim() == PlanningImplTaskDisplayLogic.ObjectName(implementationTask).Trim()
                || PlanningImplTaskDisplayLogic.IsOriginalTimeObjectName(RequestTask, name));

        /// <summary>
        /// Checks the new name of a time object: it is needed, must fit Check Point and must not be taken by a time object
        /// with another period. The name is used as entered, without origin suffix. Shows why a name may not be used.
        /// </summary>
        /// <returns>False if the name may not be used.</returns>
        private async Task<bool> CheckTimeObjectName(WfImplTask implementationTask, string name)
        {
            WfHandler wfHandler = callbacks.WfHandler();
            UserConfig userConfig = wfHandler.userConfig;
            string title = userConfig.GetText("edit_time_object");
            if (string.IsNullOrWhiteSpace(name) || ModellingTimeObjectNaming.IsTooLong(name))
            {
                wfHandler.DisplayMessage(null, title, userConfig.GetText(string.IsNullOrWhiteSpace(name) ? "E5102" : "E5135"), true);
                return false;
            }
            WfImplElement? timeElement = implementationTask.ImplElements.FirstOrDefault(element => element.Field == ElemFieldType.time.ToString());
            try
            {
                TimeObjectNameResult result = await wfHandler.CheckOrGenerateTimeObjectName(name, timeElement?.StartTime, timeElement?.EndTime,
                    TimeObjectOrigin.Planner, RequestTask);
                if (result.IsUsable)
                {
                    return true;
                }
                wfHandler.DisplayMessage(null, title, TimeObjectNameMessages.Text(result, userConfig), true);
            }
            catch (Exception exception)
            {
                wfHandler.DisplayMessage(exception, title, "", true);
            }
            return false;
        }

        /// <summary>Selects the task for editing if the user may change it.</summary>
        private bool Select(WfImplTask implementationTask, WfReqTask requestTask)
        {
            if (!callbacks.CanEdit(implementationTask, requestTask))
            {
                return false;
            }
            RequestTask = requestTask;
            callbacks.WfHandler().SelectImplTask(implementationTask, ObjAction.edit);
            taskSelected = true;
            return true;
        }

        /// <summary>
        /// Saves the task selected by opening an editor, if it may still be changed and its device belongs to its management.
        /// </summary>
        /// <returns>True if the task was handed to the host for saving.</returns>
        private async Task<bool> Save()
        {
            if (!taskSelected)
            {
                return false;
            }
            WfImplTask implementationTask = callbacks.WfHandler().ActImplTask;
            Device? device = callbacks.DisplayLogic().FindDevice(implementationTask.DeviceId);
            if (!callbacks.CanEdit(implementationTask, RequestTask)
                || !PlanningImplTaskDisplayLogic.IsDeviceCompatible(implementationTask, RequestTask, device))
            {
                return false;
            }
            await callbacks.Save();
            return true;
        }
    }
}
