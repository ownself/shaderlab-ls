#!/usr/bin/env python3
"""
Phase 2 E2E + Performance test for shaderlab-ls (Windows-compatible).
Uses interactive stdin/stdout with threaded reader.
INT.4 + INT.5
"""
import subprocess, json, time, os, threading

LSP_EXE = r"H:\Projects\ShaderLab\shaderlab-ls\Server\shaderlab-ls\bin\Release\net8.0\win-x64\publish\shaderlab-ls.exe"
PROJECT_DIR = r"E:\Projects\Unities\UnitySpriteGPUInstancing"
MID_SHADER = os.path.join(PROJECT_DIR, "Assets", "Resources", "BlinnPhong.shader")
LARGE_SHADER = os.path.join(PROJECT_DIR, "Library", "PackageCache",
    "com.unity.render-pipelines.universal@10.8.1", "Shaders", "Lit.shader")

def file_uri(path):
    return "file:///" + path.replace("\\", "/")

def make_frame(msg):
    body = json.dumps(msg, separators=(',', ':'))
    header = f"Content-Length: {len(body)}\r\n\r\n"
    return (header + body).encode('utf-8')

class LspClient:
    """Simple synchronous LSP client using threaded stdout reading."""
    
    def __init__(self):
        self.proc = subprocess.Popen(
            [LSP_EXE],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL
        )
        self.responses = b""
        self._lock = threading.Lock()
        self._reading = True
        self._reader = threading.Thread(target=self._read_loop, daemon=True)
        self._reader.start()
    
    def _read_loop(self):
        """Continuously read from stdout."""
        try:
            while self._reading:
                # Read Content-Length header
                header = b""
                while not header.endswith(b"\r\n\r\n"):
                    ch = self.proc.stdout.read(1)
                    if not ch:
                        return
                    header += ch
                
                # Parse length
                header_str = header.decode('utf-8')
                try:
                    length = int(header_str.split(":")[1].strip())
                except:
                    continue
                
                # Read body
                body = self.proc.stdout.read(length)
                if not body:
                    return
                
                with self._lock:
                    self.responses += header + body
        except:
            pass
    
    def send(self, msg):
        """Send an LSP message."""
        self.proc.stdin.write(make_frame(msg))
        self.proc.stdin.flush()
    
    def wait_for_id(client, req_id, timeout=10):
    """Wait until a response with the given id appears."""
    deadline = time.time() + timeout
    while time.time() < deadline:
        data = client.responses
        if f'"id":{req_id}'.encode() in data:
            return data
        time.sleep(0.2)
    return client.responses
    
    def close(self):
        self._reading = False
        self.send({"jsonrpc":"2.0","method":"exit","params":None})
        try:
            self.proc.wait(timeout=3)
        except:
            self.proc.kill()


def run_e2e():
    """INT.4: End-to-end test."""
    print("=== INT.4: Phase 2 E2E Test ===")
    print(f"Shader: {os.path.basename(MID_SHADER)}")
    
    if not os.path.exists(LSP_EXE):
        print(f"ERROR: LSP binary not found")
        return False

    with open(MID_SHADER, 'r', encoding='utf-8') as f:
        shader_text = f.read()

    shader_uri = file_uri(MID_SHADER)
    project_uri = file_uri(PROJECT_DIR)

    client = LspClient()
    time.sleep(0.5)

    # Initialize
    client.send({"jsonrpc":"2.0","id":1,"method":"initialize",
        "params":{"capabilities":{
            "textDocument":{"documentSymbol":{"hierarchicalSymbolSupport":True},
                "definition":{"linkSupport":True},"references":{},
                "rename":{"prepareSupport":True},"formatting":{}},
            "workspace":{"symbol":{"symbolKind":{"valueSet":list(range(1,27))}}}
        },"processId":None,"rootUri":project_uri}})
    time.sleep(1.0)
    client.send({"jsonrpc":"2.0","method":"initialized","params":{}})
    time.sleep(1.0)

    # Open document
    client.send({"jsonrpc":"2.0","method":"textDocument/didOpen",
        "params":{"textDocument":{"uri":shader_uri,"languageId":"shaderlab",
        "version":1,"text":shader_text}}})
    time.sleep(1.5)

    results = {}

    # documentSymbol
    client.send({"jsonrpc":"2.0","id":10,"method":"textDocument/documentSymbol",
        "params":{"textDocument":{"uri":shader_uri}}})
    data = wait_for_id(client, 10, 10)
    results["documentSymbol"] = data.count(b'"id":10') > 0
    print(f"  documentSymbol:  {'OK' if results['documentSymbol'] else 'FAIL'} ({data.count(b'\"kind\":')} kinds)")

    # definition
    client.send({"jsonrpc":"2.0","id":11,"method":"textDocument/definition",
        "params":{"textDocument":{"uri":shader_uri},"position":{"line":53,"character":23}}})
    data = wait_for_id(client, 11, 10)
    results["definition"] = data.count(b'"id":11') > 0
    print(f"  definition:      {'OK' if results['definition'] else 'FAIL'} ({data.count(b'\"uri\"')} uris)")

    # references
    client.send({"jsonrpc":"2.0","id":12,"method":"textDocument/references",
        "params":{"textDocument":{"uri":shader_uri},"position":{"line":53,"character":23},
        "context":{"includeDeclaration":True}}})
    data = wait_for_id(client, 12, 10)
    results["references"] = data.count(b'"id":12') > 0
    print(f"  references:      {'OK' if results['references'] else 'FAIL'} ({data.count(b'\"range\"')} ranges)")

    # prepareRename
    client.send({"jsonrpc":"2.0","id":13,"method":"textDocument/prepareRename",
        "params":{"textDocument":{"uri":shader_uri},"position":{"line":53,"character":17}}})
    data = wait_for_id(client, 13, 10)
    results["prepareRename"] = data.count(b'"id":13') > 0
    print(f"  prepareRename:   {'OK' if results['prepareRename'] else 'FAIL'}")

    # formatting
    client.send({"jsonrpc":"2.0","id":14,"method":"textDocument/formatting",
        "params":{"textDocument":{"uri":shader_uri},
        "options":{"tabSize":4,"insertSpaces":True}}})
    data = wait_for_id(client, 14, 10)
    results["formatting"] = data.count(b'"id":14') > 0
    print(f"  formatting:      {'OK' if results['formatting'] else 'FAIL'}")

    # workspaceSymbol
    client.send({"jsonrpc":"2.0","id":15,"method":"workspace/symbol",
        "params":{"query":"vert"}})
    data = wait_for_id(client, 15, 15)
    results["workspaceSymbol"] = data.count(b'"id":15') > 0
    print(f"  workspaceSymbol: {'OK' if results['workspaceSymbol'] else 'FAIL'} ({data.count(b'\"name\"')} names)")

    client.close()

    passed = sum(1 for v in results.values() if v)
    total = len(results)
    print(f"\n  Results: {passed}/{total} features responding")
    return True


