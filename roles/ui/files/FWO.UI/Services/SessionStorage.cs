using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using System.Diagnostics.CodeAnalysis;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Wrapper for ProtectedSessionStorage to implement ISessionStorage. The data is protected with the purpose of the
    /// session's <see cref="UiSessionBinding"/>, so it can only be read back in the browser that wrote it; without a
    /// known binding nothing is read or written.
    /// </summary>
    [ExcludeFromCodeCoverage]
    public class SessionStorage(ProtectedSessionStorage protectedSessionStorage, UiSessionBinding sessionBinding) : ISessionStorage
    {
        public async Task<ProtectedBrowserStorageResult<TValue>> GetAsync<TValue>(string key)
        {
            string? purpose = sessionBinding.Purpose;
            return purpose == null ? default : await protectedSessionStorage.GetAsync<TValue>(purpose, key);
        }

        public async Task SetAsync(string key, object value)
        {
            string? purpose = sessionBinding.Purpose;
            if (purpose != null)
            {
                await protectedSessionStorage.SetAsync(purpose, key, value);
            }
        }

        public async Task DeleteAsync(string key)
        {
            await protectedSessionStorage.DeleteAsync(key);
        }
    }
}
