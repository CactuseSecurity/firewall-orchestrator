# Placement-Specific Install-On Override Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Keep placement-aware Check Point rule grouping while explicitly targeting each gateway group when one shared layer produces different rule placements.

**Architecture:** `ProvisioningWorkList` first identifies one request/management/layer cohort, then partitions that cohort by effective `FirewallRulePlacement`. A cohort with one placement keeps existing install-on behavior; a cohort with multiple placements marks every placement group, including singletons, to force its gateway IDs through the external-request handoff and firewall writer instead of rendering Check Point `Policy Targets`.

**Tech Stack:** .NET 10, C#, NUnit, existing workflow external-request variables and firewall-write rendering.

**Spec:** `docs/superpowers/specs/2026-12-08-check-point-app-section-positioning-design.md`

## Global Constraints

- Preserve placement equality as layer UID, anchor kind, section UID and anchor rule UID through `FirewallRulePlacement` value equality.
- Force explicit gateway targets only when one request/management/layer cohort contains more than one distinct effective placement.
- A same-placement cohort retains current behavior, including `Policy Targets` for `ProvisioningInstallOn.Any` or `Undefined`.
- The override applies generically to every positioning algorithm; do not special-case the app-section or LayerGuard algorithms.
- Policy targets without an implementation task are intentionally excluded from a conflicting placement cohort.
- Do not add a database, GraphQL, Hasura, REST or installer contract.
- Do not stage, commit or push; leave all changes unstaged for the user.

## Review Focus

- Two singleton placement groups in one layer must each carry only their own gateway and force explicit install-on targeting; Task 1 tests this.
- A two-gateway placement group plus a singleton placement group must share within the first group and target both groups independently; Task 1 tests this.
- Multiple gateways with one equal placement must still produce one ordinary shared rule without the force flag; Tasks 1 and 2 test this.
- `InstallOn.Any` without an explicit force flag must remain `Policy Targets`, while the flag must render the supplied gateway UIDs; Task 2 tests both paths.
- `ProvisioningInstallOn.GatewaysInPath`, covered-task completion and retry persistence must remain unchanged; Task 2 runs their existing focused suites and the final full suite.

---

### Task 1: Mark distinct placement groups for explicit gateway targeting

**Files:**
- Modify: `roles/lib/files/FWO.Services/Workflow/ProvisioningWorkList.cs:47-56,180-218`
- Test: `roles/tests-unit/files/FWO.Test/ProvisioningWorkListTest.cs:793-879`

**Interfaces:**
- Consumes: `RulePositionPlacementProvider.GetPlacement(WfImplTask) -> FirewallRulePlacement?` and `RulePosition.GetRulebaseKey() -> string?`.
- Produces: `SharedRule(int WriterTaskNumber, IReadOnlyList<int> InstallOnGatewayIds, IReadOnlyList<int> CoveredTaskNumbers, bool ForceInstallOnGateways = false)`.

- [ ] **Step 1: Write failing work-list tests**

Extend the app-section shared-layer test with these assertions:

- two different placements create two `SharedRule` placement groups, even when both groups are singletons;
- each group uses its own task as writer, contains only that task's gateway ID, has no covered tasks and sets `ForceInstallOnGateways = true`;
- two equal placements still share one `SharedRule`, cover the second task and set `ForceInstallOnGateways = false`;
- with three tasks whose placements are `A, A, B`, the `A` group shares its two gateways and covers its second task, while the singleton `B` group remains an independent forced writer.

- [ ] **Step 2: Run the tests and verify RED**

Run:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --no-restore --filter "FullyQualifiedName~ProvisioningWorkListTest.Build_SharesOnlyWhenGatewayRecipesCalculateTheSameSection|FullyQualifiedName~ProvisioningWorkListTest.Build_GroupsSharedLayerGatewaysByPlacement"
```

Expected: FAIL because distinct singleton placements have `Rule == null`, `SharedRule` has no force flag, and the mixed `A, A, B` grouping does not expose a forced singleton group.

- [ ] **Step 3: Implement two-level grouping**

In `ProvisioningWorkList.ShareNewRulesOfTheSameRulebase`:

1. group eligible indexes by request-task ID, target management and nonblank rulebase key;
2. within each layer cohort, group by `RulePositionPlacementProvider.GetPlacement`;
3. if the cohort has one placement, create a `SharedRule` only when that group contains multiple tasks, with `ForceInstallOnGateways = false`;
4. if the cohort has multiple placements, create a `SharedRule` for every placement group, including singletons, with `ForceInstallOnGateways = true`;
5. retain the lowest task number as writer and the existing covered-task ordering within each placement group.

Keep the method under the repository complexity and 100-line limits; extract a private helper only if the two-level grouping would exceed them.

- [ ] **Step 4: Run the focused work-list suite and verify GREEN**

Run:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --no-restore --filter "FullyQualifiedName~ProvisioningWorkListTest"
```

