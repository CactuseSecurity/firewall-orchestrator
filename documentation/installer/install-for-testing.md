# installation options for testing purposes

always change into the firewwall-orchestrator directory before starting the installation!

## testkeys - not for production use

Use the testkeys switch only in isolated development or test environments to always use the same fixed secrets.
This includes:
- jwt generation keys
- API hasura admin secret
- UI admin user
- demo data with sample users and their passwords (see "add_demo_data" below)
These secrets are fixed and publicly known in the source tree. They must never be used for production installations.
Note: the installer writes these secrets into the etc/secrets directory and prints only the file paths at the end of the installation.

A testkeys installation must not be turned into a production system by upgrading it with testkeys=no: some of the
fixed secrets are kept on upgrade. On such an upgrade the installer replaces the fixed JWT signing key (all users log in
again), and it stops when the main key, the importer password or the UI admin password still hold their test values.
Install a new system instead; `-e accept_test_secrets=true` continues knowingly with the test secrets.

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "testkeys=yes"
```

A static jwt key helps with debugging c# code in visual studio (code) - you can use a static backend (ldap & api) with these keys.

You need to
- add the config file and keys once on your local development machine
- set up an ssh tunnel to the back end machine

        sudo ssh -i /home/user/.ssh/id_rsa -p 10222 user@localhost -L 9443:localhost:9443 -L 636:localhost:636

    or to the central test server

        sudo ssh -i /home/user/.ssh/id_rsa -p 60333 user@server.de -L 9443:localhost:9443 -L 636:localhost:636

## Debugging

Set dotnet installation mode to "debug" as follows (default = Release)
### Debugging dotnet applications
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "dotnet_mode=Debug"
```

Set debug level for extended debugging info during installation.
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "debug_level='2'"
```

## Running unit tests after installation/upgrade

To only run unit tests (for an existing installation only to be used in comination with installation_mode=upgrade) use tags as follows:

```console
./scripts/run-playbook-with-sudo.sh site.yml --tags unittests
```

## Running integration tests after installation/upgrade

To only run integration tests (for an existing installation only to be used in comination with installation_mode=upgrade) use tags as follows:

```console
./scripts/run-playbook-with-sudo.sh site.yml --tags integrationtests
```

## Running installation without any tests

```console
./scripts/run-playbook-with-sudo.sh site.yml --skip-tags unittests,integrationtests
```

## Deploying the unit test project without running it

`--skip-tags unittests_run` still copies the C# test project to `/usr/local/fworch/test/csharp`, but does not run the C# and importer unit tests. The CI test install uses this, because it runs the unit tests in separate jobs and runs single tests (e.g. the JWT integration test) from the deployed project.

```console
./scripts/run-playbook-with-sudo.sh site.yml --skip-tags unittests_run
```

## Parameter "api_no_metadata" to prevent meta data import

e.g. if your hasura metadata file needs to be re-created from scratch, then use the following switch::

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "api_no_metadata=yes"
```

## Parameter "add_demo_data" to create demo data

Demo data (sample devices, owners and LDAP users with publicly known passwords) is not created by default.
It is created automatically when installing with testkeys=yes. For a demo installation without the other
test keys, request it explicitly:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "add_demo_data=yes"
```

To install with testkeys=yes but without demo data, add -e "add_demo_data=no".
Demo data is only created during a new installation; an upgrade neither adds nor removes it.

note: demo/sample data can be removed via settings menues.

When the sample-auth-data role runs again on an existing LDAP tree, existing sample entries and
role/group memberships are kept, and missing ones are added even if earlier ones already exist.
Any other LDAP error stops the installation and names the sample tree, record number and DN of each
failing entry.

To run the sample LDAP seeding regression tests without installing FWO or running an
LDAP server, use the installer Ansible environment and run:

```console
bash scripts/tests/test-sample-auth-data.sh
```

### Parameter "second_ldap_db" to install second ldap database

if you want to install a second ldap database "dc=example,dc=com" (requires demo data, see "add_demo_data")

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "second_ldap_db=yes"
```

### Parameter "sample_data_rate" to ramp up sample data

if you want to create sample-data changes every minute set sample_data_rate to high

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "sample_data_rate=high"
```
### Parameter "audit_user" to add an audit user to ldap db - useful for demo installation

if you want to have an extra read-only audit-user called e.g. auditor1, use the following command for installation:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "audit_user=auditor1 auditor_initial_pwd=<pwd>"
```

## Parameter "db_upgrade_run_missed_scripts"

With testkeys=yes an upgrade also runs the database upgrade scripts that are older than the installed version but were
never applied, e.g. scripts `develop` added below the version of a feature branch that was installed earlier. The same
holds for such scripts whose file changed since they were applied (found by their sha256), e.g. a script `develop` fixed
after the installation. Without testkeys they are only listed in a warning. Override the default with -e "db_upgrade_run_missed_scripts=true" (or false),
see documentation/installer/server-upgrade.md.
