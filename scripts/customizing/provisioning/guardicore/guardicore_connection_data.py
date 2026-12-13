"""Read the FWO modelling connections the Guardicore rule provisioning creates rules for, and their services."""

from __future__ import annotations

import json
from typing import TYPE_CHECKING, Any, cast

if TYPE_CHECKING:
    from scripts.customizing.provisioning.guardicore.guardicore_lib import JsonDict, JsonList

PROTO_ID_ICMP: int = 1
PROTO_ID_TCP: int = 6
PROTO_ID_UDP: int = 17


# the active connections with their owners, sides and services; __APPIDS_DECL__ and __OWNER_CLAUSE__ filter by app
CONNECTIONS_QUERY_TEMPLATE: str = """
query getConnectionsForGuardicore__APPIDS_DECL__ {
  modelling_connection(
    where: {
      removed: { _eq: false },
      is_interface: { _eq: false },
      __OWNER_CLAUSE__
    },
    order_by: {id: asc}
  ) {
    id
    name
    is_published
    requested_on_fw
    owner {
      name
      app_id_external
    }
    source_approles: nwgroup_connections(
      where: {
        connection_field: { _eq: 1 },
        nwgroup: { group_type: { _eq: 20 }, is_deleted: { _eq: false } }
      }
    ) {
      nwgroup {
        id
        name
        id_string
        owner {
          name
          app_id_external
        }
      }
    }
    source_areas: nwgroup_connections(
      where: {
        connection_field: { _eq: 1 },
        nwgroup: { group_type: { _eq: 23 }, is_deleted: { _eq: false } }
      }
    ) {
      nwgroup {
        id
        name
        id_string
        owner {
          name
          app_id_external
        }
      }
    }
    destination_approles: nwgroup_connections(
      where: {
        connection_field: { _eq: 2 },
        nwgroup: { group_type: { _eq: 20 }, is_deleted: { _eq: false } }
      }
    ) {
      nwgroup {
        id
        name
        id_string
        owner {
          name
          app_id_external
        }
      }
    }
    destination_areas: nwgroup_connections(
      where: {
        connection_field: { _eq: 2 },
        nwgroup: { group_type: { _eq: 23 }, is_deleted: { _eq: false } }
      }
    ) {
      nwgroup {
        id
        name
        id_string
        owner {
          name
          app_id_external
        }
      }
    }
    used_interface: connection {
      removed
      conn_prop
      source_approles: nwgroup_connections(
        where: {
          connection_field: { _eq: 1 },
          nwgroup: { group_type: { _eq: 20 }, is_deleted: { _eq: false } }
        }
      ) {
        nwgroup {
          id
          name
          id_string
          owner {
            name
            app_id_external
          }
        }
      }
      source_areas: nwgroup_connections(
        where: {
          connection_field: { _eq: 1 },
          nwgroup: { group_type: { _eq: 23 }, is_deleted: { _eq: false } }
        }
      ) {
        nwgroup {
          id
          name
          id_string
          owner {
            name
            app_id_external
          }
        }
      }
      destination_approles: nwgroup_connections(
        where: {
          connection_field: { _eq: 2 },
          nwgroup: { group_type: { _eq: 20 }, is_deleted: { _eq: false } }
        }
      ) {
        nwgroup {
          id
          name
          id_string
          owner {
            name
            app_id_external
          }
        }
      }
      destination_areas: nwgroup_connections(
        where: {
          connection_field: { _eq: 2 },
          nwgroup: { group_type: { _eq: 23 }, is_deleted: { _eq: false } }
        }
      ) {
        nwgroup {
          id
          name
          id_string
          owner {
            name
            app_id_external
          }
        }
      }
      services: service_connections {
        service {
          id
          name
          proto_id
          port
          port_end
          protocol: stm_ip_proto {
            id: ip_proto_id
            name: ip_proto_name
          }
        }
      }
      service_groups: service_group_connections {
        service_group {
          services: service_service_groups {
            service {
              id
              name
              proto_id
              port
              port_end
              protocol: stm_ip_proto {
                id: ip_proto_id
                name: ip_proto_name
              }
            }
          }
        }
      }
    }
    services: service_connections {
      service {
        id
        name
        proto_id
        port
        port_end
        protocol: stm_ip_proto {
          id: ip_proto_id
          name: ip_proto_name
        }
      }
    }
    service_groups: service_group_connections {
      service_group {
        services: service_service_groups {
          service {
            id
            name
            proto_id
            port
            port_end
            protocol: stm_ip_proto {
              id: ip_proto_id
              name: ip_proto_name
            }
          }
        }
      }
    }
  }
}
""".strip()

