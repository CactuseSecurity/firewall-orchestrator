# Authentication and Authorization in Firewall Orchestrator

Users can either be stored in the local LDAP server that comes with the Firewall Orchestrator or you may use one or more external LDAP servers (recommended).


## Implementation
In Firewall Orchestrator all permissions are tied to roles which are enforced solely in the API layer. 
Therefore we can ensure the same access security via API access as whithin the product itself.

Also have a look at
- the [role based access control model](rbac.md)
- how to [define roles & permissions in hasura](https://hasura.io/docs/1.0/graphql/manual/auth/authorization/index.html)
  - For an example see <https://dev.to/lineup-ninja/modelling-teams-and-user-security-with-hasura-204i>
  - see [hasura doc on auth](https://hasura.io/docs/1.0/graphql/manual/auth/authorization/roles-variables.html)

![Auth process overview](fworch-auth-process.png)

## Roles

The latest and most detailed role based acccess model can always be found in the help pages of Firewall Orchestrator itself.

There is also multi-tenancy support which you can use to implement per-tenant permissions for defined firewall gateways.

See <rbac.md>

## Login name

Users log in with their account name: `sAMAccountName` for an Active Directory connection, `uid` for an OpenLDAP
connection, and for a connection of the default type the `sAMAccountName` of an entry that has one, otherwise its
`uid`. The middleware looks up exactly one entry with
an exact match on this attribute and checks the password only for that entry. Other names of the same account, such
as the `cn`, the `userPrincipalName`, the mail address or a further value of a multi-valued `uid`, are not accepted
(since 9.7.1). Login names containing LDAP filter characters (`*`, `\`, `(`, `)` or NUL) are rejected without any
directory access.

Logins with the `userPrincipalName` or the mail address are not supported on purpose. Unlike the account name, these
attributes are not guaranteed to be unique within a directory and across the connected directories, and a login
that matched several entries could select another account than the one the user intended. Users who logged in with
one of these names before 9.7.1 have to use their account name. The LDAP type of a connection (settings, LDAP
connections) determines which attribute is the account name.

## Several LDAP connections

A distinguished name (dn) is unique only inside one directory, but roles and groups (`uniqueMember`), owner
responsibles, workflow visibility groups and workflow assignments refer to users and groups by their bare dn. Since
9.7.2 (GHSA-695m-f6mv-9g72) every dn therefore belongs to exactly one LDAP connection:

- An active connection owns the subtrees below its paths: user, role and group search paths and the group write
  path. If paths of two active connections are nested (e.g. the forest root and a child domain), the more specific
  path wins; a dn below the same path of two active connections belongs to neither.
- The paths of an active connection must not equal a path of another active connection. Saving such a
  connection is refused (UI message `E5273`, REST `400`). Replicas of one directory are therefore not configured as
  separate connections but as servers of one connection (see below). Existing connections sharing a path are reported
  as a warning by the upgrade to 9.7.2 and at every start of the middleware; users below a shared path can no longer
  log in until the paths are distinct (Settings - LDAP Connections).
- A user entry or a group whose dn lies outside the paths of the directory that returned it is ignored, so a
  directory cannot claim a dn of another directory.
- The workflow compares the requester and the handler of a ticket by the local user id, and resolves the group
  memberships of a caller in the directory of the caller's local user.
- User administration (`api/User`: change, change password, reset password, delete) always acts on the directory of
  the local user; an `LdapId` of another connection is rejected. A user can only be added to one writable connection
  (`LdapId` is required when several connections are writable), and its dn has to lie within the paths of that
  connection. A group search (`api/Group/Get`) covers exactly the connection given by `LdapId`.

## Several servers of one directory

A connection lists up to 10 servers (names or ip addresses, `ldap_server` is an array since 9.7.2) of one directory,
e.g. replicas for availability. They share the port and all other settings of the connection. The middleware tries
them in the given order and keeps using the server that answered last, so a failed server delays only the first
directory operation after its failure. "Test connection" checks every server. In the UI the servers are entered
separated by commas; via REST they are sent as the list `Addresses`.

Before 9.7.2 replicas could only be configured as separate connections with the same paths. Such connections now
overlap: the upgrade and the middleware log a warning, and their users cannot log in until the servers are combined
into one connection and the other connections are deactivated or deleted. Each of the old connections has its own
local users (keyed by connection and dn), so keep the connection whose local users should be kept.

## Binding local users to directory entries

A dn can be handed to another person, e.g. when an account is deleted and a later one gets the same name. Since 9.7.2
a local user is therefore bound to the immutable object id of its directory entry (`uiuser.directory_object_id`),
read from the first of these attributes that the entry has: `objectGUID` (Active Directory), `entryUUID` (OpenLDAP,
including the internal LDAP, and newer 389 Directory Server), `nsUniqueId` (389 / Red Hat Directory Server),
`ipaUniqueID` (FreeIPA) or `GUID` (eDirectory).

- A local user is bound at its first login with password after the upgrade. A token refresh or a rebuild without
  password (scheduled reports, delegated tokens) cannot tell whether the dn still names the same person and does not
  bind. The upgrade to 9.7.2 therefore ends the sessions (refresh tokens) of all local users that are not bound yet.
- When the entry of a bound local user is renamed or moved, the local user follows it to the new dn. This includes a
  change of only the case or escaping of the dn (e.g. `uid=mueller` to `uid=Mueller`).
- When the dn of a bound local user names another entry, or an entry without object id, login, token refresh,
  scheduled reports and delegated tokens for it are refused with `A0008`, and all sessions of the local user are
  ended. The audit log names the local user. If the dn belongs to a new person, delete the old local user
  (Settings - Users); the new person then gets a new local user at the next login. Deleting a bound local user only
  deletes its directory entry (in a writable directory) while the dn still names its own object; the entry of the new
  person is kept and only the old local user is deleted. If it is still the same person
  (e.g. an account restored with a new object id), clear `uiuser.directory_object_id` of the local user instead; the
  next login with password binds it again.
- Directories that provide none of these attributes keep the binding by connection and dn only.

## Session revocation

A session consists of a short-lived access token (JWT, `accessTokenLifetime`, default 1 hour) and a refresh token
(`refreshTokenLifetime`, default 1 day). Every refresh rebuilds the user's roles, tenant and ownerships from the
directories. Refreshing does not extend a session beyond `sessionMaxLifetime` (default 1 day, never shorter than
`refreshTokenLifetime`), counted from the login: each refresh token carries the login time of its session
(`refresh_token.session_started_at`), no token of a pair outlives the session end, and a refresh after it is refused
and revokes the token, so the user has to log in again. Tokens issued before 10.2.1 count from their own creation.
Both values are set in Settings - Defaults. When an administrator reduces the permissions of a user, or a password is changed or reset, the sessions
of the affected local users are ended at once instead of when their access tokens expire:

| Change | Ended sessions |
|---|---|
| Delete a user (`DELETE api/User`, or delete the local user only) | the user's (its refresh tokens are deleted with it) |
| Remove a user from all groups and roles (`DELETE api/User/AllGroupsAndRoles`) | the user's |
| Remove a user or group from a role (`DELETE api/Role/User`) | the user's, or those of all members of the group including nested groups |
| Remove a user or group from a group (`DELETE api/Group/User`) | the user's, or those of all members of the removed group |
| Delete a group (`DELETE api/Group`) | those of all members of the group |
| Change a password (`PATCH api/User/EditPassword`) | the user's; if users change their own password, the session named by `currentRefreshToken` stays live (the UI sends its own) |
| Reset a password (`PATCH api/User/ResetPassword`) | the user's |

Ending a session revokes all refresh tokens of the user, which is written to the audit log ("Session Revocation").

Each refresh consumes its refresh token and marks it as rotated (`refresh_token.rotated_at`). If a rotated token is
presented again more than 60 seconds after its rotation, it was copied or stolen, or the client is broken: the refresh
is refused and all live refresh tokens of that session (same user and login time) are revoked, which is written to the
audit log. Within the 60 seconds the refresh is only refused, as concurrent refreshes of one client present the same
token.

The UI keeps the token pair of a session encrypted in the browser's session storage, so that a page reload does not
need a new login. The encryption is bound to a random secret in the HttpOnly cookie `fwo_session_binding`, which page
scripts cannot read: a copy of the stored data is useless in another browser.
Every UI session asks the middleware every 30 seconds whether its refresh token is still live
(`POST api/AuthenticationToken/CheckSession`), and right away when the change was made in the UI on the same UI
server. A session that has ended is sent to the login page; the user logs in again and gets the reduced permissions,
or cannot log in any more.

A refresh also reads the account state of the user's directory entry. If the directory marks the account as
disabled (Active Directory `userAccountControl` flag ACCOUNTDISABLE), locked by an administrator (OpenLDAP
`pwdAccountLockedTime` of `000001010000Z`, 389 Directory Server `nsAccountLock: true`) or expired (Active Directory
`accountExpires`, OpenLDAP `pwdEndTime`), the refresh is refused and all sessions of the user are ended. The same check
refuses a delegated token for such a user. A lockout after failed password attempts does not end the sessions: it ends
on its own, and anyone who knows the user name can cause it.

The middleware cannot withdraw an access token that it has already issued. Until it expires, such a token still
works for direct calls to the GraphQL API and the middleware REST API. Keep `accessTokenLifetime` short if this
matters. Changes made directly in an external directory are not noticed: they take effect at the next token refresh
or login.

## Login limits

Every login with credentials makes the middleware search and bind in the active LDAP connections. To keep
unauthenticated requests from turning into a flood of directory operations, the login endpoints
(`AuthenticationToken/GetTokenPair`, `Get`, `GetTokenPairForUser`, `GetForUser`) are limited as follows:

| Limit | Default | Answer when exceeded |
|---|---|---|
| Credentialed login attempts per client address and minute | 30 | `429` with `A0006` and `Retry-After` |
| Failed logins per user name and client and minute (for UI logins the browser address; running attempts count as possible failures) | 10 | `429` with `A0006` and `Retry-After` |
| Failed logins per user name and minute from all clients together | 10 × the limit above | `429` with `A0006` and `Retry-After` |
| Active LDAP connections one login may be tried against | 16 | `503` with `A0007` (logged as error) |
| Logins waiting for LDAP at the same time | 32 | `429` with `A0006` |
| LDAP operations running at the same time (user searches, password checks, group and role lookups of all logins) | 4 | queued until a slot is free |
| Time for all directory work of one login | 10 s | `503` with `A0007` |

Anonymous token requests (no user name or password) cause no LDAP work and are not limited by the login limits, but by
the per-client limit of the token endpoints described below. When a login runs out
of time or its HTTP request is cancelled, the middleware closes the login's LDAP connections, and every directory
operation of a login waits at most 10 s for an answer (the LDAP library does not stop a waiting operation otherwise).
So a directory that does not answer cannot keep the LDAP slots occupied for longer than that. A directory that needs
more than 10 s for a login cannot be used for logins.
Token refreshes are not counted by the login limits, as they require a valid refresh token, but share the deadline; a
refresh that runs out of time answers `503` without consuming the token.

The token endpoints that are called without a user token (`GetTokenPair`, `Get`, `GetTokenPairForUser`, `GetForUser`,
`Refresh` and `Revoke`) are also limited per client address: each address may send at most
`rate_limit_anonymous_requests_per_minute` requests (default 120) within any minute. The middleware host itself and the
UI hosts (`login_trusted_client_hosts`) are not limited by this, as they act for many users. The request bodies of all
`AuthenticationToken` endpoints are limited to 16 KiB (`413` above). User names and passwords longer than 1024
characters and refresh tokens longer than 88 characters are refused with `400` before any directory or database work.

The address of the calling host is the one the local Apache reverse proxy appends to `X-Forwarded-For`. The
middleware host itself and the UI hosts (`login_trusted_client_hosts`) are trusted callers:

- Their own address is exempt from the per-client limit.
- They may report the client they log in for in `options.clientAddress` of `GetTokenPair` (and of the deprecated
  `Get`). The login is then limited and logged with that address. The UI reports the address of the browser, which
  it reads from the `X-Forwarded-For` entry appended by its own Apache reverse proxy.

Logins through the UI are therefore limited per browser address, like direct logins, and no longer share the
exemption of the UI server. Users who reach the UI through one shared address (NAT, terminal server) share the limit
of that address; raise `login_client_attempts_per_minute` if 30 logins per minute are not enough for them. If
another reverse proxy runs in front of the UI's Apache (e.g. with `ui_comm_mode=allow_http`), every UI user arrives
with the address of that proxy: add it to `login_trusted_client_hosts` to exempt it from the per-client limit.

`options.clientAddress` has to be exactly one IPv4 or IPv6 address in canonical notation, without port, brackets or
scope id. Any other value is answered with `400` for every caller. A valid value from a caller that is not trusted
is ignored and the address of the caller is used, so that a client cannot choose the address it is limited and
logged with. This also applies to a UI on another host that is missing in `login_trusted_client_hosts`: its logins
are limited and logged with the address of the UI host. Anyone who can send requests from a trusted host can report
any client address, so keep the access to these hosts restricted.

The per-user failure limit (`login_user_failures_per_minute`) is counted per user name and client, for logins
through the UI per user name and browser address. Repeated wrong passwords for a user from one browser therefore
block further attempts for that user from that address only, for up to a minute; the user can still log in from
another address. All clients together may fail ten times as often for one user name (100 per minute by default):
this bounds a trusted caller that reports a new client address with every attempt. A flood of wrong passwords from
many addresses can still reach this total and block the user for up to a minute.

The limits that apply to all logins together (logins waiting for LDAP, LDAP operations at the same time) can still
be reached by many logins with arbitrary user names from many addresses. Other users then get `429` or `503` until
the flood stops; the directories themselves are not overloaded.

### Client address in the logs

Apache runs as reverse proxy in front of the UI and the middleware, so both would only see `127.0.0.1` as the source
of a request. They therefore take the address of the client from the `X-Forwarded-For` entry Apache appends. Only
that last entry is used and only from the local proxy, so an address a client sends in the header itself is ignored.

- The UI logs the address of the browser with successful and failed logins, logouts and sessions it ends because
  they were revoked (`from client address ...`). The address is read when the page is requested and kept for the
  session; it is logged as `unknown` if it could not be determined.
- The middleware logs the address with issued tokens, failed logins and logins refused by the login limits
  (`from client ...`). For logins through the UI this is the address of the browser as reported by the UI.

The limits can be changed in `/etc/fworch/fworch.json`; the middleware reads them at startup:

```json
{
  "login_max_directories": 16,
  "login_client_attempts_per_minute": 30,
  "login_user_failures_per_minute": 10,
  "login_trusted_client_hosts": ["ui-srv", "192.168.121.2"]
}
```

`login_trusted_client_hosts` is written by the installer from the `frontends` inventory group (inventory names
and `ansible_host` values). It is refreshed on every upgrade, so set the inventory variable
`login_trusted_client_hosts` instead of editing the file if you need other hosts. Host names that cannot be
resolved at startup are logged as a warning and not exempt. The inventory variable may be a list, a comma separated
string (`-e login_trusted_client_hosts=ui1,ui2`) or a JSON list given as a string
(`-e 'login_trusted_client_hosts=["ui1","ui2"]'`).

The middleware also reads hand-edited values: the numbers may be given as strings (`"16"`) and
`login_trusted_client_hosts` as a comma separated string. A value of another type is ignored with a warning in the
log, and the default applies.

## API request limits

Every request to the middleware REST API with a user token counts against a budget of that user (identified by
the `x-hasura-uuid` claim): by default 600 requests per minute, with bursts of up to one minute's budget. The budget
is refilled at least every 10 seconds (below 60 per minute: one request every 60 / value seconds); a configured value
that cannot be refilled exactly within such a period is rounded by at most 3 requests per minute. Endpoints
whose single requests are expensive (`getFlowComplianceState`, `getIpDataForOwners`, `getAvailableInterfacesForApp`,
`getAppRolesPerApp`, `getNetworkAreas`, the Flow catalog lists
`getAddressObjects`, `getAddressGroups`, `getServiceObjects`, `getServiceGroups`, `getTimeObjects`, and
`getImplTaskTargets`, `getAuditProofCriticalChanges`, `Workflow/RequestTaskCompliance`, `Rule/GetRulesByFilter`, `Rule/GetRuleLastHits`, `owners/get`,
`Compliance/designatedZoneMatrix/zones`, `Compliance/designatedZoneMatrix/resolveAddressZones`, the device specific settings export, import and snapshot endpoints
(`GET DeviceSpecificSettings`, `DeviceSpecificSettings/Import`, `DeviceSpecificSettings/Snapshots`, `Snapshots/List`,
`GET DeviceSpecificSettings/Snapshots/{id}`), the workflow configuration list, export and import (`WorkflowConfiguration/List`,
`WorkflowConfiguration/Export`, `WorkflowConfiguration/Import`) and the user, tenant and LDAP lists `GET User`, `User/Get`, `GET Tenant`,
`GET Group`, `Group/Get`, `Group/Members`, `Group/Memberships`, `Group/Resolve`) additionally run at most 2 requests
of one user at the same time; up to 4 further requests wait, the rest are rejected. Their request bodies are limited
to 1 MiB (`413` above). Rejected requests get `429` with `Retry-After: 60`.

Service identities (`importer`, `middleware-server`), anonymous login tokens and unauthenticated requests are not
counted here; logins and the other token endpoints are limited per client as described above.

The limits can be changed in `/etc/fworch/fworch.json`; the middleware reads them at startup, and values of a wrong
type are ignored like the login limits:

```json
{
  "rate_limit_requests_per_minute": 600,
  "rate_limit_concurrent_expensive_requests": 2,
  "rate_limit_anonymous_requests_per_minute": 120
}
```

Every REST endpoint returning a list returns one page per request. The maximum page size, which is also the
default when no limit is sent, is the setting "Max objects per REST API response page" (`maxRestResponseObjectLimit`,
Settings - Defaults, default 10000, at least 100, at most 100000). The middleware reads it at request time, so a change applies
without restart. Page with `limit` and `offset` until the response header `X-Has-More` is `false`; a `limit`
outside 1 to the maximum or a negative `offset` is answered with `400`. Where the keys are sent and how the items
are ordered:

| Endpoint | Paging keys | Order |
|---|---|---|
| `flow/getAddressObjects`, `getAddressGroups`, `getServiceObjects`, `getServiceGroups`, `getTimeObjects` | root `limit`, `offset` | name, id |
| `modelling/getIpDataForOwners` | `options.limit`, `options.offset` | name, external app id, id |
| `modelling/getAvailableInterfacesForApp`, `getAppRolesPerApp`, `getNetworkAreas` | `options.limit`, `options.offset` | name, id |
| `workflow/getImplTaskTargets` | `options.limit`, `options.offset` | visible targets by name, then id |
| `workflow/getAuditProofCriticalChanges` | `options.limit`, `options.offset` | newest first |
| `Workflow/RequestTaskCompliance` | `options.limit`, `options.offset` | task id |
| `Rule/GetRulesByFilter` | `options.limit`, `options.offset` | rule id |
| `Rule/GetRuleLastHits` | `options.limit`, `options.offset` | rule metadata id |
| `owners/get` | root `limit`, `offset` | name, id |
| `User/Get`, `Group/Get`, `Group/Members`, `Group/Memberships`, `Group/Resolve` | root `limit`, `offset` | dn |
| `GET User`, `GET Tenant` | query parameters `limit`, `offset` | id |
| `GET Group` | query parameters `limit`, `offset` | dn |
| `GET Compliance/designatedZoneMatrix/zones` | query parameters `limit`, `offset` | zone id |
| `Compliance/designatedZoneMatrix/resolveAddressZones` | `options.limit`, `options.offset` | address index, zone name, zone id |
| `DeviceSpecificSettings/Snapshots/List` | `options.limit`, `options.offset` | newest first, then id descending |
| `WorkflowConfiguration/List` | `options.limit`, `options.offset` | name, id |

The page size counts only the listed items. Objects nested in an item are not paged but returned complete: the
members of the groups in `flow/getAddressGroups` and `getServiceGroups`, the network and service objects of the
interfaces in `modelling/getAvailableInterfacesForApp`, the app servers in `getAppRolesPerApp` and the subnets in
`getNetworkAreas`. A page of these endpoints can therefore be much larger than the same number of plain objects;
clients send a smaller `limit` if needed, and the setting lowers the maximum for all endpoints.

Callers that receive fewer items than the maximum see no difference. The UI reads every page of the user, tenant
and LDAP group lists it uses, at most 1000 pages per list; a list with further pages after that is reported as an
error instead of being shown incomplete. The LDAP lists are read completely from the directory for every page and
cut in the middleware. `getFlowComplianceState` accepts at most 100 entries in each of `source`,
`destination` and `service`, and at most 100 `policies`.

### AI servers

The MCP server (`roles/ai`, installed with `install_ai_server`) runs on the middleware host as its own service.
AI clients connect to `https://<middleware host>:8888/mcp`, the Apache endpoint of the middleware, and send the
access token returned by `POST /api/AuthenticationToken/GetTokenPair` as `Authorization: Bearer <token>`.
It accepts only tokens of users holding at least one role other than `anonymous` and the
technical roles (`middleware-server`, `importer`, `dbbackup`, `ai-harness`); other tokens get `403`. It reads the two settings
above at startup as well, but counts on its own, separately from the middleware: every request of a user
(identified by the `x-hasura-uuid` claim, otherwise by the user name) counts against at most
`rate_limit_requests_per_minute` requests within any minute (the window moves on in steps of 10 seconds), and at
most `rate_limit_concurrent_expensive_requests` requests of one user run at the same time; up to 4 further requests
wait, the rest are rejected. Refused requests (`401`, `403`) do not count. Request bodies are limited to 1 MiB
(`413` above), and rejected requests get `429` with `Retry-After: 60`.

The AI harness (`roles/ai`, installed with the MCP server) offers an AI agent on the MCP tools at
`https://<middleware host>:8888/agui`. It accepts the same tokens as the MCP server and calls the MCP server with the
token of the request, so the agent has exactly the rights of the calling user. Only to read its AI settings (provider, model,
API key; set on the AI settings page of the UI) it logs in as the technical user `ai-harness`, whose role may read
only these config items and the one credential they reference (view `v_ai_provider_credential`). The installer creates
the user with a random password in `/usr/local/fworch/etc/secrets/ai_harness_pwd`.
