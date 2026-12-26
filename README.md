# ![FWO_logo-40px](https://user-images.githubusercontent.com/19877770/123625365-fc10ca80-d80f-11eb-80bf-0a858149b1d9.png) Firewall Orchestrator

[![Build status](https://github.com/CactuseSecurity/firewall-orchestrator/actions/workflows/test-install.yml/badge.svg)](https://github.com/CactuseSecurity/firewall-orchestrator/actions/workflows/test-install.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=CactuseSecurity_firewall-orchestrator&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=CactuseSecurity_firewall-orchestrator)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](https://opensource.org/licenses/Apache-2.0)
[![Open Source Love svg1](https://github.com/ellerbrock/open-source-badges/blob/master/badges/open-source-v1/open-source.svg)](https://github.com/ellerbrock/open-source-badges/)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg?style=flat-square)](http://makeapullrequest.com)

- Import firewall configurations (rules) of various brands (Check Point, Fortinet, Cisco, Azure, Palo  Alto, Juniper, Barracuda, Netscreen)
- Request changes on your firewall configuration using the versatile workflow module
- Generate reports on firewall configuration and changes
- Regularly re-certify firewall rules to clean up your rulebase and so meet regulatory requirements like those stated in [DORA](https://www.eiopa.europa.eu/digital-operational-resilience-act-dora_en)
- Let application owners de-centrally model network communication requirements for all of your organisation's applications
- Automate creation of firewall rules from the modelled connections
- Use the built-in API to integrate with your existing infrastructure (Directory Service, ITSM, IPAM, ...)

<b>Modelling and Recertification Demo:</b>
![An application owner models a connection by drag and drop, then recertifies the firewall rules of the application](https://github.com/user-attachments/assets/1e10d24f-4480-40f2-a4a0-17f4ae12d285)

<b>Further Demo:</b> if you want to see what it looks like in advance, visit <https://fwodemo.cactus.de>.

## Installation instructions

- See [installation instructions](documentation/installer/basic-installation.md) for simple initial installation.
- For upgrading an existing system see [upgrade instructions](documentation/installer/server-upgrade.md).
- If your system is positioned behind a proxy or you have other specific installation needs like in a distributed installation, see [advanced server installation instructions](documentation/installer/install-advanced.md). Here you can also find information on upgrading and uninstalling the product.

## Further documentation

See [getting started](documentation/get-started.MD).
