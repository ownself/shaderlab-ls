#!/usr/bin/env bash
# LSP Phase 2 E2E test for shaderlab-ls (stdin/stdout pipe version)
# Tests: documentSymbol, workspaceSymbol, definition, references, rename, formatting
# INT.4: End-to-end verification
set -e

LSP_BIN="H:/Projects/ShaderLab/shaderlab-ls/Server/shaderlab-ls/bin/Release/net8.0/win-x64/publish/shaderlab-ls.exe"
PROJECT_DIR="E:/Projects/Unities/UnitySpriteGPUInstancing"
SHADER_FILE="$PROJECT_DIR/Assets/Resources/BlinnPhong.shader"
SHADER_URI="file:///E:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader"

echo "=== LSP Phase 2 E2E Test ==="
echo "Project: $PROJECT_DIR"
echo "Shader:  $SHADER_FILE"

# Check if LSP binary exists
if [ ! -f "$LSP_BIN" ]; then
    echo "ERROR: LSP binary not found at $LSP_BIN"
    echo "Build with: cd Server/shaderlab-ls && dotnet publish -c Release"
    exit 1
fi

# Build LSP messages with Content-Length framing
make_frame() {
    local json="$1"
    local len=${#json}
    printf "Content-Length: %d\r\n\r\n%s" "$len" "$json"
}

# Read shader file
SHADER_TEXT=$(cat "$SHADER_FILE")

# Escape for JSON
escape_json() {
    echo -n "$1" | sed 's/\\/\\\\/g; s/"/\\"/g; s/$/\\n/g' | tr -d '\n'
}

SHADER_ESC=$(escape_json "$SHADER_TEXT")

# ─── Build test messages ────────────────────────────────────────────

INIT='{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{"textDocument":{"completion":{"completionItem":{"snippetSupport":false}},"hover":{"contentFormat":["markdown"]},"signatureHelp":{"signatureInformation":{"parameterInformation":{"labelOffsetSupport":true}}},"documentSymbol":{"hierarchicalSymbolSupport":true},"definition":{"linkSupport":true},"references":{},"rename":{"prepareSupport":true},"formatting":{},"rangeFormatting":{}},"workspace":{"symbol":{"symbolKind":{"valueSet":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26]}}}},"processId":null,"rootUri":"file:///E:/Projects/Unities/UnitySpriteGPUInstancing"}}'

INITIALIZED='{"jsonrpc":"2.0","method":"initialized","params":{}}'

DID_OPEN="{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"$SHADER_URI\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"$SHADER_ESC\"}}}"

DOCSYM='{"jsonrpc":"2.0","id":10,"method":"textDocument/documentSymbol","params":{"textDocument":{"uri":"'$SHADER_URI'"}}}'

DEFINITION='{"jsonrpc":"2.0","id":11,"method":"textDocument/definition","params":{"textDocument":{"uri":"'$SHADER_URI'"},"position":{"line":53,"character":23}}}'

REFERENCES='{"jsonrpc":"2.0","id":12,"method":"textDocument/references","params":{"textDocument":{"uri":"'$SHADER_URI'"},"position":{"line":53,"character":23},"context":{"includeDeclaration":true}}}'

PREPARE_RENAME='{"jsonrpc":"2.0","id":13,"method":"textDocument/prepareRename","params":{"textDocument":{"uri":"'$SHADER_URI'"},"position":{"line":53,"character":23}}}'

FORMAT='{"jsonrpc":"2.0","id":14,"method":"textDocument/formatting","params":{"textDocument":{"uri":"'$SHADER_URI'"},"options":{"tabSize":4,"insertSpaces":true}}}'

WSSYM='{"jsonrpc":"2.0","id":15,"method":"workspace/symbol","params":{"query":"vert"}}'

EXIT='{"jsonrpc":"2.0","method":"exit","params":null}'

# ─── Send all messages ──────────────────────────────────────────────

FULL_STREAM=""
FULL_STREAM+=$(make_frame "$INIT")
FULL_STREAM+=$(make_frame "$INITIALIZED")
FULL_STREAM+=$(make_frame "$DID_OPEN")
FULL_STREAM+=$(make_frame "$DOCSYM")
FULL_STREAM+=$(make_frame "$DEFINITION")
FULL_STREAM+=$(make_frame "$REFERENCES")
FULL_STREAM+=$(make_frame "$PREPARE_RENAME")
FULL_STREAM+=$(make_frame "$FORMAT")
FULL_STREAM+=$(make_frame "$WSSYM")
FULL_STREAM+=$(make_frame "$EXIT")

echo "[1] Sending LSP messages (initialize + didOpen + 6 Phase 2 requests)..."
RESPONSE=$(echo -n "$FULL_STREAM" | timeout 15 "$LSP_BIN" 2>/dev/null || true)

echo ""
echo "[2] Checking responses..."

# Check documentSymbol
if echo "$RESPONSE" | grep -q '"id":10'; then
    echo "   ✅ documentSymbol: response received"
    echo "      Symbols found: $(echo "$RESPONSE" | grep -o '"kind":[0-9]*' | head -10 | tr '\n' ' ')"
else
    echo "   ❌ documentSymbol: no response"
fi

# Check definition
if echo "$RESPONSE" | grep -q '"id":11'; then
    echo "   ✅ definition: response received"
    echo "      Contains 'uri': $(echo "$RESPONSE" | grep -c '"uri"' || echo 0)"
else
    echo "   ❌ definition: no response"
fi

# Check references
if echo "$RESPONSE" | grep -q '"id":12'; then
    REF_COUNT=$(echo "$RESPONSE" | grep -c '"range"' || echo 0)
    echo "   ✅ references: $REF_COUNT reference ranges found"
else
    echo "   ❌ references: no response"
fi

# Check prepareRename
if echo "$RESPONSE" | grep -q '"id":13'; then
    echo "   ✅ prepareRename: response received"
else
    echo "   ❌ prepareRename: no response"
fi

# Check formatting
if echo "$RESPONSE" | grep -q '"id":14'; then
    echo "   ✅ formatting: response received"
    echo "      NewText length: $(echo "$RESPONSE" | grep -o '"newText":"[^"]*"' | wc -c)"
else
    echo "   ❌ formatting: no response"
fi

# Check workspaceSymbol
if echo "$RESPONSE" | grep -q '"id":15'; then
    WS_COUNT=$(echo "$RESPONSE" | grep -o '"name":"[^"]*"' | grep -c 'vert\|VERT\|Vert' || echo 0)
    echo "   ✅ workspace/symbol: $WS_COUNT symbols matching 'vert'"
else
    echo "   ❌ workspace/symbol: no response"
fi

echo ""
echo "=== E2E Test Complete ==="