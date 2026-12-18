using System;
using Novell.Directory.Ldap;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FWO.Encryption;
using FWO.Middleware.Server;

namespace FWO.Test
{
    internal static class LdapTestSupport
    {
        private const string kTestMainKey = "0123456789ABCDEF0123456789ABCDEF";

        public static string CreateEncryptedSecret(string secret)
        {
            return AesEnc.Encrypt(secret, kTestMainKey);
        }

        /// <summary>
        /// Installs the key CreateEncryptedSecret encrypts with as the process main key, so a
        /// test can exercise the real decryption path instead of skipping where no installed
        /// key exists. Restore by disposing the returned scope.
        /// </summary>
        /// <returns>A scope that removes the key again when disposed.</returns>
        public static IDisposable UseTestMainKey()
        {
            return new TestMainKeyScope(kTestMainKey);
        }

        public static LdapEntry CreateEntry(string dn, params LdapAttribute[] attributes)
        {
            LdapAttributeSet attributeSet = [.. attributes];
            return new LdapEntry(dn, attributeSet);
        }

        public static FakeSearchResults CreateSearchResults(params LdapEntry[] entries)
        {
            return new FakeSearchResults(entries);
        }
    }

    internal sealed class TestableLdap : FWO.Middleware.Server.Ldap
    {
        private readonly ILdapClient connection;
        private int connectCount;

        public TestableLdap(ILdapClient connection)
        {
            this.connection = connection;
        }

        /// <summary>
        /// Number of times a connection to this ldap was opened. Lets tests assert that an ldap was skipped
        /// entirely, independently of whether the subsequent bind or search succeeds.
        /// </summary>
        public int ConnectCount => Volatile.Read(ref connectCount);

        protected override Task<ILdapClient> Connect(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref connectCount);
            return Task.FromResult(connection);
        }

