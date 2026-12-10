# Check Point App-Section Positioning Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implement the two existing Check Point app-section positioning algorithms so new access rules are placed in the unique matching local section, using the request owner’s external app ID and the request rule’s common-service marker.

**Architecture:** Carry `isCommonServiceRule` from REST and modelling requests in the access task’s `AdditionalInfo`, resolve the app ID from the task’s single owner, and select a graph recipe that finds one matching section across all non-global Check Point layers. Reuse PR #5921’s trailing-drop-aware boundary block to produce the final semantic position; do not duplicate that logic.

**Tech Stack:** .NET 10, ASP.NET REST DTOs, FWO workflow models, Check Point rulebase graph positioning blocks, NUnit/NSubstitute, PostgreSQL idempotent localization text.

**Spec:** [2026-12-08-check-point-app-section-positioning-design.md](../specs/2026-12-08-check-point-app-section-positioning-design.md)

## Global Constraints

- PR #5921 (`feature/avoid-trailing-drop-rules`) is a prerequisite. Before implementation, update this branch from the `Cactus/develop` commit containing `EndOfBlockAvoidingTrailingDropRules`; if that type is still absent, stop and ask whether to wait or explicitly incorporate the dependency. Do not copy or independently recreate its action/blocker semantics.
- The enum values already exist. Do not renumber or rename `CheckPointEndOfAppSection` or `CheckPointEndOfAppSectionDistinguishCommonServices`.
- Only new access-rule creation uses these algorithms, as already enforced by `RulePositioningContextValidator`.
- The app ID is `WfReqTask.Owners.Single().Owner.ExtAppId.Trim()`. Zero owners, multiple owners, or a blank external ID are `InvalidInput`; the numeric owner ID and post-import `rule_owner` mapping are not fallbacks.
- A missing or malformed `IsCommonServiceRule` additional-info value means `false`.
- Section matching trims outer whitespace and compares case-insensitively through `CheckPointSectionSelector.ByNormalizedName`; internal whitespace remains significant.
- Search every interpreted non-global layer, including inline and later ordered/domain layers. Ignore global layers entirely. One local match succeeds; zero local matches returns `ScopeNotFound`; more than one local match returns `ScopeAmbiguous`.
- Preserve existing behavior for `DefaultEndOfRulebase` and LayerGuard positioning. The default graph recipe must not start requiring an owner.
- Use the existing schema, Hasura relationships and importer output. The three positioning read queries must account for the direct MDS parent and the linked endpoints of the selected gateway.
- Do not stage, commit, or push. Leave all changes unstaged for the user.

## Review Focus

- Verify global provenance comes from `RulebaseGraphLink.IsGlobal`, never from layer names or ordering guesses.
- Verify owner validation and recipe selection happen before graph I/O, so invalid task data fails without reading the graph.
- Verify `CheckPointEndOfAppSectionDistinguishCommonServices` switches sections for common-service rules. `CheckPointEndOfAppSection` always targets the plain app-ID section.
- Verify duplicate local names fail even when they occur in different layers, while matching global sections neither win nor create ambiguity.
- Verify the final boundary is above an uninterrupted trailing `drop`/`deny`/`reject` suffix and otherwise at the section end, exactly as supplied by PR #5921.
- Verify failures contain fixed technical diagnostics only; never expose owner data or graph names in diagnostics.

---

## Task 0: Establish the PR #5921 prerequisite

**Files:**

- Inspect: `roles/lib/files/FWO.Services/RulePositioning/Blocks/EndOfBlockAvoidingTrailingDropRules.cs` (or its merged path)
- Inspect: `roles/tests-unit/files/FWO.Test/PositioningBlockTest.cs` (or the dependency’s corresponding test file)

- [ ] Confirm the dependency is present:

```powershell
rg -n "class EndOfBlockAvoidingTrailingDropRules|EndOfBlockAvoidingTrailingDropRules" roles/lib/files roles/tests-unit/files/FWO.Test
```

Expected: the production block and its existing blocker-suffix tests are found.

- [ ] Read the merged constructor and output contract, then use that exact API in Task 5. If the class is absent, stop; do not implement later tasks against a guessed substitute.

## Task 1: Add the workflow marker contract and REST input

**Files:**

- Modify: `roles/lib/files/FWO.Data/Workflow/WfReqTaskBase.cs`
- Modify: `roles/middleware/files/FWO.Middleware.Server/Requests/CreateTicketRequest.cs`
- Modify: `roles/middleware/files/FWO.Middleware.Server/Services/WorkflowTicketBuilder.cs`
- Modify: `roles/middleware/files/FWO.Middleware.Server/OpenApi/ApiExampleServiceCollectionExtensions.cs`
- Test: `roles/tests-unit/files/FWO.Test/CreateTicketEndpointTest.cs`
- Test: `roles/tests-unit/files/FWO.Test/WorkflowTicketServiceTest.cs`

