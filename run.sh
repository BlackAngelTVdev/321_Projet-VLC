#!/usr/bin/env bash
# Compile puis lance le projet C#.
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$ROOT_DIR/src/ProjetVlc/ProjetVlc.csproj"
CONFIGURATION="${CONFIGURATION:-Debug}"

# SDK .NET présent sur cette machine (surchargable : DOTNET=/chemin/dotnet ./run.sh)
DEFAULT_DOTNET="/mnt/disque2/dev/321-Back-office/.dotnet/dotnet"

# 1. Trouver le SDK : $DOTNET, PATH, ./.dotnet, ~/.dotnet, puis le SDK local
DOTNET="${DOTNET:-}"
if [ -z "$DOTNET" ]; then
  DOTNET="$(command -v dotnet || true)"
fi
if [ -z "$DOTNET" ]; then
  for candidate in "$ROOT_DIR/.tools/dotnet/dotnet" "$ROOT_DIR/.dotnet/dotnet" \
                     "$HOME/.dotnet/dotnet" \
                     "/usr/share/dotnet/dotnet" "/usr/lib64/dotnet/dotnet" \
                     "/opt/dotnet/dotnet" "$DEFAULT_DOTNET"; do
    if [ -x "$candidate" ]; then
      DOTNET="$candidate"
      break
    fi
  done
fi
if [ -z "$DOTNET" ] || [ ! -x "$DOTNET" ]; then
  echo "Erreur : le SDK .NET est introuvable." >&2
  echo "Indique-le explicitement : DOTNET=/chemin/vers/dotnet ./run.sh" >&2
  echo "ou installe-le depuis https://dotnet.microsoft.com/download" >&2
  exit 1
fi

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

echo "==> SDK : $DOTNET ($("$DOTNET" --version))"
echo "==> Compilation ($CONFIGURATION)"
"$DOTNET" build "$PROJECT" -c "$CONFIGURATION"

echo "==> Lancement"
"$DOTNET" run --project "$PROJECT" -c "$CONFIGURATION" --no-build
