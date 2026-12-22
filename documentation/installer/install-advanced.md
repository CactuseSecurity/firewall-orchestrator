# Advanced installation options

always change into the firewwall-orchestrator directory before starting the installation.

On Ubuntu 26.04 or other systems with sudo 1.9.16+, use `./scripts/run-playbook-with-sudo.sh` instead of `ansible-playbook ... -K`. For example:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e installation_mode=upgrade
```

Full sudoers rights are still required. If sudo already works without a password, the wrapper runs the playbook directly; otherwise it creates a temporary passwordless sudoers entry for the current user, runs the playbook without `-K`, and removes the entry again when the playbook exits.

## Role duration summary

At the end of an installer playbook run, `ROLE DURATIONS` lists the elapsed task time of each role in seconds,
longest first. Repeated executions of the same role are combined, including its handlers. For multiple hosts,
the duration measures the shared task interval rather than adding each host's time. Tasks outside roles and
time between plays are excluded, so these durations do not equal the entire installer runtime.
The controller callback is enabled by `callbacks_enabled = fwo_role_durations` in `ansible.cfg` and adds no
timing lines during task execution.

## Install parameters

### Installation mode parameter

installation_mode options:
- new (default) - assumes that no fworch is installed on the target devices - fails if it finds an installation
- uninstall     - uninstalls the product including any data (database, ldap, files)!
- upgrade       - installs on top of an existing system preserving any existing data in ldap, database, api; removes all files from target and copies latest sources instead

#### Upgrading ####

Before doing an upgrade, (re-)create the installer Ansible environment so the upgrade runs with the pinned Ansible version and refreshed collections:

```console
cd ~/firewall-orchestrator
source scripts/install-ansible-from-venv.sh
```

Then for upgrading firewall orchestrator, use the following switch:

```console
cd ~/firewall-orchestrator
./scripts/run-playbook-with-sudo.sh site.yml -e installation_mode=upgrade
```

#### Uninstall ####
If you want to drop the database and re-install from scratch, do the following:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e installation_mode=uninstall
./scripts/run-playbook-with-sudo.sh site.yml
```

### Installation behind a proxy (no direct Internet connection)

By default, during installation or upgrade the proxy settings are read from the OS environment of the installer host.
The installer reads both lowercase and uppercase proxy variables. If both forms are set and non-empty, the lowercase value wins.
For example you may either use /etc/environment or add a global system-wide config file /etc/profile.d/proxy.sh and add the following content:

```console
export http_proxy=http://proxy.int:3128
export https_proxy=http://proxy.int:3128
export no_proxy=127.0.0.1,localhost
```

Also make sure that your proxy is configured in your .gitconfig to be able to do the initial repo cloning.
See https://gist.github.com/evantoli/f8c23a37eb3558ab8765.

If instead you need to individually set a proxy before installation/upgrade, use the following commands in your terminal:
```console
export http_proxy=http://proxy.int:3128
export https_proxy=http://proxy.int:3128
export no_proxy=127.0.0.1,localhost
./scripts/run-playbook-with-sudo.sh site.yml
```

Use the following syntax for authenticated proxy access:

    export http_proxy=http://USERNAME:PASSWORD@proxy.int:8080/

If you use Debian you need to additionally specify the proxy for apt in:

    sudo vim.tiny /etc/apt/apt.conf.d/proxy.conf

Add the following lines with your proxy and port:
```console
Acquire::http::Proxy "http://proxy_server:port/";
Acquire::https::Proxy "http://proxy_server:port/";
```

If you use authentication:

    Acquire::http::Proxy "http://user:password@proxy_server:port/";

Note that the following domains (and their sub-domains) must be reachable through the proxy:

    cactus.de (and sub-Domains, only for downloading test data, not needed if run with "--skip-tags test")
    ubuntu.com
    canonical.com
    github.com, api.github.com
    githubusercontent.com
    galaxy.ansible.com (for downloading the pinned Ansible collections)
    docker.io (and subdomains)
    hasura.io, releases.hasura.io
    postgresql.org
    microsoft.com
    nuget.org, api.nuget.org
    googlechromelabs.github.io
    storage.googleapis.com
    pypi.org
    pythonhosted.org (and sub-domains)
    snapcraft.io, api.snapcraft.io
    snapcraftcontent.com (and sub-domains)

