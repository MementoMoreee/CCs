#!/bin/bash
# Upgrade only Aurora Link, keeping the runtime, group credential and HTTPS configuration.
set -euo pipefail
umask 077
cd -- "$(dirname -- "$0")"
fail() { echo "Остановка. $*" >&2; exit 1; }
(( EUID == 0 )) || fail 'Запустите от root.'
root=/opt/aurora-link
unit=/etc/systemd/system/aurora-link.service
cfg=/etc/aurora-link
[[ -x $root/runtime/dotnet && -s $root/app/Aurora.Server.dll && -f $unit && -s $cfg/group ]] ||
    fail 'Не найдена установка Aurora VPS. Этот пакет предназначен для обновления.'
exec 9>"$cfg/.acme.lock"
flock -n 9 || fail 'Идёт продление сертификата. Повторите позже.'
sha256sum --quiet -c SHA256SUMS || fail 'Повреждён комплект обновления.'
"$root/runtime/dotnet" --list-runtimes |grep -q 'Microsoft.AspNetCore.App 10[.]' || fail 'Нужен ASP.NET Core Runtime 10.'
if [[ -f $unit.d/https.conf ]]; then
    [[ -s $cfg/ip ]] || fail 'Не найден адрес HTTPS.'
    addr=$(<"$cfg/ip")
fi
check() {
    curl --noproxy '*' -fsS --max-time 3 http://127.0.0.1:5187/v2/health 2>/dev/null | grep -Fxq '"Aurora Play 2.5"' || return 1
    if [[ -n ${addr:-} ]]; then
        curl --noproxy '*' -fsS --max-time 4 --connect-to "$addr:18443:127.0.0.1:18443" "https://$addr:18443/v2/health" 2>/dev/null |grep -Fxq '"Aurora Play 2.5"' || return 1
    fi
}
old=0
if grep -q '^PartOf=aurora-zt.service$' "$unit"; then
    [[ -f /etc/systemd/system/aurora-zt.service ]] && grep -q '^ExecStart=/opt/aurora-link/zerotier-one ' /etc/systemd/system/aurora-zt.service ||
        fail 'Нестандартная служба контроллера. Изменения не внесены.'
    old=1
fi
saved=$(mktemp -d "$root/backup-XXXXXXXX")
echo "Резервная копия $saved"
cp -a "$unit" "$saved/"
rollback() {
    trap - EXIT INT TERM
    echo 'Не удалось запустить обновление, восстанавливаю предыдущую версию.' >&2
    systemctl stop aurora-link.service || true
    if [[ -e "$saved/original" ]]; then
        if [[ -e "$root/app" ]]; then mv "$root/app" "$saved/failed"; fi
        mv "$saved/original" "$root/app"
    fi
    cp -a "$saved/aurora-link.service" "$unit"
    systemctl daemon-reload
    if (( old )); then systemctl enable --now aurora-zt.service; fi
    systemctl restart aurora-link.service
    exit 1
}
install -d -m 755 "$saved/new"
install -m 644 app/Aurora.Server.dll app/Aurora.Server.*json "$saved/new/"
trap rollback EXIT
trap 'exit 1' INT TERM
systemctl stop aurora-link.service
mv "$root/app" "$saved/original"
mv "$saved/new" "$root/app"
install -m 644 aurora-link.service "$unit"
systemctl daemon-reload
systemctl restart aurora-link.service
wait_ready() {
    for i in {1..25}; do
        if check; then return 0; fi
        sleep 1
    done
    return 1
}
wait_ready
if (( old )); then
    systemctl disable --now aurora-zt.service
    wait_ready
fi
trap - EXIT INT TERM
echo 'Aurora Play 2.5 запущена. Пароль и сертификат сохранены.'
if [[ -n ${addr:-} ]]; then echo "Для лаунчера https://$addr:18443"; fi
