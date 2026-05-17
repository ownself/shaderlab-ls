#!/usr/bin/env bash
# Performance benchmark for shaderlab-ls Phase 2
# INT.5: Tests documentSymbol (< 200ms for large file) and workspaceSymbol (< 3s for 210 files)
set -e

LSP_BIN="H:/Projects/ShaderLab/shaderlab-ls/Server/shaderlab-ls/bin/Release/net8.0/win-x64/publish/shaderlab-ls.exe"
PROJECT_DIR="E:/Projects/Unities/UnitySpriteGPUInstancing"

# Largest shader (570 lines) and a mid-size one (94 lines)
LARGE_SHADER="$PROJECT_DIR/Library/PackageCache/com.unity.render-pipelines.universal@10.8.1/Shaders/Lit.shader"
MID_SHADER="$PROJECT_DIR/Assets/Resources/BlinnPhong.shader"

echo "=== Performance Benchmark ==="
echo "Project: $PROJECT_DIR"
echo "Large shader: $(wc -l < "$LARGE_SHADER") lines"
echo "Mid shader:   $(wc -l < "$MID_SHADER") lines"
echo "Total shader files: $(find "$PROJECT_DIR" -name '*.shader' -o -name '*.cginc' -o -name '*.hlsl' -o -name '*.compute' 2>/dev/null | wc -l)"
echo ""

if [ ! -f "$LSP_BIN" ]; then
    echo "ERROR: LSP binary not found at $LSP_BIN"
    exit 1
fi

# ─── Helper ─────────────────────────────────────────────────────────

make_frame() {
    local json="$1"
    local len=${#json}
    printf "Content-Length: %d\r\n\r\n%s" "$len" "$json"
}

escape_json() {
    echo -n "$1" | sed 's/\\/\\\\/g; s/"/\\"/g; s/$/\\n/g' | tr -d '\n'
}

# ─── INIT message (shared) ──────────────────────────────────────────
INIT='{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"capabilities":{"textDocument":{"documentSymbol":{"hierarchicalSymbolSupport":true}},"workspace":{"symbol":{"symbolKind":{"valueSet":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26]}}}},"processId":null,"rootUri":"file:///E:/Projects/Unities/UnitySpriteGPUInstancing"}}'
INITIALIZED='{"jsonrpc":"2.0","method":"initialized","params":{}}'

# ─── INT.5: Test documentSymbol performance ─────────────────────────

test_docsym() {
    local file="$1"
    local label="$2"
    local uri="file:///${file//\\//}"  # Convert backslashes to forward slashes, remove leading slash issue

    local text=$(cat "$file")
    local escaped=$(escape_json "$text")

    local DID_OPEN="{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"$uri\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"$escaped\"}}}"
    local DOCSYM="{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"textDocument/documentSymbol\",\"params\":{\"textDocument\":{\"uri\":\"$uri\"}}}"
    local EXIT='{"jsonrpc":"2.0","method":"exit","params":null}'

    local STREAM=""
    STREAM+=$(make_frame "$INIT")
    STREAM+=$(make_frame "$INITIALIZED")
    STREAM+=$(make_frame "$DID_OPEN")
    STREAM+=$(make_frame "$DOCSYM")
    STREAM+=$(make_frame "$EXIT")

    local START_TIME=$(date +%s%3N 2>/dev/null || echo 0)
    local RESPONSE=$(echo -n "$STREAM" | timeout 10 "$LSP_BIN" 2>/dev/null || true)
    local END_TIME=$(date +%s%3N 2>/dev/null || echo 0)
    local ELAPSED=$((END_TIME - START_TIME))

    # Count symbols in response
    local SYM_COUNT=$(echo "$RESPONSE" | grep -o '"kind":[0-9]*' | wc -l)

    echo "   $label: ${ELAPSED}ms, $SYM_COUNT symbols"

    if [ $ELAPSED -lt 200 ]; then
        echo "   ✅ Pass (< 200ms)"
    else
        echo "   ⚠️  Slower than target (200ms)"
    fi
}

# ─── INT.5: Test workspaceSymbol performance ────────────────────────

test_wssym() {
    local query="$1"
    local label="$2"

    local WSSYM="{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"workspace/symbol\",\"params\":{\"query\":\"$query\"}}"
    local EXIT='{"jsonrpc":"2.0","method":"exit","params":null}'

    local STREAM=""
    STREAM+=$(make_frame "$INIT")
    STREAM+=$(make_frame "$INITIALIZED")
    STREAM+=$(make_frame "$WSSYM")
    STREAM+=$(make_frame "$EXIT")

    local START_TIME=$(date +%s%3N 2>/dev/null || echo 0)
    local RESPONSE=$(echo -n "$STREAM" | timeout 30 "$LSP_BIN" 2>/dev/null || true)
    local END_TIME=$(date +%s%3N 2>/dev/null || echo 0)
    local ELAPSED=$((END_TIME - START_TIME))

    # Count symbols in response
    local SYM_COUNT=$(echo "$RESPONSE" | grep -o '"name":"[^"]*"' | wc -l)

    echo "   $label: ${ELAPSED}ms, $SYM_COUNT results"

    if [ $ELAPSED -lt 3000 ]; then
        echo "   ✅ Pass (< 3s for rg, target)"
    elif [ $ELAPSED -lt 10000 ]; then
        echo "   ⚠️  Under 10s (built-in fallback target)"
    else
        echo "   ❌ Over 10s"
    fi
}

# ─── Run benchmarks ─────────────────────────────────────────────────

echo "[1] DocumentSymbol Performance"
echo "    Target: < 200ms"
test_docsym "$MID_SHADER" "94-line shader"
echo ""
test_docsym "$LARGE_SHADER" "570-line shader"

echo ""
echo "[2] Workspace Symbol Performance (210 files in workspace)"
echo "    Target: < 3s (rg) / < 10s (built-in)"

# Check if rg is available
if command -v rg &>/dev/null; then
    echo "    Search backend: ripgrep (rg)"
else
    echo "    Search backend: built-in fallback"
fi

test_wssym "vert" "Query 'vert'"
echo ""
test_wssym "frag" "Query 'frag'"

echo ""
echo "=== Benchmark Complete ==="