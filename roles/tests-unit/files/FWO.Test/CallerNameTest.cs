using System.Security.Claims;
using FWO.Basics;
using FWO.Middleware.Server.Services;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the caller name of audit log entries: the middleware keeps the claims of the token unmapped, so the name is
    /// the <c>unique_name</c> claim, not the name claim type of the identity.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class CallerNameTest
    {
        [Test]
        public void NameClaimOfTheToken_IsTheCaller()
        {
            ClaimsPrincipal user = new(new ClaimsIdentity([new Claim(JwtClaimTypes.kName, "tester")], "test", ClaimTypes.Name, JwtClaimTypes.kRole));

            Assert.That(CallerName.Of(user), Is.EqualTo("tester"));
        }

        [Test]
        public void NameOfTheIdentity_IsUsedWithoutTheClaim()
        {
            ClaimsPrincipal user = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "mapped")], "test"));

            Assert.That(CallerName.Of(user), Is.EqualTo("mapped"));
        }

        [Test]
        public void WithoutName_TheCallerIsUnknown()
        {
            Assert.That(CallerName.Of(new ClaimsPrincipal(new ClaimsIdentity())), Is.EqualTo("unknown user"));
        }
    }
}