#### For vscode-debugging only - most are needed for downloading extensions
    visualstudio.com (and subdomains)
    vsassets.io (and subdomains)
    digicert.com (and subdomains)
    dot.net (and subdomains) 
    windows.net (and subdomains)
    applicationinsights.azure.com (and subdomains)
    exp-tas.com (and subdomains)

#### Pyhton proxy config

When using `scripts/install-ansible-from-venv.sh`, export the proxy variables described above. Pip automatically honors them; the script does not write a pip configuration file.


In case of timeout issues (you might be behind a security proxy that does intensive scanning), try to install ansible using the command:

          pip --default-timeout=3600 install ansible
          
##### Existing pip configuration

The venv helper preserves any existing pip configuration, including an organization-provided package index. It sets only a command-local download timeout and does not create or change `$HOME/.config/pip/pip.conf`.

If that configuration cannot provide the required packages, have the package-index administrator correct the repository or use an approved index. Do not remove an existing user or OS-managed pip configuration as an installer workaround.

### Parameter "api_no_metadata" to prevent meta data import

e.g. if your hasura metadata file needs to be re-created from scratch, then use the following switch:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "api_no_metadata=yes"
```
### Parameter "force_install" to force installation even though operating system packages are not up2date

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "force_install=yes"
```

### Parameter "apt_lock_timeout" to wait for background package updates (Debian, Ubuntu)

On a freshly provisioned Debian or Ubuntu host, `apt-daily` and `unattended-upgrades` may hold the package manager lock for many minutes, and they can also start in the middle of an installation. Every apt task of the installer therefore waits up to `apt_lock_timeout` seconds (default 1800) for the lock instead of failing; `scripts/install-ansible-from-venv.sh` waits equally long. To fail sooner, e.g.:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "apt_lock_timeout=300"
```

### Parameter "allow_unsupported_os" to install on an unsupported operating system release

The installer stops before changing anything on an operating system release it does not support (supported are Red Hat 9+, Rocky 9+, Debian 12+ including Debian testing, and Ubuntu 22.04+ LTS). For development or for testing a new release, install anyway with a warning instead:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "allow_unsupported_os=true"
```

The resulting installation is not supported. The supported releases are defined by `supported_os_minimum_major_versions` in `inventory/group_vars/all.yml`.

### Parameters "dotnet_runtime_upgrade_below_minimum" and "dotnet_runtime_allow_below_minimum" for the minimum .NET runtime

The middleware, the UI and the AI services are published framework-dependent and run on the .NET runtime of the host
(`Microsoft.AspNetCore.App` and `Microsoft.NETCore.App`), not on the ASP.NET Core package versions FWO is built
with. Runtime security fixes therefore only reach an installation when the host's runtime is updated.

On every installation and upgrade, the installer checks `dotnet --list-runtimes` against `dotnet_min_runtime_version`
in `inventory/group_vars/all.yml`. One runtime of the `dotnet_version` channel at or above the minimum per framework is
enough, because the services roll forward to the highest installed patch.

- The runtime meets the minimum: nothing is changed. Middleware, UI and the AI services (MCP server and agent
  harness) are only restarted if their running process still uses a runtime below the minimum (read from
  `/proc/<pid>/maps`), for example after an earlier run upgraded the runtime and then failed before the restart.
- The runtime is below the minimum and the dotnet packages (`dotnet-sdk-10.0`, `aspnetcore-runtime-10.0`,
  `dotnet-runtime-10.0`) were installed through apt or dnf: those packages are upgraded from the configured package
  sources, honouring existing apt pins such as the Microsoft origin of the Ubuntu fallback. Middleware, UI and the
  AI services are restarted in the same run.
