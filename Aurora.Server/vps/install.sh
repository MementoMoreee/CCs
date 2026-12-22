#!/bin/bash
# First installation only. No package manager, sysctls or firewall changes.
set -euo pipefail
umask 077
cd -- "$(dirname -- "$0")"
fail() { echo "Остановка. $*" >&2; exit 1; }
[[ ${1:-} == --check || $# == 0 ]] || fail 'Используйте bash install.sh [--check]'
[[ $(uname -m) == x86_64 ]] || fail 'Нужна архитектура x86_64.'
. /etc/os-release
[[ $ID == ubuntu && $VERSION_ID == 26.04 ]] || fail 'Комплект рассчитан на Ubuntu 26.04.'
[[ -d /run/systemd/system ]] || fail 'Нужен работающий systemd.'
for tool in systemctl systemd-analyze python3 curl ss sha256sum openssl; do
    command -v "$tool" >/dev/null || fail "Отсутствует $tool."
done
sha256sum --quiet -c SHA256SUMS || fail 'Проверка комплекта не прошла.'
for path in /opt/aurora-link /etc/aurora-link /var/lib/aurora-link /var/lib/private/aurora-link /etc/systemd/system/aurora-{link,cert}.{timer,service}; do
    [[ ! -e $path && ! -L $path ]] || fail "Уже существует $path. Повторная установка отменена."
done
used=$(ss -H -ltn 'sport = :5187')
[[ -z "$used" ]] || fail 'Занят TCP 5187. Существующую службу Aurora можно обновить через update.sh.'
available=$(awk '/^MemAvailable:/{print int($2/1024)}' /proc/meminfo)
echo "Доступно памяти $available МиБ."
(( available >= 240 )) || fail 'Мало доступной памяти для первого запуска. Текущие службы оставлены без изменений.'
(( $(df -Pk /opt | awk 'END{print $4}') > 210000 )) || fail 'Нужно около 210 МиБ свободного места.'
echo 'Проверка пройдена. Используется 127.0.0.1:5187.'
if [[ ${1:-} == --check ]]; then exit 0; fi
(( EUID == 0 )) || fail 'Запустите установку от root.'
echo 'Устанавливается сервер миров Aurora Play 2.5.'
read -rp 'Продолжить установку и включить автозапуск? [y/N] ' choice
[[ $choice == y || $choice == Y ]] || exit 0
install -d -m 755 /opt/aurora-link
cp -R app runtime /opt/aurora-link/
chown -R root:root /opt/aurora-link
chmod -R u=rwX,go=rX /opt/aurora-link
install -m 755 https.sh /opt/aurora-link/
install -d -m 700 /etc/aurora-link
openssl rand -hex 16 > /etc/aurora-link/group
install -m 644 aurora-link.service aurora-cert.timer aurora-cert.service /etc/systemd/system/
systemd-analyze verify --man=no /etc/systemd/system/aurora-{link.service,cert.service,cert.timer}
systemctl daemon-reload
systemctl enable --now aurora-link.service
for i in {1..30}; do
    if curl --noproxy '*' -fsS --max-time 2 http://127.0.0.1:5187/v2/health 2>/dev/null | grep -q 'Aurora Play 2.5'; then
        echo 'Aurora Link запущен. Для просмотра пароля выполните на VPS cat /etc/aurora-link/group. Пароль не публикуйте.'
        echo 'Для доступа из интернета по HTTPS выполните /opt/aurora-link/https.sh'
        exit 0
    fi
    sleep 1
done
fail 'Проверьте journalctl -u aurora-link -n 25 --no-pager'