# conn_prop key FWO sets on an interface that its owner has decommissioned (ConState.Decommissioned)
CONN_PROP_DECOMMISSIONED: str = "Decommissioned"


def is_decommissioned(conn_prop: object) -> bool:
    """Return whether a conn_prop value (a JSON object of state names) marks the connection as decommissioned."""
    if not isinstance(conn_prop, str) or not conn_prop.strip():
        return False
    try:
        props: object = json.loads(conn_prop)
    except ValueError:
        return False
    return isinstance(props, dict) and CONN_PROP_DECOMMISSIONED in props


def get_provisioning_skip_reason(connection: JsonDict, include_unrequested: bool) -> str | None:
    """
    Return why a connection must not become a Guardicore rule, or None if it may.

    Like on the firewalls, only connections that were requested through the FWO workflow are provisioned,
    unless include_unrequested is set. A connection that uses an interface which was removed or
    decommissioned is never provisioned, because it would keep the access the interface no longer grants.
    """
    if not include_unrequested and not connection.get("requested_on_fw"):
        return "connection was not requested on the firewalls yet (use --include-unrequested to provision it)"
    used_interface: object = connection.get("used_interface")
    if isinstance(used_interface, dict):
        interface: JsonDict = cast("JsonDict", used_interface)
        if interface.get("removed"):
            return "the used interface was removed"
        if is_decommissioned(interface.get("conn_prop")):
            return "the used interface is decommissioned"
    return None


def build_graphql_query(filter_by_app_ids: bool) -> str:
    owner_clause = "owner: { app_id_external: { _in: $appIds } }," if filter_by_app_ids else ""
    app_ids_decl = "($appIds: [String!]!)" if filter_by_app_ids else ""
    single_line_query = " ".join(CONNECTIONS_QUERY_TEMPLATE.splitlines())
    return single_line_query.replace("__APPIDS_DECL__", app_ids_decl).replace("__OWNER_CLAUSE__", owner_clause)


def build_graphql_variables(app_ids: list[str] | None) -> JsonDict:
    if app_ids is None:
        return {}
    return {"appIds": app_ids}


def normalize_protocol_name(protocol_name: str | None) -> str | None:
    if not protocol_name:
        return None
    normalized = protocol_name.upper()
    if normalized in {"TCP", "UDP", "ICMP", "SCTP", "GRE", "ESP", "AH"}:
        return normalized
    if normalized == "IP":
        return None
    return normalized


def protocol_from_proto_id(proto_id: int | None) -> str | None:
    if proto_id == PROTO_ID_TCP:
        return "TCP"
    if proto_id == PROTO_ID_UDP:
        return "UDP"
    if proto_id == PROTO_ID_ICMP:
        return "ICMP"
    return None


def parse_protocol_id(value: Any) -> int | None:
    if isinstance(value, int):
        return value
    if isinstance(value, str) and value.isdigit():
        return int(value)
    return None


def get_service_protocol(service: JsonDict, default_protocol: str) -> str:
    protocol_object = service.get("protocol")
    protocol_name: str | None = None
    protocol_id: int | None = None
    if isinstance(protocol_object, dict):
        protocol_dict = cast("JsonDict", protocol_object)
        protocol_raw_name = protocol_dict.get("name")
        if isinstance(protocol_raw_name, str):
            protocol_name = protocol_raw_name
        protocol_id = parse_protocol_id(protocol_dict.get("id"))

    normalized = normalize_protocol_name(protocol_name)
    if normalized:
        return normalized

    service_proto_id = parse_protocol_id(service.get("proto_id"))
    if service_proto_id is not None:
        from_proto_id = protocol_from_proto_id(service_proto_id)
        if from_proto_id:
            return from_proto_id

    if protocol_id is not None:
        from_proto_id = protocol_from_proto_id(protocol_id)
        if from_proto_id:
            return from_proto_id

    return default_protocol.upper()


def extract_service_dicts(service_wrappers: Any) -> list[JsonDict]:
    if not isinstance(service_wrappers, list):
        return []
    extracted_services: list[JsonDict] = []
    for wrapper in cast("JsonList", service_wrappers):
        if not isinstance(wrapper, dict):
            continue
        service = cast("JsonDict", wrapper).get("service")
        if isinstance(service, dict):
            extracted_services.append(cast("JsonDict", service))
    return extracted_services


