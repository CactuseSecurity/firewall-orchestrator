#!/usr/bin/env bash
# Lists the components of a CycloneDX JSON SBOM, e.g. the fwo-combined.cdx.json
# attached to every stable GitHub release or written by scripts/sbom/generate_sbom.py.

set -euo pipefail

if [[ $# -ne 1 ]]; then
    echo "usage: $0 <cyclonedx-sbom.json>" >&2
    exit 1
fi

sbom_file="$1"

if ! command -v jq >/dev/null 2>&1; then
    echo "jq is required" >&2
    exit 1
fi

if [[ ! -f "$sbom_file" ]]; then
    echo "SBOM file not found: $sbom_file" >&2
    exit 1
fi

jq -r '
    .components[]?
    | [
        (.name // "-"),
        (.version // "-"),
        (
            [
                .licenses[]?
                | (.expression // .license.id // .license.name)
                | select(. != null)
            ]
            | if length == 0 then "-" else join(" AND ") end
        ),
        (.purl // "-")
    ]
    | @tsv
' "$sbom_file" | column -t -s $'\t'
