# Check Point App-Section Positioning Design

Status: proposed

## Intent

Implement the existing `ProvisioningPositioningAlgorithm.CheckPointEndOfAppSection` and
`ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices` options in the graph-based Check
Point positioning pipeline. New access rules must be placed at the effective end of the uniquely named application
section while remaining above any uninterrupted trailing group of blocking rules.

The common-service distinction is supplied by the request that creates the rule. It is not inferred during positioning.

## Confirmed Behaviour

- `CheckPointEndOfAppSection` always targets the section named `<App-Id>`.
- `CheckPointEndOfAppSectionDistinguishCommonServices` targets:
  - `ComSvc <App-Id>` when the rule is marked as a common-service rule;
  - `<App-Id>` otherwise.
- A missing common-service marker means `false` for backward compatibility.
- The App ID is the external App ID (`FwoOwner.ExtAppId`) of the request task's single owner. The internal numeric owner ID
  is only the owner lookup and persistence key; it never becomes part of a section name.
- Exactly one request-task owner with a nonblank external App ID is required. Zero owners, multiple owners, or a blank
  external App ID produce `InvalidInput` and no position.
- Section names are compared after trimming outer whitespace and normalizing case. Internal whitespace and all other
  characters remain significant.
- Every imported non-global layer of the target gateway is searched. Global Domain layers and their sections are ignored.
- Exactly one matching section is required across the complete graph:
  - no match produces `ScopeNotFound`;
  - more than one match produces `ScopeAmbiguous`;
  - either failure returns no position and does not fall back to another scope.
- Placement uses the boundary introduced by PR #5921. An uninterrupted trailing suffix of `drop`, `deny`, or `reject`
  rules is skipped, and the new rule is positioned above the first rule in that suffix. Blocking rules elsewhere in the
  section do not affect the boundary.
- Positioning remains applicable only to creation of new access rules, as enforced by the existing
  `RulePositioningContextValidator` contract.

## Goals

- Make both existing Check Point app-section enum values executable by the graph positioning strategy.
- Carry the per-rule common-service marker from REST and modelling requests into the parent workflow request task.
- Select a section safely across all eligible non-global layers without depending on graph or import ordering.
- Reuse existing workflow persistence, typed positioning failures, and PR #5921's trailing-blocking-rule boundary.
- Preserve existing callers and stored workflow tasks that do not contain the new marker.

## Non-Goals

- Do not create a missing section.
- Do not choose among duplicate section names.
- Do not infer whether a rule is a common-service rule from its objects, owner, or title.
- Do not use the post-import `rule_owner` mapping to identify the owner of a requested rule.
- Do not change positioning for rule modifications or deletions.
- Do not change the behavior of `DefaultEndOfRulebase` or `CheckPointLayerGuardEndOfZonePairSection`.
- Do not add a workflow database column or a new GraphQL field for the marker.
- Do not duplicate the trailing-drop implementation from PR #5921.
- Do not broaden the graph interpreter to support a physical inline layer referenced through multiple graph edges. The
  existing invalid-graph failure remains safe and unchanged for that topology.
- Do not position into Check Point Global Domain layers or count their sections as duplicate candidates.

## App ID Source

Both supported creation paths already attach the application owner to the access request task:

- REST resolves `rules[].ownerId` to a `FwoOwner` and stores that owner in `WfReqTask.Owners`;
- modelling assigns the connection/application owner to the generated request task.

Positioning requires exactly one `WfReqTask.Owners` entry and uses its trimmed `Owner.ExtAppId` as the App ID. The workflow
task detail query already loads `app_id_external`; no additional owner query or App-ID metadata key is needed.

The `rule_owner` mapping is deliberately not consulted. It maps imported firewall rules after they exist, while positioning
runs before the new rule is written and therefore has no imported rule to map.

## Approaches Considered

### 1. Cross-layer section scope block — selected

Add a leaf positioning block that searches all non-global interpreted layers for one section matching a normalized name. It
returns a normal `CheckPointScopeValue` on one match and the existing typed scope failures on zero or multiple matches.
Compose that scope with PR #5921's `EndOfBlockAvoidingTrailingDropRules` boundary.

