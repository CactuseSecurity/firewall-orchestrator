# Network Matrix Import Interface

The matrix import creates or synchronizes a network-zone matrix from
a JSON file. Upload the file under **Settings > Network Topology > Matrix**.
See the complete
[sample network matrix import](sample-network-matrix-import.json).

## Top-Level Object

```json
{
  "name": "Corporate network zones",
  "comment": "Imported from the network source of truth",
  "areas": [
    { /* network zone */ }
  ]
}
```

| Field     | Type     | Required | Description |
|-----------|----------|----------|-------------|
| `name`    | string   | yes      | Name of the matrix. The importer uses this value to find the matrix on later imports. |
| `comment` | string   | no       | Description or source information displayed with the matrix. |
| `areas`   | object[] | yes      | Complete list of network zones in the matrix. |

The matrix name must not be empty. If a matrix with this name already exists,
it can be updated only if it was originally created by an import. The importer
does not overwrite a manually created matrix with the same name.

## Network-Zone Object

Each entry in `areas` defines one network zone and its allowed, directional
communications.

| Field              | Type     | Required | Description |
|--------------------|----------|----------|-------------|
| `name`             | string   | yes      | Human-readable zone name. Must be unique within the matrix. |
| `id_string`        | string   | yes      | Stable technical identifier. Must be unique within the matrix and remain unchanged between imports. |
| `subnets`          | object[] | yes      | Complete list of IP addresses or ranges assigned to the zone. May be empty. |
| `communication_to` | object[] | yes      | Complete list of destination zones to which communication from this zone is allowed. May be empty. |

`communication_to` is directional. Allowing communication from `office` to
`datacenter` does not automatically allow communication from `datacenter` to
`office`. A destination is referenced by its zone `id_string`:

```json
{
  "name": "Office",
  "id_string": "office",
  "subnets": [
    {
      "name": "Office network",
      "ip": "10.10.0.0/16",
      "path_to_root": [
        { "mgmt_name": "cp-mgm-1", "device_name": "fw-access-01" },
        { "mgmt_name": "cp-mgm-1", "device_name": "fw-core-01" }
      ],
      "path_to_internet": [
        { "mgmt_name": "cp-mgm-1", "device_name": "fw-core-01" },
        { "mgmt_name": "router-mgm", "device_name": "border-router-01" }
      ]
    }
  ],
  "communication_to": [
    {
      "id_string": "datacenter"
    }
  ]
}
```

Every `communication_to.id_string` must identify a zone available in the
resulting matrix. Communications not listed for a source zone are restricted.

### Auto-calculated Zones

FWO calculates two special zones itself, each enabled by its own switch under
**Settings > Internet**:

| Reserved `id_string`                      | Contains |
|-------------------------------------------|----------|
| `AUTO_CALCULATED_ZONE_INTERNET`           | All IPv4 ranges neither defined in other zones nor part of the selected internal address ranges. |
| `AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL` | All parts of the selected internal address ranges not defined in other zones. |

The two zones are independent of each other. While a zone is enabled, the document
may contain it once to define its communications, and other zones may reference it
in `communication_to`. Only its `id_string` and `communication_to` are used:
`subnets` must be empty, because FWO calculates the zone's ranges on every import,
and the `name` given in the document is not persisted. If the zone is disabled, a
document that contains or references it is rejected.

```json
{
  "name": "Internet",
  "id_string": "AUTO_CALCULATED_ZONE_INTERNET",
  "subnets": [],
  "communication_to": [
    { "id_string": "dmz" }
  ]
},
{
  "name": "Undefined internal",
  "id_string": "AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL",
  "subnets": [],
  "communication_to": [
    { "id_string": "AUTO_CALCULATED_ZONE_INTERNET" }
  ]
}
```

## Subnet Object

A subnet entry supports a single address, CIDR notation, or an inclusive range.

