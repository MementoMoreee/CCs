#!/bin/bash
# Optional HTTPS on a dedicated port. No changes to any other web server.
set -euo pipefail
umask 077
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
fail() { echo "Остановка. $*" >&2; exit 1; }
(( EUID == 0 )) || fail 'Запустите от root.'
cd /etc/aurora-link
exec 9>.acme.lock
flock -n 9 || fail 'Обновление уже выполняется.'
drop=/etc/systemd/system/aurora-link.service.d
mode=${1:-setup}
if [[ "$mode" == setup ]]; then
    used=$(ss -H -ltn 'sport = :80')
    [[ -z "$used" ]] || fail 'TCP 80 уже используется. Не останавливайте VPN или веб-сервер.'
    if [[ ! -f $drop/https.conf ]]; then
        used=$(ss -H -ltn 'sport = :18443')
        [[ -z "$used" ]] || fail 'TCP 18443 уже используется.'
    fi
    echo 'Для выпуска и продления сертификата нужен доступ извне на TCP 80, для друзей на TCP 18443.'
    echo 'Скрипт скачает lego с GitHub, укажет IP в публичном сертификате и отправит email в Let’s Encrypt.'
    echo 'При активации HTTPS или смене сертификата Aurora Link кратковременно перезапустится.'
    echo 'Условия Let’s Encrypt https://letsencrypt.org/repository/'
    read -rp 'Согласны с условиями и выпуском? [y/N] ' consent
    [[ "$consent" == y || "$consent" == Y ]] || exit 0
    read -rp 'Публичный IPv4 сервера без порта: ' addr
    python3 -c 'import ipaddress,sys
ip=ipaddress.IPv4Address(sys.argv[1])
sys.exit(0 if ip.is_global and not ip.is_multicast and not ip.is_reserved else 1)' "$addr" || fail 'Нужен публичный IPv4.'
    if [[ -f ip && $(<ip) != "$addr" ]]; then fail 'Уже выбран другой адрес.'; fi
    read -rp 'Email для учётной записи Let’s Encrypt: ' mail
    [[ "$mail" == ?*@?*.?* ]] || fail 'Проверьте email.'
    printf '%s\n' "$addr" >ip
    printf '%s\n' "$mail" >email
elif [[ "$mode" != --renew ]]; then
    fail 'Неизвестный аргумент.'
fi
addr=$(<ip)
mail=$(<email)
bin=/opt/aurora-link/lego
if [[ ! -x "$bin" ]]; then
    tmp=$(mktemp -d)
    trap 'rm -f -- "$tmp/lego.tgz" "$tmp/lego"; rmdir "$tmp"' EXIT
    curl -fsSL --proto '=https' --proto-redir '=https' --max-time 150 'https://github.com/go-acme/lego/releases/download/v5.10.3/lego_v5.10.3_linux_amd64.tar.gz' -o "$tmp/lego.tgz"
    echo "7cc659e72831edb002a772269b8c23eddb258f620ab2b3406bda52ea3223aa24  $tmp/lego.tgz" | sha256sum -c
    tar -xzf "$tmp/lego.tgz" -C "$tmp" lego
    install -m 755 "$tmp/lego" "$bin"
fi
"$bin" run --server letsencrypt --path /etc/aurora-link/acme --cert.name aurora --accept-tos --email "$mail" --domains "$addr" --profile shortlived --http --http.address 0.0.0.0:80 --renew-days 2
cert=/etc/aurora-link/acme/certificates/aurora
openssl x509 -in "$cert.crt" -noout -checkip "$addr" |grep -q 'does match' || fail 'Сертификат не соответствует IP.'
digest=$(sha256sum "$cert.crt")
if [[ ! -f "$drop/https.conf" ]]; then
    install -d -m 755 "$drop"
    cat > "$drop/https.conf" <<UNIT
[Service]
LoadCredential=chain.pem:$cert.crt
LoadCredential=key.pem:$cert.key
Environment="ASPNETCORE_URLS=http://127.0.0.1:5187;https://0.0.0.0:18443"
Environment=ASPNETCORE_Kestrel__Certificates__Default__Path=%d/chain.pem
Environment=ASPNETCORE_Kestrel__Certificates__Default__KeyPath=%d/key.pem
UNIT
    systemctl daemon-reload
fi
if [[ ! -f deployed || $(<deployed) != "$digest" ]]; then
    systemctl restart aurora-link
    for i in {1..25}; do
        if curl --noproxy '*' -fsS --connect-to "$addr:18443:127.0.0.1:18443" --max-time 2 "https://$addr:18443/health" 2>/dev/null | grep -q 'Aurora Link'; then
            printf '%s\n' "$digest" > deployed
            break
        fi
        sleep 1
    done
    [[ -f deployed && $(<deployed) == "$digest" ]] || fail 'Проверка HTTPS не прошла. Проверьте journalctl -u aurora-link.'
fi
if [[ "$mode" == setup ]]; then systemctl enable --now aurora-cert.timer; fi
echo "Адрес для лаунчера https://$addr:18443"