def run_perf():
    """INT.5: Performance benchmark."""
    print("\n=== INT.5: Performance Benchmark ===")
    
    file_count = 0
    for dirpath, dirnames, filenames in os.walk(PROJECT_DIR):
        dirnames[:] = [d for d in dirnames if d not in
            {'.git','node_modules','Library','obj','bin','Temp','Build','.vs'}]
        for f in filenames:
            if any(f.endswith(e) for e in ['.shader','.cginc','.hlsl','.compute']):
                file_count += 1
    print(f"  Workspace shader files: {file_count}")
    print()

    project_uri = file_uri(PROJECT_DIR)

    # ── DocumentSymbol ──
    print("  [1] DocumentSymbol (target < 200ms)")

    for label, sp in [("94-line", MID_SHADER), ("570-line", LARGE_SHADER)]:
        if not os.path.exists(sp):
            print(f"      {label}: file not found")
            continue
        with open(sp, 'r', encoding='utf-8') as f:
            text = f.read()
        uri = file_uri(sp)

        client = LspClient()
        time.sleep(0.3)
        client.send({"jsonrpc":"2.0","id":1,"method":"initialize",
            "params":{"capabilities":{"textDocument":{"documentSymbol":{"hierarchicalSymbolSupport":True}}},"processId":None,"rootUri":project_uri}})
        time.sleep(0.5)
        client.send({"jsonrpc":"2.0","method":"initialized","params":{}})
        time.sleep(0.3)
        client.send({"jsonrpc":"2.0","method":"textDocument/didOpen",
            "params":{"textDocument":{"uri":uri,"languageId":"shaderlab","version":1,"text":text}}})
        time.sleep(0.3)

        start = time.perf_counter()
        client.send({"jsonrpc":"2.0","id":2,"method":"textDocument/documentSymbol",
            "params":{"textDocument":{"uri":uri}}})
        data = client.wait_response(5)
        elapsed = (time.perf_counter() - start) * 1000

        syms = data.count(b'"kind":')
        s = "OK" if elapsed < 200 else "SLOW"
        print(f"      {label}: {elapsed:.0f}ms, {syms} symbols {s}")
        client.close()

    # ── WorkspaceSymbol ──
    print("\n  [2] Workspace Symbol (target < 3s rg / < 10s built-in)")

    for query in ["vert", "frag"]:
        client = LspClient()
        time.sleep(0.3)
        client.send({"jsonrpc":"2.0","id":1,"method":"initialize",
            "params":{"capabilities":{"workspace":{"symbol":{"symbolKind":{"valueSet":list(range(1,27))}}}},"processId":None,"rootUri":project_uri}})
        time.sleep(0.5)
        client.send({"jsonrpc":"2.0","method":"initialized","params":{}})
        time.sleep(0.3)

        start = time.perf_counter()
        client.send({"jsonrpc":"2.0","id":2,"method":"workspace/symbol",
            "params":{"query":query}})
        data = client.wait_response(25)
        elapsed = (time.perf_counter() - start) * 1000

        n = data.count(b'"name":')
        if elapsed < 3000:
            s = "OK"
        elif elapsed < 10000:
            s = "SLOW (built-in range)"
        else:
            s = "FAIL"
        print(f"      '{query}': {elapsed:.0f}ms, {n} results {s}")
        client.close()


if __name__ == "__main__":
    print("=" * 60)
    print("  shaderlab-ls Phase 2 Integration Tests")
    print("=" * 60)
    run_e2e()
    run_perf()
    print("\n" + "=" * 60)