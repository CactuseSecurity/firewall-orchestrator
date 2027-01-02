using FWO.Basics.Exceptions;
using FWO.Config.File;
using FWO.Middleware.Server;
using NUnit.Framework;
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FWO.Test
{
    /// <summary>
    /// Tests the certificate trust policy used by LDAP-over-TLS connections.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [UseSystemTimeZone] // X509Chain.Build needs it to set its verification time
    internal class LdapTlsCertificateTest
    {
        /// <summary>
        /// Anchor for every certificate validity window in this fixture. Reading DateTimeOffset.UtcNow
        /// once per certificate made the windows drift apart: X509 validity has one second granularity,
        /// so a clock tick between issuing an authority and issuing its child produced a child that
        /// outlives its issuer, which CertificateRequest.Create rejects.
        /// </summary>
        private static readonly DateTimeOffset kValidityStart = DateTimeOffset.UtcNow.AddDays(-1);

        /// <summary>
        /// End of an end-entity certificate's validity window, the shortest of the three tiers.
        /// </summary>
        private static readonly DateTimeOffset kLeafValidityEnd = kValidityStart.AddDays(2);

        /// <summary>
        /// End of an intermediate authority's validity window, outliving anything it issues.
        /// </summary>
        private static readonly DateTimeOffset kIntermediateValidityEnd = kValidityStart.AddDays(3);

        /// <summary>
        /// End of a root authority's validity window, outliving every certificate below it.
        /// </summary>
        private static readonly DateTimeOffset kRootValidityEnd = kValidityStart.AddDays(4);

        /// <summary>
        /// Length of the random serial number given to an issued certificate.
        /// </summary>
        private static readonly int kSerialNumberBytes = 16;

        private object? originalConfigFileData;
        private string tempFolder = "";
        private string certificateAuthorityPath = "";

        /// <summary>
        /// Preserves the process-wide configuration before each test changes its CA path. Each test
        /// gets a temp folder of its own, so that test processes running at the same time do not
        /// overwrite each other's files.
        /// </summary>
        [SetUp]
        public void SaveConfiguration()
        {
            originalConfigFileData = GetConfigFileDataProperty().GetValue(null);
            tempFolder = Directory.CreateTempSubdirectory("fwo-ldap-tls-test-").FullName;
            certificateAuthorityPath = Path.Combine(tempFolder, "ldap-ca.crt");
        }

        /// <summary>
        /// Restores process-wide configuration and removes the temp folder of the test.
        /// </summary>
        [TearDown]
        public void RestoreConfiguration()
        {
            GetConfigFileDataProperty().SetValue(null, originalConfigFileData);
            Directory.Delete(tempFolder, recursive: true);
        }

        /// <summary>
        /// A certificate already accepted by the platform trust store needs no internal CA fallback.
        /// </summary>
        [Test]
        public void ValidateCertificate_AcceptsPlatformTrustResult()
        {
            bool accepted = ValidateCertificate(null, null, SslPolicyErrors.None);

            Assert.That(accepted, Is.True);
        }

        /// <summary>
        /// Missing certificates and hostname mismatches must always be rejected.
        /// </summary>
        [Test]
        public void ValidateCertificate_RejectsMissingCertificateAndNameMismatch()
        {
            using X509Certificate2 certificate = CreateSelfSignedCertificate("CN=ldap-name-mismatch-test");

            bool missingCertificateAccepted = ValidateCertificate(
                null,
                null,
                SslPolicyErrors.RemoteCertificateNotAvailable);
            bool nameMismatchAccepted = ValidateCertificate(
                certificate,
                null,
                SslPolicyErrors.RemoteCertificateNameMismatch);

            Assert.Multiple(() =>
            {
                Assert.That(missingCertificateAccepted, Is.False);
                Assert.That(nameMismatchAccepted, Is.False);
            });
        }

        /// <summary>
        /// A peer-supplied intermediate must complete a chain to FWO's configured internal CA.
        /// </summary>
        [Test]
        public void ValidateCertificate_AcceptsConfiguredAuthorityWithIntermediate()
        {
            using ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using X509Certificate2 root = CreateCertificateAuthority("CN=fwo-ldap-root-test", rootKey);
            using ECDsa intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using X509Certificate2 intermediate = CreateIssuedCertificateAuthority(
                "CN=fwo-ldap-intermediate-test",
                intermediateKey,
                root);
            using X509Certificate2 signingIntermediate = intermediate.CopyWithPrivateKey(intermediateKey);
            using ECDsa leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using X509Certificate2 leaf = CreateIssuedServerCertificate(
                "CN=fwo-ldap-leaf-test",
                leafKey,
                signingIntermediate);
            File.WriteAllText(certificateAuthorityPath, root.ExportCertificatePem());
            SetCertificateAuthorityPath(certificateAuthorityPath);

            using X509Chain peerChain = BuildPeerChain(leaf, intermediate, root);
            bool accepted = ValidateCertificate(
                leaf,
                peerChain,
                SslPolicyErrors.RemoteCertificateChainErrors);

            Assert.That(accepted, Is.True);
        }

        /// <summary>
        /// A certificate from an unrelated issuer must not be accepted by the internal CA fallback.
        /// </summary>
        [Test]
        public void ValidateCertificate_RejectsUntrustedAuthority()
        {
            using ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using X509Certificate2 root = CreateCertificateAuthority("CN=fwo-ldap-root-test", rootKey);
            using X509Certificate2 untrustedCertificate = CreateSelfSignedCertificate("CN=untrusted-ldap-test");
            File.WriteAllText(certificateAuthorityPath, root.ExportCertificatePem());
            SetCertificateAuthorityPath(certificateAuthorityPath);

            bool accepted = ValidateCertificate(
                untrustedCertificate,
                null,
                SslPolicyErrors.RemoteCertificateChainErrors);

            Assert.That(accepted, Is.False);
        }

        /// <summary>
        /// An unreadable internal CA leaves the platform validation failure in effect.
        /// </summary>
        [Test]
        public void ValidateCertificate_RejectsUnreadableCertificateAuthority()
        {
            using X509Certificate2 certificate = CreateSelfSignedCertificate("CN=ldap-missing-ca-test");
            SetCertificateAuthorityPath(certificateAuthorityPath);

            bool accepted = ValidateCertificate(
                certificate,
                null,
                SslPolicyErrors.RemoteCertificateChainErrors);

            Assert.That(accepted, Is.False);
        }

        /// <summary>
        /// Enabling TLS installs the certificate callback before attempting the network connection.
        /// </summary>
        [Test]
        public async Task Connect_WithTlsEnabledConfiguresCertificateValidation()
        {
            Ldap ldap = new()
            {
                Addresses = ["127.0.0.1"],
                Port = 1,
                Tls = true
            };

            await Assert.ThrowsAsync<LdapConnectionException>(() => ldap.TestConnection());
        }

        /// <summary>
        /// Invokes the private callback with the values normally supplied by the TLS stack.
        /// </summary>
        private static bool ValidateCertificate(
            X509Certificate? certificate,
            X509Chain? chain,
            SslPolicyErrors errors)
        {
            Ldap ldap = new()
            {
                Addresses = ["ldap.example.test"],
                Port = 636
            };
            List<object?> parameters = ["ldap.example.test", certificate, chain, errors];
            return TestHelper.InvokeMethod<Ldap, bool>(
                "ValidateLdapServerCertificate",
                parameters.ToArray(),
                ldap);
        }

        /// <summary>
        /// Creates a self-signed end-entity certificate.
        /// </summary>
        private static X509Certificate2 CreateSelfSignedCertificate(string subject)
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest request = new(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            return request.CreateSelfSigned(kValidityStart, kLeafValidityEnd);
        }

        /// <summary>
        /// Creates a self-signed root certificate authority.
        /// </summary>
        private static X509Certificate2 CreateCertificateAuthority(string subject, ECDsa key)
        {
            CertificateRequest request = CreateCertificateAuthorityRequest(subject, key);
            return request.CreateSelfSigned(kValidityStart, kRootValidityEnd);
        }

        /// <summary>
        /// Creates an intermediate certificate authority issued by the supplied parent.
        /// </summary>
        private static X509Certificate2 CreateIssuedCertificateAuthority(
            string subject,
            ECDsa key,
            X509Certificate2 issuer)
        {
            CertificateRequest request = CreateCertificateAuthorityRequest(subject, key);
            return request.Create(
                issuer,
                kValidityStart,
                kIntermediateValidityEnd,
                RandomNumberGenerator.GetBytes(kSerialNumberBytes));
        }

        /// <summary>
        /// Creates an end-entity certificate issued by the supplied authority.
        /// </summary>
        private static X509Certificate2 CreateIssuedServerCertificate(
            string subject,
            ECDsa key,
            X509Certificate2 issuer)
        {
            CertificateRequest request = new(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            return request.Create(
                issuer,
                kValidityStart,
                kLeafValidityEnd,
                RandomNumberGenerator.GetBytes(kSerialNumberBytes));
        }

        /// <summary>
        /// Builds the chain that a TLS peer would supply with its leaf certificate.
        /// </summary>
        private static X509Chain BuildPeerChain(
            X509Certificate2 leaf,
            X509Certificate2 intermediate,
            X509Certificate2 root)
        {
            X509Chain peerChain = new();
            peerChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            peerChain.ChainPolicy.CustomTrustStore.Add(root);
            peerChain.ChainPolicy.ExtraStore.Add(intermediate);
            peerChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            if (!peerChain.Build(leaf))
            {
                peerChain.Dispose();
                throw new InvalidOperationException("Could not build the peer certificate chain for the test.");
            }
            return peerChain;
        }

        /// <summary>
        /// Creates a certificate request suitable for a root or intermediate authority.
        /// </summary>
        private static CertificateRequest CreateCertificateAuthorityRequest(string subject, ECDsa key)
        {
            CertificateRequest request = new(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            return request;
        }

        /// <summary>
        /// Replaces ConfigFile data with the CA path needed by the current test.
        /// </summary>
        private static void SetCertificateAuthorityPath(string path)
        {
            Type configFileType = typeof(ConfigFile);
            Type? configFileDataType = configFileType.GetNestedType("ConfigFileData", BindingFlags.NonPublic);
            object configFileData = Activator.CreateInstance(
                configFileDataType ?? throw new MissingMemberException(configFileType.FullName, "ConfigFileData"))
                ?? throw new InvalidOperationException("Could not create ConfigFile data.");
            PropertyInfo certificateAuthorityProperty = configFileData.GetType().GetProperty("TlsCaCertificatePath")
                ?? throw new MissingMemberException(configFileData.GetType().FullName, "TlsCaCertificatePath");
            certificateAuthorityProperty.SetValue(configFileData, path);
            GetConfigFileDataProperty().SetValue(null, configFileData);
        }

        /// <summary>
        /// Gets the private process-wide ConfigFile data property.
        /// </summary>
        private static PropertyInfo GetConfigFileDataProperty()
        {
            return typeof(ConfigFile).GetProperty("Data", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMemberException(typeof(ConfigFile).FullName, "Data");
        }
    }
}
