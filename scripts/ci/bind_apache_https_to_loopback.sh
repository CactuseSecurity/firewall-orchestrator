#!/usr/bin/env bash
# Lets Apache listen on port 443 of the loopback addresses only, instead of on all addresses.
# On some GitHub-hosted runners a process of GitHub (outbound-proxy) already listens on
# 127.0.0.2:443, which makes a bind to port 443 on all addresses fail, so Apache does not start
# (https://github.com/actions/runner-images/issues/15496).
#
# For CI runners only, never for an installation: the UI is then reachable from the machine itself
# only. The tests of an install job run on the runner and reach the UI through localhost.
#
# Usage: bind_apache_https_to_loopback.sh [apache ports file]
#
# NOTE: used by .github/workflows/test-install.yml, documented in
# documentation/developer-docs/github/test-install-workflow.md - please keep that doc in
# sync when changing it.
set -euo pipefail

ports_file="${1:-/etc/apache2/ports.conf}"
wildcard_listen='^([[:space:]]*)Listen[[:space:]]+443[[:space:]]*$'
loopback_listen='^[[:space:]]*Listen[[:space:]]+127\.0\.0\.1:443[[:space:]]*$'

if [[ ! -f "$ports_file" ]]; then
    echo "::warning title=Apache port 443::No Apache ports file at $ports_file, port 443 is not limited to loopback."
    exit 0
fi

if grep -qE "$wildcard_listen" "$ports_file"; then
    sed -i -E "s/${wildcard_listen}/\1Listen 127.0.0.1:443\n\1Listen [::1]:443/" "$ports_file"
    echo "Limited port 443 in $ports_file to loopback:"
elif grep -qE "$loopback_listen" "$ports_file"; then
    echo "$ports_file already limits port 443 to loopback:"
else
    echo "::warning title=Apache port 443::$ports_file has no 'Listen 443' line and stays unchanged."
fi
cat "$ports_file"