- [ ] Add failing DTO tests proving omitted JSON gives `false`, explicit `true` gives `true`, and explicit `false` remains `false`.

Use the existing JSON-deserialization pattern near `RuleLoggingDefaultsToLogWhenOmittedOrNull` in `CreateTicketEndpointTest.cs`.

- [ ] Add a failing workflow-builder/service test proving a rule created with `IsCommonServiceRule = true` stores `true` on the generated access task, while the default stores `false`.

Assert through the public helper:

```csharp
accessTask.GetAddInfoBoolValue(AdditionalInfoKeys.IsCommonServiceRule)
```

- [ ] Run the focused tests and confirm they fail for the missing contract:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --filter "FullyQualifiedName~CreateTicketEndpointTest|FullyQualifiedName~WorkflowTicketServiceTest"
```

- [ ] Add the stable key to `AdditionalInfoKeys`:

```csharp
/// <summary>Whether a requested access rule belongs to a common service.</summary>
public const string IsCommonServiceRule = "IsCommonServiceRule";
```

- [ ] Add the REST property to `CreateTicketRuleRequest`:

```csharp
/// <summary>Gets whether the rule belongs to a common service. Defaults to false.</summary>
[JsonPropertyName("isCommonServiceRule")]
public bool IsCommonServiceRule { get; set; }
```

Do not add validation for a boolean and do not make omission distinguishable from explicit `false`.

- [ ] In `WorkflowTicketBuilder.BuildRuleTask`, construct the `WfReqTask` in a local variable, call:

```csharp
task.SetAddInfo(
    AdditionalInfoKeys.IsCommonServiceRule,
    rule.IsCommonServiceRule.ToString());
```

then return the task. Keep the existing owner resolution unchanged.

- [ ] Add `IsCommonServiceRule = false` to the OpenAPI create-ticket example so clients can discover the field and its default.

- [ ] Re-run the focused tests and confirm they pass.

## Task 2: Carry the marker from modelling requests

**Files:**

- Modify: `roles/lib/files/FWO.Services/Modelling/ModellingVarianceAnalysisLabelRules.cs`
- Modify: `roles/lib/files/FWO.Data/Modelling/ModellingRequestExtraConfigs.cs` and `roles/lib/files/FWO.Services/Workflow/RequestTaskBundler.cs`
- Test: `roles/tests-unit/files/FWO.Test/ModellingVarianceAnalysisTest.cs`
- Test: `roles/tests-unit/files/FWO.Test/ModellingNotificationRequestBuilderTest.cs` and `roles/tests-unit/files/FWO.Test/RequestTaskBundlerTest.cs`

- [ ] Add a focused failing test that creates one ordinary and one common-service `ModellingConnection`, calls `AnalyseModelledConnectionsForRequest`, locates their access tasks by `AdditionalInfoKeys.ConnId`, and asserts the stored marker is respectively `false` and `true`.

Also assert each access task still has exactly one owner and that its `Owner.ExtAppId` is the connection app’s external ID. This protects the positioning input path without changing owner mapping.

- [ ] Run the focused test and confirm it fails because the marker is absent:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --filter "FullyQualifiedName~ModellingVarianceAnalysisTest"
```

- [ ] Store the connection's Boolean explicitly in `ModellingRequestExtraConfigs.AdditionalInfo`, the shared metadata builder for Workflow Notifications and variance analysis. Exercise both true and false and verify the external owner ID on both creation paths.
- [ ] Use the effective marker for bundle compatibility and retain it when a compatible bundle grows. Verify opposite values in both orders, missing and explicit false, and malformed legacy values.

- [ ] Re-run the focused test and confirm it passes.

## Task 3: Preserve global-layer provenance in the interpreted graph

**Files:**

- Modify: `roles/lib/files/FWO.Services/RulePositioning/CheckPoint/CheckPointRulebaseGraphInterpreter.cs`
- Modify: `RulebaseGraphSnapshotReader.cs`, `RulebaseGraphSnapshot.cs`, and the three graph read operations in `roles/common/files/fwo-api-calls/rulePositioning/`
- Test: `roles/tests-unit/files/FWO.Test/CheckPointStructuralBlocksTest.cs`

