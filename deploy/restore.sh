#!/usr/bin/env bash
# Восстановление production из резервной копии. Перезаписывает базу и медиафайлы.
#
# Запуск:  bash deploy/restore.sh backups/db-<дата>.sql.gz backups/media-<дата>.tgz
# Параметр окружения:
#   COMPOSE_FILE  файл compose (по умолчанию docker-compose.prod.yml)
set -euo pipefail

show_help() {
    sed -n '2,6p' "$0" | sed 's/^# \{0,1\}//'
}

if [[ "${1:-}" == "-h" || "${1:-}" == "--help" ]]; then
    show_help
    exit 0
fi

if [[ $# -ne 2 ]]; then
    echo "Использование: bash deploy/restore.sh <дамп-базы.sql.gz> <архив-медиа.tgz>" >&2
    exit 1
fi

DB_FILE="$1"
MEDIA_FILE="$2"

for file in "$DB_FILE" "$MEDIA_FILE"; do
    if [[ ! -f "$file" ]]; then
        echo "Файл не найден: $file" >&2
        exit 1
    fi
done

ENV_MISSING_SUFFIX="."
source "$(dirname "${BASH_SOURCE[0]}")/_common.sh"

restore_dir="$(mktemp -d)"
media_staged=0
site_stopped=0
database_restored=0
site_started=0

# Оба каталога находятся в томе media-data: переключение делается через mv без копирования.
media_script="$(cat <<'SH'
root=/var/www/media
work="$root/.doska-restore"

move_entries() {
    for entry in "$1"/* "$1"/.[!.]* "$1"/..?*; do
        [ "$entry" != "$work" ] || continue
        if [ -e "$entry" ] || [ -L "$entry" ]; then
            mv "$entry" "$2/" || return 1
        fi
    done
}

case "$1" in
    stage)
        if ! (umask 077; mkdir "$work"); then
            echo 'В томе уже есть .doska-restore. Проверьте состояние предыдущего восстановления.' >&2
            exit 1
        fi
        trap 'rm -rf "$work"' EXIT
        mkdir "$work/new" "$work/previous"
        tar -xzf - -C "$work/new"
        if [ -e "$work/new/.doska-restore" ] || [ -L "$work/new/.doska-restore" ]; then
            echo 'Архив содержит служебный каталог .doska-restore.' >&2
            exit 1
        fi
        trap - EXIT
        ;;
    replace)
        move_entries "$root" "$work/previous"
        touch "$work/publishing"
        move_entries "$work/new" "$root"
        ;;
    rollback)
        if [ -f "$work/publishing" ]; then
            move_entries "$root" "$work/new"
            rm "$work/publishing"
        fi
        move_entries "$work/previous" "$root"
        rm -rf "$work"
        ;;
    cleanup)
        rm -rf "$work"
        ;;
esac
SH
)"

media() {
    compose run --rm --no-deps -T --entrypoint sh api -eu -c "$media_script" sh "$1"
}

finish() {
    local status=$?
    trap - EXIT

    if (( media_staged && !database_restored )); then
        if media rollback; then
            if (( site_stopped )); then
                compose up -d --wait --wait-timeout 180 || status=1
            fi
        else
            echo 'Не удалось вернуть медиа. Предыдущие файлы сохранены в .doska-restore/previous; сайт не перезапущен.' >&2
            status=1
        fi
    elif (( database_restored && !site_started )); then
        echo 'База и медиа восстановлены, но сайт не прошёл проверку запуска. Предыдущие медиа сохранены в .doska-restore/previous.' >&2
    fi

    rm -f "$restore_dir/restore.sql" "$restore_dir/media.entries"
    rmdir "$restore_dir"
    exit "$status"
}
trap finish EXIT

echo "Проверка резервных копий..."
{
    printf '%s\n' 'DROP SCHEMA public CASCADE;' 'CREATE SCHEMA public;'
    gzip -dc -- "$DB_FILE"
} > "$restore_dir/restore.sql"
if ! grep -Fxq -- '-- PostgreSQL database dump' "$restore_dir/restore.sql" \
    || ! grep -Fxq -- '-- PostgreSQL database dump complete' "$restore_dir/restore.sql"; then
    echo 'Файл не содержит полный SQL-дамп pg_dump.' >&2
    exit 1
fi
gzip -t -- "$MEDIA_FILE"
if ! tar -tzf "$MEDIA_FILE" > "$restore_dir/media.entries" || [[ ! -s "$restore_dir/media.entries" ]]; then
    echo 'Файл не содержит читаемый архив медиафайлов.' >&2
    exit 1
fi

echo "Восстановление перезапишет базу данных и медиафайлы."
echo "  база:  $DB_FILE"
echo "  медиа: $MEDIA_FILE"
read -r -p "Продолжить? Введите yes: " answer
if [[ "$answer" != "yes" ]]; then
    echo "Отменено."
    exit 1
fi

echo "Подготовка медиафайлов..."
media stage < "$MEDIA_FILE"
media_staged=1

echo "Остановка сайта..."
site_stopped=1
compose stop web api

echo "Переключение медиафайлов..."
media replace

echo "Восстановление базы..."
compose exec -T postgres sh -c \
    'psql --single-transaction --set=ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" --file=-' \
    < "$restore_dir/restore.sql"
database_restored=1

echo "Запуск сайта..."
compose up -d --wait --wait-timeout 180
site_started=1
media cleanup

echo "Готово. Проверьте состояние и здоровье:"
echo "  docker compose -f \"$COMPOSE_FILE\" ps"
echo "  curl -fsS https://<домен>/api/health"
