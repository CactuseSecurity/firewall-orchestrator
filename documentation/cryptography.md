# Cryptography in FWO and post-quantum status

This page lists the cryptography that Firewall Orchestrator controls itself and how far it is protected
against a future cryptographically relevant quantum computer (issue #5896). Connections to external
systems (firewall management APIs, SMTP, ticket systems, Azure, customer LDAP) are out of scope: their
algorithms are chosen by the peer. FWO only *allows* post-quantum (PQ) algorithms where the peer offers
them, which follows from the OpenSSL default of the FWO host (see "Clients" below).

## Inventory

| # | Mechanism | Where | Algorithm | Quantum risk | Status |
|---|---|---|---|---|---|
| 1 | TLS key exchange of the FWO web endpoints (UI, API, middleware incl. `/mcp` and `/agui`, maintenance page) | Apache (`roles/common/tasks/apache/tls-key-exchange.yml`) | hybrid `X25519MLKEM768` preferred where OpenSSL >= 3.5, else ECDHE (X25519, P-256, ...) | high ("harvest now, decrypt later" of JWTs, passwords, firewall credentials) | **done** for OpenSSL >= 3.5, see below |
| 1a | TLS key exchange of LDAPS (slapd) | `roles/openldap-server` | library / crypto policy default | high (lower in single host installations, where LDAPS stays on loopback) | Red Hat / Rocky: follows the system crypto policy, classical with `DEFAULT`, hybrid with `DEFAULT:PQ` (see below). Debian / Ubuntu: slapd is built with GnuTLS, not configured yet. An FWO setting for slapd is a follow-up (#5950) |
| 1b | TLS clients of FWO (middleware, UI, importer, AI servers to API, middleware and LDAP) | .NET `HttpClient` / `SslStream`, Python `requests` | OpenSSL / crypto policy default of the host | high | they offer `X25519MLKEM768` where the OpenSSL configuration of the host does (OpenSSL >= 3.5 upstream default); the Apache endpoints then select it. Red Hat / Rocky: only with crypto policy `DEFAULT:PQ`. FWO does not configure its clients |
| 1c | Database connections | PostgreSQL | loopback TCP without TLS; network without TLS in distributed installations | - | not encrypted in transit; out of scope of #5896 |
| 2 | Internal CA and server / client certificates | `roles/internalCA` (`internalca_key_type`) | ECDSA P-256 (default) or RSA-3072 | medium (forgery needs a live quantum computer) | classical; ML-DSA certificates are a follow-up (#5949), browsers do not accept them yet. The hybrid key exchange (1) already protects the confidentiality of the traffic |
| 3 | JWT signature (middleware signs; Hasura, UI, middleware, AI servers verify) | `JwtWriter.cs`, `roles/middleware/tasks/create_auth_secrets.yml` | RS256, RSA key of at least `jwt_rsa_key_size` (3072) bits | medium (forged token = full privilege escalation, but tokens are short-lived) | **RSA-3072** since 10.1; ML-DSA (`ML-DSA-65`) is blocked until Hasura and `Microsoft.IdentityModel` support it (#5948) |
| 4 | Encryption of stored secrets (credentials, LDAP and email passwords) | `FWO.Encryption/AesEnc.cs`, `importer/fwo_encrypt.py`, `fworch-encryption.sql` | `fwo-v2`: AES-256-CBC + HMAC-SHA256 (encrypt-then-MAC), keys derived from the main key | low (symmetric, Grover halves the effective key length) | the installer generates a 32 byte main key of letters (about 182 bit entropy); a full 256 bit key with re-encryption of all secrets is a follow-up (#5951) |
| 5 | Hashes and HMACs (key derivation, tags, change detection) | as above, importer | SHA-256 / HMAC-SHA256 | low | keep. No MD5 or SHA-1 in security relevant paths; the only SHA-1 is the opt-in SSH key exchange `diffie-hellman-group14-sha1` for old Cisco ASA devices (device specific setting) |
| 6 | Password storage | slapd (`userPassword`), PostgreSQL (`pg_hba.conf` method `md5`) | slapd default `{SSHA}`; PostgreSQL stores `scram-sha-256` (default `password_encryption`), `md5` in `pg_hba.conf` also accepts it | low (not a quantum issue) | unchanged; `{ARGON2}` / `scram-sha-256` in `pg_hba.conf` are separate topics |

## Hybrid TLS key exchange of the web endpoints

All TLS of the FWO web endpoints ends at Apache; Kestrel (UI, middleware, AI servers) and Hasura only
listen on plain http on loopback behind it. The installer therefore configures the key exchange once,
for every FWO virtual host, in `/etc/apache2/conf-available/fworch-tls-key-exchange.conf` (Debian,
Ubuntu) or `/etc/httpd/conf.d/fworch-tls-key-exchange.conf` (Red Hat, Rocky):

    SSLOpenSSLConfCmd Groups "?X25519MLKEM768/?X25519:?secp256r1:?secp384r1:?X448:?secp521r1"

- The file is only written where `openssl list -tls-groups` of the host lists `X25519MLKEM768`
  (OpenSSL >= 3.5). Older OpenSSL versions know neither the group nor the `?` prefix, and Apache would
  not start. On such hosts the file is removed and Apache keeps the library default; the installer
  reports this host in a message.
- `/` separates preference tuples: a client that supports `X25519MLKEM768` always gets it, even if it
  sent its key share for X25519 first (the server asks for the hybrid share). A client without PQ
  support gets X25519 or an ECDH curve as before, TLS 1.2 clients too.
- `?` skips a group the library does not offer, e.g. X25519 in FIPS mode.
- On Red Hat and Rocky the list replaces the groups of the system wide crypto policy for Apache. To keep
  the crypto policy (or library default) instead, set `apache_tls_hybrid_pq_key_exchange: false`. The
  group list can be changed with `apache_tls_hybrid_pq_groups`.
- An operating system upgrade to a release with OpenSSL >= 3.5 enables the hybrid key exchange with the
  next FWO upgrade or installer run.

Browsers (Chrome, Edge, Firefox, Safari) negotiate `X25519MLKEM768` already. To check an endpoint from a
host with OpenSSL >= 3.5:

    openssl s_client -connect <ui host>:443 -groups X25519MLKEM768:X25519 </dev/null 2>/dev/null | grep -i group
    # Negotiated TLS1.3 group: X25519MLKEM768

The integration test `test-apache-tls-key-exchange.yml` checks every endpoint of a host this way, and
checks that a classical-only client is still accepted.

## PQ status per supported platform

| Platform | OpenSSL | FWO web endpoints (Apache) | FWO clients and slapd |
|---|---|---|---|
| Debian 12 | 3.0 | classical | classical |
| Debian 13 and newer | 3.5 | hybrid | clients: OpenSSL default; slapd (GnuTLS): not configured |
| Ubuntu 22.04 / 24.04 | 3.0 | classical | classical |
| Ubuntu 26.04 | 3.5 | hybrid (tested) | clients: OpenSSL default; slapd (GnuTLS): not configured |
| Red Hat / Rocky 9 | 3.0 - 3.5, depends on the minor release (Rocky 9.8: 3.5) | hybrid where OpenSSL lists `X25519MLKEM768` (tested on Rocky 9.8) | classical with crypto policy `DEFAULT`, hybrid with `DEFAULT:PQ` (tested on Rocky 9.8) |
| Red Hat / Rocky 10 | >= 3.5 depending on the minor release | hybrid where OpenSSL lists `X25519MLKEM768` | follows the crypto policy |

The installer decides per host, so the table is only a guide: `openssl list -tls-groups` on the host gives
the answer.

### Red Hat / Rocky: crypto policy

The `DEFAULT` crypto policy of Red Hat / Rocky 9 does not offer the ML-KEM groups, even with OpenSSL 3.5.
The FWO Apache configuration above overrides it for the web endpoints only. The installer does not change
the system wide crypto policy. To let the FWO clients (importer, middleware, UI, AI servers) and slapd use
the hybrid key exchange as well, an administrator can enable the `PQ` policy module, which adds the hybrid
groups and affects every application on the host:

    update-crypto-policies --set DEFAULT:PQ
    systemctl restart slapd httpd fworch-middleware fworch-ui fworch-importer-api fworch-ai-mcp fworch-ai-harness

Check with `openssl s_client -connect localhost:636 </dev/null | grep group`.

## JWT signing key

The middleware signs every JWT with the RSA key in `/usr/local/fworch/etc/secrets/jwt_private_key.pem`
(`jwt_private_key_file`); Hasura, the UI and the AI servers verify it with
`jwt_public_key.pem`. The installer keeps an existing RSA key of at least `jwt_rsa_key_size` bits
(default 3072) and replaces a smaller one - e.g. the RSA-2048 key of installations before 10.1 - and
derives the public key again. The old private key is kept as a backup file next to it.

Consequences of the replacement during the upgrade:

- every JWT signed with the old key becomes invalid: users log in again once, which an upgrade needs
  anyway as it restarts all services;
- in a distributed installation copy the new `jwt_public_key.pem` from the middleware host to the API and
  UI hosts before they are upgraded (as for a new installation, see
  `documentation/installer/changes-necessary-for-distributed-setup.md`).

## Follow-ups

- #5948: ML-DSA JWT signatures once Hasura and `Microsoft.IdentityModel` support ML-DSA JOSE algorithms
- #5949: ML-DSA (or composite) certificates for the internal CA once Apache, slapd, .NET and browsers accept them
- #5950: hybrid TLS key exchange for slapd set by FWO (`olcTLSECName` with OpenSSL on Red Hat / Rocky, GnuTLS priority on Debian / Ubuntu)
- #5951: main key with full 256 bit entropy, re-encrypting all stored secrets on upgrade; optionally AES-256-GCM
