using FWO.Config.Api;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using RestSharp;
using System;
using System.Net;
using System.Threading.Tasks;

namespace FWO.Ui.Services
{
    public class PasswordChanger
    {
        /// <summary>
        /// The password was written, but revocation needs administrator attention.
        /// </summary>
        public bool SessionRevocationFailed { get; private set; }

        private string errorMsg = "";
        private readonly MiddlewareClient middlewareClient;
        private readonly TokenService? tokenService;

        /// <summary>
        /// Creates the password changer.
        /// </summary>
        /// <param name="MiddlewareClient">Client of the middleware that changes the password.</param>
        /// <param name="tokenService">Token store of the current session. A password change ends all other sessions of the user;
        /// without it, the current session ends as well.</param>
        public PasswordChanger(MiddlewareClient MiddlewareClient, TokenService? tokenService = null)
        {
            middlewareClient = MiddlewareClient;
            this.tokenService = tokenService;
        }

        public async Task<string> ChangePassword(string oldPassword, string newPassword1, string newPassword2, UserConfig userConfig, GlobalConfig globalConfig)
        {
            SessionRevocationFailed = false;
            try
            {
                if (doChecks(oldPassword, newPassword1, newPassword2, userConfig, globalConfig))
                {
                    // Ldap call
                    UserChangePasswordParameters parameters = new()
                    {
                        LdapId = userConfig.User.LdapConnection.Id,
                        NewPassword = newPassword1,
                        OldPassword = oldPassword,
                        UserId = userConfig.User.DbId,
                        ExecutionMode = userConfig.ExecutionMode,
                        CurrentRefreshToken = await GetCurrentRefreshToken()
                    };
                    RestResponse<string> middlewareServerResponse = await middlewareClient.ChangePassword(parameters);
                    if (middlewareServerResponse.StatusCode == HttpStatusCode.FailedDependency)
                    {
                        SessionRevocationFailed = true;
                        errorMsg = userConfig.GetText("E5416");
                    }
                    else if (middlewareServerResponse.StatusCode != HttpStatusCode.OK || middlewareServerResponse.Data == null)
                    {
                        errorMsg = "internal error";
                    }
                    else
                    {
                        errorMsg = middlewareServerResponse.Data;
                    }
                }
            }
            catch (Exception exception)
            {
                errorMsg = exception.Message;
            }
            return errorMsg;
        }

        private async Task<string> GetCurrentRefreshToken()
        {
            if (tokenService == null)
            {
                return "";
            }
            TokenPair? currentTokenPair = await tokenService.GetTokenPair();
            return currentTokenPair?.RefreshToken ?? "";
        }

        private bool doChecks(string oldPassword, string newPassword1, string newPassword2, UserConfig userConfig, GlobalConfig globalConfig)
        {
            if (oldPassword == "")
            {
                errorMsg = userConfig.GetText("E5401");
                return false;
            }
            else if (newPassword1 == "")
            {
                errorMsg = userConfig.GetText("E5402");
                return false;
            }
            else if (newPassword1 == oldPassword)
            {
                errorMsg = userConfig.GetText("E5403");
                return false;
            }
            else if (newPassword1 != newPassword2)
            {
                errorMsg = userConfig.GetText("E5404");
                return false;
            }
            else if (!PasswordPolicy.CheckPolicy(newPassword1, globalConfig, userConfig, out errorMsg))
            {
                return false;
            }
            return true;
        }
    }
}
