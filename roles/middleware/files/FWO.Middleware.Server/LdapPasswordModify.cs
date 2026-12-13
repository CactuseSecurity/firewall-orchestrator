using System.Formats.Asn1;
using System.Text;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Request of the LDAP Password Modify extended operation (RFC 3062). The directory server stores the new password
    /// with its own password hash (OpenLDAP: olcPasswordHash, default {SSHA}) instead of the clear text that a plain
    /// modification of userPassword would leave in the directory.
    /// </summary>
    public static class LdapPasswordModify
    {
        /// <summary>
        /// Object identifier of the Password Modify extended operation.
        /// </summary>
        public const string kOid = "1.3.6.1.4.1.4203.1.11.1";

        private const int kUserIdentityTag = 0;
        private const int kNewPasswordTag = 2;

        /// <summary>
        /// Encodes the request value that sets the password of a user without the old password, as an administrator
        /// of the directory does: PasswdModifyRequestValue ::= SEQUENCE { userIdentity [0], newPasswd [2] }.
        /// </summary>
        /// <param name="userDn">Distinguished name of the user.</param>
        /// <param name="newPassword">The new password.</param>
        /// <returns>The BER encoded request value.</returns>
        public static byte[] EncodeSetPasswordRequest(string userDn, string newPassword)
        {
            AsnWriter writer = new(AsnEncodingRules.BER);
            using (writer.PushSequence())
            {
                writer.WriteOctetString(Encoding.UTF8.GetBytes(userDn), new Asn1Tag(TagClass.ContextSpecific, kUserIdentityTag));
                writer.WriteOctetString(Encoding.UTF8.GetBytes(newPassword), new Asn1Tag(TagClass.ContextSpecific, kNewPasswordTag));
            }
            return writer.Encode();
        }
    }
}