Expected: all `ProvisioningWorkListTest` cases pass with zero failures.

- [ ] **Step 5: Review the unstaged Task 1 diff**

Run `git diff --check` and inspect the two Task 1 files. Do not stage or commit.

### Task 2: Carry and enforce the placement-specific install-on override

**Files:**
- Modify: `roles/lib/files/FWO.Data/ExternalRequest.cs:20-33`
- Modify: `roles/middleware/files/FWO.Middleware.Server/ExternalRequestHandlerProvisioning.cs:424-443`
- Modify: `roles/middleware/files/FWO.Middleware.Server/ExternalRequestSender.cs:35,58-69`
- Modify: `roles/middleware/files/FWO.Middleware.Server/ExternalRequestSenderFirewallWrite.cs:86-91`
- Modify: `roles/lib/files/FWO.Services/Workflow/WfHandlerProvisioning.cs:179-214`
- Modify: `roles/lib/files/FWO.ExternalSystems/FirewallWrite/FirewallWriteContext.cs:19-26,98-115`
- Modify: `roles/lib/files/FWO.ExternalSystems/FirewallWrite/FirewallWriter.cs:48-64`
- Modify: `roles/lib/files/FWO.ExternalSystems/FirewallWrite/ImplTaskStepPlanner.cs:96-119`
- Test: `roles/tests-unit/files/FWO.Test/ExternalRequestHandlerProvisioningTest.cs`
- Test: `roles/tests-unit/files/FWO.Test/ExternalRequestFirewallWriteTest.cs:499-510`
- Test: `roles/tests-unit/files/FWO.Test/ExternalRequestWaitForPersonTest.cs:189-200` (delegate signature only)
- Test: `roles/tests-unit/files/FWO.Test/WfHandlerProvisioningTest.cs:314-350`
- Test: `roles/tests-unit/files/FWO.Test/ImplTaskStepPlannerTest.cs:611-669`

**Interfaces:**
- Consumes: `SharedRule.ForceInstallOnGateways` from Task 1.
- Produces: `ExternalVarKeys.ForceInstallOnGateways`, serialized as `[1]` only for a forced placement-group writer; `FirewallWriteContext.ForceInstallOnGateways`; `FirewallWriteContext.WithInstallOnGateways(IReadOnlyList<int>? gatewayIds, bool forceInstallOnGateways = false)`; and `FirewallWriter.ModifyFirewall(WfImplTask implTask, IReadOnlyList<int>? installOnGatewayIds = null, bool forceInstallOnGateways = false)`.

- [ ] **Step 1: Write failing handoff and rendering tests**

Add assertions that:

- `ExternalRequestHandlerProvisioning` stores `InstallOnGateways`, an empty or populated `CoveredTasks` list, and `ForceInstallOnGateways: [1]` for a forced writer, but omits the force key for an ordinary same-placement shared writer;
- `ExternalRequestSender` passes both the gateway IDs and force flag to its injected firewall-write delegate;
- a completed forced singleton writer remains eligible when the work list is rebuilt, just like a writer with nonempty
  `CoveredTasks`, so the remaining cohort cannot silently lose its split-placement override;
- `ImplTaskStepPlanner` renders supplied gateway UIDs when `Settings.InstallOn` is `Any` and `FirewallWriteContext.ForceInstallOnGateways` is true;
- `Any` without the flag still renders `["Policy Targets"]` even when an ordinary shared-rule gateway list exists;
- `GatewaysInPath` continues to render all supplied gateway UIDs without requiring the flag.

- [ ] **Step 2: Run the focused tests and verify RED**

