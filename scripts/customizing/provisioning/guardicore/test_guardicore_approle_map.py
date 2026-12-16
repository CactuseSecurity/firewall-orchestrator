from __future__ import annotations

import sys
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from types import ModuleType


def load_module() -> ModuleType:
    module_path = Path(__file__).with_name("guardicore_approle_map.py")
    spec = spec_from_file_location("guardicore_approle_map", module_path)
    assert spec is not None
    assert spec.loader is not None
    module = module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def test_extract_id_string_from_label_value_parses_trailing_parentheses():
    module = load_module()

    parsed = module.extract_id_string_from_label_value("My App (APP-1) - Role Name (AR-1234)")

    assert parsed == "AR-1234"


def test_extract_nwgroup_name_from_label_value_parses_fwo_style_value():
    module = load_module()

    parsed = module.extract_nwgroup_name_from_label_value("My App (APP-1) - NeMo-All_Nemo_Servers (AR-1234)")

    assert parsed == "NeMo-All_Nemo_Servers"


def test_is_guardicore_policy_label_key_accepts_spacing_and_case_variants():
    module = load_module()

    assert module.is_guardicore_policy_label_key("AppRole")
    assert module.is_guardicore_policy_label_key(" app role ")
    assert module.is_guardicore_policy_label_key("APP_ROLE:")
    assert module.is_guardicore_policy_label_key("NetworkArea")
    assert module.is_guardicore_policy_label_key(" network area ")
    assert not module.is_guardicore_policy_label_key("AppZone")


def test_is_probable_policy_label_accepts_ar_or_na_suffix_when_key_is_not_policy_key():
    module = load_module()

    assert module.is_probable_policy_label("AppZone", "NeMo (APP-5630) - NeMo Entwicklung (AR5005630-006)")
    assert module.is_probable_policy_label("AppZone", "NeMo (APP-5630) - NeMo Entwicklung (NA5005630-006)")
    assert not module.is_probable_policy_label("AppZone", "NeMo (APP-5630) - NeMo Zone (AZ5005630-001)")


def test_label_candidate_and_pagination_helpers():
    module = load_module()
    item = {"id": 1, "key": "AppRole", "value": "App (APP-1) - Role (AR-1)"}
    nested_item = {"label": {"id": "2", "key": "NetworkArea", "value": "Area (NA-1)"}}
    state = module.AppRoleMapBuildState(
        app_role_map={},
        full_value_keys=set(),
        role_name_keys=set(),
        role_id_keys=set(),
        label_ids_seen=set(),
        approle_full_value_counter=module.Counter(),
    )

    assert module.parse_existing_labels({"objects": [item]}) == [item]
    assert module.extract_label_id_key_value_candidates({"id": "", "key": "AppRole", "value": "Role"}) == []
    assert module.extract_label_id_key_value_candidates(nested_item) == [("2", "NetworkArea", "Area (NA-1)")]
    assert module.build_guardicore_label_query_params({}, 5) == {"start_at": 5, "offset": 5}

    module.update_approle_map_state(state, [item, nested_item, {"id": "3", "key": "AppZone", "value": "Zone (AZ-1)"}])

    assert state.app_role_map["AR-1"] == ["1"]
    assert state.app_role_map["NA-1"] == ["2"]
    assert module.extract_page_objects("bad") == (None, [])
    assert module.extract_page_objects({"objects": "bad"}) == ({"objects": "bad"}, [])
    assert module.determine_page_progress({"next_offset": 10}, [{}], 0) == module.PageProgress(1, True), (
        "no next_offset"
    )
    assert module.determine_page_progress({}, [], 3) == module.PageProgress(3, False)
    assert module.determine_page_progress({"total": 2}, [{}, {}], 0) == module.PageProgress(2, False)
    assert module.determine_page_progress({"total_count": 3}, [{}, {}], 0) == module.PageProgress(2, True)

    stats = module.build_approle_map_stats(state, page_count=1)
    assert stats.total_approle_labels == 2
