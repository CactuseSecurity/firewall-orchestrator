using FWO.Api.Client.Queries;
using NUnit.Framework;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Pins the conditions of the refresh token mutations that keep a token rotation and a concurrent session revocation
    /// from both succeeding. The controller tests stub the database, so only these conditions guarantee it.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal partial class AuthQueriesTest
    {
        /// <summary>
        /// A rotation may only replace the hash of the live, unexpired row of the presented token and its user: once a
        /// revocation has set revoked_at, the rotation must update no row.
        /// </summary>
        [TestCase("user_id: {_eq: $userId}")]
        [TestCase("token_hash: {_eq: $tokenHash}")]
        [TestCase("revoked_at: {_is_null: true}")]
        [TestCase("expires_at: {_gt: $createdAt}")]
        public void RotateRefreshToken_UpdatesOnlyTheLiveRowOfThePresentedToken(string condition)
        {
            string whereClause = WhereClauseOf(AuthQueries.rotateRefreshToken);

            Assert.That(WithoutWhitespace(whereClause), Does.Contain(WithoutWhitespace(condition)));
        }

        /// <summary>
        /// A rotation keeps the row's owner and revocation state, so that it cannot move a session to another user or
        /// undo a revocation.
        /// </summary>
        [TestCase("user_id")]
        [TestCase("revoked_at")]
        public void RotateRefreshToken_DoesNotSetOwnerOrRevocation(string column)
        {
            string setClause = SetClauseOf(AuthQueries.rotateRefreshToken);

            Assert.Multiple(() =>
            {
                Assert.That(setClause, Does.Contain("token_hash"), "the rotation must replace the hash");
                Assert.That(setClause, Does.Not.Contain(column));
            });
        }

        /// <summary>
        /// Revoking the sessions of users matches their rows by user, not by token hash, so it also reaches a row whose
        /// hash a concurrent rotation has just replaced.
        /// </summary>
        [Test]
        public void RevokeRefreshTokensOfUsers_MatchesRowsByUserNotByHash()
        {
            string whereClause = WithoutWhitespace(WhereClauseOf(AuthQueries.revokeRefreshTokensOfUsers));

            Assert.Multiple(() =>
            {
                Assert.That(whereClause, Does.Contain("user_id:{_in:$userIds}"));
                Assert.That(whereClause, Does.Contain("revoked_at:{_is_null:true}"));
                Assert.That(whereClause, Does.Not.Contain("token_hash"));
            });
        }

        private static string WhereClauseOf(string query)
        {
            Match match = WhereClauseRegex().Match(query);
            Assert.That(match.Success, Is.True, "the mutation must have a where clause before _set");
            return match.Groups["where"].Value;
        }

        private static string SetClauseOf(string query)
        {
            Match match = SetClauseRegex().Match(query);
            Assert.That(match.Success, Is.True, "the mutation must have a _set clause");
            return match.Groups["set"].Value;
        }

        private static string WithoutWhitespace(string text)
        {
            return WhitespaceRegex().Replace(text, "");
        }

        [GeneratedRegex(@"where:\s*\{(?<where>.*?)\}\s*,?\s*_set:", RegexOptions.Singleline)]
        private static partial Regex WhereClauseRegex();

        [GeneratedRegex(@"_set:\s*\{(?<set>[^}]*)\}", RegexOptions.Singleline)]
        private static partial Regex SetClauseRegex();

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespaceRegex();
    }
}
