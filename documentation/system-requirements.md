# Getting started with Firewall Orchestrator

## system requirements

### Time synchronization

Synchronize every host with a reliable time source using NTP, chrony or an equivalent service. Verify synchronization on database, API, middleware, UI and importer hosts before installation and after changes. Keep IANA time zone data current. Hosts may use different OS time zones. The installation time zone determines schedule times and calendar dates. See [time zone configuration and upgrades](developer-docs/time-zones.md).

### Hardware Requirements

Both physical and virtual systems are supported

#### For minimal (test) installations
- 50 GB HDD
- 8 GB RAM
- 2 CPUs

#### For standard production installations (<1000 rules)
- 200 GB SSD 
- 16 GB RAM
- 4 CPUs

#### For large production installations (>1000 rules)
- 800 GB SSD 
- 32 GB RAM
- 16 CPUs

### Software Requirements

Supported operating systms: 
- Debian 12+
- Ubuntu 22.04+ (LTS only)
- RHEL 9+
- Rocky 9+

Recommended: Debian 13

### Requirements Network Connection
- For software download during installation and upgrade:
  - Either direct Internet connection via http or https or http(s) proxy-based Internet connection.
  - In case of a security filtered Internet access, download of all required packages (operating system and base components) for installation and upgrade must be possible.
- In case of an existing support contract, remote access via ssh to all firewall orchestrator systems must be possible for Cactus eSecurity support personnel.

## Initial login web ui

- use your local browser to connect to [https://localhost/](https://localhost)
- login with username admin, the password can be found in /etc/fworch/secets/ui_admin_pwd, it will also displayed at the end of the installation routine
- create additional users and assign roles (see help pages) 

## API login graphiql

- use your local browser to connect to <https://localhost:9443/api>
- login with hasura admin password found in file /etc/fworch/secets/hasura_admin_pwd

## non local login

- you may also access the web UI and API remotely by replacing localhost with your systems IP address or resolvable hostname

## Using the Web Interface
Sample data (demo users, owners and devices with publicly known passwords) is only installed with `-e testkeys=yes` or `-e add_demo_data=yes`, for testing in isolated environments. Upgrades leave existing sample data in place. The sample data may be removed at any time using the "Remove sample data" buttons in the respective settings section.

## How to integrate your own firewall systems

Open the Web UI, head to Settings - Managements, then have a look at the help pages. 