def extract_service_group_services(service_groups: Any) -> list[JsonDict]:
    if not isinstance(service_groups, list):
        return []
    extracted_services: list[JsonDict] = []
    for service_group_wrapper in cast("JsonList", service_groups):
        if not isinstance(service_group_wrapper, dict):
            continue
        service_group = cast("JsonDict", service_group_wrapper).get("service_group")
        if not isinstance(service_group, dict):
            continue
        extracted_services.extend(extract_service_dicts(cast("JsonDict", service_group).get("services", [])))
    return extracted_services


def extract_services_from_container(container: JsonDict) -> list[JsonDict]:
    services = extract_service_dicts(container.get("services", []))
    services.extend(extract_service_group_services(container.get("service_groups", [])))
    return services


def extract_services(connection: JsonDict) -> list[JsonDict]:
    services = extract_services_from_container(connection)
    if services:
        return services
    used_interface = connection.get("used_interface")
    if not isinstance(used_interface, dict):
        return []
    return extract_services_from_container(cast("JsonDict", used_interface))


def extend_group_items(groups: list[JsonDict], container: JsonDict, field_names: list[str]) -> None:
    for field_name in field_names:
        groups_raw = container.get(field_name)
        if not isinstance(groups_raw, list):
            continue
        groups_list = cast("JsonList", groups_raw)
        groups.extend(cast("JsonDict", item) for item in groups_list if isinstance(item, dict))


def extract_connection_policy_groups(connection: JsonDict, side: str) -> list[JsonDict]:
    group_fields = [f"{side}_approles", f"{side}_areas"]
    groups: list[JsonDict] = []
    extend_group_items(groups, connection, group_fields)
    if groups:
        return groups

    used_interface = connection.get("used_interface")
    if not isinstance(used_interface, dict):
        return []
    extend_group_items(groups, cast("JsonDict", used_interface), group_fields)
    return groups


def extract_protocol_name_from_service(service: JsonDict) -> str | None:
    protocol_object = service.get("protocol")
    if not isinstance(protocol_object, dict):
        return None
    protocol_raw_name = cast("JsonDict", protocol_object).get("name")
    return protocol_raw_name if isinstance(protocol_raw_name, str) else None


def update_service_ports(
    ports: set[int],
    port_ranges: set[tuple[int, int]],
    service: JsonDict,
) -> None:
    port = service.get("port")
    port_end = service.get("port_end")
    if not isinstance(port, int) or port <= 0:
        return
    if isinstance(port_end, int) and port_end > port:
        port_ranges.add((port, port_end))
        return
    ports.add(port)


def collect_ports_and_protocols(
    services: list[JsonDict],
    default_protocol: str,
) -> tuple[list[int], list[dict[str, int]], list[str]]:
    ports: set[int] = set()
    port_ranges: set[tuple[int, int]] = set()
    protocols: set[str] = set()

    for service in services:
        protocol = normalize_protocol_name(extract_protocol_name_from_service(service))
        if protocol:
            protocols.add(protocol)
        update_service_ports(ports, port_ranges, service)

    if not protocols:
        protocols.add(default_protocol.upper())

    sorted_ports = sorted(ports)
    sorted_ranges = [{"start": start, "end": end} for (start, end) in sorted(port_ranges)]
    sorted_protocols = sorted(protocols)
    return sorted_ports, sorted_ranges, sorted_protocols


def collect_ports_and_protocols_by_protocol(
    services: list[JsonDict],
    default_protocol: str,
) -> dict[str, tuple[list[int], list[dict[str, int]]]]:
    grouped_ports: dict[str, set[int]] = {}
    grouped_ranges: dict[str, set[tuple[int, int]]] = {}

    for service in services:
        protocol = get_service_protocol(service, default_protocol)

        grouped_ports.setdefault(protocol, set())
        grouped_ranges.setdefault(protocol, set())

        port = service.get("port")
        port_end = service.get("port_end")
        if isinstance(port, int) and port > 0:
            if isinstance(port_end, int) and port_end > port:
                grouped_ranges[protocol].add((port, port_end))
            else:
                grouped_ports[protocol].add(port)

    if not grouped_ports and not grouped_ranges:
        protocol = default_protocol.upper()
        grouped_ports[protocol] = set()
        grouped_ranges[protocol] = set()

    result: dict[str, tuple[list[int], list[dict[str, int]]]] = {}
    for protocol in sorted(set(grouped_ports.keys()) | set(grouped_ranges.keys())):
        protocol_ports = sorted(grouped_ports.get(protocol, set()))
        protocol_ranges = [{"start": start, "end": end} for (start, end) in sorted(grouped_ranges.get(protocol, set()))]
        result[protocol] = (protocol_ports, protocol_ranges)
    return result
