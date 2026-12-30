#!/usr/bin/env bash
# Copies the plugin and the theme into an Obsidian vault. Notes and settings are not touched.
# Usage: bash install.sh "/path/to/your/vault"
set -euo pipefail

if [ $# -ne 1 ]; then
  echo 'Usage: bash install.sh "/path/to/your/vault"' >&2
  exit 1
fi

vault=$1
settings="$vault/.obsidian"
here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

if [ ! -d "$settings" ]; then
  echo "No Obsidian vault found at: $vault" >&2
  echo 'Give the folder that holds your notes, and open it in Obsidian once before installing.' >&2
  exit 1
fi

mkdir -p -- "$settings/plugins/minimal-wysiwyg" "$settings/themes/Black Minimal"
cp -- "$here/plugin/minimal-wysiwyg/"* "$settings/plugins/minimal-wysiwyg/"
cp -- "$here/theme/Black Minimal/"* "$settings/themes/Black Minimal/"

echo 'Installed. Now restart Obsidian and follow "Turn it on" in the README.'
