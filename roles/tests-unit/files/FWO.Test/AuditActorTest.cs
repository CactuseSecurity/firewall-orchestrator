using System.Security.Claims;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class AuditActorTest
    {
        private const string kUserName = "jdoe";
        private const string kUserDn = "uid=jdoe,ou=users,dc=fworch,dc=internal";

        [Test]
        public void FromClaims_ReadsLoginNameAndDnOfTheJwt()
        {
            ClaimsPrincipal caller = new(new ClaimsIdentity(
            [
                new Claim(AuditActor.kNameClaim, kUserName),
                new Claim(AuditActor.kDnClaim, kUserDn),
                new Claim("x-hasura-user-id", "7")
            ], "jwt"));

            Assert.That(AuditActor.FromClaims(caller), Is.EqualTo(new AuditActor(kUserName, kUserDn)));
        }

        [Test]
        public void FromClaims_FallsBackToTheIdentityName()
        {
            ClaimsPrincipal caller = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, kUserName)], "jwt"));

            Assert.That(AuditActor.FromClaims(caller), Is.EqualTo(new AuditActor(kUserName, "")));
        }

        [Test]
        public void FromClaims_WithoutClaims_IsNone()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AuditActor.FromClaims(null), Is.EqualTo(AuditActor.None));
                Assert.That(AuditActor.FromClaims(new ClaimsPrincipal(new ClaimsIdentity())), Is.EqualTo(AuditActor.None));
            });
        }
    }
}