Run:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --no-restore --filter "FullyQualifiedName~ExternalRequestHandlerProvisioningTest|FullyQualifiedName~ExternalRequestFirewallWriteTest|FullyQualifiedName~WfHandlerProvisioningTest|FullyQualifiedName~ImplTaskStepPlannerTest"
```

Expected: FAIL because the force flag and three-argument writer contract do not exist and `Any` still ignores the explicit placement-group list.

- [ ] **Step 3: Persist the force flag with the external request**

Add `ExternalVarKeys.ForceInstallOnGateways = "ForceInstallOnGateways"`. In `AddSharedRule`, keep the existing gateway and covered-task variables and add `[1]` only when the writer's `SharedRule.ForceInstallOnGateways` is true. Covered tasks continue to receive only `CoveredBy`.

Treat a completed successful/acknowledged write carrying `ForceInstallOnGateways: [1]` as a written grouped rule in
`WfHandlerProvisioning.LoadSharedRuleWriters`, even when `CoveredTasks` is empty. Preserve the existing written-state
filter and the existing nonempty-covered-tasks behavior.

- [ ] **Step 4: Carry the flag into the firewall-write context**

Extend the `ExternalRequestSender` injected delegate and `FirewallWriter.ModifyFirewall` with the trailing Boolean shown in Interfaces. Read the force variable by checking for the integer value `1`; pass it alongside `InstallOnGateways`. `WithInstallOnGateways` validates the gateway IDs as today and sets `ForceInstallOnGateways` on the returned context. A true flag without a nonempty validated gateway list must not be constructed by provisioning.

- [ ] **Step 5: Make the explicit placement group win over `Any`**

In `ImplTaskStepPlanner.SetInstallOn`, use Check Point `Policy Targets` only when `ForceInstallOnGateways` is false and the configured mode is not `GatewaysInPath`. Otherwise render `EffectiveInstallOnGateways` through the existing UID/name selection and missing-gateway failure path.

- [ ] **Step 6: Run the focused handoff/writer suites and verify GREEN**

Run:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --no-restore --filter "FullyQualifiedName~ExternalRequestHandlerProvisioningTest|FullyQualifiedName~ExternalRequestFirewallWriteTest|FullyQualifiedName~WfHandlerProvisioningTest|FullyQualifiedName~FirewallWriterTest|FullyQualifiedName~ImplTaskStepPlannerTest"
```

Expected: all selected tests pass with zero failures.

- [ ] **Step 7: Check production-code constraints**

Run `git diff --check` and the `.agents/AGENTS.md` constant-collection regex on every changed production C# file. Confirm no method exceeds 100 lines, no method has more than seven parameters and no source file newly exceeds 1,000 lines. Do not stage or commit.

### Task 3: Verify the complete behavior and preserve the design decision

**Files:**
- Modify: `docs/superpowers/specs/2026-12-08-check-point-app-section-positioning-design.md:198-210,245-255`
- Modify: `docs/superpowers/plans/2026-12-10-check-point-app-section-positioning.md:340`
- Test: all changed production and test files from Tasks 1-2

**Interfaces:**
- Consumes: the placement-group force contract from Tasks 1-2.
- Produces: documented shared-policy behavior and fresh repository verification evidence.

- [ ] **Step 1: Update the original implementation plan's provisioning step**

Replace its statement that different placements use ordinary per-gateway writes with the approved rule: distinct placements in one shared layer form explicit gateway-targeted placement groups that override `Any`; equal placements retain normal install-on behavior.

- [ ] **Step 2: Run formatting and verify no formatter churn outside scope**

Run:

```powershell
dotnet format roles/FWO.sln
dotnet format roles/FWO.sln --verify-no-changes
```

If the existing NU1903 dependency advisories block restore, record that exact output and run both commands with `--no-restore`; do not change dependencies in this feature.

- [ ] **Step 3: Build the solution**

Run:

```powershell
dotnet build --configuration Debug roles/FWO.sln
```

If the existing NU1903 advisories remain promoted to errors, record them and rely only on successful normal focused compilations; do not suppress or change repository dependency policy in product files.

- [ ] **Step 4: Run both complete unit-test suites**

Run:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --no-build
dotnet test roles/tests-unit/files/FWO.Ai.Tests/FWO.Ai.Tests.csproj --no-build
```

Expected: zero failures; the existing skipped-test count may remain.

- [ ] **Step 5: Measure changed-code coverage**

Collect coverage for the focused work-list, external-request and firewall-writer tests. Intersect the report with executable lines added or changed by this follow-up and require more than 80% changed-line coverage.

- [ ] **Step 6: Inspect final state**

Run:

```powershell
git status --short --branch
git diff --check
git diff --stat
```

Confirm the PR #5921 dependency source remains byte-identical to its incorporated commit, no schema/importer/installer/auth changes appeared, and all changes remain unstaged.
