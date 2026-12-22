
# Customizing Script for Importing Application Data into FWO

## Importing from normalized CSV files

We provide a customizing script `get_owner_data_from_normalized_csvs.py` that reads owner/application data and related IPs from normalized CSV exports and converts them into the JSON format expected by the App Data Import.

### Preparation

#### Files

Copy the configuration file `customizingConfig.json` from the `$FWORCH/scripts/customizing/modelling` directory to the `/etc/fworch/secrets` directory and ensure only the fworch user can read it (`chmod 600`).

#### FWO Configuration 

##### Custom config file

Adjust `/etc/fworch/secrets/customizingConfig.json` as follows:

- `gitRepo`, `gitUser`, `gitPassword`: Git repository URL (without protocol), user, and password that host the CSV exports.
- `csvOwnerFilePattern`: regex for owner/app metadata files (e.g., `NeMo_..._meta.csv`).
- `csvAppServerFilePattern`: regex for server/IP files (e.g., `NeMo_..._IP.*?.csv`).
- `csvOwnerColumnPatterns` (optional): JSON object with regexes for the owner CSV headers (`name`, `app_id`, `owner_kwita`, `owner_lifecycle_state`); defaults match `col: Name`, `col: Alfabet-ID`, `kwITA`, and `Lifecycle State`.
- `csvIpColumnPatterns` (optional): JSON object with regexes for the IP CSV headers (`app_id`, `ip`); defaults match `col: Alfabet-ID` and `col: IP`.
- `ldapPath`: DN template containing `{USERID}` to expand responsibles into DNs. If responsibles level `1` is present, its first DN is also written to `main_user`.
- `localRepoBaseDir` (optional): base directory used for local git checkouts when `--local_repo_base_dir` is not provided.

You can bypass Git and read from a local folder by providing `--import_from_folder` when running the script.

Owner row import can be filtered via CLI parameters:
- `--local_repo_base_dir` (optional): base directory for local git checkouts. If omitted, the script uses `localRepoBaseDir` from `customizingConfig.json`, falling back to `/usr/local/fworch/etc/`.
- `--csvSeparator` (optional): csv delimiter used for owner and ip csv files. Allowed values are `,` and `;`. If omitted, the value from `customizingConfig.json` is used, falling back to `;`.
- `--filterColumn` (default: `Aktive Firewallregel`): owner CSV header used for filtering. Repeat the option to require matches in multiple columns.
- `--includeValues` (default: `Ja`): one or more values to include for the preceding `--filterColumn`. Repeat per filter column. If only one `--includeValues` group is provided for multiple filter columns, that same value set is reused for all of them.
- `--lifecycleState` (default: `Lifecycle State`): owner CSV header used to import `owner_lifecycle_state`.
- `--criticalityColumnHeader` (optional): owner CSV header used to import `criticality`; if omitted, `criticality` is not included in JSON output.
- `--criticalityRecertPeriodMapping` (optional): list of mappings `PREFIX:DAYS` (for example `1:360 2:360 3:180 4:180 5:180`). If `criticality` starts with `PREFIX`, `recert_period_days` is set to `DAYS`; otherwise default logic applies.
  Changing this mapping updates the imported owner interval on the next app data import; it does not reset completed recertification history, but open future recertification entries use the updated interval after recalculation.
- `--responsiblesColumns` (optional): grouped mapping `LEVEL:HEADER [HEADER ...]`, where each `HEADER` may be either an exact column name or a regex that may match zero or one CSV column. Example: `1:"^UserID$" "^UserID Vertreter$" 2:"^UserIDs Mitwirkende$" 3:"^UserID Leiter OE$"`. Imports `responsibles` into owner JSON using the configured levels and column order. Missing matches are ignored; ambiguous regexes are rejected.
- `--add_users_by_pattern` (optional): grouped mapping `LEVEL:PATTERN [LEVEL:PATTERN ...]` used to append generated users to `responsibles` without overwriting existing entries. Example: `1:"ROLE_@@AppId@@" 2:"A_@@AppPrefix@@_@@AppId@@_FW_RULEMGT"`.
- `--compositeIdFields` (optional): list of owner CSV headers used to build `app_id_external` as a composite key.
- `--compositeIdFieldsDelimiterStr` (default: empty): delimiter string used between composite id field values.
- `--compositeIdFieldsMaxLength` (optional): list of max lengths per composite field; values are truncated before joining. Length must match `--compositeIdFields`.
- Set `--filterColumn ""` to disable filtering completely.

Example:
`--filterColumn "Aktive Firewallregel" --includeValues "Ja" "Ausnahme" --filterColumn "Importieren" --includeValues "Ja"`

## Generate test owner data

`generate_owner_data.py` creates normalized owner JSON for local testing. Each generated owner has
a unique `APP-` application ID and a unique server address, so the output can be used directly as
input to `log_data_import/generate_log_data.py`.

```bash
python3 generate_owner_data.py 500 /path/to/app-data.json
```

The script refuses to replace an existing output file unless `--overwrite` is supplied.

Use `--reverse-dns-resolvable` to take the server addresses from a built-in list of public resolver
addresses with stable PTR records (for example `8.8.8.8`, `1.1.1.1`, `9.9.9.9`) instead of the
private `10.0.0.0/8` test network. Log data generated from such owners shows source or destination
names after the log data import. Every candidate is reverse-resolved on the generating host and
only resolvable addresses are used, so the owner count is limited to the number of resolvable
candidates (at most 32). The script fails without writing a file when fewer candidates resolve than
owners are requested.

