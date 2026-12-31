# ![FWO_logo-40px](https://user-images.githubusercontent.com/19877770/123625365-fc10ca80-d80f-11eb-80bf-0a858149b1d9.png) Firewall Orchestrator

[![Build status](https://github.com/CactuseSecurity/firewall-orchestrator/actions/workflows/test-install.yml/badge.svg)](https://github.com/CactuseSecurity/firewall-orchestrator/actions/workflows/test-install.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=CactuseSecurity_firewall-orchestrator&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=CactuseSecurity_firewall-orchestrator)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](https://opensource.org/licenses/Apache-2.0)
[![Open Source Love svg1](https://github.com/ellerbrock/open-source-badges/blob/master/badges/open-source-v1/open-source.svg)](https://github.com/ellerbrock/open-source-badges/)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg?style=flat-square)](http://makeapullrequest.com)

- Import firewall configurations (rules) of various brands (Check Point, Fortinet, Cisco, Palo Alto, Azure, VMware NSX, Akamai Guardicore, OPNsense), see [supported firewalls](#supported-firewalls)
- Request changes on your firewall configuration using the versatile workflow module
- Generate reports on firewall configuration and changes
- Regularly re-certify firewall rules to clean up your rulebase and so meet regulatory requirements like those stated in [DORA](https://www.eiopa.europa.eu/digital-operational-resilience-act-dora_en)
- Check your rulebase for compliance with a network zone matrix
- Find the firewalls between two IP addresses with the path analysis
- Let application owners de-centrally model network communication requirements for all of your organisation's applications
- Automate creation of firewall rules from the modelled connections, written directly to the firewall or requested via Tufin SecureChange
- Use the built-in APIs (GraphQL and REST) to integrate with your existing infrastructure (Directory Service, ITSM, IPAM, ...)
- Ask the optional AI assistant (Ollama, OpenAI, Anthropic or Google), or connect your own AI client to the built-in MCP server

<b>Modelling and Recertification Demo:</b>
![An application owner models a connection by drag and drop, then recertifies the firewall rules of the application](https://github.com/user-attachments/assets/1e10d24f-4480-40f2-a4a0-17f4ae12d285)

<b>Further Demo:</b> if you want to see what it looks like in advance, visit <https://fwodemo.cactus.de>.

## Supported firewalls

| Manufacturer | Product | Import | Direct write |
|---|---|---|---|
| Akamai | Guardicore Segmentation | REST API | labels and rules |
| Check Point | R8x management server and Multi-Domain Server (MDS) | management API | objects, groups and rules |
| Cisco | ASA 9 | SSH | - |
| Cisco | Secure Firewall Management Center (Firepower) 7 and higher, single or multi-domain | REST API | - |
| Deciso | OPNsense 25 and higher | REST API | objects and groups |
| Fortinet | FortiManager with its ADOMs | JSON-RPC API | objects and groups |
| Fortinet | FortiGate without FortiManager | FortiOS REST API | objects and groups |
| Microsoft | Azure Firewall with firewall policies | Azure Resource Manager API | IP groups |
| Palo Alto Networks | PAN-OS firewall and Panorama, version 9.1 and higher | XML API for login and version, REST API for configuration | - |
| VMware | NSX distributed firewall (NSX-T 3 and NSX 4) | policy API | - |
| any other | generic firewall | normalized configuration as JSON file or URL | - |

How much of a configuration is imported differs per product. For details see the help pages on managements in the web UI.

## Installation instructions

- Check the [system requirements](documentation/system-requirements.md) first.
- See [installation instructions](documentation/installer/basic-installation.md) for simple initial installation.
- For upgrading an existing system see [upgrade instructions](documentation/installer/server-upgrade.md).
- If your system is positioned behind a proxy or you have other specific installation needs like in a distributed installation, see [advanced server installation instructions](documentation/installer/install-advanced.md). Here you can also find information on upgrading and uninstalling the product.

## Further documentation

See [getting started](documentation/get-started.MD).
