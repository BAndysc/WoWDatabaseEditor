#!/bin/bash
# Downloads the latest world database of every supported core and imports it into a
# persistent local database (ci_<Core>), dropping the previous one first. Unlike
# database_test.sh it neither runs DatabaseTester nor drops the database afterwards -
# use it to keep local ci_* databases fresh for DatabaseTester runs.
#
# TrinityCore based cores get the latest full TDB release (with data) when there is one,
# then the updates on top of it; set BASE=dev to import the structure only dump instead.
# Free disk space is printed before every core and the script stops when less than
# MIN_FREE_GB (default 4) is left.
#
# Usage: ./refresh_databases.sh [host] [port] <user> <password> [mysql path] [core filter]
#   core filter (optional): only refresh cores whose tag contains this substring,
#   e.g. ./refresh_databases.sh localhost 3306 user pass mysql TrinityWrath
set -e

HOST="${1:-localhost}"
PORT="${2:-3306}"
USER="${3:?usage: ./refresh_databases.sh [host] [port] <user> <password> [mysql path] [core filter]}"
PASSWORD="${4:?missing password}"
MYSQL_PATH="${5:-mysql}"
FILTER="${6:-}"

BASE="${BASE:-full}"
MIN_FREE_GB="${MIN_FREE_GB:-4}"

export MYSQL_PWD="$PASSWORD"
MYSQL=("$MYSQL_PATH" -h "$HOST" -P "$PORT" -u "$USER")

# the imports are big, don't write them to the binary log as well (needs a privileged user)
if "${MYSQL[@]}" --init-command="SET sql_log_bin=0" -e "SELECT 1" >/dev/null 2>&1; then
    MYSQL+=(--init-command="SET sql_log_bin=0")
fi

FREE_GB() { df -Pk "$1" | awk 'NR==2 { printf "%.1f", $4 / 1048576 }'; }
CHECK_SPACE() {
    local free
    free="$(FREE_GB "$WORKDIR")"
    echo "--- free disk space: ${free} GB"
    if awk -v f="$free" -v m="$MIN_FREE_GB" 'BEGIN { exit !(f < m) }'; then
        echo "less than ${MIN_FREE_GB} GB of free disk space left, stopping" >&2
        exit 1
    fi
}

# prints the download url of the newest release asset whose tag matches the pattern
LATEST_RELEASE_ASSET() { # <repo url> <tag regex>
    curl -fsSL "https://api.github.com/repos/${1#https://github.com/}/releases?per_page=50" | python3 -c '
import json, re, sys
for release in json.load(sys.stdin):
    if re.search(sys.argv[1], release["tag_name"]):
        for asset in release["assets"]:
            if asset["name"].endswith(".7z") and "hotfixes" not in asset["name"]:
                print(asset["browser_download_url"])
                sys.exit(0)
' "$2"
}

if command -v 7z >/dev/null 2>&1; then
    EXTRACT() { 7z e "$1"; }
elif command -v 7zz >/dev/null 2>&1; then
    EXTRACT() { 7zz e "$1"; }
else
    EXTRACT() { unzip -o -j "$1"; }
fi

URLs=( 'https://github.com/TrinityCore/TrinityCore' 'https://github.com/TrinityCore/TrinityCore' 'https://github.com/The-Cataclysm-Preservation-Project/TrinityCore' 'https://github.com/azerothcore/azerothcore-wotlk' 'https://github.com/cmangos/wotlk-db' 'https://github.com/cmangos/tbc-db' 'https://github.com/cmangos/classic-db' )
BRANCHEs=( 'master' '3.3.5' 'master' 'master' 'master' 'master' 'master' )
UPDATEs=( 'master' '3.3.5' '4.3.4' '' '' '' '' )
COREs=( 'TrinityMaster' 'TrinityWrath' 'TrinityCata' 'Azeroth' 'CMaNGOS-WoTLK' 'CMaNGOS-TBC' 'CMaNGOS-Classic' )
MANGOSFILEs=( '' '' '' '' 'wotlk' 'tbc' 'classic' )
TYPEs=( 'TC' 'TC' 'TC' 'TC' 'CMANGOS' 'CMANGOS' 'CMANGOS' )
# tag of the full TDB releases of the core (empty = the core has no such releases)
TDBTAGs=( '^TDB1[0-9]' '^TDB335' '^TDB434' '' '' '' '' )