```bash
python3 generate_owner_data.py 10 /path/to/app-data.json --reverse-dns-resolvable
```

`--no-reverse-dns-resolvable` explicitly selects the default private test network.

## Generate test area IP data

`../area_ip_data_import/generate_area_ip_data.py` creates area IP data JSON in the format imported by
the area IP data import (ImportIpDataJob). It reads an app-data JSON file and distributes its app
servers over `--area-count` areas (default 3) named `Generated Area 1`, `Generated Area 2`, ... with
the id strings `NA01`, `NA02`, ... Consecutive servers share an area, and every server becomes a subnet
named after the server. A server range which is not a single network is split into several subnets.

```bash
python3 ../area_ip_data_import/generate_area_ip_data.py /path/to/app-data.json /path/to/area-ip-data.json --area-count 5
```

To import the file, enter its path without the `.json` extension in Settings - Further Settings -
Modelling - "Path and Name of Subnet data import". The import replaces the complete area data:
areas which exist in FWORCH but not in the imported files are deleted. The script refuses to replace
an existing output file unless `--overwrite` is supplied.

## Generate matching app, log and area IP data

`../generate_app_and_log_data.py` generates normalized app-data JSON, compatible log-data JSON and
area IP data JSON in one command. By default it creates one log flow per generated application; every
log `app_id` and `destination` matches that application's `app_id_external` and server IP in the
app-data output. The area IP data covers the generated app servers as described above; use
`--area-count` to choose the number of areas.

```bash
python3 ../generate_app_and_log_data.py 20 /path/to/app-data.json /path/to/log-data.json /path/to/area-ip-data.json
```

Unlike `generate_owner_data.py`, this script uses reverse DNS resolvable server addresses by default
(see `--reverse-dns-resolvable` above), so the imported log data shows destination names. This
limits the number of applications to the resolvable candidates (at most 32). Use
`--no-reverse-dns-resolvable` to generate more applications with addresses of the private test
network instead:

```bash
python3 ../generate_app_and_log_data.py 500 /path/to/app-data.json /path/to/log-data.json /path/to/area-ip-data.json --no-reverse-dns-resolvable
```

Use `--log-count` to create a different number of flows. Additional flows are assigned round-robin
across the generated applications. The script refuses to overwrite any of the output files unless
`--overwrite` is supplied.

Use `--log-format csv` to write the log data as CSV instead:

```bash
python3 ../generate_app_and_log_data.py 20 /path/to/app-data.json /path/to/log-data.csv /path/to/area-ip-data.json --log-format csv
```

The default JSON output has a `logs` array. Each entry contains the matching `app_id` and
`destination`, plus `log_count`, `source`, `protocol`, `port`, and `action` fields accepted by the
log-data importer.

#### Settings via UI

In the FWORCH Web UI, go to Settings - Further Settings - Modelling and enter the full path to the script (leave out the extension) in "Path and Name of App data import", e.g.:
`/usr/local/fworch/scripts/customizing/app-data-import/get_owner_data_from_normalized_csvs`

Then click "Add". You can configure multiple import sources the same way.

## Importing from Tufin RLM

We provide a customizing script that fetches all owner/application data via the Tufin RLM API and converts the data into the expected normalized json format for the App Data Import.
Additionally we provide a script to convert Network Object data (Areas) from a .csv-File to the json format expected by the 
Subnet Data Import.

### Preparation

#### Files

In order to protect your credentials, copy the configuration file customizingConfig.json from the $FWORCH/scripts/customizing/modelling directory to the /etc/fworch/secrets directory and make sure only the fworch user has access (0x600).

#### FWO Configuration 

##### Custom config file

Adjust the settings in the config file /etc/fworch/secrets/customizingConfig.json as follows:

- username should be an admin user for Tufin RLM
- under ldapPath enter your standard LDAP path and make sure the user id parameter [USERID] is at the right place
- finally enter the path to your Tufin installation, e.g. https://tufin.cactus.de/ without any path informatin just ending with a "/"
- checkCertificates validates the TLS certificate of the RLM API against the host trust store; add the issuing CA there if RLM uses a self-signed or internal certificate. A config file without this key checks the certificate; set "checkCertificates": false only to switch checking off, which logs a warning on every run
- for the Subnet Data import enter the path to the .csv-File

```json
{
    "username": "user1",
    "password": "pwd1",
    "ldapPath": "CN={USERID},OU=Benutzer,DC=CACTUS,DC=DE",
    "apiBaseUri": "https://tufin.cactus.de/",
    "checkCertificates": true,
    "subnetData": "/usr/local/fworch/scripts/customizing/modelling/NwObjDataOrigExample.csv"
}
```

For testing purposes (e.g. if you do not have access to the RLM API yet), you may also specify a local JSON file for importing as follows:

    "apiBaseUri": "/usr/local/fworch/scripts/customizing/modelling/sampleOwnerDataOrig.json"


#### Settings via UI

Go the the Web UI of FWORCH and login as an admin user. Go to Settings - Further Settings - Modelling and enter the full path of the appropriate script in directory $FWORCH/scripts/customizing/modelling/ (note: leave out the extension!) into the field "Path and Name of App data import". For example for importing from RLM this would be:
/usr/local/fworch/scripts/customizing/modelling/getOwnersFromTufinRlm

Then click the "Add" button.

Note: you can enter several scripts for multiple import sources

With the same logic a script path for the Subnet Data import can be entered in "Path and Name of Subnet data import".
An example script is delivered at $FWORCH/scripts/customizing/modelling/convertNwObjDataExample.py

Then enter suitable scheduling information and click "Save".

## Open Issues

- write alerts when import fails