- The runtime is still below the minimum afterwards, for example because an offline mirror is not synchronized yet,
  or .NET was installed manually or with `dotnet-install.sh`: the installation stops with a message naming the
  installed and the required versions. Update the host's .NET runtime and run the installer again.

To never let the installer change the dotnet packages (for example on air-gapped hosts with a change process for
OS packages), stop with that message instead of upgrading:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "dotnet_runtime_upgrade_below_minimum=false"
```

If the required runtime cannot be provided in time, for example because the offline mirror or the distribution
has not published it yet, install anyway with a warning instead of the stop:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "dotnet_runtime_allow_below_minimum=true"
```

The installer still tries the upgrade first (unless `dotnet_runtime_upgrade_below_minimum=false`). The services
then run on the highest installed runtime below the minimum, without the security fixes of the minimum. A service
still running on an older patch than that one, for example after an earlier run upgraded the runtime and then
stopped, is restarted. Update the runtime as soon as it is available and run the installer again without the
parameter. Do not lower `dotnet_min_runtime_version` for this purpose.

`dotnet_min_runtime_version` is raised together with security-relevant ASP.NET Core package updates. Release notes
then name the enforced minimum. If only package references are raised, they must not claim that the runtime fixes
ship with FWO.

### Parameter "internalca_reset_certificates" to rotate FWO-managed certificates

Use this one-shot switch only with `installation_mode=upgrade` to generate a new
internal CA and new FWO-managed client, Apache, and OpenLDAP identities:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "installation_mode=upgrade internalca_reset_certificates=true"
```

Customer-managed Apache and OpenLDAP certificate/key pairs are retained unchanged,
while the self-signed identities installed by FWO before 9.5.0 are replaced. Run the
full playbook against every host, and remove the switch after the run so a later
upgrade does not rotate the CA again - the installer refuses a run that finds it in
`/etc/fworch-installer/fwo-install-settings.yml` rather than in `-e`. Internal TLS is unavailable
between the trust-anchor replacement and the reissue of the leaves, so plan the run as
a maintenance window. See `documentation/certificates.md` for the trust-store
follow-up, the recovery from an interrupted reset, and the detailed ownership rules.

### Parameter "internalca_ca_rotation" to rotate the internal CA without downtime

Replaces the internal CA in two upgrade runs, keeping TLS between all FWO components
working throughout. Pass 1 creates the next CA and makes every host trust both CAs;
repeat it until it has reached every host. Its first run must include the CA host (the
first middleware server), because only that host can create the next CA:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "installation_mode=upgrade internalca_ca_rotation=prepare"
```

Pass 2 runs against the complete inventory, refuses to start until pass 1 has completed
on every host, re-signs every FWO-managed identity with the new CA and then withdraws
trust in the previous one:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "installation_mode=upgrade internalca_ca_rotation=activate"
```

Both passes may be limited with `--tags certificates`, and an interrupted pass is
resumed by running it again. Pass the switch with `-e` only - the installer refuses it in
`/etc/fworch-installer/fwo-install-settings.yml`. See `documentation/certificates.md` for browser
trust stores and exported client certificates.

### Parameter "allowRepoChangesForRedhat" to allow RedHat repository changes

By default, the installer does not add or enable RedHat repositories. If required packages are not available from the already enabled repositories, prepare the OS repositories outside the installer.

Set this parameter only if the installer is allowed to install EPEL and enable CodeReady Builder/CRB on RedHat-like systems:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "allowRepoChangesForRedhat=true"
```

### Parameter "install_syslog" allows disabling of separate syslog installation

Default value is install_syslog=yes but if you already have a syslog service running then you can skip syslog installation and configure your existing service manually.

