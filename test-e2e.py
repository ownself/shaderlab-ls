"""
LSP End-to-End test client for shaderlab-ls.
Handles server→client requests (workspace/configuration).
"""
import subprocess, json, threading, queue, sys

LSP = r'H:/Projects/ShaderLab/shaderlab-ls/Server/shaderlab-ls/bin/Release/net8.0/win-x64/publish/shaderlab-ls.exe'
SHADER_PATH = r'e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader'
SHADER_URI = 'file:///e:/Projects/Unities/UnitySpriteGPUInstancing/Assets/Resources/BlinnPhong.shader'
ROOT_URI = 'file:///e:/Projects/Unities/UnitySpriteGPUInstancing'

with open(SHADER_PATH, 'r', encoding='utf-8') as f:
    shader_text = f.read()

proc = subprocess.Popen([LSP], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
response_q = queue.Queue()
next_id = 1

def send(msg):
    body = json.dumps(msg, ensure_ascii=False).encode('utf-8')
    frame = f'Content-Length: {len(body)}\r\n\r\n'.encode('utf-8') + body
    proc.stdin.write(frame)
    proc.stdin.flush()

def reader_thread():
    """Read all messages from server stdout, dispatch to response queue."""
    while True:
        # Read headers
        h = b''
        while b'\r\n\r\n' not in h:
            b = proc.stdout.read(1)
            if not b: return
            h += b
        hdr = h.decode('utf-8')
        clen = int(hdr.split('Content-Length: ')[1].split('\r\n')[0])
        body = json.loads(proc.stdout.read(clen).decode('utf-8'))
        response_q.put(body)

# Start reader thread
reader = threading.Thread(target=reader_thread, daemon=True)
reader.start()

def request(method, params=None):
    """Send a request and wait for matching response (by id)."""
    global next_id
    rid = next_id
    next_id += 1
    send({'jsonrpc':'2.0','id':rid,'method':method,'params':params or {}})
    
    while True:
        msg = response_q.get(timeout=30)
        if 'id' in msg and msg['id'] == rid:
            return msg
        # Handle server→client requests
        if 'method' in msg and msg.get('method') == 'workspace/configuration':
            # Respond with default config
            send({
                'jsonrpc':'2.0',
                'id': msg['id'],
                'result': [{'completion':{'basic':True,'unity':True,'urp':True,'word':False}}]
            })
        # Log other server requests
        elif 'method' in msg:
            print(f'  [server→client] {msg.get("method")}')
            # Send null result for unknown requests
            send({'jsonrpc':'2.0','id':msg['id'],'result':None})

def notify(method, params=None):
    """Send a notification (no response expected)."""
    send({'jsonrpc':'2.0','method':method,'params':params or {}})

print('=== LSP E2E Test ===\n')

# 1. Initialize
print('[1] Initialize...')
resp = request('initialize', {
    'capabilities': {
        'textDocument': {'completion':{}, 'hover':{}, 'signatureHelp':{}}
    },
    'processId': None,
    'rootUri': ROOT_URI
})
caps = resp.get('result',{}).get('capabilities',{})
print(f'    completion={bool(caps.get("completionProvider"))} '
      f'hover={bool(caps.get("hoverProvider"))} '
      f'sigHelp={bool(caps.get("signatureHelpProvider"))}')

# 2. Initialized
notify('initialized')
print('[2] Initialized sent')

# 3. Open shader file
notify('textDocument/didOpen', {
    'textDocument': {
        'uri': SHADER_URI, 'languageId': 'shaderlab',
        'version': 1, 'text': shader_text
    }
})
print(f'[3] didOpen ({len(shader_text)} chars)')

# 4. Test Completion
print('\n[4] Completion Tests:')

tests = [
    (0, 3,   '"Sha" on line 0'),           # word "Shader"
    (1, 8,   '"Prop" in Properties area'),  # word "Properties"
    (3, 14,  '"2D" in Properties block'),   # word "2D"
    (50, 50, '"GetVertex" in HLSL block'),  # HLSL function area
    (48, 22, 'after "#pragma "'),           # pragma line
]

for line, col, desc in tests:
    resp = request('textDocument/completion', {
        'textDocument': {'uri': SHADER_URI},
        'position': {'line': line, 'character': col}
    })
    items = resp.get('result',{}).get('items',[])
    labels = [i['label'] for i in items[:8]]
    sc = len(items)
    print(f'    Line {line} col {col} ({desc}): {sc} items → {labels}')

# 5. Test Hover
print('\n[5] Hover Tests:')
hover_tests = [
    (53, 36, 'GetMainLight'),       # line 53 "Light mainLight = GetMainLight();"
    (44, 46, 'TRANSFORM_TEX'),      # line 44
    (50, 51, 'GetVertexPositionInputs'),
]

for line, col, name in hover_tests:
    resp = request('textDocument/hover', {
        'textDocument': {'uri': SHADER_URI},
        'position': {'line': line, 'character': col}
    })
    val = resp.get('result',{}).get('contents',{}).get('value','')
    hit = '✓' if val else '✗'
    print(f'    {hit} {name} → {val[:80]}')

# 6. Test SignatureHelp
print('\n[6] SignatureHelp Tests:')
sig_tests = [
    (53, 34, 'GetMainLight('),
    (50, 68, 'GetVertexPositionInputs('),
]

for line, col, name in sig_tests:
    resp = request('textDocument/signatureHelp', {
        'textDocument': {'uri': SHADER_URI},
        'position': {'line': line, 'character': col}
    })
    sigs = resp.get('result',{}).get('signatures',[])
    param = resp.get('result',{}).get('activeParameter',-1)
    hits = [s['label'][:60] for s in sigs[:3]]
    print(f'    param={param}, {len(sigs)} overloads: {hits}')

# 7. Shutdown
request('shutdown')
notify('exit')
proc.wait(3)
print('\n✓ All tests complete')