# openldap_server

This roles installs the OpenLDAP server on the target machine. It has the
option to enable/disable SSL by setting it in defaults or overriding it.

For FWO installer use, Debian-family targets are expected to be Debian >= 12
or Ubuntu >= 20.04.

## Requirements

This role requires Ansible 1.4 or higher, and platform requirements are listed
in the metadata file.

## Role Variables

The variables that can be passed to this role and a brief description about
them are as follows:

```console
openldap_server_domain_name: fworch.internal   # The domain prefix for ldap
openldap_server_rootpw:                        # The password for admin user (Manager) for openldap is now randomly generated
openldap_server_enable_ssl: true               # To enable/disable ssl for the ldap
distributed_install: false                     # Restrict listeners to IPv4 and IPv6 loopback addresses
openldap_server_services: ldap://127.0.0.1/ ldap://[::1]/ ldaps://127.0.0.1/ ldaps://[::1]/
```

The TLS certificate and key are issued by the `internalCA` role, not by this
role. See `documentation/certificates.md`.

## Example: Configure an OpenLDAP server with SSL

```yaml
- hosts: all
  sudo: true
  roles:
  - role: openldap_server
    openldap_server_domain_name: fworch.internal
    openldap_server_rootpw: <randomly generated>
    openldap_server_enable_ssl: true
```

## Dependencies

None

## Notes

- The role writes `SLAPD_SERVICES` to the OS-specific service defaults file.
- With `distributed_install: false`, LDAP and LDAPS listen only on `127.0.0.1`
  and `::1`. With `true`, they listen only on the `openldap_server` address,
  which the middleware connects to.
- The systemd drop-in consumes that value so the listener configuration is
  defined in one place.
- The systemd drop-in starts `slapd` with `-d0` only for systemd `Type=notify`
  units so they keep the daemon in the foreground and receive the readiness
  signal. Generated SysV `Type=forking` units continue to let `slapd`
  daemonize.
- When `openldap_server_enable_ssl` is `false`, the role starts `slapd`
  without an `ldaps://` listener.

## License

BSD

## Author Information

Benno Joy
