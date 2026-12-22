using FWO.Api.Client;
using FWO.Data;
using FWO.Logging;
using RestSharp;

namespace FWO.DeviceAutoDiscovery
{
    public class FortiManagerClient : RestApiClient
    {
        /// <summary>
        /// Creates a client for the FortiManager json rpc API of the given management.
        /// </summary>
        /// <param name="fortiManager">The management to connect to.</param>
        /// <param name="checkCertificates">Whether the server certificate is checked (global setting for firewall connections).</param>
        public FortiManagerClient(Management fortiManager, bool checkCertificates) : base("https://" + fortiManager.Hostname + ":" + fortiManager.Port + "/jsonrpc", checkCertificates: checkCertificates)
        { }

        public async Task<RestResponse<SessionAuthInfo>> AuthenticateUser(string? user, string pwd, string domainString = "")
        {
            List<object> dataList = [];
            dataList.Add(new { passwd = pwd, user });

            List<object> paramList = [];
            paramList.Add(new { data = dataList, url = "/sys/login/user" });

            var body = new
            {
                method = "exec",
                id = 1,
                @params = paramList // because "params" is a c# keyword, we have to escape it here with @
            };
            RestRequest request = new("", Method.Post);
            request.AddJsonBody(body);
            return await restClient.ExecuteAsync<SessionAuthInfo>(request);
        }

        /// <summary>
        /// Ends a session. The session id belongs on the top level of the json rpc request, like in all other calls.
        /// </summary>
        /// <param name="session">The session to end.</param>
        /// <returns>The response; use <see cref="IsSuccessfulLogout"/> to check it, as errors also come with http status 200.</returns>
        public async Task<RestResponse<FmApiLogoutResponse>> DeAuthenticateUser(string session)
        {
            RestRequest request = new("", Method.Post);
            request.AddJsonBody(BuildLogoutBody(session));
            return await restClient.ExecuteAsync<FmApiLogoutResponse>(request);
        }

        /// <summary>
        /// Builds the json rpc body of a logout.
        /// </summary>
        /// <param name="session">The session to end.</param>
        /// <returns>The request body.</returns>
        public static object BuildLogoutBody(string session)
        {
            List<object> paramList = [new { url = "/sys/logout" }];
            return new
            {
                method = "exec",
                id = 1,
                @params = paramList, // because "params" is a c# keyword, we have to escape it here with @
                session
            };
        }

        /// <summary>
        /// Checks the answer to a logout: FortiManager reports json rpc errors with http status 200, so the status code
        /// of the first result must be 0.
        /// </summary>
        /// <param name="response">The logout response.</param>
        /// <returns>True if the session was ended.</returns>
        public static bool IsSuccessfulLogout(RestResponse<FmApiLogoutResponse> response)
        {
            return response.IsSuccessful && response.Data?.Result.FirstOrDefault()?.Status.Code == 0;
        }

        public async Task<string> GetFortiManagerDetails(string sessionId)
        {
            string[] fieldArray = ["name", "oid", "uuid"];
            List<object> paramList = [new { fields = fieldArray, url = "/sys/status" }];

            var body = new
            {
                @params = paramList,
                method = "get",
                id = 1,
                session = sessionId
            };
            RestRequest request = new("", Method.Post);
            request.AddJsonBody(body);
            Log.WriteDebug("Autodiscovery", $"using FortiManager REST API call with body='{body.ToString()}' and paramList='{paramList.ToString()}'");
            await restClient.ExecuteAsync<FmApiTopLevelHelper>(request);

            return "dummy-uid";
        }

        public async Task<RestResponse<FmApiTopLevelHelper>> GetAdoms(string sessionId)
        {
            string[] fieldArray = { "name", "oid", "uuid" };
            List<object> paramList = [];
            paramList.Add(new { fields = fieldArray, url = "/dvmdb/adom" });

            var body = new
            {
                @params = paramList,
                method = "get",
                id = 1,
                session = sessionId
            };
            RestRequest request = new("", Method.Post);
            request.AddJsonBody(body);
            Log.WriteDebug("Autodiscovery", $"using FortiManager REST API call with body='{body.ToString()}' and paramList='{paramList.ToString()}'");
            return await restClient.ExecuteAsync<FmApiTopLevelHelper>(request);
        }

        public async Task<RestResponse<FmApiTopLevelHelperDev>> GetDevices(string sessionId)
        {
            string[] fieldArray = ["name", "desc", "hostname", "vdom", "ip", "mgmt_id", "mgt_vdom", "os_type", "os_ver", "platform_str", "dev_status"];
            List<object> paramList = [];
            paramList.Add(new { fields = fieldArray, url = "/dvmdb/device" });

            var body = new
            {
                @params = paramList,
                method = "get",
                id = 1,
                session = sessionId
            };
            RestRequest request = new("", Method.Post);
            request.AddJsonBody(body);
            return await restClient.ExecuteAsync<FmApiTopLevelHelperDev>(request);
        }

        public async Task<RestResponse<FmApiTopLevelHelperDev>> GetDevicesPerAdom(string sessionId, string adomName)
        {
            string[] fieldArray = ["name", "desc", "hostname", "vdom", "ip", "mgmt_id", "mgt_vdom", "os_type", "os_ver", "platform_str", "dev_status"];
            List<object> paramList = [];
            paramList.Add(new { fields = fieldArray, url = $"/dvmdb/adom/{adomName}/device" });

            var body = new
            {
                @params = paramList,
                method = "get",
                id = 1,
                session = sessionId
            };
            RestRequest request = new("", Method.Post);
            request.AddJsonBody(body);
            return await restClient.ExecuteAsync<FmApiTopLevelHelperDev>(request);
        }
    }
}
