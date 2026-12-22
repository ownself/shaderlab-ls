-- Run from the repository root; see README.md. No external Lua plugins required.
local function check(value, message)
  if not value then error(message, 2) end
end

local deferred_directories, exited_clients = {}, {}
local function defer_directory_cleanup(directory)
  deferred_directories[#deferred_directories + 1] = directory
end
local function run()
  local root = vim.fn.getcwd()
  if vim.g.shaderlab_ls_check_local_config then
    local plugin = require('lazy.core.config').plugins['shaderlab-ls-dev']
    check(plugin and plugin._.loaded, 'local lazy.nvim plugin link was not loaded')
    check(vim.fs.normalize(plugin.dir) == vim.fs.normalize(root .. '/clients/neovim'), 'local plugin points to the wrong directory')
  end
  vim.opt.runtimepath:prepend(root .. '/clients/neovim')
  vim.cmd('filetype on')
  local exited
  local owned_hlsl_path, owned_hlsl_root
  local aot = vim.env.SHADERLAB_LS_TEST_EXE
  require('shaderlab_ls').setup({ cmd = aot and { aot } or nil, root_dir = function(buffer)
    if owned_hlsl_path and vim.fs.normalize(vim.api.nvim_buf_get_name(buffer)) == owned_hlsl_path then return owned_hlsl_root end
  end, on_exit = function(code, signal, id)
    exited = { code, signal }
    exited_clients[id] = true
  end })
  local sent = {}
  local path = vim.fn.tempname() .. '.shader'
  vim.fn.writefile({ 'Shader "测试😀" {', '}' }, path)
  vim.cmd.edit(vim.fn.fnameescape(path))
  local bufnr = vim.api.nvim_get_current_buf()
  check(vim.bo[bufnr].filetype == 'shaderlab', 'filetype detection failed')
  local client
  check(vim.wait(10000, function()
    client = vim.lsp.get_clients({ bufnr = bufnr, name = 'shaderlab_ls' })[1]
    return client and client.initialized
  end, 20), 'LSP initialize/attach timed out')
  check(client.offset_encoding == 'utf-16', 'UTF-16 negotiation failed')
  check(client.server_capabilities.textDocumentSync.change == 2, 'incremental sync missing')
  check(client.server_capabilities.completionProvider, 'completion capability missing')
  check(client.server_capabilities.documentSymbolProvider, 'outline capability missing')
  check(client.server_capabilities.hoverProvider, 'hover capability missing')
  local uri = vim.uri_from_bufnr(bufnr)
  local symbols = client:request_sync('textDocument/documentSymbol', { textDocument = { uri = uri } }, 3000, bufnr)
  check(symbols and not symbols.err and #symbols.result == 1, 'outline request failed')
  local hover = client:request_sync('textDocument/hover', {
    textDocument = { uri = uri }, position = { line = 0, character = 1 },
  }, 3000, bufnr)
  check(hover and not hover.err and hover.result.contents.value:find('Shader'), 'hover request failed')
  local notify = client.rpc.notify
  client.rpc.notify = function(method, params)
    sent[#sent + 1] = { method = method, params = vim.deepcopy(params) }
    return notify(method, params)
  end
  vim.api.nvim_buf_set_text(bufnr, 0, 8, 0, 8, { '中文' })
  check(vim.wait(3000, function()
    for _, message in ipairs(sent) do
      if message.method == 'textDocument/didChange' then return true end
    end
    return false
  end, 20), 'didChange was not sent')
  -- A request acts as an ordering barrier after the preceding synchronization notification.
  local response = client:request_sync('shaderlab/test-unregistered', {}, 3000, bufnr)
  check(response and response.err and response.err.code == -32601, 'server did not process request after edit')
  -- Exercise diagnostics and root completion against real synchronized edits.
  vim.api.nvim_buf_set_lines(bufnr, 0, -1, false, { 'Shader "T" {' })
  check(vim.wait(5000, function() return #vim.diagnostic.get(bufnr) > 0 end, 20), 'missing syntax diagnostics')
  vim.api.nvim_buf_set_lines(bufnr, 0, -1, false, { 'Shader "T" {}', '' })
  local completed = client:request_sync('textDocument/completion', {
    textDocument = { uri = uri }, position = { line = 1, character = 0 },
  }, 3000, bufnr)
  check(completed and not completed.err, 'completion request failed')
  local found_shader = false
  for _, item in ipairs(completed.result) do
    if item.label == 'Shader' then found_shader = true end
  end
  check(found_shader, 'context completion missing Shader')
  check(vim.wait(5000, function() return #vim.diagnostic.get(bufnr) == 0 end, 20), 'diagnostics not cleared after repair')
  -- Stage 5B: real Shader Program, versioned edits and wire responses (not UI selection).
  check(client.server_capabilities.signatureHelpProvider, 'signature help capability missing')
  local publications = {}
  local diagnostic_handler = client.handlers['textDocument/publishDiagnostics'] or vim.lsp.handlers['textDocument/publishDiagnostics']
  client.handlers['textDocument/publishDiagnostics'] = function(err, params, ctx, config)
    if params.uri == uri then publications[#publications + 1] = vim.deepcopy(params) end
    return diagnostic_handler(err, params, ctx, config)
  end
  -- Signature help queries routed entries, which require explicitly enabled composition.
  client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
    includes = { projectRoot = vim.fn.fnamemodify(path, ':h') },
  } } })
  local declarations = 'float f(int a,int b); float f(int c,int d,int e); float z();'
  local function signature_request(call, slot)
    -- Cursor bytes are converted using the negotiated encoding on the actual buffer.
    local line = vim.api.nvim_buf_get_lines(bufnr, 3, 4, false)[1]
    local byte = assert(line:find(call, 1, true)) - 1 + assert(call:find('(', 1, true)) + slot
    local character = vim.str_utfindex(line, client.offset_encoding, byte)
    local response = client:request_sync('textDocument/signatureHelp', {
      textDocument = { uri = uri }, position = { line = 3, character = character },
    }, 3000, bufnr)
    check(response and not response.err, 'Shader signature request failed')
    return response.result
  end
  local function edit_signature(call, dirty, slot)
    local before = #sent
    vim.api.nvim_buf_set_lines(bufnr, 0, -1, false, {
      'Shader "签名😀" { SubShader { Pass {', 'HLSLPROGRAM', declarations,
      'float use(){return ' .. call .. ';}', 'ENDHLSL', '} } }',
    })
    -- request_sync flushes Neovim's pending buffer changes before sending the request.
    local result = signature_request(call, slot or 0)
    local version
    for i = before + 1, #sent do
      local message = sent[i]
      if message.method == 'textDocument/didChange' and message.params.textDocument.uri == uri then
        version = message.params.textDocument.version
      end
    end
    check(version ~= nil, 'signature edit did not synchronize a buffer version')
    check(vim.wait(5000, function()
      for _, report in ipairs(publications) do
        if report.version == version then return dirty == nil or (#report.diagnostics > 0) == dirty end
      end
      return false
    end, 20), 'missing or incorrect diagnostics for signature buffer version ' .. version)
    -- Wait for this version, not a stale diagnostic count from an earlier edit.
    return result, version
  end
  local function candidates(result, count, parameter)
    check(result and result ~= vim.NIL and #result.signatures == count, 'signature candidate count wrong: ' .. vim.inspect(result))
    check(result.activeSignature == nil, 'candidate incorrectly selects an overload')
    check(result.activeParameter == parameter, 'activeParameter missing, stale, or wrong')
    local expected = { { 'int a', 'int b' }, { 'int c', 'int d', 'int e' } }
    for i, signature in ipairs(result.signatures) do
      check(signature.label == (i == 1 and 'float f(int a, int b)' or 'float f(int c, int d, int e)') .. ' — candidate; overload/variant not selected', 'signature label wrong')
      check(#signature.parameters == #expected[i], 'parameter count wrong')
      for j, parameter_info in ipairs(signature.parameters) do
        check(parameter_info.label == expected[i][j], 'wire parameter label wrong')
      end
    end
  end
  local complete, first_version = edit_signature('f(1,2)', false)
  candidates(complete, 1, 0)
  -- Internal parser recovery is not a public parser-diagnostics feature:
  -- these fixtures publish empty diagnostic arrays, including balanced empty slots.
  local empty, empty_version = edit_signature('f(,)', false)
  candidates(empty, 2, 0)
  candidates(signature_request('f(,)', 1), 2, 1)
  for _, signature in ipairs(empty.signatures) do
    check(signature.documentation:find('empty slots are not applicability evidence', 1, true), 'incomplete candidate warning missing')
  end
  local prefix, prefix_version = edit_signature('f(1,)', false, 2)
  candidates(prefix, 2, 1)
  local prefix_start = signature_request('f(1,)', 0)
  check(prefix_start == nil or prefix_start == vim.NIL, 'prefix position outside certified empty slot must be null')
  local unknown, unknown_version = edit_signature('f(missing,)', false, 8)
  check(unknown == nil or unknown == vim.NIL, 'Unknown incorrectly falls back to first signature')
  local restored, restored_version = edit_signature('f(1,2)', false)
  candidates(restored, 1, 0)
  check(vim.deep_equal(complete, restored), 'restored signature differs from complete result')
  check(first_version < empty_version and empty_version < prefix_version and prefix_version < unknown_version and unknown_version < restored_version, 'buffer versions not ordered')
  local zero = edit_signature('z()', false)
  check(zero and zero ~= vim.NIL and #zero.signatures == 1 and #zero.signatures[1].parameters == 0, 'zero-argument signature missing')
  check(zero.activeParameter == nil and zero.activeSignature == nil, 'zero-argument fields must be omitted, not zero')
  -- Resolve relative to this harness, not package.path or a user's Lua configuration.
  local harness = debug.getinfo(1, 'S').source:sub(2)
  dofile(vim.fn.fnamemodify(harness, ':p:h') .. '/stage5c.lua')(client, sent, check)
  dofile(vim.fn.fnamemodify(harness, ':p:h') .. '/stage5d.lua')(client, sent, check, defer_directory_cleanup)
  client.handlers['textDocument/publishDiagnostics'] = diagnostic_handler
  vim.api.nvim_buf_delete(bufnr, { force = true })
  check(vim.wait(3000, function()
    for _, message in ipairs(sent) do
      if message.method == 'textDocument/didClose' then return true end
    end
    return false
  end, 20), 'didClose was not sent')
  local hlsl_path = vim.fn.tempname() .. '.hlsl'
  owned_hlsl_path = vim.fs.normalize(hlsl_path)
  owned_hlsl_root = vim.fs.normalize(vim.fn.fnamemodify(hlsl_path, ':h'))
  vim.fn.writefile({ 'float value;', 'float f() { return value; }' }, hlsl_path)
  vim.cmd.edit(vim.fn.fnameescape(hlsl_path))
  local hlsl_buf = vim.api.nvim_get_current_buf()
  check(vim.wait(5000, function() return #vim.lsp.get_clients({bufnr=hlsl_buf,name='shaderlab_ls'}) > 0 end, 20), 'HLSL attach failed')
  local hlsl_client = vim.lsp.get_clients({bufnr=hlsl_buf,name='shaderlab_ls'})[1]
  check(vim.fs.normalize(hlsl_client.config.root_dir) == owned_hlsl_root, 'standalone HLSL fixture ownership lost')
  local definition = hlsl_client:request_sync('textDocument/definition', {
    textDocument={uri=vim.uri_from_bufnr(hlsl_buf)}, position={line=1,character=20},
  }, 3000, hlsl_buf)
  check(definition and not definition.err and #definition.result == 1, 'HLSL definition failed')
  check(definition.result[1].range.start.line == 0, 'HLSL definition range wrong')
  local hlsl_uri = vim.uri_from_bufnr(hlsl_buf)
  local function hlsl_request(method, line, character, context)
    local response = hlsl_client:request_sync(method, {
      textDocument={uri=hlsl_uri}, position={line=line,character=character}, context=context,
    }, 3000, hlsl_buf)
    check(response and not response.err, method .. ' failed')
    return response.result
  end
  -- Enable composition explicitly and exercise a real dependency through the LSP.
  local include_path = vim.fn.fnamemodify(hlsl_path, ':h') .. '/shaderlab-smoke-include.hlsl'
  vim.fn.writefile({ '#pragma once', 'float includedValue;' }, include_path)
  hlsl_client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
    includes = { projectRoot = vim.fn.fnamemodify(hlsl_path, ':h') },
  } } })
  vim.api.nvim_buf_set_lines(hlsl_buf, 0, -1, false, {
    '#include "shaderlab-smoke-include.hlsl"', 'float f(){ return includedValue; }',
  })
  local cross_definition = hlsl_request('textDocument/definition', 1, 20)
  check(#cross_definition == 1 and cross_definition[1].uri == vim.uri_from_fname(include_path), 'cross-include definition failed')
  check(hlsl_request('textDocument/hover', 1, 20).contents.value:find('includedValue'), 'cross-include hover failed')
  -- Force the old full-path budget to exercise guarded declarations in the real client.
  local guarded_header = {}
  for i = 1, 8 do
    vim.list_extend(guarded_header, { '#if FEATURE' .. i, 'float yes' .. i .. ';', '#else', 'float no' .. i .. ';', '#endif' })
  end
  guarded_header[#guarded_header + 1] = 'float guardedValue;'
  vim.fn.writefile(guarded_header, include_path)
  hlsl_client:notify('workspace/didChangeWatchedFiles', { changes = { { uri = vim.uri_from_fname(include_path), type = 2 } } })
  vim.api.nvim_buf_set_lines(hlsl_buf, 0, -1, false, {
    '#include "shaderlab-smoke-include.hlsl"', 'float f(){ return guardedValue; }',
  })
  local guarded_definition = hlsl_request('textDocument/definition', 1, 20)
  check(#guarded_definition == 1 and guarded_definition[1].uri == vim.uri_from_fname(include_path), 'guarded fallback definition failed')
  check(guarded_definition[1].range.start.line == 40, 'guarded fallback origin line wrong')
  check(hlsl_request('textDocument/hover', 1, 20).contents.value:find('guardedValue'), 'guarded fallback hover failed')
  local guarded_completions = hlsl_request('textDocument/completion', 1, 22)
  local found_guarded = false
  for _, item in ipairs(guarded_completions) do if item.label == 'guardedValue' then found_guarded = true end end
  check(found_guarded, 'guarded fallback prefix completion failed')
  -- Query shared source via its two Program consumers, not a synthetic global scope.
  local shared_buf = vim.fn.bufadd(path)
  vim.fn.bufload(shared_buf)
  vim.bo[shared_buf].filetype = 'shaderlab'
  vim.lsp.buf_attach_client(shared_buf, hlsl_client.id)
  vim.api.nvim_buf_set_lines(shared_buf, 0, -1, false, {
    'Shader "Shared" {', 'HLSLINCLUDE', '#include "shaderlab-smoke-include.hlsl"',
    'float helper(){return guardedValue;}', 'ENDHLSL', 'SubShader {',
    'Pass { HLSLPROGRAM', 'float a;', 'ENDHLSL', '}',
    'Pass { HLSLPROGRAM', 'float b;', 'ENDHLSL', '}', '}', '}',
  })
  local function shared_request(method, character)
    local response = client:request_sync(method, { textDocument={uri=uri}, position={line=3,character=character} }, 3000, shared_buf)
    check(response and not response.err, 'shared ' .. method .. ' failed')
    return response.result
  end
  local shared_definition = shared_request('textDocument/definition', 24)
  check(#shared_definition == 1 and shared_definition[1].uri == vim.uri_from_fname(include_path), 'shared definition not deduplicated')
  check(shared_definition[1].range.start.line == 40, 'shared definition origin line wrong')
  check(shared_request('textDocument/hover', 24).contents.value:find('consuming Program'), 'shared hover context missing')
  local shared_count = 0
  for _, item in ipairs(shared_request('textDocument/completion', 26)) do if item.label == 'guardedValue' then shared_count = shared_count + 1 end end
  check(shared_count == 1, 'shared prefix completion not deduplicated')
  vim.api.nvim_buf_set_lines(shared_buf, 0, -1, false, {
    'Shader "Recovery" {', 'HLSLINCLUDE', '#include "shaderlab-smoke-include.hlsl"',
    'struct S {float field;};', 'float helper(S input){return input.;}', 'ENDHLSL',
    'SubShader { Pass { HLSLPROGRAM', 'float a;', 'ENDHLSL', '}',
    'Pass { HLSLPROGRAM', 'float b;', 'ENDHLSL', '}', '}', '}',
  })
  local recovered = client:request_sync('textDocument/completion', {
    textDocument={uri=uri}, position={line=4,character=35}, context={triggerKind=2,triggerCharacter='.'},
  }, 3000, shared_buf)
  check(recovered and not recovered.err and #recovered.result == 1 and recovered.result[1].label == 'field', 'shared missing-member recovery failed')
  vim.api.nvim_buf_delete(shared_buf, { force = true })
  hlsl_client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = { includes = vim.NIL } } })
  vim.api.nvim_buf_set_lines(hlsl_buf, 0, -1, false, { 'float value;', 'float f() { return value; }' })
  vim.fn.delete(include_path)
  local hlsl_hover = hlsl_request('textDocument/hover', 1, 6)
  check(hlsl_hover and hlsl_hover.contents.value:find('float f()'), 'HLSL function signature missing')
  vim.api.nvim_buf_set_lines(hlsl_buf, 0, -1, false, {
    'struct S { float field; };',
    'float f(S input) { input. }',
  })
  local members = hlsl_request('textDocument/completion', 1, 25, {triggerKind=2,triggerCharacter='.'})
  local found_field = false
  for _, item in ipairs(members) do if item.label == 'field' then found_field = true end end
  check(found_field, 'HLSL dot completion missing field after edit')
  vim.api.nvim_buf_set_lines(hlsl_buf, 0, -1, false, { 'float value; /* unfinished' })
  check(vim.wait(5000, function() return #vim.diagnostic.get(hlsl_buf) > 0 end, 20), 'HLSL lexical diagnostic missing')
  vim.api.nvim_buf_set_lines(hlsl_buf, 0, -1, false, { 'float value; /* repaired */' })
  check(vim.wait(5000, function() return #vim.diagnostic.get(hlsl_buf) == 0 end, 20), 'HLSL diagnostic did not clear')
  vim.api.nvim_buf_delete(hlsl_buf, {force=true})
  -- Reopen the same URI and confirm fresh analysis, not a previous overlay.
  vim.cmd.edit(vim.fn.fnameescape(hlsl_path))
  hlsl_buf = vim.api.nvim_get_current_buf()
  check(vim.wait(5000, function() return #vim.lsp.get_clients({bufnr=hlsl_buf,name='shaderlab_ls'}) > 0 end, 20), 'HLSL reopen failed')
  check(vim.lsp.get_clients({bufnr=hlsl_buf,name='shaderlab_ls'})[1].id == hlsl_client.id, 'HLSL reopen lost explicit owner')
  local reopened = hlsl_request('textDocument/definition', 1, 20)
  check(#reopened == 1 and reopened[1].range.start.line == 0, 'HLSL reopened definition failed')
  vim.api.nvim_buf_delete(hlsl_buf, {force=true})
  -- Run the external-root gate after the old include-write tests, with includes
  -- disabled; it must not restore a deleted Stage 5D fixture as a watcher root.
  dofile(vim.fn.fnamemodify(harness, ':p:h') .. '/stage6.lua')(client, sent, check, defer_directory_cleanup)
  dofile(vim.fn.fnamemodify(harness, ':p:h') .. '/stage7.lua')(client, sent, check, defer_directory_cleanup)
  dofile(vim.fn.fnamemodify(harness, ':p:h') .. '/stage8a.lua')(client, sent, check, defer_directory_cleanup)
  if hlsl_client.id ~= client.id then hlsl_client:stop() end
  vim.fn.delete(hlsl_path)
  client:stop()
  check(vim.wait(5000, function() return exited ~= nil end, 20), 'shutdown/exit timed out')
  check(exited[1] == 0 and exited[2] == 0, 'server did not exit cleanly: ' .. vim.inspect(exited))
  vim.fn.delete(path)
  print('SHADERLAB_LS_SMOKE_OK: initialize, UTF-16, outline, hover, completion, Shader signature slots/restoration, versioned diagnostics/repair, didChange, didClose, shutdown/exit')
end

local ok, error_message = xpcall(run, debug.traceback)
-- Relative watcher roots live until the client has exited, including failures.
local cleanup_safe = true
for _, client in ipairs(vim.lsp.get_clients({ name = 'shaderlab_ls' })) do
  client:stop(true)
  if not vim.wait(5000, function() return exited_clients[client.id] == true and vim.lsp.get_client_by_id(client.id) == nil end, 20) then
    cleanup_safe = false
    ok = false
    error_message = (error_message and error_message .. '\n' or '') ..
      'Client exit not confirmed; retaining watcher fixture directories'
  end
end
if cleanup_safe then
  for _, directory in ipairs(deferred_directories) do vim.fn.delete(directory, 'rf') end
end
if not ok then
  io.stderr:write(error_message .. '\n')
  vim.cmd('cquit 1')
else
  vim.cmd('qa!')
end
