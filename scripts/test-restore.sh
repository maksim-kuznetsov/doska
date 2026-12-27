#!/usr/bin/env bash
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$(mktemp -d)"
cleanup() {
    local status=$?
    if (( status != 0 )) && [[ -f "$fixture/output" ]]; then
        cat "$fixture/output" >&2
    fi
    rm -rf "$fixture"
}
trap cleanup EXIT
mkdir -p "$fixture/deploy" "$fixture/bin" "$fixture/media" "$fixture/snapshot/photos"
cp "$repo/deploy/restore.sh" "$repo/deploy/_common.sh" "$fixture/deploy/"
touch "$fixture/.env" "$fixture/docker-compose.prod.yml"
printf '%s\n' 'new photo' > "$fixture/snapshot/photos/new.jpg"
tar -czf "$fixture/media.tgz" -C "$fixture/snapshot" .
gzip -c > "$fixture/db.sql.gz" <<'SQL'
-- PostgreSQL database dump
CREATE TABLE restored (id integer);
-- PostgreSQL database dump complete
SQL
printf 'broken gzip\n' > "$fixture/broken.gz"
printf 'not a tar archive\n' | gzip > "$fixture/invalid.tar.gz"
printf 'not a database dump\n' | gzip > "$fixture/incomplete.sql.gz"
mkdir "$fixture/snapshot/.doska-restore"
tar -czf "$fixture/reserved.tgz" -C "$fixture/snapshot" .

export RESTORE_FIXTURE="$fixture"
export PATH="$fixture/bin:$PATH"
cat > "$fixture/bin/docker" <<'SH'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == compose && "$2" == -f && "$4" == --project-directory ]]
shift 5
case "$1" in
    run)
        printf 'media %s\n' "${12}" >> "$RESTORE_FIXTURE/events"
        export RESTORE_TEST_MEDIA="$RESTORE_FIXTURE/media"
        script="${10//\/var\/www\/media/\$RESTORE_TEST_MEDIA}"
        sh -eu -c "$script" sh "${12}"
        ;;
    stop)
        printf 'stop\n' >> "$RESTORE_FIXTURE/events"
        ;;
    up)
        printf 'up\n' >> "$RESTORE_FIXTURE/events"
        [[ "$*" == *'--wait --wait-timeout 180'* ]]
        [[ "${RESTORE_TEST_START_FAIL:-0}" != 1 ]]
        ;;
    exec)
        printf 'sql\n' >> "$RESTORE_FIXTURE/events"
        [[ "$*" == *'--single-transaction --set=ON_ERROR_STOP=1'* && "$*" == *'--file=-'* ]]
        cat > "$RESTORE_FIXTURE/applied.sql"
        [[ "${RESTORE_TEST_SQL_FAIL:-0}" != 1 ]]
        ;;
    *) exit 99 ;;
esac
SH
chmod +x "$fixture/bin/docker"

restore() {
    printf 'yes\n' | bash "$fixture/deploy/restore.sh" "$fixture/$1" "$fixture/$2" > "$fixture/output" 2>&1
}

expect_failure() {
    if restore "$1" "$2"; then
        cat "$fixture/output" >&2
        return 1
    fi
}

mkdir "$fixture/media/photos"
printf '%s\n' 'old photo' > "$fixture/media/photos/old.jpg"
printf '%s\n' 'old hidden file' > "$fixture/media/.old-file"
for pair in 'broken.gz media.tgz' 'db.sql.gz broken.gz' 'incomplete.sql.gz media.tgz' 'db.sql.gz invalid.tar.gz'; do
    read -r database archive <<< "$pair"
    expect_failure "$database" "$archive"
    [[ ! -e "$fixture/events" && -f "$fixture/media/photos/old.jpg" ]]
done

expect_failure db.sql.gz reserved.tgz
[[ "$(cat "$fixture/events")" == 'media stage' ]]
[[ -f "$fixture/media/photos/old.jpg" && ! -e "$fixture/media/.doska-restore" ]]

: > "$fixture/events"
export RESTORE_TEST_SQL_FAIL=1
expect_failure db.sql.gz media.tgz
unset RESTORE_TEST_SQL_FAIL
diff -u <(printf '%s\n' 'media stage' stop 'media replace' sql 'media rollback' up) "$fixture/events"
[[ -f "$fixture/media/photos/old.jpg" && -f "$fixture/media/.old-file" ]]
[[ ! -e "$fixture/media/photos/new.jpg" && ! -e "$fixture/media/.doska-restore" ]]

: > "$fixture/events"
restore db.sql.gz media.tgz || { cat "$fixture/output" >&2; exit 1; }
diff -u <(printf '%s\n' 'media stage' stop 'media replace' sql up 'media cleanup') "$fixture/events"
grep -Fxq 'DROP SCHEMA public CASCADE;' "$fixture/applied.sql"
grep -Fxq 'CREATE TABLE restored (id integer);' "$fixture/applied.sql"
[[ -f "$fixture/media/photos/new.jpg" && ! -e "$fixture/media/photos/old.jpg" ]]
[[ ! -e "$fixture/media/.old-file" && ! -e "$fixture/media/.doska-restore" ]]

printf '%s\n' 'existing photo' > "$fixture/media/photos/existing.jpg"
: > "$fixture/events"
export RESTORE_TEST_START_FAIL=1
expect_failure db.sql.gz media.tgz
unset RESTORE_TEST_START_FAIL
diff -u <(printf '%s\n' 'media stage' stop 'media replace' sql up) "$fixture/events"
[[ -f "$fixture/media/photos/new.jpg" ]]
[[ -f "$fixture/media/.doska-restore/previous/photos/existing.jpg" ]]

echo 'Restore regression checks passed.'