- [ ] Read the most recent completed successful rule import on the gateway's management or its direct parent. Check the returned import against the gateway hierarchy and validate the owner and identity of each linked endpoint. Admit the importer's source-less, non-initial local Policy metadata.
- [ ] Follow local Domain transitions from global sections and standalone concatenated placeholders, including a local policy wrapper when present. Exercise the reader and real recipes with identically named global and local sections.
- [ ] Add failing interpreter tests in `CheckPointStructuralBlocksTest.cs` that call `CheckPointGraphStructure.TryCreate`, select the interpreted layer by UID, and assert its `IsGlobal` value for each supported relationship:

  - a direct initial link with `IsGlobal = true`;
  - a policy initial link whose ordered successor has `IsGlobal = true`;
  - an ordered/domain successor with its own `IsGlobal` value;
  - an inline link with its own `IsGlobal` value.

The tests should demonstrate that global/local status follows the incoming link to that selectable layer, not the initial policy wrapper or layer name. These are direct interpreter tests; Task 4 separately proves the selector consumes the provenance correctly.

- [ ] Implement immutable provenance on `CheckPointLayerStructure`:

```csharp
/// <summary>Gets whether the layer belongs to the Check Point global policy.</summary>
internal bool IsGlobal { get; }
```

Pass the value into its constructor and never mutate it later.

- [ ] Add a small private value type inside `GraphInterpreter`, for example:

```csharp
private readonly record struct LayerTarget(long RulebaseId, bool IsGlobal);
```

Use it consistently so provenance cannot be separated from an ID during traversal:

  - non-policy initial target: `initialLink.IsGlobal`;
  - policy target: the resolved ordered successor’s `IsGlobal`;
  - ordered/domain targets: the successor link’s `IsGlobal`;
  - inline targets: the inline link’s `IsGlobal`.

- [ ] Carry each layer's provenance through iterative traversal of ordered, domain and inline successors. Reject repeated nodes across layers and their content chains.

- [ ] Keep all global layers in `CheckPointGraphStructure.Layers`; filtering is a responsibility of the new scope block only, so existing initial-layer behavior stays unchanged.

- [ ] Run the Check Point structural tests:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --filter "FullyQualifiedName~CheckPointStructuralBlocksTest"
```

## Task 4: Add the cross-layer local-section scope block

**Files:**

- Modify: `roles/lib/files/FWO.Services/RulePositioning/CheckPoint/CheckPointStructuralBlocks.cs`
- Test: `roles/tests-unit/files/FWO.Test/CheckPointStructuralBlocksTest.cs`

- [ ] Add failing tests for a new leaf block covering:

  - a unique normalized-name match in the initial local layer;
  - a unique match in a later ordered/domain layer;
  - a unique match in an inline layer;
  - outer whitespace and case differences matching;
  - internal whitespace differences not matching;
  - no local match returning `ScopeNotFound`;
  - two local matches in one layer returning `ScopeAmbiguous`;
  - local matches in different layers returning `ScopeAmbiguous`;
  - a matching global section being ignored when a unique local match exists;
  - only matching global sections returning `ScopeNotFound`;
  - unexpected child values returning `InvalidRecipe`;
  - cancellation propagating.

- [ ] Implement `CheckPointCrossLayerSectionScopeBlock` as a zero-child leaf beside the existing layer/section scope blocks:

```csharp
public sealed class CheckPointCrossLayerSectionScopeBlock
    : IPositioningBlock<CheckPointPositioningContext, CheckPointBlockValue>
{
    public const string kKind = "check-point.cross-layer-section-scope";

    public CheckPointSectionSelector Selector { get; }

    public CheckPointCrossLayerSectionScopeBlock(CheckPointSectionSelector selector)
    {
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        if (selector.Mode != CheckPointSectionSelectionMode.NormalizedName)
        {
            throw new ArgumentException(
                "Cross-layer section selection requires a normalized-name selector.",
                nameof(selector));
        }
    }
}
```

Use static read-only empty child/role collections as the other leaf blocks do.

- [ ] In `EvaluateAsync`, use `CheckPointBlockValidation.ValidateContext`, reject non-empty `childValues`, then enumerate:

```csharp
structure.Layers
    .Where(layer => !layer.IsGlobal)
    .SelectMany(layer => layer.Sections.Select(section => (Layer: layer, Section: section)))
