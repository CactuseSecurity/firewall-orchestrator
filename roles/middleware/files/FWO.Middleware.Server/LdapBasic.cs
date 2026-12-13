using FWO.Basics.Exceptions;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Encryption;
using FWO.Logging;
using Novell.Directory.Ldap;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Class handling the ldap transactions
    /// </summary>
    public partial class Ldap : LdapConnectionBase
    {
        /// <summary>
        /// Result of <see cref="ChangePassword"/> when the old password is wrong.
        /// </summary>
        public const string kWrongOldPassword = "wrong old password";

        // The following properties are retrieved from the database api:
        // ldap_server ldap_port ldap_search_user ldap_tls ldap_tenant_level ldap_connection_id ldap_search_user_pwd ldap_searchpath_for_users ldap_searchpath_for_roles    
        private static readonly char[] kInvalidLoginCharacters = { '*', '\\', '\0', '(', ')' };

        // some ldap keywords
        private readonly string UniqueMember = "uniqueMember";
        private readonly string UniqueMemberLowerCase = "uniquemember";
        private readonly string BusinessCategory = "businessCategory";
        private readonly string MemberOf = "memberOf";
        private readonly string MemberOfLowerCase = "memberof";
        private readonly string OwnerGroupLowerCase = "ownergroup";


        /// <summary>
        /// Default constructor
        /// </summary>
        public Ldap()
        { }

        /// <summary>
        /// Constructor from parameter struct
        /// </summary>
        public Ldap(LdapGetUpdateParameters ldapGetUpdateParameters) : base(ldapGetUpdateParameters)
        { }

        /// <summary>
        /// Builds a connection and attempts an LDAP bind with the provided user.
        /// </summary>
        /// <param name="user">LDAP user name to bind with.</param>
        /// <param name="password">LDAP password to bind with.</param>
        /// <param name="followReferrals">Whether LDAP referrals should be followed.</param>
        /// <param name="cancellationToken">Cancels authentication work when the request ends.</param>
        /// <returns>Connected LDAP connection that has attempted the bind.</returns>
        private async Task<ILdapClient> GetBoundConnection(string? user, string? password, bool followReferrals = false, CancellationToken cancellationToken = default)
        {
            ILdapClient connection = await Connect(cancellationToken);
            try
            {
                await TryBind(connection, user, password, cancellationToken: cancellationToken);
                if (followReferrals)
                {
                    EnableReferralFollowing(connection);
                }
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Enables LDAP referral following for the given connection.
        /// </summary>
        /// <param name="connection">LDAP connection to configure.</param>
        private static void EnableReferralFollowing(ILdapClient connection)
        {
            LdapConstraints constraints = connection.SearchConstraints;
            constraints.ReferralFollowing = true;
            connection.Constraints = constraints;
        }

        /// <summary>
        /// try an ldap bind, decrypting pwd before bind; using pwd as is if it cannot be decrypted
        /// false if bind fails
        /// </summary>
        /// <param name="connection">Connection to bind on.</param>
        /// <param name="user">Distinguished name of the binding user.</param>
        /// <param name="password">Password of the binding user.</param>
        /// <param name="decryptPassword">False if the password is already clear text and must be used as it is.</param>
        /// <param name="cancellationToken">Cancels the bind when the request ends.</param>
        private static async Task<bool> TryBind(ILdapClient connection, string? user, string? password, bool decryptPassword = true, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
            {
                Log.WriteDebug("TryBind", $"found empty ldap user name or password");
                return false;
            }
            else
            {
                await connection.BindAsync(user, decryptPassword ? AesEnc.TryDecrypt(password, true) : password, cancellationToken);
            }
            return connection.Bound;
        }

        /// <summary>
        /// Test a connection to the specified Ldap server.
        /// Throws exception if not successful
        /// </summary>
        /// <remarks>
        /// The passwords are used as they were handed over, they are never decrypted: this test
        /// reaches a server chosen by the caller, so it must not be usable to turn a stored
        /// credential back into its clear text form.
        /// Every server of the connection is tested, as each of them has to be able to stand in for the others.
        /// </remarks>
        public async Task TestConnection()
        {
            if (Addresses.Count == 0)
            {
                throw new LdapConnectionException("No LDAP server given");
            }
            foreach (string address in Addresses)
            {
                using ILdapClient connection = await ConnectToServer(address);
                if (!string.IsNullOrEmpty(SearchUser) && !string.IsNullOrEmpty(SearchUserPwd) && !await TryBind(connection, SearchUser, SearchUserPwd, false))
                {
                    throw new LdapConnectionException($"Binding failed for search user on {address}:{Port}");
                }
                if (!string.IsNullOrEmpty(WriteUser) && !string.IsNullOrEmpty(WriteUserPwd) && !await TryBind(connection, WriteUser, WriteUserPwd, false))
                {
                    throw new LdapConnectionException($"Binding failed for write user on {address}:{Port}");
                }
            }
        }

        /// <summary>
        /// Escapes an LDAP assertion value according to RFC 4515.
        /// </summary>
        public static string EscapeFilterValue(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }

            StringBuilder escaped = new();
            foreach (char character in value)
            {
                switch (character)
                {
                    case '\\':
                        escaped.Append(@"\5c");
                        break;
                    case '*':
                        escaped.Append(@"\2a");
                        break;
                    case '(':
                        escaped.Append(@"\28");
                        break;
                    case ')':
                        escaped.Append(@"\29");
                        break;
                    case '\0':
                        escaped.Append(@"\00");
                        break;
                    default:
                        escaped.Append(character);
                        break;
                }
            }
            return escaped.ToString();
        }

        /// <summary>
        /// Escapes an LDAP search pattern according to RFC 4515 while preserving
        /// '*' characters as substring wildcards. Each segment between wildcards is
        /// escaped individually, so filter injection is prevented while the
        /// user-supplied wildcards remain functional.
        /// </summary>
        /// <param name="pattern">The raw search pattern, may contain '*' wildcards.</param>
        /// <returns>An escaped pattern safe to embed in an LDAP filter.</returns>
        public static string EscapeSearchPattern(string? pattern)
        {
            if (string.IsNullOrEmpty(pattern))
            {
                return "";
            }
            return string.Join("*", Array.ConvertAll(pattern.Split('*'), EscapeFilterValue));
        }

        private string GetUserSearchFilter(string searchPattern)
        {
            string userFilter;
            string searchFilter;
            string escapedSearchPattern = EscapeSearchPattern(searchPattern);
            if (Type == (int)LdapType.ActiveDirectory)
            {
                userFilter = "(&(objectclass=user)(!(objectclass=computer)))";
                searchFilter = $"(|(cn={escapedSearchPattern})(sAMAccountName={escapedSearchPattern}))";
            }
            else if (Type == (int)LdapType.OpenLdap)
            {
                userFilter = "(|(objectclass=user)(objectclass=person)(objectclass=inetOrgPerson)(objectclass=organizationalPerson))";
                searchFilter = $"(|(cn={escapedSearchPattern})(uid={escapedSearchPattern}))";
            }
            else // LdapType.Default
            {
                userFilter = "(&(|(objectclass=user)(objectclass=person)(objectclass=inetOrgPerson)(objectclass=organizationalPerson))(!(objectclass=computer)))";
                searchFilter = $"(|(cn={escapedSearchPattern})(uid={escapedSearchPattern})(userPrincipalName={escapedSearchPattern})(mail={escapedSearchPattern}))";
            }
            return (searchPattern == null || searchPattern == "") ? userFilter : $"(&{userFilter}{searchFilter})";
        }

        private string GetGroupSearchFilter(string searchPattern)
        {
            string groupFilter;
            string searchFilter;
            string escapedSearchPattern = EscapeSearchPattern(searchPattern);
            if (Type == (int)LdapType.ActiveDirectory)
            {
                groupFilter = "(objectClass=group)";
                searchFilter = $"(|(cn={escapedSearchPattern})(name={escapedSearchPattern}))";
            }
            else if (Type == (int)LdapType.OpenLdap)
            {
                groupFilter = "(|(objectclass=group)(objectclass=groupofnames)(objectclass=groupofuniquenames))";
                searchFilter = $"(cn={escapedSearchPattern})";
            }
            else // LdapType.Default
            {
                groupFilter = "(|(objectclass=group)(objectclass=groupofnames)(objectclass=groupofuniquenames))";
                searchFilter = $"(|(dc={escapedSearchPattern})(o={escapedSearchPattern})(ou={escapedSearchPattern})(cn={escapedSearchPattern})(uid={escapedSearchPattern})(mail={escapedSearchPattern}))";
            }
            return (searchPattern == null || searchPattern == "") ? groupFilter : $"(&{groupFilter}{searchFilter})";
        }

        /// <summary>
        /// Get the LdapEntry for the given user with option to validate credentials
        /// </summary>
        /// <returns>LdapEntry for the given user if found</returns>
        public async Task<LdapEntry?> GetLdapEntry(UiUser user, bool validateCredentials, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.WriteDebug("User Validation", $"Validating User: \"{user.Name}\" ...");
            if (validateCredentials && (string.IsNullOrWhiteSpace(user.Name)
                || user.Name.IndexOfAny(kInvalidLoginCharacters) >= 0))
            {
                return null;
            }
            try
            {
                using ILdapClient connection = await GetBoundConnection(SearchUser, SearchUserPwd, followReferrals: true, cancellationToken: cancellationToken);

                List<LdapEntry> possibleUserEntries = await FindUserEntries(user, connection, validateCredentials, cancellationToken);
                // a cancelled login closes the connection, which ends the search without results instead of throwing
                cancellationToken.ThrowIfCancellationRequested();

                // If credentials are not checked return user that was found first
                // It could happen that multiple users with the same name were found (impossible if dn was provided)
                if (!validateCredentials)
                {
                    return possibleUserEntries.Count > 0 ? possibleUserEntries[0] : null;
                }
                if (await IsUniqueValidLogin(connection, possibleUserEntries, user, cancellationToken))
                {
                    return possibleUserEntries[0];
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (LdapException ldapException)
            {
                Log.WriteInfo("Ldap entry exception", $"Ldap entry search at \"{Host()}\" lead to exception: {ldapException.Message}");
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception \"{Host()}\"", "Unexpected error while trying to validate user", exception);
            }

            // the failure may stem from the connection closed by the cancellation: that is no invalid login
            cancellationToken.ThrowIfCancellationRequested();
            Log.WriteDebug("Invalid Credentials", $"Invalid login credentials - could not authenticate user \"{user.Name}\" on {Host()}.");
            return null;
        }

        /// <summary>
        /// Reads the user entry by dn if given, otherwise searches for the user name.
        /// </summary>
        /// <returns>All candidate entries in search order.</returns>
        private async Task<List<LdapEntry>> FindUserEntries(UiUser user, ILdapClient connection, bool exactLogin, CancellationToken cancellationToken)
        {
            List<LdapEntry> possibleUserEntries = [];
            if (string.IsNullOrEmpty(user.Dn))
            {
                await SearchUserName(user.Name, possibleUserEntries, connection, exactLogin, cancellationToken);
            }
            else
            {
                LdapEntry? userEntry = await connection.ReadAsync(user.Dn, LdapDirectoryObjectId.BuildUserAttributeList(), cancellationToken);
                if (userEntry != null)
                {
                    possibleUserEntries.Add(userEntry);
                }
            }
            return possibleUserEntries;
        }

        /// <summary>
        /// Checks the password only for a single candidate whose name equals the entered login name.
        /// </summary>
        /// <returns>True if exactly one matching entry was found and the password is valid for it.</returns>
        private async Task<bool> IsUniqueValidLogin(ILdapClient connection, List<LdapEntry> possibleUserEntries, UiUser user, CancellationToken cancellationToken)
        {
            return possibleUserEntries.Count == 1
                && string.Equals(GetName(possibleUserEntries[0]), user.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                && await CredentialsValid(connection, possibleUserEntries[0].Dn, user.Password, cancellationToken);
        }

        private async Task SearchUserName(string userName, List<LdapEntry> possibleUserEntries, ILdapClient connection, bool exactLogin, CancellationToken cancellationToken)
        {
            string[] attrList = LdapDirectoryObjectId.BuildUserAttributeList(MemberOfLowerCase);
            string userSearchFilter = exactLogin ? GetLoginSearchFilter(userName.Trim()) : GetUserSearchFilter(userName);

            // Search for users in ldap with same name as user to validate
            ILdapSearchResults? searchResults = await connection.SearchAsync(
                UserSearchPath,             // top-level path under which to search for user
                Novell.Directory.Ldap.LdapConnection.ScopeSub,    // search all levels beneath
                userSearchFilter,
                attrList,
                typesOnly: false,
                cancellationToken
            );

            if (searchResults != null)
            {
                while (await searchResults.HasMoreAsync(cancellationToken))
                {
                    LdapEntry? result = await searchResults.NextAsync(cancellationToken);
                    possibleUserEntries.Add(result);
                }
            }
        }

        /// <summary>
        /// Finds the users whose name attributes (those of the user search) equal the identifier. Wildcards are not
        /// allowed, so an identifier with '*' or an empty one finds nothing.
        /// </summary>
        /// <param name="identifier">User identifier, e.g. from an import.</param>
        /// <returns>The distinct distinguished names of the matching users; empty if none matches or the search fails.</returns>
        public async Task<List<string>> GetUserDnsByExactName(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier) || identifier.Contains('*'))
            {
                return [];
            }
            try
            {
                using ILdapClient connection = await GetBoundConnection(SearchUser, SearchUserPwd, followReferrals: true);
                List<LdapEntry> entries = [];
                await SearchUserName(identifier.Trim(), entries, connection, false, CancellationToken.None);
                return [.. entries.Select(entry => entry.Dn).Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception \"{Host()}\"", "Unexpected error while trying to find users by name", exception);
                return [];
            }
        }

        /// <summary>
        /// Builds an exact filter for the canonical login attribute.
        /// </summary>
        private string GetLoginSearchFilter(string userName)
        {
            string escapedName = EscapeFilterValue(userName);
            return (LdapType)Type switch
            {
                LdapType.ActiveDirectory => $"(&(objectclass=user)(!(objectclass=computer))(sAMAccountName={escapedName}))",
                LdapType.OpenLdap => $"(&(|(objectclass=user)(objectclass=person)(objectclass=inetOrgPerson)(objectclass=organizationalPerson))(uid={escapedName}))",
                _ => $"(&(|(objectclass=user)(objectclass=person)(objectclass=inetOrgPerson)(objectclass=organizationalPerson))(!(objectclass=computer))(|(sAMAccountName={escapedName})(uid={escapedName})))"
            };
        }

        /// <summary>
        /// Get the LdapEntry for the given user by Dn
        /// </summary>
        /// <returns>LdapEntry for the given user if found</returns>
        public async Task<LdapEntry?> GetUserDetailsFromLdap(string distinguishedName)
        {
            try
            {
                using ILdapClient connection = await GetBoundConnection(SearchUser, SearchUserPwd, followReferrals: true);

                // Try to read user entry directly, including the immutable id that binds it to its local user
                return await connection.ReadAsync(distinguishedName, LdapDirectoryObjectId.BuildUserAttributeList(), CancellationToken.None);
            }
            catch (LdapException ldapException)
            {
                Log.WriteInfo("Ldap entry exception", $"Ldap entry search at \"{Host()}\" lead to exception: {ldapException.Message}");
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception \"{Host()}\"", "Unexpected error while trying to validate user", exception);
            }
            return null;
        }

        /// <summary>
        /// Reads an entry by its distinguished name. Unlike GetUserDetailsFromLdap, a directory that cannot be asked
        /// throws instead of being mistaken for a missing entry.
        /// </summary>
        /// <param name="distinguishedName">Distinguished name of the entry.</param>
        /// <returns>The entry, or null if the directory has no entry with that name.</returns>
        public async Task<LdapEntry?> ReadEntryIfExists(string distinguishedName)
        {
            using ILdapClient connection = await GetBoundConnection(SearchUser, SearchUserPwd, followReferrals: true);
            try
            {
                return await connection.ReadAsync(distinguishedName, LdapDirectoryObjectId.BuildUserAttributeList(), CancellationToken.None);
            }
            catch (LdapException ldapException) when (ldapException.ResultCode == LdapException.NoSuchObject)
            {
                return null;
            }
        }

        private async Task<bool> CredentialsValid(ILdapClient connection, string dn, string password, CancellationToken cancellationToken)
        {
            try
            {
                Log.WriteDebug("User Validation", $"Trying to validate user with distinguished name: \"{dn}\" ...");

                // Try to authenticate as user with given password; a password entered by a user is used as it is,
                // never decrypted, so a stored ciphertext cannot stand in for the password it protects
                if (await TryBind(connection, dn, password, decryptPassword: false, cancellationToken: cancellationToken))
                {
                    // Return ldap dn
                    Log.WriteDebug("User Validation", $"\"{dn}\" successfully authenticated in {Host()}.");
                    return true;
                }
                else
                {
                    // this will probably never be reached as an error is thrown before
                    // Incorrect password - do nothing, assume its another user with the same username
                    Log.WriteDebug($"User Validation {Host()}", $"Found user with matching uid but different pwd: \"{dn}\".");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (LdapException exc)
            {
                if (exc.ResultCode == 49)  // 49 = InvalidCredentials
                    Log.WriteDebug($"Duplicate user {Host()}", $"Found user with matching uid but different pwd: \"{dn}\".");
                else
                    Log.WriteError($"Ldap exception {Host()}", $"Unexpected error while trying to validate user \"{dn}\".");
            }
            return false;
        }

        /// <summary>
        /// Get the EmailAddress for the given user
        /// </summary>
        /// <returns>EmailAddress of the given user</returns>
        public static string GetEmail(LdapEntry user)
        {
            return user.GetAttributeSet().ContainsKey("mail") ? user.Get("mail").StringValue : "";
        }

        /// <summary>
        /// Get the first name for the given user
        /// </summary>
        /// <returns>first name of the given user</returns>
        public static string GetFirstName(LdapEntry user)
        {
            return user.GetAttributeSet().ContainsKey("givenName") ? user.Get("givenName").StringValue : "";
        }

        /// <summary>
        /// Get the last name for the given user
        /// </summary>
        /// <returns>last name of the given user</returns>
        public static string GetLastName(LdapEntry user)
        {
            return user.GetAttributeSet().ContainsKey("sn") ? user.Get("sn").StringValue : "";
        }

        /// <summary>
        /// Get the user name for the given user
        /// </summary>
        /// <returns>username of the given user</returns>
        public static string GetName(LdapEntry user)
        {
            // active directory:
            if (user.GetAttributeSet().ContainsKey("sAMAccountName"))
            {
                return user.Get("sAMAccountName").StringValue;
            }

            // openldap:
            if (user.GetAttributeSet().ContainsKey("uid"))
            {
                return user.Get("uid").StringValue;
            }
            return "";
        }

        /// <summary>
        /// Determines whether the given LDAP entry represents a group object.
        /// </summary>
        /// <param name="entry">LDAP entry to classify.</param>
        /// <returns>True if the entry is a group; otherwise false.</returns>
        public static bool IsGroupEntry(LdapEntry entry)
        {
            return HasAttribute(entry, "member")
                || HasAttribute(entry, "uniqueMember")
                || HasAttribute(entry, "uniquemember")
                || GetAttributeValues(entry, "objectClass").Any(value =>
                    value.Equals("group", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("groupOfNames", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("groupOfUniqueNames", StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasAttribute(LdapEntry entry, string attributeName)
        {
            return entry.GetAttributeSet().ContainsKey(attributeName);
        }

        private static string[] GetAttributeValues(LdapEntry entry, string attributeName)
        {
            if (entry.GetAttributeSet().ContainsKey(attributeName))
            {
                return entry.Get(attributeName).StringValueArray;
            }
            return [];
        }

        /// <summary>
        /// Get the tenant name for the given user
        /// </summary>
        /// <returns>tenant name of the given user</returns>
        public string GetTenantName(LdapEntry user)
        {
            DistName dn = new(user.Dn);
            return dn.GetTenantNameViaLdapTenantLevel(TenantLevel);
        }

        /// <summary>
        /// Get the groups for the given user
        /// </summary>
        /// <returns>list of groups for the given user</returns>
        public List<string> GetGroups(LdapEntry user)
        {
            // Simplest way as most ldap types should provide the memberof attribute.
            // - Probably this doesn't work for nested groups.
            // - Some systems may only save the "primaryGroupID", then we would have to resolve the name.
            // - Some others may force us to look into all groups to find the membership.
            List<string> groups = [];
            foreach (var attribute in user.GetAttributeSet())
            {
                if (string.Equals(attribute.Name, MemberOfLowerCase, StringComparison.OrdinalIgnoreCase))
                {
                    groups.AddRange(attribute.StringValueArray.Where(membership =>
                        (!string.IsNullOrWhiteSpace(GroupSearchPath) && membership.EndsWith(GroupSearchPath))
                        || (!string.IsNullOrWhiteSpace(GroupWritePath) && membership.EndsWith(GroupWritePath))));
                }
            }
            return groups;
        }

        /// <summary>
        /// Change the password of the given user: the old password is checked with a bind as the user, the new one is
        /// set by the write user, as users have no write access to their own password in the directory (so that the
        /// password policy of the middleware cannot be bypassed).
        /// </summary>
        /// <returns>error message if not successful</returns>
        public async Task<string> ChangePassword(string userDn, string oldPassword, string newPassword)
        {
            try
            {
                using (ILdapClient connection = await Connect())
                {
                    // Try to authenticate as user with the old password as it was entered (never decrypted)
                    if (!await OldPasswordValid(connection, userDn, oldPassword))
                    {
                        return kWrongOldPassword;
                    }
                }
                return await SetPassword(userDn, newPassword);
            }
            catch (Exception exception)
            {
                return exception.Message;
            }
        }

        /// <summary>
        /// Checks the old password of a password change with a bind as the user. Invalid credentials are a wrong old
        /// password, not an error, so that the caller can count them like a failed login.
        /// </summary>
        private static async Task<bool> OldPasswordValid(ILdapClient connection, string userDn, string oldPassword)
        {
            try
            {
                return await TryBind(connection, userDn, oldPassword, decryptPassword: false);
            }
            catch (LdapException exception) when (exception.ResultCode == LdapException.InvalidCredentials)
            {
                return false;
            }
        }

        /// <summary>
        /// Set the password of the given user
        /// </summary>
        /// <returns>error message if not successful</returns>
        public async Task<string> SetPassword(string userDn, string newPassword)
        {
            try
            {
                using ILdapClient connection = await GetBoundConnection(WriteUser, WriteUserPwd);
                if (connection.Bound)
                {
                    // authentication was successful: set new password
                    await SetUserPassword(connection, userDn, newPassword);
                    Log.WriteDebug("Change password", $"Password for user {userDn} changed in {Host()}");
                }
                else
                {
                    return "error in write user authentication";
                }
            }
            catch (Exception exception)
            {
                return exception.Message;
            }
            return "";
        }

        /// <summary>
        /// Sets the password of a user with the Password Modify extended operation, so that the directory stores it
        /// hashed. Directories without that operation get the password as plain modification of userPassword.
        /// </summary>
        private async Task SetUserPassword(ILdapClient connection, string userDn, string newPassword)
        {
            try
            {
                await connection.SetPasswordAsync(userDn, newPassword);
            }
            catch (LdapException exception) when (exception.ResultCode is LdapException.ProtocolError or LdapException.UnwillingToPerform)
            {
                Log.WriteWarning("Set password", $"{Host()} does not support the password modify operation ({exception.Message}); "
                    + "the password is written as it is, so the directory has to hash it itself.");
                LdapAttribute attribute = new("userPassword", newPassword);
                await connection.ModifyAsync(userDn, [new LdapModification(LdapModification.Replace, attribute)]);
            }
        }

        /// <summary>
        /// Search all users with search pattern
        /// </summary>
        /// <returns>list of users</returns>
        public async Task<List<LdapUserGetReturnParameters>> GetAllUsers(string searchPattern)
        {
            Log.WriteDebug("GetAllUsers", $"Looking for users with pattern {searchPattern} in {Host()}");
            List<LdapUserGetReturnParameters> allUsers = [];

            try
            {
                using ILdapClient connection = await GetBoundConnection(SearchUser, SearchUserPwd, followReferrals: true);

                // Search for Ldap users in given directory          
                int searchScope = Novell.Directory.Ldap.LdapConnection.ScopeSub;

                ILdapSearchResults? searchResults = await connection.SearchAsync(UserSearchPath, searchScope, GetUserSearchFilter(searchPattern), null, false);

                if (searchResults != null)
                {
                    while (await searchResults.HasMoreAsync())
                    {
                        LdapEntry? entry = await searchResults.NextAsync();
                        allUsers.Add(new LdapUserGetReturnParameters()
                        {
                            UserDn = entry.Dn,
                            Email = entry.GetAttributeSet().ContainsKey("mail") ? entry.Get("mail").StringValue : null
                            // add first and last name of user
                        });
                    }
                }
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception {Host()}", "Unexpected error while trying to get all users", exception);
            }
            return allUsers;
        }

        /// <summary>
        /// Add new user
        /// </summary>
        /// <returns>true if user added</returns>
        public async Task<bool> AddUser(string userDn, string password, string email)
        {
            Log.WriteInfo("Add User", $"Trying to add User: \"{userDn}\"");
            bool userAdded = false;
            try
            {
                using ILdapClient connection = await GetBoundConnection(WriteUser, WriteUserPwd);

                string userName = new DistName(userDn).UserName;
                LdapAttributeSet attributeSet =
                [
                    new LdapAttribute("objectclass", "inetOrgPerson"),
                    new LdapAttribute("sn", userName),
                    new LdapAttribute("cn", userName),
                    new LdapAttribute("uid", userName),
                    new LdapAttribute("mail", email)
                ];

                LdapEntry newEntry = new(userDn, attributeSet);

                try
                {
                    //Add the entry to the directory; the password is set afterwards, so that the directory stores it hashed
                    await connection.AddAsync(newEntry);
                    userAdded = await SetPasswordOfNewUser(connection, userDn, password);
                    Log.WriteDebug("Add user", $"User {userName} added in {Host()}");
                }
                catch (Exception exception)
                {
                    Log.WriteInfo("Add User", $"couldn't add user to LDAP {Host()}: {exception}");
                }
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception {Host()}", "Unexpected error while trying to add user", exception);
            }
            return userAdded;
        }

        /// <summary>
        /// Sets the password of a user that was just added; if that fails the user is removed again, so that no user
        /// without password is left behind.
        /// </summary>
        /// <returns>True if the password was set.</returns>
        private async Task<bool> SetPasswordOfNewUser(ILdapClient connection, string userDn, string password)
        {
            try
            {
                await SetUserPassword(connection, userDn, password);
                return true;
            }
            catch (LdapException exception)
            {
                Log.WriteInfo("Add User", $"couldn't set the password of the new user in LDAP {Host()}: {exception.Message}");
                await connection.DeleteAsync(userDn);
                return false;
            }
        }

        /// <summary>
        /// Update user
        /// </summary>
        /// <returns>true if user updated</returns>
        public async Task<bool> UpdateUser(string userDn, string email)
        {
            Log.WriteInfo("Update User", $"Trying to update User: \"{userDn}\"");
            bool userUpdated = false;
            try
            {
                using ILdapClient connection = await GetBoundConnection(WriteUser, WriteUserPwd);
                LdapAttribute attribute = new("mail", email);
                LdapModification[] mods = [new(LdapModification.Replace, attribute)];

                try
                {
                    //Add the entry to the directory
                    await connection.ModifyAsync(userDn, mods);
                    userUpdated = true;
                    Log.WriteDebug("Update user", $"User {userDn} updated in {Host()}");
                }
                catch (Exception exception)
                {
                    Log.WriteInfo("Update User", $"couldn't update user in LDAP {Host()}: {exception}");
                }
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception {Host()}", "Unexpected error while trying to update user", exception);
            }
            return userUpdated;
        }

        /// <summary>
        /// Deletes the directory entry of a local user. A dn can be handed to another account after the original one was
        /// deleted, so when the local user is bound to a directory object, the entry is only deleted while the dn still
        /// names that object (GHSA-695m-f6mv-9g72).
        /// </summary>
        /// <param name="userDn">Dn of the local user.</param>
        /// <param name="directoryObjectId">Immutable id the local user is bound to, see <see cref="LdapDirectoryObjectId"/>;
        /// null if it is not bound yet, then the entry named by the dn is deleted.</param>
        /// <returns>Whether the entry was deleted, left untouched because it is not the bound object, or could not be deleted.</returns>
        public async Task<LdapUserDeletion> DeleteUser(string userDn, string? directoryObjectId)
        {
            Log.WriteInfo("Delete User", $"Trying to delete User: \"{userDn}\"");
            try
            {
                using ILdapClient connection = await GetBoundConnection(WriteUser, WriteUserPwd);

                if (directoryObjectId != null && !await NamesDirectoryObject(connection, userDn, directoryObjectId))
                {
                    return LdapUserDeletion.NotBound;
                }
                try
                {
                    //Delete the entry in the directory
                    await connection.DeleteAsync(userDn);
                    Log.WriteDebug("Delete user", $"User {userDn} deleted in {Host()}");
                    return LdapUserDeletion.Deleted;
                }
                catch (Exception exception)
                {
                    Log.WriteInfo("Delete User", $"couldn't delete user in LDAP {Host()}: {exception}");
                }
            }
            catch (Exception exception)
            {
                Log.WriteError($"Non-LDAP exception {Host()}", "Unexpected error while trying to delete user", exception);
            }
            return LdapUserDeletion.Failed;
        }

        /// <summary>
        /// Checks whether a dn still names the given directory object. Other read errors are thrown, so that an
        /// unreachable directory is not mistaken for a missing entry.
        /// </summary>
        private async Task<bool> NamesDirectoryObject(ILdapClient connection, string userDn, string directoryObjectId)
        {
            LdapEntry? entry;
            try
            {
                entry = await connection.ReadAsync(userDn, LdapDirectoryObjectId.BuildUserAttributeList(), CancellationToken.None);
            }
            catch (LdapException ldapException) when (ldapException.ResultCode == LdapException.NoSuchObject)
            {
                entry = null;
            }
            string? currentObjectId = entry == null ? null : LdapDirectoryObjectId.GetFrom(entry);
            if (string.Equals(currentObjectId, directoryObjectId, StringComparison.Ordinal))
            {
                return true;
            }
            Log.WriteWarning("Delete User", $"The dn {userDn} in {Host()} no longer names directory object {directoryObjectId} " +
                $"but {(entry == null ? "no entry" : currentObjectId ?? "an entry without object id")}. The directory entry is left untouched.");
            return false;
        }

        private static bool IsFullyQualifiedDn(string name)
        {
            name = name.ToLower();
            return name.Contains(',') && (name.StartsWith("cn=") || name.StartsWith("uid="));
        }

        /// <summary>
        /// Add user to entry
        /// </summary>
        /// <returns>true if user added</returns>
        public async Task<bool> AddUserToEntry(string userDn, string entry)
        {
            Log.WriteDebug("Add User to Entry", $"Trying to add User: \"{userDn}\" to Entry: \"{entry}\"");
            return await ModifyUserInEntry(userDn, entry, LdapModification.Add);
        }

        /// <summary>
        /// Remove user from entry
        /// </summary>
        /// <returns>true if user removed</returns>
        public async Task<bool> RemoveUserFromEntry(string userDn, string entry)
        {
            Log.WriteInfo("Remove User from Entry", $"Trying to remove User: \"{userDn}\" from Entry: \"{entry}\"");
            return await ModifyUserInEntry(userDn, entry, LdapModification.Delete);
        }

        /// <summary>
        /// Remove user from all entries
        /// </summary>
        /// <returns>true if user removed from all entries</returns>
        public async Task<bool> RemoveUserFromAllEntries(string userDn)
        {
            List<string> dnList = [userDn]; // group memberships do not need to be regarded here
            List<string> roles = await GetRoles(dnList);
            bool allRemoved = true;
            foreach (var role in roles)
            {
                allRemoved &= await RemoveUserFromEntry(userDn, $"cn={role},{RoleSearchPath}");
            }
            List<string> groups = await GetGroups(dnList);
            foreach (var group in groups)
            {
                allRemoved &= await RemoveUserFromEntry(userDn, $"cn={group},{GroupWritePath}");
            }
            return allRemoved;
        }

        /// <summary>
        /// Decide if a membership change should be applied based on current state.
        /// </summary>
        public static bool ShouldModifyMembership(bool memberExists, int ldapModification)
        {
            return ldapModification switch
            {
                LdapModification.Add => !memberExists,
                LdapModification.Delete => memberExists,
                _ => true
            };
        }

        /// <summary>
        /// Normalizes a distinguished name for safe membership comparisons across equivalent escaped forms.
        /// </summary>
        public static string NormalizeDnForComparison(string? dn)
        {
            return DistName.NormalizeDnForComparison(dn);
        }

        private async Task<bool> ModifyUserInEntry(string userDn, string entry, int ldapModification)
        {
            bool userModified = false;
            try
            {
                using ILdapClient connection = await GetBoundConnection(WriteUser, WriteUserPwd);

                LdapEntry? entryData;
                try
                {
                    entryData = await connection.ReadAsync(entry);
                    if (entryData == null)
                    {
                        Log.WriteDebug("Modify Entry", $"Entry not found: {entry}");
                        return false;
                    }
                }
                catch (LdapException ex) when (ex.ResultCode == LdapException.NoSuchObject)
                {
                    Log.WriteDebug("Modify Entry", $"Entry not found: {entry}");
                    return false;
                }

                string[] existingMembers = entryData.GetAttributeSet().ContainsKey(UniqueMemberLowerCase)
                    ? entryData.Get(UniqueMemberLowerCase).StringValueArray
                    : [];
                string normalizedRequestedDn = NormalizeDnForComparison(userDn);
                string? matchingStoredMemberDn = existingMembers.FirstOrDefault(memberDn =>
                    NormalizeDnForComparison(memberDn).Equals(normalizedRequestedDn, StringComparison.Ordinal));
                bool memberExists = !string.IsNullOrWhiteSpace(matchingStoredMemberDn);

                if (!ShouldModifyMembership(memberExists, ldapModification))
                {
                    if (ldapModification == LdapModification.Add)
                    {
                        Log.WriteDebug("Modify Entry", $"User {userDn} already member of {entry}");
                    }
                    else if (ldapModification == LdapModification.Delete)
                    {
                        Log.WriteDebug("Modify Entry", $"User {userDn} not member of {entry}");
                    }
                    // Treat no-op membership changes as success so callers can use add/remove idempotently.
                    return true;
                }

                string memberDnForModification = ldapModification == LdapModification.Delete
                    ? matchingStoredMemberDn ?? userDn
                    : userDn;
                LdapAttribute attribute = new(UniqueMemberLowerCase, memberDnForModification);
                LdapModification[] mods = [new(ldapModification, attribute)];

                await connection.ModifyAsync(entry, mods);
                userModified = true;

                Log.WriteDebug("Modify Entry", $"User {memberDnForModification} modified in {entry}");
            }
            catch (Exception ex)
            {
                Log.WriteError($"Non-LDAP exception {Host()}", $"Unexpected error while modifying user {userDn}", ex);
            }
            return userModified;
        }
    }
}
