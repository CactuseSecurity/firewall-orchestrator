namespace FWO.Data.Middleware
{
    public class UserGetReturnParameters
    {
        public string Name { get; set; } = "";
        public int UserId { get; set; }
        public string UserDn { get; set; } = "";
        public string? Email { get; set; }
        public string? Firstname { get; set; }
        public string? Lastname { get; set; }
        public int TenantId { get; set; }
        public string? Language { get; set; }
        public DateTime? LastLogin { get; set; }
        public DateTime? LastPasswordChange { get; set; }
        public bool PwChangeRequired { get; set; }
        public int LdapId { get; set; }
    }

    public class LdapUserGetParameters : PagingParameters
    {
        public int LdapId { get; set; }
        public string SearchPattern { get; set; } = "";
    }

    public class LdapUserGetReturnParameters
    {
        public string UserDn { get; set; } = "";
        public string? Email { get; set; }
        public string? Firstname { get; set; }
        public string? Lastname { get; set; }
    }

    public class UserAddParameters
    {
        public int LdapId { get; set; }
        public string UserDn { get; set; } = "";
        public string Password { get; set; } = "";
        public string? Email { get; set; }
        public string? Firstname { get; set; }
        public string? Lastname { get; set; }
        public int TenantId { get; set; }
        public bool PwChangeRequired { get; set; }
    }

    public class UserEditParameters
    {
        public int LdapId { get; set; }
        public int UserId { get; set; }
        public string? Email { get; set; }
        public string? Firstname { get; set; }
        public string? Lastname { get; set; }
    }

    public class UserChangePasswordParameters
    {
        /// <summary>
        /// Description of <see cref="CurrentRefreshToken"/>, used for the API documentation and the validation feedback.
        /// </summary>
        public static readonly string kCurrentRefreshTokenDescription = "Optional, defaults to empty. Refresh token of the caller's "
            + "current session, as issued together with the access token of the caller; at most "
            + $"{SessionCheckParameters.kMaxRefreshTokenLength} characters. A successful password change ends all sessions of the user. "
            + "If the caller changes their own password, the session of this refresh token stays live; "
            + "empty ends this session as well.";

        public int LdapId { get; set; }
        public int UserId { get; set; }
        public string OldPassword { get; set; } = "";
        public string NewPassword { get; set; } = "";
        public string ExecutionMode { get; set; } = "";

        /// <summary>
        /// Refresh token of the caller's current session, described by <see cref="kCurrentRefreshTokenDescription"/>.
        /// </summary>
        public string CurrentRefreshToken { get; set; } = "";
    }

    public class UserResetPasswordParameters
    {
        public int LdapId { get; set; }
        public int UserId { get; set; }
        public string NewPassword { get; set; } = "";
    }

    public class UserDeleteParameters
    {
        public int LdapId { get; set; }
        public int UserId { get; set; }
    }

    public class UserDeleteAllEntriesParameters
    {
        public int UserId { get; set; }
    }
}