This approach directly represents the requirement, keeps lookup semantics inside the recipe system, and avoids adding an
orchestration service solely to translate a name into UIDs.

### 2. Resolve layer and section UIDs before recipe construction

Add a resolver to the graph strategy, then build a recipe from the existing layer-by-UID and section-by-UID blocks. This
reuses existing blocks but adds a service, a second failure mapping, and more strategy orchestration for the same lookup.

### 3. Add a global mode to `CheckPointSectionScopeBlock`

Make the existing block work either beneath a selected layer or without a parent. This reduces the type count but makes its
child-role contract conditional and weakens its current guarantee that it searches exactly one supplied layer.

## Request and Workflow Contract

### REST `createTicket`

Add `isCommonServiceRule` to each `CreateTicketRuleRequest` as a non-nullable Boolean with an explicit `false` default.
Omitted input therefore deserializes to `false`; explicit `true` and `false` are preserved. Document the default in the
property XML documentation and the OpenAPI example.

This extends an existing bounded rule item and does not alter endpoint cost, result size, paging, rate limiting, or request
collection caps. Existing `createTicket` validation and aggregated error handling remain unchanged because every JSON Boolean
value is valid and malformed JSON is handled before semantic validation.

### Workflow metadata

Add one stable `AdditionalInfoKeys` entry for the marker and store its Boolean text value in `WfReqTask.AdditionalInfo` for
new access tasks. Store both `true` and `false` explicitly on newly created tasks. When reading older tasks, a missing or
unparseable marker is treated as `false`.

The REST `WorkflowTicketBuilder` writes the DTO value into access task metadata. Workflow Notifications and variance
analysis both use `ModellingRequestExtraConfigs.AdditionalInfo` to save `ModellingConnection.IsCommonService`.
Request bundling compares the effective Boolean and carries it through subsequent merges. Older tasks without the marker
can bundle with explicitly ordinary rules. Each new access task therefore retains the marker used when positioning it.

The existing REST `ownerId` contract and workflow owner relationship remain unchanged. The numeric ID resolves the task
owner; positioning then uses that owner's external App ID for the section name.

The existing `additional_info` database column, GraphQL variables, fragments, and `WfReqTaskBase` parsing helpers already
persist and read this metadata. The marker uses the existing storage and workflow operations.

## Positioning Design

### Cross-layer section block

Add a Check Point scope block with no child blocks and one immutable normalized section-name selector. During evaluation it:

1. validates the positioning context and interpreted graph using the existing block validation helper;
2. requires zero child values;
3. enumerates every section in every interpreted non-global layer;
4. compares `section.Node.Name.Trim()` to the requested name using ordinal case-insensitive semantics;
5. returns the section's `CheckPointScopeValue` when exactly one match exists;
6. returns `ScopeNotFound` for zero matches and `ScopeAmbiguous` for multiple matches.

The block never selects the first match and never searches outside the target gateway snapshot. Global sections are absent
from both the match count and the returned scope. A name found only in a Global Domain layer therefore produces
`ScopeNotFound`.

### Global-layer provenance

For an MDS gateway, the latest successful completed rule import may belong to its own management or its direct parent.
Read that import once. Validate its owner against the gateway hierarchy and read only historically valid endpoints
referenced by that gateway's links. Global link targets can be owned by the parent. Local targets belong to the child,
and rules must belong to their actual rulebase owner. The source-less, non-initial local Policy record identifies the
gateway's local policy for NAT resolution. The global initial policy remains the sole entry point.

The normalized graph links already carry `IsGlobal`, but `CheckPointLayerStructure` currently discards that provenance.
Extend the interpreted layer structure with an immutable global flag and propagate it from the incoming policy, ordered,
domain, or inline relationship while building the graph. Keep global layers in the interpreted structure for existing
algorithms; only the new cross-layer section block filters them out.

Do not infer global status from layer names, ordering, or vendor identifiers. Add interpreter tests for a global-to-local
domain chain and for global and local inline layers so the provenance remains correct across graph shapes.