        protected override Task<ILdapClient> ConnectToServer(string address, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref connectCount);
            return Task.FromResult(connection);
        }
    }

    internal sealed class RecordingLdapClient : ILdapClient
    {
        public bool Bound { get; private set; }
        public LdapConstraints SearchConstraints { get; } = new();
        public LdapConstraints Constraints { get; set; } = new();
        public LdapEntry? ReadResult { get; set; }
        public ILdapSearchResults? SearchResults { get; set; }
        public Func<string?, int, string, string[]?, bool, ILdapSearchResults?>? SearchResponder { get; set; }
        public List<string> BoundUsers { get; } = [];
        public List<(string User, string Password)> BindCalls { get; } = [];
        public List<string> ReadCalls { get; } = [];
        public List<(string? BaseDn, int Scope, string Filter, string[]? Attributes, bool TypesOnly)> SearchCalls { get; } = [];
        public List<LdapEntry> AddedEntries { get; } = [];
        public List<string> DeletedDns { get; } = [];
        public List<(string DistinguishedName, LdapModification[] Mods)> ModifyCalls { get; } = [];
        public List<(string DistinguishedName, string NewRdn, bool DeleteOldRdn)> RenameCalls { get; } = [];
        public Dictionary<string, LdapEntry?> ReadResultsByDn { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool ThrowOnAdd { get; set; }
        public bool ThrowOnDelete { get; set; }
        public bool ThrowOnModify { get; set; }
        public bool ThrowOnRename { get; set; }
        public bool BindSucceeds { get; set; } = true;
        public Exception? ReadException { get; set; }
        public Exception? BindException { get; set; }
        public Exception? SearchException { get; set; }

        /// <summary>Raised by every modification, if set.</summary>
        public Exception? ModifyException { get; set; }

        /// <summary>Users whose bind fails with invalid credentials, like a wrong password on a real server.</summary>
        public HashSet<string> RejectedBindUsers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task BindAsync(string user, string password)
        {
            if (BindException != null)
            {
                throw BindException;
            }
            BindCalls.Add((user, password));
            if (RejectedBindUsers.Contains(user))
            {
                return Task.FromException(new LdapException("Invalid Credentials", LdapException.InvalidCredentials, ""));
            }
            BoundUsers.Add(user);
            Bound = BindSucceeds;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Attribute lists of the reads that requested specific attributes.
        /// </summary>
        public List<string[]> ReadAttributeCalls { get; } = [];

        public Task<LdapEntry?> ReadAsync(string distinguishedName, string[] attributes, CancellationToken cancellationToken)
        {
            ReadAttributeCalls.Add(attributes);
            return ReadAsync(distinguishedName);
        }

        public Task<LdapEntry?> ReadAsync(string distinguishedName)
        {
            ReadCalls.Add(distinguishedName);
            if (ReadException != null)
            {
                throw ReadException;
            }
            if (ReadResultsByDn.TryGetValue(distinguishedName, out LdapEntry? result))
            {
                return Task.FromResult(result);
            }
            return Task.FromResult(ReadResult);
        }

        public Task<ILdapSearchResults?> SearchAsync(string? baseDn, int scope, string filter, string[]? attributes, bool typesOnly)
        {
            SearchCalls.Add((baseDn, scope, filter, attributes, typesOnly));
            if (SearchException != null)
            {
                throw SearchException;
            }
            if (SearchResponder != null)
            {
                return Task.FromResult(SearchResponder(baseDn, scope, filter, attributes, typesOnly));
            }
            return Task.FromResult(SearchResults);
        }

        public Task AddAsync(LdapEntry entry)
        {
            if (ThrowOnAdd)
            {
                throw new InvalidOperationException("add failed");
            }
            AddedEntries.Add(entry);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string distinguishedName)
        {
            if (ThrowOnDelete)
            {
                throw new InvalidOperationException("delete failed");
            }
            DeletedDns.Add(distinguishedName);
            return Task.CompletedTask;
        }

        public Task ModifyAsync(string distinguishedName, LdapModification[] mods)
        {
            if (ThrowOnModify)
            {
                throw new InvalidOperationException("modify failed");
            }
            ModifyCalls.Add((distinguishedName, mods));
            return ModifyException == null ? Task.CompletedTask : Task.FromException(ModifyException);
        }

        /// <summary>Password Modify extended operations, by user DN and new password.</summary>
        public List<(string UserDn, string NewPassword)> SetPasswordCalls { get; } = [];

        /// <summary>Raised by the Password Modify extended operation instead of <see cref="ModifyException"/>, if set.</summary>
        public Exception? SetPasswordException { get; set; }

        /// <summary>
        /// Records a password set as extended operation and, as it modifies the entry, also as replacement of userPassword.
        /// </summary>
        public Task SetPasswordAsync(string userDn, string newPassword)
        {
            SetPasswordCalls.Add((userDn, newPassword));
            if (SetPasswordException != null)
            {
                return Task.FromException(SetPasswordException);
            }
            return ModifyAsync(userDn, [new LdapModification(LdapModification.Replace, new LdapAttribute("userPassword", newPassword))]);
        }

        public Task RenameAsync(string distinguishedName, string newRdn, bool deleteOldRdn)
        {
            if (ThrowOnRename)
            {
                throw new InvalidOperationException("rename failed");
            }
            RenameCalls.Add((distinguishedName, newRdn, deleteOldRdn));
            return Task.CompletedTask;
        }

        public void Dispose()
        { }
    }

    internal sealed class FakeSearchResults : ILdapSearchResults
    {
        private readonly List<LdapEntry> entries;
        private int index;

        public FakeSearchResults(IEnumerable<LdapEntry> entries)
        {
            this.entries = entries.ToList();
        }

        public LdapControl[] ResponseControls { get; private set; } = Array.Empty<LdapControl>();

        public Task<bool> HasMoreAsync(CancellationToken ct = default)
        {
            return Task.FromResult(index < entries.Count);
        }

        public Task<LdapEntry> NextAsync(CancellationToken ct = default)
        {
            if (index >= entries.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(ct));
            }

            return Task.FromResult(entries[index++]);
        }

        public IAsyncEnumerator<LdapEntry> GetAsyncEnumerator(CancellationToken ct = default)
        {
            return new FakeSearchResultsEnumerator(this, ct);
        }

        private sealed class FakeSearchResultsEnumerator : IAsyncEnumerator<LdapEntry>
        {
            private readonly FakeSearchResults parent;
            private readonly CancellationToken cancellationToken;

            public FakeSearchResultsEnumerator(FakeSearchResults parent, CancellationToken cancellationToken)
            {
                this.parent = parent;
                this.cancellationToken = cancellationToken;
            }

            public LdapEntry Current { get; private set; } = null!;

            public async ValueTask<bool> MoveNextAsync()
            {
                if (!await parent.HasMoreAsync(cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                Current = await parent.NextAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }

            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }
    }
}