| Field              | Type     | Required | Description |
|--------------------|----------|----------|-------------|
| `name`             | string   | no       | Optional descriptive name for the address or range. |
| `ip`               | string   | yes      | Single IP address, CIDR network, explicit `start-end` range, or the first address when `ip_end` is used. IPv4 and IPv6 are supported. |
| `ip_end`           | string   | no       | Last address of an inclusive range. Omit it when `ip` contains a single address, CIDR network, or explicit range. |
| `path_to_root`     | object[] | no       | Gateways on path from subnet to predefined root network. Across all subnets these paths must describe one tree. Will be used for Network Zone Tree Path Analysis Algorithm. If omitted algorithm will expect no gateways on path |
| `path_to_internet` | object[] | no       | Gateways on path from subnet to internet as defined in settings. Will be used for Network Zone Tree Path Analysis Algorithm. If omitted algorithm will expect no gateways on path |

Valid examples are:

```json
{ "name": "Host", "ip": "192.0.2.10" }
{ "name": "Network", "ip": "192.0.2.0/24" }
{ "name": "Inline range", "ip": "192.0.2.10-192.0.2.20" }
{ "name": "Range", "ip": "192.0.2.10", "ip_end": "192.0.2.20" }
```

The start and end of a range must use the same IP address family, and the start
must not be greater than the end.

## Path Objects

Both path_to_root and path_to_internet store lists of dicts with management and device name. They are ordered with list position, case sensitive management and device name combination has to be known and unique in database. Duplicate devices per path result in an error. Managements and Devices that are disabled for import may still be used. Managements and Devices that are marked as hidden in GUI are not resolvable and cause the import to fail with an unknown-device error.

| Field         | Type     | Required | Description |
|---------------|----------|----------|-------------|
| `mgmt_name`   | string   | yes      | Name of management of device |
| `device_name` | string   | yes      | Name of device |

## Synchronization Behavior

The JSON document represents the complete desired state of the imported matrix:

- A new matrix is created when no matrix with the supplied `name` exists.
- Existing imported zones are matched by `id_string`; their names and IP ranges
  are updated.
- Existing imported zones omitted from `areas` are deactivated.
- The auto-calculated zones are never deactivated by an import. They are recalculated in place and keep their identity; their communications are synchronized like those of any other zone, so omitting such a zone from `areas` removes its outgoing communications.
- For each source zone, allowed destinations omitted from `communication_to`
  are removed.
- The matrix comment and recorded import-source filename are updated on
  reimport.

Always export the full matrix. Do not use a partial document to update only one
zone or connection.

The import is not transactional. If processing fails after some zones or connections have been saved, those earlier changes can remain in the matrix. Validate the complete document before importing it into a production system.

The following is checked before anything is written: a non-empty matrix name; zone names and `id_string` values unique within the document; the reserved zones `AUTO_CALCULATED_ZONE_INTERNET` and `AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL` only used while enabled in the settings and without subnets; every `communication_to` target naming a zone the document defines or an enabled auto-calculated zone; every device referenced in `path_to_root` or `path_to_internet` being resolvable, unambiguous and listed at most once per path; every gateway in `path_to_root` naming the same successor towards the root across all subnets of the document, and those successors not forming a cycle, so that the paths to root describe one tree — `path_to_internet` is exempt, as several routes to the internet are intended; and every `ip` / `ip_end` being parseable, of one address family and not ending before it starts. Not covered: two ip ranges overlapping within the same zone are rejected by the database while zones are being written, so such a document can leave the matrix partially updated.

## Validation Checklist

- Save the input as a valid `.json` file.
- Set a non-empty matrix `name`.
- Keep every zone `name` and `id_string` unique within the matrix.
- Keep `id_string` values stable across imports.
- Reference only valid destination `id_string` values in `communication_to`.
- Provide valid IPv4 or IPv6 values for every subnet.
- The reserved zones `AUTO_CALCULATED_ZONE_INTERNET` and
  `AUTO_CALCULATED_ZONE_UNDEFINED_INTERNAL` may be defined without subnets and referenced in `communication_to` only while the respective auto-calculation is enabled in the settings.
- In subnet paths every referenced management/device pair must exist case sensitive in database.
- The name pair must be unique.
- No device is twice in one path.