A global section containing a placeholder can lead to a local layer through a Domain edge. A standalone placeholder is
a non-section member of the global concatenated content chain and can carry that edge as well. Follow both the local
transition and any subsequent global content or ordered layer. A referenced local policy wrapper resolves to its single
selectable access layer. Reject competing successors and repeat visits to a graph node.

### Target section name

The graph strategy first requires exactly one owner on `ParentRequestTask` and resolves its trimmed, nonblank `ExtAppId`.
Recipe selection receives the selected algorithm, that validated external App ID, and the Boolean marker:

- `CheckPointEndOfAppSection` ignores the marker and uses the App ID as the target name.
- `CheckPointEndOfAppSectionDistinguishCommonServices` prefixes the App ID with `ComSvc ` only when the marker is `true`.
- A missing or blank App ID produces a typed invalid-input failure before recipe execution.

Use a named constant for the `ComSvc ` prefix. Do not normalize the App ID beyond the section selector's outer trimming and
case-insensitive comparison.

### Recipe composition and strategy

Extend the graph recipe catalog to support the two app-section algorithms in addition to `DefaultEndOfRulebase`. App-section
recipes compose:

```text
EndOfBlockAvoidingTrailingDropRules
└── CheckPointCrossLayerSectionScopeBlock(<target section name>)
```

`DefaultEndOfRulebase` retains its existing initial-layer recipe unchanged. The graph strategy reads the common-service
marker from `ParentRequestTask.AdditionalInfo`, obtains the external App ID from the task's single owner, and passes both to
recipe selection.

### Failures

Recipe execution retains the existing public failure mapping:

- `ScopeNotFound` and `ScopeAmbiguous` become `RulePositioningFailureCategory.CalculationFailed` with the existing fixed safe
  diagnostics and no position;
- invalid recipe construction remains `ConfigurationInvalid`;
- zero or multiple task owners, or a blank external App ID, are `InvalidInput` and produce no position.

Diagnostics must not contain the App ID, section name, or other caller-controlled values.

### Provisioning shared policies

Implementation tasks of one request can share a write on one management when their effective firewall placements agree
on the layer UID, anchor kind, section UID and anchor rule UID.
Two algorithms that calculate the same insertion point can share. A display-name change also preserves that identity.

When one request and management has multiple effective placements in the same Check Point layer, provisioning creates one
write for each distinct placement. Each placement group explicitly targets only the gateways represented by its
implementation tasks, overriding `ProvisioningInstallOn.Any`/`Undefined` for those writes. Policy targets without an
implementation task are intentionally excluded because no placement was calculated for them. If every task in the layer
has the same placement, existing behavior remains unchanged: one shared write uses the configured install-on semantics,
including Check Point `Policy Targets` for `Any`. This conflict handling is algorithm-independent and therefore also
applies if LayerGuard or a future positioning algorithm produces distinct placements in one shared layer.

## Dependency on PR #5921

The incorporated dependency from PR #5921 (`feature/avoid-trailing-drop-rules`) supplies:

- normalized rule actions in the immutable graph snapshot;
- the `EndOfBlockAvoidingTrailingDropRules` boundary;
- tests for empty, ordinary, mixed, trailing-blocking, and all-blocking scopes.

Both app-section recipes compose its existing boundary directly.

## Compatibility and Safety

- Existing REST callers omit the marker and retain non-common-service behavior.
- Existing stored access tasks lack the marker and are read as `false`.
- Existing and new app-section tasks require exactly one owner carrying a nonblank external App ID; the numeric owner ID is
  never used as a section name.
- Existing numeric enum values and serialized enum names do not change.
- Duplicate section names fail deterministically instead of depending on traversal order.
- Global Domain sections are ignored as targets and as duplicate candidates.
- Missing target sections fail rather than placing a rule in a broader scope.
- No authentication, authorization, tenant, secret, or installer boundary changes.

## Tests

Add focused unit coverage for:

