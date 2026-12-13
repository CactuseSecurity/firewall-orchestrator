# Role-based access control Firewall Orchetrator

## Architecture and basic funtionality
- All users including password and roles a user belong to (role-mapping) are defined within ldap directories.
- All roles and their permissions are defined within the API.
- The user-tenant mapping is implemented in the LDAP hierarchy (either locally or on the external ldap).
- The user-role mapping is defined in the local LDAP hierarchy under role, adding users to a role with the "uniqueMember" attribute.
- The ldap directory can either be locally installed (based on open-ldap) or an external (eg. ActiveDirectory) ldap directory.
- Roles are non-additive (meaning a user can only have permissions belonging to a single role at a given time). But the user can switch roles during a workflow without changing the JWT by sending an addtional HTTP header x-hasura-role.

## Roles

The following roles are defined in ascending order of permissions:
- anonymous - anonymous users can only access the login page and health statistics
- middleware-server - allows the middleware server to read necessary tables (ldap_connection)
- ai-harness - allows the AI harness to read the AI settings and the credential holding the API key of the AI provider (technical user `ai-harness`)
- reporter - reporters have access to basic tables (stm_...) and limited rights for object and rule tables depending on the visible devices for the tenant the user belongs to.
- reporter-viewall - reporter role for full read access to all devices
- importer - users can import config changes into the database
- dbbackup - users that are able to read data tables for backup purposes
- auditor - users that can view all data & settings (in the UI) but cannot make any changes
- modeller - users who can model applications
- recertifier - users who can re-certify or de-certify firewall rules
- requester - users that have the right to create requests
- approver - users that have the right to approve requests
- planner - users that have the right to plan requests
- implementer - users that have the right to implement requests
- reviewer - users that have the right to review requests
- admin - users with full access rights to firewall orchestrator (this is also the pre-defined hasura role 'admin')

The former role fw-admin was removed in 9.5.9. It could change tenants, managements and credentials of all tenants without any tenant restriction. The upgrade to 9.5.9 deletes the role from the internal LDAP directory and lists its former members in the installer output; give them another role or group where they still need access.

Admin is trusted with the managements and their credentials. An admin cannot read a stored secret in plaintext, but can point a management to another host (including the Firewall Orchestrator host itself) while keeping its credentials, and the next import sends those credentials there. Grant the admin role only to users who may use every stored firewall credential. Credentials that a management still uses cannot be deleted; the management has to get other credentials first.

The above mentioned access rights are implemented on the following levels 
1. as grants within the database. E.g. a reporter does not have the right to change any of the tables rule, object, service.
2. in the api as "permissions without restrictions"
3. in the api as "permissions with restrictions" on a tenant-level allowing access only to specifice managements and devices and objects/roles defined there (see next section)
4. in the UI controlling access to certain (admin-only) menus.

Just having the reporter role would mean a user can view basic tables like device types, service types in full but can only view those devices that are assigned via the tenant_to_device relation.

## Tenants
In addition there is the possiblity to restrict certain users to specific devices or managements. These granular rights are enforced via API access control for all tables that contain references to either management or device tables.

The default tenant "tenant0" is always defined and has access rights to all devices. The access rights have to be explicitly present in tenant_to_device table.

These tenant-based permissions are assigned during login as follows:
- The tenant(s) a user belongs to are read from an ldap directory.
- The devices a tenant has access to are read from the database table tenent_to_device.
- This information is written to a JWT (visible_devices, visible_managements) and signed by the Middleware-Module.

### Visibility of users
Local users (table uiuser) are visible to the roles admin and auditor in full, except for the password history, which only the middleware reads. Every other role sees:
- its own user,
- the users of its own tenant,
- all users, when it belongs to tenant0.

Of these users it sees directory fields only: id, user name, first and last name, email, dn and language. The dn is kept because workflows assign tasks and send notifications by it. Login time, password change time, password change flag, start and end date, tenant and LDAP connection of other users are not visible. A user reads its own login time, password change time and password change flag through the computed fields own_last_login, own_last_password_change and own_password_must_be_changed, which return NULL for every other user. These roles also see only the LDAP connection they belong to. A user relationship pointing to a user outside that scope (for example the handler of a workflow task in another tenant) is returned as null.

A user whose tenant cannot be resolved at login gets the tenant id 0 in its JWT, which no tenant has, so tenant-scoped permissions match nothing for that user.

### Visibility of owners and rules
For the roles modeller, recertifier and reporter, the API limits owner data and rule data as follows:
- Owners and their recertifications, responsibles, rule assignments and networks are visible if the owner belongs to the user's tenant or has no tenant.
- Recertifications and owner changes can be written only for the owners in the JWT claims x-hasura-editable-owners (modeller) or x-hasura-recertifiable-owners (recertifier).
- The rules of an owner, and the resolved objects of a rule, are returned only for the user's own owners and only for rules that are relevant for the user's tenant. The roles admin, auditor and reporter-viewall see all of them.
- Rule metadata and rulebases are limited to the visible managements.
- A recertification report generated through the REST API is limited to the caller's owners, whatever owners the request names.

These limits do not apply to the following data, so it stays visible across owners and tenants:
- Modelling data (applications, interfaces, app roles, service groups): interfaces are published to be used by other applications.
- The network objects, services and users of a visible management, also those that only rules of other tenants use.
- The change history of workflow objects, for the workflow roles.

Queries are not limited in their number of rows, and aggregations are allowed, because reports read large result sets in chunks. Use the role reporter-viewall only for users who may see all data.

## LDAP - remote vs. local
- When using only the local LDAP server, the user <--> role matching is implemented with LDAP groups managed via the web user interface.
- When using a remote LDAP server, the user <--> role matching is done on the local ldap.

### Adding users

#### When creating a new user locally
The user does not get any role assignments to avoid any unwanted access rights.

#### When adding a new user or tenant from a remote LDAP server

Initially the user or tenant group does not get any role assignments to avoid any unwanted access rights.
An admin needs to manually assign role(s) to the user.

## Default users
- There is no fixed default password. On each system an "admin" user, belonging to tenant0, is created with full access to everything. This user gets assigned the role "administrator".
- A new installation generates a random password for "admin" and stores it in `/usr/local/fworch/etc/secrets/ui_admin_pwd` (readable by the fworch user only); the installer prints this path at the end. The password needs to be changed when logging in for the first time.
- Only installations with `-e testkeys=yes` use a fixed, publicly known admin password (`ui_admin_testonly_password` in `inventory/group_vars/all.yml`). Use them only in isolated development or test environments.
- Demo data is created only with `-e testkeys=yes` or `-e add_demo_data=yes`. It adds sample users such as "user1_demo" and "user2_demo" with fixed, publicly known passwords (`sample_user1_pw`, `sample_user2_pw` in `inventory/group_vars/middlewareserver.yml`), so it must not be used in production either.
- The integration tests create their own temporary test users with random passwords.
