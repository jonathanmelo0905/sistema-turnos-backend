#!/usr/bin/env bash
# Solo desarrollo: deja la base local con la Barbería Demo recién creada y un periodo contable desde el día 1 del mes hasta
# hoy, sin cierres y con la caja de hoy abierta. BORRA TODAS LAS EMPRESAS LOCALES (menos la interna de la plataforma).
# Requisitos: API corriendo en https://localhost:7122 (seed-demo.mjs la usa), build Release al día
# (dotnet build -c Release) y Node 22 en el PATH.
# Uso (desde backend/): bash scripts/restablecer-demo.sh [yyyy-MM-dd]
set -euo pipefail
cd "$(dirname "$0")/.."
DESDE="${1:-$(date +%Y-%m-01)}"
export ASPNETCORE_ENVIRONMENT=Development

echo "1/4 Borrando las empresas locales…"
dotnet bin/Release/net8.0/AgendaApp.dll limpiar-local --confirmar | grep -E "conservan|borran" || true
echo "2/4 Creando la Barbería Demo…"
node scripts/seed-demo.mjs
echo "3/4 Periodo contable desde $DESDE…"
dotnet bin/Release/net8.0/AgendaApp.dll seed-contable "$DESDE" | grep -E "Demo contable|Caja de hoy|rror" || true
echo "4/4 Esquemas de pago…"
node scripts/esquemas-demo.mjs "$DESDE"
echo "Listo: entra con owner@demo.com / Demo1234*"
