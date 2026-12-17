#!/bin/bash
# DockHub'in Mac surumleri icin kendinden imzali, sabit bir kod imzalama sertifikasi uretir (1.7).
# macOS Erisilebilirlik iznini imzaya baglar: her surum ayni sertifikayla imzalanirsa izin guncellemelerde kalir.
# Bir kez calistir; cikan iki degeri GitHub sirri olarak ekle (docs/mac-signing.md). Mac gerekmez: Mac'te
# LibreSSL'le, Windows'ta Git Bash'in OpenSSL 3'uyle, Linux'ta OpenSSL'le calisir.
# Kullanim: Scripts/make-signing-cert.sh <cikti klasoru> [parola]   (OPENSSL=... baska bir openssl secer)
set -euo pipefail
OUT="${1:?cikti klasoru ver}"
PASSWORD="${2:-$(head -c 1024 /dev/urandom | LC_ALL=C tr -dc 'A-Za-z0-9' | head -c 32)}"
NAME="DockHub Self-Signed"
if [ -z "${OPENSSL:-}" ]; then
  OPENSSL=/usr/bin/openssl
  [ -x "$OPENSSL" ] || OPENSSL=openssl
fi
# OpenSSL 3 .p12'yi varsayilan olarak AES ve SHA-256 ile sifreler; macOS'un `security import`'u onu okuyamaz.
# Eski, macOS'un okudugu bicim (3DES, SHA-1 MAC) acikca secilir. LibreSSL ve OpenSSL 1.1 zaten onu yazar.
P12_FORMAT=()
case "$("$OPENSSL" version)" in
  "OpenSSL 3"*|"OpenSSL 4"*) P12_FORMAT=(-certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1) ;;
esac
echo "openssl: $("$OPENSSL" version)"

mkdir -p "$OUT"
chmod 700 "$OUT"
cat > "$OUT/cert.cnf" <<CNF
[req]
distinguished_name = dn
x509_extensions = ext
prompt = no
[dn]
CN = $NAME
[ext]
basicConstraints = critical, CA:FALSE
keyUsage = critical, digitalSignature
extendedKeyUsage = critical, codeSigning
subjectKeyIdentifier = hash
CNF

"$OPENSSL" req -x509 -newkey rsa:2048 -nodes -days 3650 -config "$OUT/cert.cnf" \
  -keyout "$OUT/key.pem" -out "$OUT/cert.pem" 2>/dev/null
"$OPENSSL" pkcs12 -export -inkey "$OUT/key.pem" -in "$OUT/cert.pem" -name "$NAME" \
  ${P12_FORMAT[@]+"${P12_FORMAT[@]}"} -passout "pass:$PASSWORD" -out "$OUT/dockhub-signing.p12"
# Parolayla geri okunabildigini dogrula.
"$OPENSSL" pkcs12 -in "$OUT/dockhub-signing.p12" -passin "pass:$PASSWORD" -nokeys -noout
rm -f "$OUT/key.pem" "$OUT/cert.cnf"
base64 < "$OUT/dockhub-signing.p12" | tr -d '\n' > "$OUT/MAC_SIGNING_CERT.txt"
printf '%s' "$PASSWORD" > "$OUT/MAC_SIGNING_PASSWORD.txt"
chmod 600 "$OUT"/*

echo "Hazir: $OUT"
echo "  MAC_SIGNING_CERT.txt     -> GitHub sirri MAC_SIGNING_CERT"
echo "  MAC_SIGNING_PASSWORD.txt -> GitHub sirri MAC_SIGNING_PASSWORD"
echo "  dockhub-signing.p12      -> guvenli bir yerde sakla; kaybolursa izin bir kez daha istenir"
