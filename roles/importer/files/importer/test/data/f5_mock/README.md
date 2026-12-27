# F5 BIG-IP sample configuration

Sample data for the iControl REST mock (`test/mock_servers/f5_icontrol_mock.py`). Each file is one collection of the API
with the path of the collection, e.g. `ltm/virtual.json` or `ltm/profile/http.json`. The files hold the settings of the
objects; the mock adds links, `fullPath` and the values that change on a real device without a configuration change.

| Object | Owner tag | Shows |
|---|---|---|
| virtual server `/Common/web_shop_https` | `123` (metadata) | iRule with data group and further pool, own profiles, monitor and persistence with secrets |
| virtual server `/Common/payroll.app/payroll_http` | `234` (description) | folder, policy with data group and pool |
| virtual server `/partner/partner_api` | `234` (metadata) | IPv6 address with route domain, pool member with a host name, SNAT pool |
| virtual server `/Common/intranet` | `999` (matches no owner) | address and port lists |
| virtual server `/Common/legacy_ftp` | none | disabled |
| virtual server `/Common/outbound` | none | forwarding, restricted to a source and a VLAN |
| self IP address `/Common/internal_self` | `123` (description) | default port lockdown |
| self IP addresses `/Common/external_self`, `/Common/ha_self` | none | no and single services allowed |
| routes `/Common/default`, `/Common/to_partner`, `/Common/blocked` | none | gateway, pool, blackhole |
| SNAT `/Common/mail_out` | `123` (metadata) | single address |
| SNAT `/Common/servers_out` | none | automap |
| NAT `/Common/backup_server` | `234` (description) | |

Objects named `unused_...` and the draft policy must not appear in any config item. The iRule `block_and_route` and the
description of `payroll_http` contain HTML with quotes, to check that reports show them as text. All secrets
(`$M$mock$...`, the authorization header, the API key and the token) are made up.

The owner tags are the external app ids of the demo owners (`ownerF_demo` = `123`, `ownerD_demo` = `234`), so on a demo
installation the items are mapped to them without further setup; the others go to the default owner of the device type.