```

Match only the validated normalized selector. Return `CheckPointScopeValue(layer, section)` for exactly one match, `ScopeNotFound` for zero, and `ScopeAmbiguous` for more than one. Check cancellation while traversing rather than materializing an unbounded result first.

- [ ] Re-run `CheckPointStructuralBlocksTest` and confirm all old and new cases pass.

## Task 5: Select and execute the two app-section recipes

**Files:**

- Modify: `roles/lib/files/FWO.Compliance/RulePositioning/CheckPoint/ICheckPointGraphPositioningRecipeCatalog.cs`
- Modify: `roles/lib/files/FWO.Compliance/RulePositioning/CheckPoint/CheckPointGraphRulePositioningStrategy.cs`
- Test: `roles/tests-unit/files/FWO.Test/CheckPointGraphPositioningTest.cs`

- [ ] Remove the two app-section algorithms from `Catalog_RejectsEveryUnsupportedAlgorithm` and add failing catalog tests proving:

  - `DefaultEndOfRulebase` still returns `EndOfBlock(CheckPointLayerScopeBlock(InitialLayer))`;
  - `CheckPointEndOfAppSection` targets the normalized plain app ID regardless of the marker;
  - `CheckPointEndOfAppSectionDistinguishCommonServices` targets the plain app ID when false and `ComSvc <AppId>` when true;
  - every call returns a fresh recipe;
  - a blank app ID for either app algorithm produces an input failure rather than a recipe.

- [ ] Add strategy tests proving:

  - exactly one owner with `ExtAppId = "  App-42  "` succeeds and uses `App-42`;
  - zero owners, multiple owners, null/empty/whitespace external IDs return `InvalidInput` without calling the graph reader;
  - missing or malformed `AdditionalInfoKeys.IsCommonServiceRule` behaves as false;
  - `DefaultEndOfRulebase` still succeeds without an owner;
  - catalog input failure maps to public `InvalidInput` with a fixed safe diagnostic.

- [ ] Update the catalog interface to receive explicit immutable inputs, keeping algorithm support independently queryable:

```csharp
public sealed record CheckPointGraphPositioningRecipeInput(
    string? AppId,
    bool IsCommonServiceRule);

PositioningResult<PositioningRecipe<CheckPointPositioningContext, CheckPointBlockValue>,
    CheckPointGraphRecipeSelectionFailureCategory> SelectRecipe(
        ProvisioningPositioningAlgorithm positioningAlgorithm,
        CheckPointGraphPositioningRecipeInput input);
```

Add `InvalidInput` to `CheckPointGraphRecipeSelectionFailureCategory` and update all test doubles/call sites.

- [ ] Make `SupportsAlgorithm` return true only for:

```csharp
ProvisioningPositioningAlgorithm.DefaultEndOfRulebase
ProvisioningPositioningAlgorithm.CheckPointEndOfAppSection
ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices
```

- [ ] In the catalog, keep the default recipe unchanged. For app-section recipes, trim and validate `input.AppId`, define a named constant for `"ComSvc "`, and build the target name as:

```csharp
string targetSectionName = positioningAlgorithm ==
        ProvisioningPositioningAlgorithm.CheckPointEndOfAppSectionDistinguishCommonServices
        && input.IsCommonServiceRule
    ? kCommonServiceSectionPrefix + appId
    : appId;
```

Create the recipe using the dependency’s exact constructor contract:

```csharp
new EndOfBlockAvoidingTrailingDropRules(
    new CheckPointCrossLayerSectionScopeBlock(
        CheckPointSectionSelector.ByNormalizedName(targetSectionName)))
```

- [ ] In `CheckPointGraphRulePositioningStrategy`, build the recipe input before reading the graph. For either app-section algorithm, require exactly one `ParentRequestTask.Owners` entry and a nonblank `Owner.ExtAppId`; trim it once. For the default algorithm, pass `AppId = null` and do not inspect owners.

Read the marker with:

```csharp
bool isCommonServiceRule = context.ParentRequestTask.IsCommonServiceRule();
```

- [ ] Select the recipe before calling `graphReader.ReadAsync`. Map catalog `InvalidInput` to `RulePositioningFailureCategory.InvalidInput`, `NoMatchingRecipe` to `PositioningMethodNotImplemented`, and `InvalidRecipe` to `ConfigurationInvalid`.

- [ ] Add end-to-end graph cases for both algorithms. Each should assert the selected `LayerUid`, anchor kind, anchor rule UID, algorithm, and section identity where the semantic position contract permits it:

  - empty target section -> bottom of section, with the selected `SectionUid`;
  - ordinary final rule -> bottom of section, with the selected `SectionUid`;
  - one trailing `drop`/`deny`/`reject` rule -> above the first trailing blocker, with no `SectionUid` on the rule-relative anchor;
  - several uninterrupted trailing blockers -> above the first blocker, with no `SectionUid`;
  - a blocker followed by a non-blocker -> bottom of section, with the selected `SectionUid`;
  - missing/duplicate local target -> `CalculationFailed`, with no position returned.

Do not retest every internal blocker permutation already covered by PR #5921; these cases verify composition and algorithm wiring.

- [ ] Run the focused graph-positioning tests:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --filter "FullyQualifiedName~CheckPointGraphPositioningTest|FullyQualifiedName~CheckPointStructuralBlocksTest"
```

