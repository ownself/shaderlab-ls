-- Functional editor gate; automatic watcher races are legal, not missed-event proof.
return function(client, sent, check, defer_directory_cleanup)
  local command = 'shaderlab.rescanDependencies'
  local commands = (client.server_capabilities.executeCommandProvider or {}).commands or {}
  check(vim.tbl_contains(commands, command), '6 rescan command not advertised')
  local directory = vim.fn.tempname()
  local project, external = directory .. '/project', directory .. '/external'
  vim.fn.mkdir(project, 'p'); vim.fn.mkdir(external, 'p')
  defer_directory_cleanup(directory)
  local header = external .. '/shared.hlsl'
  vim.fn.writefile({}, header)
  local previous_settings = { settings = { shaderlab = { includes = vim.NIL } } }
  for _, message in ipairs(sent) do
    if message.method == 'workspace/didChangeConfiguration' then
      previous_settings = vim.deepcopy(message.params)
    end
  end
  local reports, hosts = {}, {}
  local watcher_handlers, watcher_transitions = {}, 0
  for _, method in ipairs({ 'client/registerCapability', 'client/unregisterCapability' }) do
    local handler = client.handlers[method] or vim.lsp.handlers[method]
    watcher_handlers[method] = { original = client.handlers[method], handler = handler }
    client.handlers[method] = function(...)
      local result = handler(...)
      watcher_transitions = watcher_transitions + 1
      return result
    end
  end
  local function settle_watchers()
    -- A handler completes before its RPC response is sent. The next request
    -- barrier therefore drains that response on the server; repeat if it caused
    -- another reconciliation request. No sleeps or private watcher APIs.
    for _ = 1, 16 do
      local before = watcher_transitions
      local response = client:request_sync('shaderlab/test-unregistered', {}, 3000)
      check(response and response.err and response.err.code == -32601, '6 watcher barrier failed')
      if watcher_transitions == before then return end
    end
    error('6 watcher reconciliation did not settle')
  end
  local previous = client.handlers['textDocument/publishDiagnostics'] or vim.lsp.handlers['textDocument/publishDiagnostics']
  client.handlers['textDocument/publishDiagnostics'] = function(err, params, ctx, config)
    reports[#reports + 1] = vim.deepcopy(params)
    return previous(err, params, ctx, config)
  end
  local ok, failure = xpcall(function()
    client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
      includes = { projectRoot = project, includeDirectories = { external } },
    } } })
    local lines = { 'Shader "6" { SubShader { Pass {', 'HLSLPROGRAM',
      '#include <shared.hlsl>', 'struct S {float field;}; float f(int a);',
      'float use(S value){/*😀*/ return value.fielx+f(1,2);}', 'ENDHLSL', '} } }' }
    local expected = {}
    for _, rule in ipairs({ { 'HlslArgumentCount', 'f(1,2)', 1 }, { 'HlslMissingField', 'fielx', 5 } }) do
      local byte = assert(lines[5]:find(rule[2], 1, true)) - 1
      local character = vim.str_utfindex(lines[5], client.offset_encoding, byte)
      expected[#expected + 1] = { rule[1], 1, 4, character, 4, character + rule[3] }
    end
    local function payload(report)
      local actual = {}
      for _, diagnostic in ipairs(report.diagnostics) do
        actual[#actual + 1] = { diagnostic.code, diagnostic.severity,
          diagnostic.range.start.line, diagnostic.range.start.character,
          diagnostic.range['end'].line, diagnostic.range['end'].character }
      end
      table.sort(actual, function(a, b) return a[1] < b[1] end)
      return actual
    end
    local function expect(after, wanted)
      check(vim.wait(5000, function()
        for _, host in ipairs(hosts) do
          local found = false
          for i = after + 1, #reports do
            local report = reports[i]
            if report.uri == host.uri then
              check(report.version == host.version, '6 dependency refresh changed host version')
              found = vim.deep_equal(payload(report), wanted)
            end
          end
          if not found then return false end
        end
        return true
      end, 20), '6 missing fresh exact publication for both hosts: ' .. vim.inspect(wanted))
    end
    local baseline = #reports
    for i = 1, 2 do
      local path = project .. '/host' .. i .. '.shader'
      vim.fn.writefile(lines, path)
      local host = { buf = vim.fn.bufadd(path) }
      hosts[#hosts + 1] = host
      vim.cmd('noautocmd call bufload(' .. host.buf .. ')')
      vim.api.nvim_buf_call(host.buf, function() vim.cmd('noautocmd setfiletype shaderlab') end)
      host.uri = vim.uri_from_bufnr(host.buf)
      local before = #sent
      check(vim.lsp.buf_attach_client(host.buf, client.id), '6 attach failed')
      for n = before + 1, #sent do
        local message = sent[n]
        if message.method == 'textDocument/didOpen' and message.params.textDocument.uri == host.uri then
          host.version = message.params.textDocument.version
        end
      end
      check(host.version ~= nil, '6 didOpen version missing')
    end
    expect(baseline, expected)
    local start = #sent
    local function rescan()
      local response = client:request_sync('workspace/executeCommand', {
        command = command, arguments = {},
      }, 10000, hosts[1].buf)
      check(response and not response.err and type(response.result) == 'table', '6 executeCommand failed')
      local count = response.result.publishedDocuments
      check(type(count) == 'number' and count == math.floor(count) and count >= 0 and count <= 2,
        '6 invalid publishedDocuments: ' .. vim.inspect(response.result))
      return count
    end
    -- No synthetic watched notification. Native watchers may win this race; counts
    -- alone (including zero) never satisfy the fresh-publication state oracle.
    local after = #reports
    vim.fn.writefile({ 'float foreignValue;' }, header)
    local suppressed = rescan()
    expect(after, {})
    after = #reports
    vim.fn.writefile({}, header)
    local restored = rescan()
    expect(after, expected)
    for i = start + 1, #sent do
      local message = sent[i]
      if message.method == 'textDocument/didChange' then
        for _, host in ipairs(hosts) do
          check(message.params.textDocument.uri ~= host.uri, '6 host edited during disk recovery')
        end
      end
    end
    print('SHADERLAB_LS_6_OK: advertised/requested rescan, two real-disk hosts, fresh foreign-veto suppression/exact two Error UTF-16 restoration, unchanged versions; publishedDocuments=' .. suppressed .. '/' .. restored .. '; automatic watcher race allowed, not missed-event proof')
  end, debug.traceback)
  local cleaned, cleanup_failure = xpcall(function()
    for _, host in ipairs(hosts) do
      if vim.api.nvim_buf_is_valid(host.buf) then vim.api.nvim_buf_delete(host.buf, { force = true }) end
    end
    client:notify('workspace/didChangeConfiguration', previous_settings)
    settle_watchers()
  end, debug.traceback)
  client.handlers['textDocument/publishDiagnostics'] = previous
  for method, handlers in pairs(watcher_handlers) do client.handlers[method] = handlers.original end
  if not ok then error(failure, 0) end
  if not cleaned then error(cleanup_failure, 0) end
end
