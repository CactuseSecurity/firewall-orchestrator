# Basic server installation

Install Firewall Orchestrator on a dedicated Red Hat 9+, Rocky 9+, Debian 12+ or Ubuntu 22.04+ LTS server. The installer stops before changing anything on other operating systems or releases. Use an account that can run `sudo`. For proxy, upgrade, test, or other non-default setups, see the [advanced installation guide](install-advanced.md).

1. Install Git and clone the repository:

```console
sudo apt update
sudo apt install --yes git
git clone https://github.com/CactuseSecurity/firewall-orchestrator.git
cd firewall-orchestrator
```

2. Create and activate the installer Ansible environment:

```console
source scripts/install-ansible-from-venv.sh
```

The script installs `python3-venv` if needed, installs the supported Ansible version and required collections, and leaves the virtual environment active. It preserves any existing pip configuration.

3. Run the installer:

```console
./scripts/run-playbook-with-sudo.sh site.yml
```

Enter your sudo password if prompted. At the end of the installation, record the generated UI administrator password and sign in at <https://localhost/> as `admin`.

By default, the installer ends with its unit and integration tests. While they run, they add test tenants, users (with random passwords) and sample data to the installation, and remove them again at the end. On a production system you can leave them out:

```console
./scripts/run-playbook-with-sudo.sh site.yml --skip-tags unittests,integrationtests
```

When finished, leave the installer virtual environment:

```console
deactivate
```
