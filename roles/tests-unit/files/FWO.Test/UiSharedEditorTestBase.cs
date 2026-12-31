using Bunit;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FWO.Test;

internal abstract class UiSharedEditorTestBase
{
    protected static BunitContext CreateContext()
    {
        BunitContext context = new();
        context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
        context.Services.AddSingleton<DomEventService>();
        context.Services.AddSingleton<ApiConnection>(new UiRequestWorkflowTest.RequestWorkflowApiConn());
        return context;
    }
}