run installation without syslog installation:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "install_syslog=no"
```

Here is a sample config you can use for configuring your already running syslog.
All Firewall Orchestrator components log locally, so the installer opens no network syslog receiver (versions up to 9.8.2 opened one on TCP port 514; the installation now removes it).
The routing rules select messages by program name and message text, which the sender chooses. If your syslog service receives messages from the network, keep the rules restricted to local inputs as below, otherwise anyone who can reach the receiver can forge entries in the audit log.

variables (already set in inventory):
```console
product_name: fworch
middleware_server_syslog_id: "{{ product_name }}.middleware-server"
ui_syslog_id: "{{ product_name }}-ui"
ai_mcp_syslog_id: "{{ product_name }}-ai-mcp"
ai_harness_syslog_id: "{{ product_name }}-ai-harness"
ldap_syslog_id: slapd
```
rsyslog config
```console

  - name: edit rsyslog
    blockinfile:
      path: "/etc/rsyslog.d/30-{{ product_name }}.conf"
      create: yes
      block: |
        # syslog for {{ product_name }}
        # Log {{ product_name }} log messages to file
        local6.warning                 /var/log/{{ product_name }}/error.log
        local6.=info                   /var/log/{{ product_name }}/login_info.log
        local6.debug                   /var/log/{{ product_name }}/debug.log

        # only route messages of local inputs, see the note below
        if ($inputname == 'imuxsock' or $inputname == 'imjournal') then {
          if $programname == '{{ product_name }}-database' then /var/log/{{ product_name }}/database.log
          if $programname == '{{ middleware_server_syslog_id }}' then /var/log/{{ product_name }}/middleware.log
          if $programname == '{{ ui_syslog_id }}' then /var/log/{{ product_name }}/ui.log
          if $programname == '{{ ldap_syslog_id }}' then /var/log/{{ product_name }}/ldap.log
          if $programname == '{{ product_name }}-api' then /var/log/{{ product_name }}/api.log
          if $programname startswith '{{ product_name }}-import' then /var/log/{{ product_name }}/importer.log
          if $programname == '{{ ai_mcp_syslog_id }}' then /var/log/{{ product_name }}/ai-mcp.log
          if $programname == '{{ ai_harness_syslog_id }}' then /var/log/{{ product_name }}/ai-harness.log
          if $programname startswith '{{ product_name }}-' and $msg contains "Audit" then /var/log/{{ product_name }}/audit.log
        }
  - name: edit logrotate
    blockinfile:
      path: "/etc/logrotate.d/{{ product_name }}"
      create: yes
      block: |
        /var/log/{{ product_name }}/*.log {
            compress
            maxage 7
            rotate 99
            maxsize 4096k
            missingok
            copytruncate
        }
```

### Parameter "api_hasura_console" to switch on the Hasura console

Default value is api_hasura_console=false. The Hasura console can change the API metadata and run SQL with the admin
secret, so it is off by default. Apache then only forwards the GraphQL endpoint (`/api/v1/graphql`) and the version and
health checks (`/api/v1/version`, `/api/healthz`) of Hasura; the metadata, query and config APIs stay on the loopback
interface, where the installer uses them. To use the console at `https://<api server>:9443/api/`, run:

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "installation_mode=upgrade api_hasura_console=true"
```

### Parameter "api_docu" to install API documentation

Generating a full hasura (all tables, etc. tracked) API documentation  currently requires
- at least 10 GB total free hdd for test install
- a minimum of 8 GB RAM

```console
./scripts/run-playbook-with-sudo.sh site.yml -e "api_docu=yes"
```

api docu can then be accessed at <https://server/api_schema/index.html>

### Parameter "install_ai_server" allows skipping the AI (MCP) server and AI harness installation

Default value is install_ai_server=yes: the installer adds the MCP server (`roles/ai`), which offers FWO tools and prompts to AI clients. It is always installed on the middleware host, as its own service `fworch-ai-mcp` next to the middleware, and listens on the loopback interface only (port `ai_mcp_internal_port`, default 8890). AI clients reach it through the Apache endpoint of the middleware, under the path `/mcp`: `https://<middleware host>:8888/mcp` (port `middleware_web_listener_port`), with the same certificate as the middleware. It accepts the access tokens issued by the middleware, see [AI servers](../auth/README.md#ai-servers).

With the same parameter, the installer adds the AI harness (`roles/ai`), which runs an AI agent on the tools of the MCP server and offers it to user interfaces over AG-UI. It is installed on the middleware host as well. It has its own service `fworch-ai-harness` and listens on the loopback interface only (port `ai_harness_internal_port`, default 8891) and is reached through the Apache endpoint of the middleware under the path `/agui`: `https://<middleware host>:8888/agui`. It accepts the same access tokens as the MCP server. The installer does not configure an AI provider (provider, model, API key): the harness starts without one, but every run fails until an admin sets one on the AI settings page of the UI (`Settings > AI settings`), with the API key stored as a credential in `Settings > Credentials`. The harness reads these settings with the technical LDAP user `ai-harness`, which the installer creates with a random password in `/usr/local/fworch/etc/secrets/ai_harness_pwd`; `ai_harness_settings_refresh_seconds` (default 30) sets how often it reads them.

The MCP server logs to `/var/log/fworch/ai-mcp.log` and the AI harness to `/var/log/fworch/ai-harness.log` (with `install_syslog=yes`, otherwise see the sample rsyslog config above).

run installation without the AI (MCP) server and the AI harness:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "install_ai_server=no"
```

Setting the parameter to no on an existing installation removes the `/mcp` and `/agui` paths from the Apache endpoint of the middleware, but leaves already installed services untouched; stop them with `sudo systemctl disable --now fworch-ai-mcp fworch-ai-harness`. An uninstallation (`installation_mode=uninstall`) removes both services.

## User interface 

### Communication modes

The following options exist for communication to the UI:
- standard: with http-->https rewrite and websockets (this is the default value)
- no_ws: do not use websocket connection (in case you have a filtering proxy in your line of communication that does not like ws)
- allow_http: do not rewrite http to https - helpful if you do the TLS termination on a reverse proxy in front of the UI
- no_ws_and_allow_http: combination of the two above

Example:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "ui_comm_mode=no_ws"
```

## Host-wide installer settings

`inventory/hosts.yml` and `inventory/group_vars/` are tracked files in the git repository
the installer is run from, so anything changed there is lost by a fresh clone and
conflicts on `git pull`. Settings that must outlive an upgrade belong in

```
/etc/fworch-installer/fwo-install-settings.yml
```

The installer runs as root and the file outranks `inventory/group_vars/`, so it is applied
only when the file and every directory above it belong to root and are not writable by
group or others (a directory with the sticky bit, such as `/tmp`, may be). Otherwise the
installer stops and names the path to fix. The installer creates `/etc/fworch-installer`
with these rights.

Up to version 10.2.0 the file was read from `/usr/local/fworch/etc/fwo-install-settings.yml`
(also reachable as `/etc/fworch-installer/fwo-install-settings.yml`). That directory belongs to the
service account `fworch`, which could change the file, so it is no longer read. If a file
is still there, the installer stops: check its content, then move it:

```console
sudo install -D -o root -g root -m 0644 /usr/local/fworch/etc/fwo-install-settings.yml /etc/fworch-installer/fwo-install-settings.yml
sudo rm /usr/local/fworch/etc/fwo-install-settings.yml
```

`site.yml` reads that file in its first play, so it applies to **every** way of starting
the installer - `./scripts/run-playbook-with-sudo.sh` and a plain `ansible-playbook
site.yml` alike, and to a tag-limited run such as `--tags certificates`. It overrides
`inventory/group_vars/`, and anything given on the command line still overrides the file.
The run reports what it applied:

```
TASK [report the endpoints the installer settings put in force] ****************
ok: [localhost] => {
    "msg": "Applied installer settings from /etc/fworch-installer/fwo-install-settings.yml - api: fwo.example.com, middleware: fwo.example.com, ui: fwo.example.com"
}
```

If that task does not appear, the file was not found and nothing in it is in force.

It is shared by every clone on the host by design: two administrators upgrading the same
installation from their own repositories would otherwise write different endpoints into
`fworch.json` and have the certificates reissued for different names.

A commented reference copy is installed next to it as
`/etc/fworch-installer/fwo-install-settings.template.yml`, refreshed on every run. It is
never read by the installer, so the quickest start is to copy it and edit:

```console
cd /etc/fworch-installer
sudo cp fwo-install-settings.template.yml fwo-install-settings.yml
sudo chmod 644 fwo-install-settings.yml
sudo editor fwo-install-settings.yml
```

Copied verbatim it changes nothing, so it is safe to put in place before deciding what to
set. Keep at least one active setting in the file: a settings file that holds only
comments is not a dictionary and Ansible rejects it.

The most common use is giving the endpoints a DNS name instead of the inventory's
`localhost` - one line covers the api, middleware and ui of a single-host installation:

```yaml
# /etc/fworch-installer/fwo-install-settings.yml
fwo_endpoint_hostname: fwo.example.com
```

Any other inventory variable may be set the same way, one per line. On a distributed
installation `fwo_endpoint_hostname` is refused, because it would give every endpoint the
same name; set `api_hostname`, `api_network_listening_ip_address`, `middleware_hostname`
and `ui_hostname` there individually instead, or name the hosts in `inventory/hosts.yml`.

Before the very first installation the directory does not exist yet. Creating it early
is safe - the installer decides whether FWO is already installed by the presence of
`fworch.json`, not of this directory:

```console
sudo install -d -o root -g root -m 0755 /etc/fworch-installer
sudo tee /etc/fworch-installer/fwo-install-settings.yml <<'EOF'
fwo_endpoint_hostname: fwo.example.com
EOF
sudo chmod 644 /etc/fworch-installer/fwo-install-settings.yml
```

Two things to know about the file:

- It must contain **no secrets**. The directory is world-readable so that every
  administrator who may run the installer can read the file, and the installer fails with
  a `chmod` hint if it cannot.
- An **uninstall deletes it** along with the rest of `/usr/local/fworch`. Copy it out
  first if the reinstall is meant to keep the same endpoint names - otherwise the
  reinstall silently falls back to the inventory names and issues certificates for those.

An installation that moved `fworch_parent_dir` away from `/usr/local` sets
`FWORCH_LOCAL_SETTINGS` to the file's path instead; the launcher cannot read Ansible
variables to find it. That variable also selects a different file for a single run, and
the launcher fails rather than continuing silently if it points at a file that is missing.

### Specifying server name and aliases

`ui_server_name` defaults to the name the UI host carries in `inventory/hosts.yml`, and
that name is also the one the UI certificate is issued for, so naming the host there is
normally all that is needed. The parameters below add further names on top of it - each
one is added to the certificate as well.

To make sure that firewall orchestrator UI webserver responds to the correct DNS name, you may add the following parameters:

Example to set fwodemo.cactus.de as webserver name:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "ui_server_name='fwodemo.cactus.de'"
```
Example to set fwodemo.cactus.de and two additional aliases as websrver names:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "ui_server_name=fwodemo.cactus.de ui_server_alias=' fwo1.cactus.de fwo2.cactus.de'"
```

### Server Alias string

To be able to configure your webserver name, you may add the following parameter:

Example to set fwodemo.cactus.de as websrver name:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "ui_server_alias='fwodemo.cactus.de'"
```
Example to set fwodemo.cactus.de and fwo2.cactus.de as websrver names:
```console
./scripts/run-playbook-with-sudo.sh site.yml -e "ui_server_alias='fwodemo.cactus.de fwo2.cactus.de'"
```

## Distributed setup with multiple servers

Single-host installations are the default. They set `distributed_install: false`
in `inventory/group_vars/all.yml`, which restricts PostgreSQL and internal LDAP
to the IPv4 and IPv6 localhost interfaces. Hasura retains its existing IPv4
localhost listener.

The internal LDAP is used only by the middleware on the same host. In a distributed
setup it therefore listens only on the address in `openldap_server` (default
`127.0.0.1`), not on all interfaces.

Before placing FWO components on separate servers, enable their existing network
listener behavior in `inventory/group_vars/all.yml`:

```yaml
distributed_install: true
```

You then have to edit inventory/hosts.yml according to your needs.

In a distributed setup, all logins through the UI reach the middleware from the UI server's address. The installer
therefore exempts the hosts of the `frontends` group from the middleware's per-client login limit, see
[login limits](../auth/README.md#login-limits).

install-srv is the local machine the installation is started from. By default FWO is installed on this server

If you want to use distributed machines add them like ui-srv and test-srv in the following example

```console
all:
  hosts:
    install-srv:
      ansible_connection: local
      ansible_host: localhost
    ui-srv:
      ansible_connection: ssh
      ansible_host: 192.168.121.2
    test-srv:
      ansible_connection: ssh
      ansible_host: test.example.com
```

The names you define (like ui-srv and test-srv) are abitrary and only relevant in the hosts.yml file.

The installer connects to remote servers with `StrictHostKeyChecking=accept-new` (`ansible_ssh_common_args` in
`inventory/group_vars/all.yml`): the host key of a server is recorded in the installing user's `known_hosts` on the
first connection, and a different key on a later run aborts the installation instead of connecting to a possibly
impersonated host. If a server was legitimately reinstalled, remove its old entry with `ssh-keygen -R <host>`. For
strict checking from the first connection on, add the keys to `known_hosts` beforehand (verify the fingerprints
out of band) and override the setting, for example with `-e "ansible_ssh_common_args='-o StrictHostKeyChecking=yes'"`.

After you defined additional distributed servers you have to add them to the host groups in hosts.yml

```console
  children:
    frontends:
      hosts:
        ui-srv:
    databaseserver:
      hosts:
        install-srv:
    apiserver:
      hosts:
        install-srv:
    importers:
      hosts:
        install-srv:
    middlewareserver:
      hosts:
        install-srv:
    sampleserver:
      hosts:
        test-srv:
    testservers:
      hosts:
        test-srv:
    logserver:
      hosts:
        install-srv:
```

## .NET SDK version

The installer builds and tests the middleware and the UI with the .NET SDK of `dotnet_version` in
`inventory/group_vars/all.yml`. It writes a `global.json` to `/usr/local/fworch/global.json` (`dotnet_sdk_global_json_file`)
that pins all `dotnet` commands below `/usr/local/fworch` to that version. Any newer feature band and patch of
the same version is accepted, a newer major version is not. Without the pin, `dotnet` takes the newest SDK on the host,
so a newer major SDK that is installed alongside would build the FWO projects and can break the installation.

If no SDK of `dotnet_version` is installed, the build stops with `A compatible .NET SDK was not found`. Other .NET
versions on the host can stay installed. The pin only affects `dotnet` commands run below `/usr/local/fworch`.

The repository has its own `global.json` with the same version for local and CI builds. When `dotnet_version` is
raised, update that file and the `dotnet-version` in `.github/workflows/sonarcloud-pr.yml` as well. The test-install
workflow fails if they differ.

## Verified downloads

The following downloaded artifacts are checked against a value pinned in the inventory, so an artifact that was
changed after review fails the installation before it is executed or installed:

| Artifact | Pin | Checked by |
|----------|-----|------------|
| Hasura container image | `api_hasura_image_digest` (multi-arch index digest) in `inventory/group_vars/apiserver.yml` | podman when pulling; after the start the installer compares the version the server reports with `api_hasura_version` |
| Hasura CLI | `api_hasura_cli_sha256` per architecture in `inventory/group_vars/apiserver.yml` | `get_url` before the binary is used |
| `dotnet-install.sh` (Debian >= 13/testing, Ubuntu fallback) | `dotnet_install_script_commit` and `dotnet_install_script_sha256` in `inventory/group_vars/all.yml` | `get_url` before the script runs |
| Microsoft repository package `packages-microsoft-prod.deb` (Debian 12, Ubuntu fallback) | `dotnet_ms_repo_package_sha256` per `<distribution>/<release>` in `inventory/group_vars/all.yml` | `get_url` before it is installed; it is only downloaded when it is not installed yet |
| Microsoft repository package `packages-microsoft-prod.rpm` (Red Hat / Rocky) | `dotnet_ms_signing_keys` per major version in `inventory/group_vars/all.yml` | the signing key is imported only with its pinned fingerprint, the package is installed only with a valid signature (`rpmkeys --checksig`) |
| EPEL release package (Red Hat / Rocky, when not available from the configured repositories) | `epel_signing_key_fingerprints` per major version in `inventory/group_vars/all.yml` | as for the Microsoft `.rpm` |

When `api_hasura_version` is raised, update its pins together with it: the index digest is returned as
`Docker-Content-Digest` for the tag by the registry (or shown as the tag's digest on Docker Hub), the CLI checksums
are the `digest` values of the release assets (`gh api repos/hasura/graphql-engine/releases/tags/<version>`). A digest
that belongs to another version fails the installation at the version check after the start of Hasura.
`dotnet-install.sh` is taken from a commit of `github.com/dotnet/install-scripts`; to move to a newer script, set the
commit and the sha256 of `src/dotnet-install.sh` at that commit. When the Microsoft repository package needs to be
installed, if a distribution release has no entry in
`dotnet_ms_repo_package_sha256`, the installation stops with a message naming the missing entry. If Microsoft
republishes `packages-microsoft-prod.deb` and its checksum differs from the pinned value, the `get_url` task fails
with a checksum mismatch after its configured retries; this error does not identify the inventory entry to update.
After reviewing the replacement package, update the corresponding `<distribution>/<release>` entry in
`inventory/group_vars/all.yml` with the sha256 of
`https://packages.microsoft.com/config/<distribution>/<release>/packages-microsoft-prod.deb`. Signed `.rpm` packages
need no update as long as their signing keys stay the same.

The policy tests in `scripts/ci` check the inventory, the role tasks and the playbooks in `scripts/`: container images
in the inventory need a digest and the running Hasura version is checked, downloaded scripts and `.deb` packages need a
checksum, downloaded `.rpm` packages need a signature check against a signing key imported with a pinned fingerprint,
and neither the inventory nor `ansible.cfg` may disable SSH host key checking (`StrictHostKeyChecking no`,
`UserKnownHostsFile=/dev/null`, `host_key_checking = False`).

Packages installed through apt or dnf from the distribution and vendor repositories are verified through the package
manager's repository or package signature checks. This does not cover packages fetched from PyPI or npm.
The following downloads are outside the pinned checksum/signature checks described above:

- Importer Python packages fetched from PyPI: direct requirements in
  `roles/importer/files/importer/requirements.txt` have version pins, but no artifact hashes are required. Transitive
  dependencies are not fully pinned, so version pins alone do not verify the downloaded artifacts or fix the entire
  dependency set.
- `@2fd/graphdoc`, installed globally from npm when optional API documentation generation (`api_docu`) is enabled:
  neither its version nor its dependency set is pinned by the installer, and no reviewed artifact hash is pinned.
- Chrome for Testing, which is downloaded for PDF generation when no system chromium package is available. It is
  deliberately not pinned: it follows the current stable release, so that browser security fixes arrive without an
  installer change.

## old

if you want to distribute functionality to different hosts:

modify firewall-orchestrator/inventory/hosts to your needs

change ip addresses) of hosts to install to, e.g.

```console
isofront ansible_host=10.5.5.5
isoback ansible_host=10.5.10.10
```

put the hosts into the correct section (`[frontends]`, `[backends]`, `[importers]`)

make sure all target hosts meet the requirements for ansible (user with pub key auth & full sudo rights)

enter the address of the database backend server, e.g.

```console
fworch database hostname              10.5.10.10
```

modify /etc/postgresql/x.y/main/pg_hba.conf to allow dbadmin access from web frontend(s), e.g.

```console

host    all         dbadmin             10.5.10.10/32          md5
```