WORKDIR="$(mktemp -d)"
trap 'rm -rf "$WORKDIR"' EXIT
cd "$WORKDIR"

for index in ${!URLs[*]}; do
    CORE="${COREs[$index]}"

    if [ -n "$FILTER" ] && [[ "$CORE" != *"$FILTER"* ]]; then
        continue
    fi

    DB="ci_${CORE//-/_}"
    echo "=== $CORE -> $DB"
    CHECK_SPACE

    "${MYSQL[@]}" -e "DROP DATABASE IF EXISTS \`$DB\`"
    "${MYSQL[@]}" -e "CREATE DATABASE \`$DB\`"

    rm -rf Repo
    git clone \
        -b "${BRANCHEs[$index]}" \
        --depth 1 \
        --filter=blob:none \
        --sparse \
        "${URLs[$index]}" Repo
    cd Repo

    if [ "${TYPEs[$index]}" = "CMANGOS" ]; then
        curl -L "${URLs[$index]}/releases/download/latest/${MANGOSFILEs[$index]}-world-db.zip" -o "${MANGOSFILEs[$index]}-world-db.zip"
        EXTRACT "${MANGOSFILEs[$index]}-world-db.zip"
        "${MYSQL[@]}" "$DB" < "${MANGOSFILEs[$index]}mangos.sql"
    else
        git sparse-checkout set sql/base/dev
        git sparse-checkout add "sql/updates/world/${UPDATEs[$index]}"
        git sparse-checkout add data/sql/base/db_world/
        git sparse-checkout add data/sql/updates/db_world/

        if [ -f "sql/base/dev/world_database.sql" ];
        then
            TDB_URL=""
            if [ "$BASE" = "full" ] && [ -n "${TDBTAGs[$index]}" ]; then
                TDB_URL="$(LATEST_RELEASE_ASSET "${URLs[$index]}" "${TDBTAGs[$index]}" || true)"
            fi

            TDB_SQL=""
            if [ -n "$TDB_URL" ]; then
                echo "--- downloading $TDB_URL"
                mkdir tdb
                if (cd tdb && curl -fL "$TDB_URL" -o tdb.7z && EXTRACT tdb.7z >/dev/null && rm tdb.7z); then
                    TDB_SQL="$(ls tdb/*world*.sql 2>/dev/null | head -n 1)"
                fi
            fi

            if [ -n "$TDB_SQL" ]; then
                echo "--- importing $TDB_SQL"
                "${MYSQL[@]}" "$DB" < "$TDB_SQL"
            else
                echo "--- importing base world_database.sql"
                "${MYSQL[@]}" "$DB" < sql/base/dev/world_database.sql
            fi
            rm -rf tdb

            for i in sql/updates/world/${UPDATEs[$index]}/*.sql
            do
                echo "--- $i"
                "${MYSQL[@]}" "$DB" < "${i}"
            done
        else
            # AzerothCore: skip updates already contained in the base dump (updates.sql lists
            # them as ('2026_01_01_00.sql','<hash>','RELEASED',...) tuples, one per line)
            grep -oE "[0-9]{4}_[0-9]{2}_[0-9]{2}_[0-9]+\.sql" data/sql/base/db_world/updates.sql | sort -u | while read -r applied; do
                rm -f "data/sql/updates/db_world/$applied"
            done

            rm -rf data/sql/updates/db_world/2024_03_04_00.sql || true

            for i in data/sql/base/db_world/*.sql
            do
                echo "--- $i"
                "${MYSQL[@]}" "$DB" < "${i}"
            done

            for i in data/sql/updates/db_world/*.sql
            do
                echo "--- $i"
                "${MYSQL[@]}" "$DB" < "${i}"
            done
        fi
    fi

    cd ..
    rm -rf Repo
    echo "=== $CORE done"
done

echo "ALL DONE"
