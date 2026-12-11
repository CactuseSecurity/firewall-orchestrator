using System.Text.Json;
using FWO.Basics;

namespace FWO.Config.Api.Data
{
    /// <summary>
    /// Module availability of the configuration.
    /// </summary>
    public partial class ConfigData
    {
        /// <summary>
        /// Whether the given module is offered in the UI; an empty setting offers all modules.
        /// </summary>
        /// <exception cref="JsonException">The setting is no list of modules.</exception>
        public bool IsModuleAvailable(Module module)
        {
            if (string.IsNullOrEmpty(AvailableModules))
            {
                return true;
            }
            List<Module> modules = JsonSerializer.Deserialize<List<Module>>(AvailableModules)
                ?? throw new JsonException("Config data could not be parsed.");
            return modules.Contains(module);
        }
    }
}
