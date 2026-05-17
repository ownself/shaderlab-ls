#!/usr/bin/env bash
# LSP E2E test for shaderlab-ls (stdin/stdout pipe version)
set -e

LSP_BIN="H:/Projects/ShaderLab/shaderlab-ls/Server/shaderlab-ls/bin/Release/net8.0/win-x64/publish/shaderlab-ls.exe"
SHADER_FILE="e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader"

echo "=== LSP E2E Test ==="

# Build LSP messages with Content-Length framing
make_frame() {
    local json="$1"
    local len=${#json}
    printf "Content-Length: %d\r\n\r\n%s" "$len" "$json"
}

# Read shader file
SHADER_TEXT=$(cat "$SHADER_FILE")

# Escape for JSON (single-pass: backslash, quotes, newlines)
escape_json() {
    echo -n "$1" | sed 's/\\/\\\\/g; s/"/\\"/g; s/$/\\n/g' | tr -d '\n'
}

SHADER_ESC=$(escape_json "$SHADER_TEXT")

# Build test messages
INIT='{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{"textDocument":{"completion":{"completionItem":{"snippetSupport":false}},"hover":{"contentFormat":["markdown"]},"signatureHelp":{"signatureInformation":{"parameterInformation":{"labelOffsetSupport":true}}}}},"processId":null,"rootUri":"file:///e:/Projects/Unities/UnitySpriteGPUInstancing"}}'

INITIALIZED='{"jsonrpc":"2.0","method":"initialized","params":{}}'

COMPLETION='{"jsonrpc":"2.0","id":2,"method":"textDocument/completion","params":{"textDocument":{"uri":"file:///e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader"},"position":{"line":53,"character":23}}}'

HOVER='{"jsonrpc":"2.0","id":3,"method":"textDocument/hover","params":{"textDocument":{"uri":"file:///e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader"},"position":{"line":53,"character":30}}}'

SIGHELP='{"jsonrpc":"2.0","id":4,"method":"textDocument/signatureHelp","params":{"textDocument":{"uri":"file:///e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader"},"position":{"line":53,"character":34}}}'

EXIT='{"jsonrpc":"2.0","method":"exit","params":null}'

# Combine all messages into one stream
FULL_STREAM=""
FULL_STREAM+=$(make_frame "$INIT")
FULL_STREAM+=$(make_frame "$INITIALIZED")
FULL_STREAM+=$(make_frame "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"file:///e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"$SHADER_ESC\"}}}")
FULL_STREAM+=$(make_frame "$COMPLETION")
FULL_STREAM+=$(make_frame "$HOVER")
FULL_STREAM+=$(make_frame "$SIGHELP")
FULL_STREAM+=$(make_frame "$EXIT")

echo "[1] Sending LSP initialize + didOpen + completion + hover + signatureHelp..."
RESPONSE=$(echo -n "$FULL_STREAM" | timeout 5 "$LSP_BIN" 2>/dev/null || true)

echo ""
echo "[2] Checking completion response..."
echo "$RESPONSE" | grep -o '"label":"[^"]*"' | head -15 || echo "   (no completion labels found)"

echo ""
echo "[3] Checking hover response..."
echo "$RESPONSE" | grep -o '"kind":"markdown".*"value":"[^"]*"' | head -3 || echo "   (no hover content found)"

echo ""
echo "[4] Checking signatureHelp response..."
echo "$RESPONSE" | grep -o '"label":"[^"]*"' | tail -10 || echo "   (no signature labels found)"

echo ""
echo "[5] Checking overall response count..."
COMP_COUNT=$(echo "$RESPONSE" | grep -c '"completionItem\|"label"' || echo 0)
echo "   Response bytes: $(echo "$RESPONSE" | wc -c)"
echo "   Contains 'completion': $(echo "$RESPONSE" | grep -c 'completion' || echo 0)"
echo "   Contains 'hover': $(echo "$RESPONSE" | grep -c '"hover"' || echo 0)"
echo "   Contains 'signatureHelp': $(echo "$RESPONSE" | grep -c 'signatureHelp' || echo 0)"

echo ""
echo "=== Test Complete ==="