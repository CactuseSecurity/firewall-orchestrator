#!/bin/bash

# this script must be executed from within the repo directory using source as follows:
# source scripts/install-ansible-from-venv.sh

# for this you also need access to pypi.org and github.com (either directly or through proxy)
# for downloading ansible and the ansible collections

main() {
    local python_bin="python3"
    local venv_dir="${FWORCH_INSTALLER_VENV:-$HOME/.fwo/installer-venv}"
    local -a pip_install_options=(--default-timeout 3600)
    # apt-daily and unattended-upgrades may hold the dpkg lock for many minutes on a freshly
    # provisioned host; wait as long as the installer does (apt_lock_timeout in inventory/group_vars/all.yml)
    local -a apt_lock_options=(-o DPkg::Lock::Timeout=1800)

    if [[ ! -f /etc/os-release ]]; then
        echo "Could not detect operating system: /etc/os-release missing."
        return 1
    fi

    . /etc/os-release

    # requirements.txt pins the production Ansible version for Python 3.11.
    # On RHEL/Rocky 9 the platform python3 is 3.9, so the venv must use python3.11 there.
    case "${ID_LIKE:-$ID}" in
        *debian*)
            sudo apt "${apt_lock_options[@]}" update || return $?
            # python3-dev supplies Python.h, which python-ldap needs to build its C extension.
            sudo apt "${apt_lock_options[@]}" install git python3-venv python3-dev build-essential libldap2-dev libsasl2-dev -y || return $?
            ;;
        *rhel*|*fedora*)
            sudo dnf install git python3.11 python3.11-pip python3.11-devel gcc openldap-devel cyrus-sasl-devel -y || return $?
            python_bin="python3.11"
            ;;
        *)
            echo "Unsupported operating system family: ${ID_LIKE:-$ID}"
            return 1
            ;;
    esac

    mkdir -p "$(dirname "$venv_dir")" || return $?
    "$python_bin" -m venv --clear "$venv_dir" || return $?

    source "$venv_dir/bin/activate" || return $?
    # pip automatically honors the standard HTTP(S)_PROXY environment variables.
    # Keep the timeout command-local so this script never changes user pip config.
    pip install "${pip_install_options[@]}" -r requirements.txt || return $?
    if [[ -f scripts/requirements.txt ]]; then
        pip install "${pip_install_options[@]}" -r scripts/requirements.txt || return $?
    fi
    pip install "${pip_install_options[@]}" ansible || return $?
    # --no-deps: a dependency missing in the requirements file would be downloaded from
    # galaxy.ansible.com, without a pinned commit.
    ansible-galaxy collection install -r installer/collections/requirements.yml -p installer/collections --force --no-deps || return $?
}

main "$@"
script_status=$?
if [[ "${BASH_SOURCE[0]}" != "$0" ]]; then
    return "$script_status"
fi
exit "$script_status"
