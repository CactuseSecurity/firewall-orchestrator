using FWO.Data.Middleware;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class NormalizedConfigGetParametersTest
    {
        [Test]
        public void OneManagementIdWithoutConfigTimeIsValid()
        {
            NormalizedConfigGetParameters parameters = new() { ManagementIds = [7] };

            Assert.That(parameters.Validate(), Is.Empty);
        }

        [Test]
        public void AConfigTimeOfTheMaximumLengthIsValid()
        {
            NormalizedConfigGetParameters parameters = new()
            {
                ManagementIds = [7],
                ConfigTime = new string('1', NormalizedConfigGetParameters.kMaxConfigTimeLength)
            };

            Assert.That(parameters.Validate(), Is.Empty);
        }

        [TestCase(new int[0])]
        [TestCase(new[] { 1, 2 })]
        [TestCase(new[] { 0 })]
        [TestCase(new[] { -3 })]
        public void AnythingButOnePositiveManagementIdIsRejected(int[] managementIds)
        {
            NormalizedConfigGetParameters parameters = new() { ManagementIds = managementIds };

            Dictionary<string, string[]> errors = parameters.Validate();

            Assert.That(errors.Keys, Is.EqualTo((List<string>)["mgm-ids"]));
        }

        [Test]
        public void AManyManagementIdsRequestIsRejected()
        {
            NormalizedConfigGetParameters parameters = new() { ManagementIds = [.. Enumerable.Range(1, 10000)] };

            Assert.That(parameters.Validate().Keys, Does.Contain("mgm-ids"));
        }

        [Test]
        public void ATooLongConfigTimeIsRejected()
        {
            NormalizedConfigGetParameters parameters = new()
            {
                ManagementIds = [7],
                ConfigTime = new string('1', NormalizedConfigGetParameters.kMaxConfigTimeLength + 1)
            };

            Assert.That(parameters.Validate()["config-time"], Is.EqualTo((List<string>)[NormalizedConfigGetParameters.kConfigTimeDescription]));
        }
    }
}
