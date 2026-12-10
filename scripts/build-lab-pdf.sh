#!/usr/bin/env bash
# Converts a lab submission markdown file to PDF: pandoc -> .docx (with docs/lab-parts/reference.docx
# styles) -> LibreOffice -> .pdf. Usage: scripts/build-lab-pdf.sh docs/lab-parts/part-1/part-1-lab-submission.md OUTPUT.pdf
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
INPUT="$1"
OUTPUT="$2"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

NAME="$(basename "${OUTPUT%.pdf}")"
pandoc "$INPUT" --from markdown --reference-doc "$ROOT/docs/lab-parts/reference.docx" \
    --resource-path "$(dirname "$INPUT")" -o "$WORK/$NAME.docx"
soffice --headless --convert-to pdf --outdir "$WORK" "$WORK/$NAME.docx" > /dev/null
mkdir -p "$(dirname "$OUTPUT")"
cp "$WORK/$NAME.pdf" "$OUTPUT"
cp "$WORK/$NAME.docx" "${OUTPUT%.pdf}.docx"
echo "Wrote $OUTPUT"
