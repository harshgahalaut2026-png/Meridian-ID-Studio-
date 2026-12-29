#!/usr/bin/env bash
# Regenerates FILE_MANIFEST.md (run from the repository root).
set -e
{
  echo "# FILE_MANIFEST"; echo
  echo "Generated: $(date -u +%Y-%m-%dT%H:%MZ). Lines are counted per file; regenerate with scripts/make-manifest.sh."; echo
  echo '| File | Lines |'; echo '|---|---|'
  find . -type f ! -path './.git/*' ! -path '*/bin/*' ! -path '*/obj/*' ! -name 'FILE_MANIFEST.md' | sort | while read -r f; do
    echo "| ${f#./} | $(wc -l < "$f") |"
  done
} > FILE_MANIFEST.md