- REST deserialization defaulting omission to `false` and preserving explicit `true`/`false`;
- REST task construction writing the marker to `AdditionalInfo`;
- modelling task construction copying `ModellingConnection.IsCommonService`;
- old or malformed workflow metadata reading as `false`;
- cross-layer section selection with a unique match in each representative layer position;
- graph interpretation preserving global provenance across global, domain-transition, local, and inline layers;
- a matching global section being ignored when a unique local match exists;
- a name found only in global sections producing `ScopeNotFound`;
- duplicate global names not making a unique local match ambiguous;
- outer whitespace and case normalization;
- internal-whitespace mismatch;
- missing, duplicate-in-one-layer, and duplicate-across-layers failures;
- cancellation, invalid context, and invalid child-value shape for the new block;
- catalog support and recipe shape for both algorithms and both marker values;
- `CheckPointEndOfAppSection` ignoring a `true` marker;
- parent-owned imports and global link targets, the local Policy record, and rejection of unrelated management or gateway rows;
- local domain transitions from global sections and standalone placeholders, including matching global and local section names;
- effective marker compatibility throughout bundling and semantic insertion-anchor compatibility across gateways;
- same-placement shared writes retaining normal `Policy Targets`, while distinct placements in one shared layer force
  their own placement group's explicit gateway targets, including singleton groups;
- end-to-end graph strategy placement in ordinary, empty, trailing-blocking, and all-blocking sections;
- public failure mapping returning no position for missing and ambiguous sections;
- regression coverage for `DefaultEndOfRulebase` and unsupported algorithms;
- zero owners, multiple owners, and a blank external App ID;
- the external App ID, rather than the numeric owner ID, forming the section name;
- REST and modelling request tasks carrying the owner data required by positioning.

Run the required C# validation after implementation:

- `dotnet format roles/FWO.sln`
- the constant-collection argument scan from `.agents/AGENTS.md` on each changed production C# or Razor file
- `dotnet build --configuration Debug roles/FWO.sln`
- `dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj`

New-code line and branch coverage must remain above 80%.

## Documentation

- Update the English and German device-specific-setting help for the two Check Point algorithms, including cross-layer
  uniqueness, common-service section naming, missing/duplicate failure, and trailing blocking rules.
- Update the relevant UI help page if it documents positioning settings.
- Update the REST XML/OpenAPI description and example for `isCommonServiceRule`.
- Add the feature to the current-version revision history and synchronized `whats_new_facts` entries required by the project
  contribution rules.

## Routing Summary

Impacted Layers: Middleware REST, shared workflow data, modelling services, shared rule-positioning services, firewall-write integration, UI localization/documentation, unit tests

Recommended Skills:
- `fwo-rest-api`
- `superpowers:test-driven-development` during implementation

Minimal Change Set:
- `CreateTicketRequest` and its OpenAPI example
- `WorkflowTicketBuilder`
- `AdditionalInfoKeys` and workflow metadata readers
- modelling rule-task additional-info construction
- Check Point interpreted layer provenance and structural scope blocks
- Check Point graph recipe catalog and strategy
- provisioning work-list grouping, external-request handoff and firewall-write install-on rendering
- focused unit tests and positioning documentation/localization

Ripple Checklist:
- [ ] Incorporate PR #5921 before wiring the recipes.
- [ ] Preserve REST omission as `false`.
- [ ] Verify missing and duplicate sections never return a position.
- [ ] Keep enum persistence values unchanged.
- [ ] Override `InstallOn.Any` only when one shared layer splits into distinct effective placement groups.
- [ ] Update localized help and release documentation.
- [ ] Run formatting, build, unit tests, and coverage checks.

Risk Notes:
- App-section positioning fails closed when task ownership is absent, ambiguous, or lacks an external App ID.
- Global Domain layers remain in the graph for existing behavior but are explicitly excluded from the new section lookup.
- Cross-layer matching intentionally turns duplicate names into a recoverable calculation failure.
- Reusing `AdditionalInfo` avoids database and upgrade risk while preserving old tasks.
- Placement-specific gateway targeting intentionally excludes policy targets for which no placement was calculated.
- The feature depends on PR #5921 and must not fork its trailing-drop logic.