- [ ] In `ProvisioningWorkList`, group eligible implementation tasks for one request and management first by their shared layer, then by effective firewall placement. Equal placements share one write using the configured install-on semantics. When a layer has distinct placements, every placement group, including a singleton, explicitly targets only the gateways represented by its implementation tasks, overriding `ProvisioningInstallOn.Any` and `ProvisioningInstallOn.Undefined`. Exclude policy targets without an implementation task from these writes because no placement was calculated for them. The grouping applies to the app-section algorithms, LayerGuard, and future positioning algorithms.

## Task 6: Update user-facing help and release notes

**Files:**

- Modify: `roles/database/files/sql/idempotent/fworch-texts.sql`
- Modify: `documentation/revision-history.md`
- Verify only: `roles/ui/files/FWO.UI/Pages/Help/HelpSettingsDeviceSpecific.cshtml`

- [ ] Extend `H5195` in German and English to describe both Check Point app-section options:

  - app ID comes from the rule owner’s external app ID;
  - ordinary target is `<AppId>`;
  - the distinguish-common-services option uses `ComSvc <AppId>` for common-service rules;
  - search covers local layers and requires exactly one matching section;
  - trailing drop/deny/reject rules are not placed after.

Keep the existing default, LayerGuard, and Guardicore descriptions intact.

- [ ] Add the feature to both language versions of `whats_new_facts` for 10.1.x. Keep the German and English lists semantically synchronized; do not remove other 10.1.0 features.

- [ ] Add a concise bullet under `## 10.1.0` in `documentation/revision-history.md`, including the REST field name and the invalid-owner/missing-or-duplicate-section failure behavior.

- [ ] Verify the existing help page still renders `H5195`; no Razor change should be needed:

```powershell
rg -n 'GetText\("H5195"\)' roles/ui/files/FWO.UI/Pages/Help/HelpSettingsDeviceSpecific.cshtml
```

## Task 7: Full verification and handoff

**Files:**

- Verify all changed production and test files

- [ ] Run formatting:

```powershell
dotnet format roles/FWO.sln
```

- [ ] Review the formatter diff. It must not rewrite unrelated user changes.

- [ ] Run the constant-collection allocation scan on each changed production C# file:

```powershell
rg -U -nP '[(,]\s*(?:new\s*\w*\s*\[\]\s*\{|\[)\s*(?:@"(?:[^"]|"")*"|"(?:[^"\\]|\\.)*"|\x27(?:[^\x27\\]|\\.)+\x27|-?(?:0[xXbB][\da-fA-F_]+|\d[\d_]*(?:\.\d[\d_]*)?(?:[eE][+-]?\d+)?)[a-zA-Z]*|true|false|null|k[A-Z]\w*|[A-Z]\w*(?:\.[A-Z]\w*)*\.k?[A-Z]\w*)(?:\s*,\s*(?:@"(?:[^"]|"")*"|"(?:[^"\\]|\\.)*"|\x27(?:[^\x27\\]|\\.)+\x27|-?(?:0[xXbB][\da-fA-F_]+|\d[\d_]*(?:\.\d[\d_]*)?(?:[eE][+-]?\d+)?)[a-zA-Z]*|true|false|null|k[A-Z]\w*|[A-Z]\w*(?:\.[A-Z]\w*)*\.k?[A-Z]\w*))*\s*,?\s*[\]}](?!\s*=)' <changed-production-files>
```

Manually inspect every hit whose argument parameter is an array or read-only interface.

- [ ] Build the solution:

```powershell
dotnet build --configuration Debug roles/FWO.sln
```

- [ ] Run the complete unit-test project:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj
```

- [ ] Collect coverage for the new code and inspect the generated report; new/changed behavior must exceed 80% line coverage:

```powershell
dotnet test roles/tests-unit/files/FWO.Test/FWO.Test.csproj --collect:"XPlat Code Coverage" --results-directory TestResults/positioning-algorithms
```

- [ ] Inspect final repository state without staging anything:

```powershell
git status --short --branch
git diff --check
git diff --stat
```

- [ ] Review the final diff for management and gateway scoping in the positioning queries, accidental schema or importer edits, duplicated PR #5921 logic, unrelated formatter churn and exposure of owner/section names in failure diagnostics.

- [ ] Hand off the unstaged changes and verification results to the user. Do not commit or push.
