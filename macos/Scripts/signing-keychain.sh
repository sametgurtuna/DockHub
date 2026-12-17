#!/bin/bash
# CI'da imza sertifikasini gecici bir anahtar zincirine yukler ve package-dmg.sh'in kullanacagi
# MAC_SIGNING_IDENTITY ile MAC_SIGNING_KEYCHAIN degerlerini $GITHUB_ENV'e (yoksa ekrana) yazar.
# Girdi: MAC_SIGNING_CERT (base64 .p12) ve MAC_SIGNING_PASSWORD ortam degiskenleri.
set -euo pipefail
: "${MAC_SIGNING_CERT:?MAC_SIGNING_CERT yok}"
: "${MAC_SIGNING_PASSWORD:?MAC_SIGNING_PASSWORD yok}"
TMP="${RUNNER_TEMP:-$(mktemp -d)}"
KC="$TMP/dockhub-signing.keychain-db"
KC_PASSWORD="$(head -c 1024 /dev/urandom | LC_ALL=C tr -dc 'A-Za-z0-9' | head -c 32)"

security delete-keychain "$KC" 2>/dev/null || true
security create-keychain -p "$KC_PASSWORD" "$KC"
security set-keychain-settings -lut 21600 "$KC"
security unlock-keychain -p "$KC_PASSWORD" "$KC"
printf '%s' "$MAC_SIGNING_CERT" | base64 --decode > "$TMP/dockhub-signing.p12"
security import "$TMP/dockhub-signing.p12" -k "$KC" -P "$MAC_SIGNING_PASSWORD" -T /usr/bin/codesign >/dev/null
rm -f "$TMP/dockhub-signing.p12"
security set-key-partition-list -S apple-tool:,apple: -s -k "$KC_PASSWORD" "$KC" >/dev/null
# codesign kimligi arama listesinden bulur; gecici zinciri listeye ekle.
security list-keychains -d user -s "$KC" $(security list-keychains -d user | tr -d '"')

# Kendinden imzali sertifika guvenilir sayilmaz, bu yuzden -v olmadan aranir; imza icin yine kullanilabilir.
IDENTITY="$(security find-identity -p codesigning "$KC" | awk '/^ *[0-9]+\)/ { print $2; exit }')"
[ -n "$IDENTITY" ] || { echo "Imza kimligi bulunamadi" >&2; exit 1; }
echo "Imza kimligi: $IDENTITY"
if [ -n "${GITHUB_ENV:-}" ]; then
  { echo "MAC_SIGNING_IDENTITY=$IDENTITY"; echo "MAC_SIGNING_KEYCHAIN=$KC"; } >> "$GITHUB_ENV"
else
  echo "export MAC_SIGNING_IDENTITY=$IDENTITY MAC_SIGNING_KEYCHAIN=$KC"
fi
