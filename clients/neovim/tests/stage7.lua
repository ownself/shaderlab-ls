-- Same-client scoped references gate. Consumers stay unopened for the entire test.
return function(client, sent, check, defer_directory_cleanup)
  local commands = (client.server_capabilities.executeCommandProvider or {}).commands or {}
  check(vim.tbl_contains(commands, 'shaderlab.referenceStatus'), '7 status command not advertised')
  local directory = vim.fn.tempname()
  vim.fn.mkdir(directory, 'p')
  defer_directory_cleanup(directory)
  local header = directory .. '/shared.hlsl'
  local first, second = directory .. '/first.shader', directory .. '/second.shader'
  local header_lines = { '/*😀*/ float sharedValue;' }
  local use = 'float use(){/*😀*/ return sharedValue;}'
  local lines = { 'Shader "7" {SubShader {Pass {HLSLPROGRAM', '#include "shared.hlsl"',
    use, 'ENDHLSL', '}}}' }
  vim.fn.writefile(header_lines, header)
  vim.fn.writefile(lines, first); vim.fn.writefile(lines, second)
  local function range(line, number)
    local byte = assert(line:find('sharedValue', 1, true)) - 1
    local start = vim.str_utfindex(line, client.offset_encoding, byte)
    return { start = { line = number, character = start }, ['end'] = { line = number, character = start + 11 } }
  end
  local header_range, use_range = range(header_lines[1], 0), range(use, 2)
  local uri = vim.uri_from_fname(header)
  local function params(declarations)
    return { textDocument = { uri = uri }, position = header_range.start,
      context = { includeDeclaration = declarations } }
  end
  local original_notify = client.rpc.notify
  local queue = dofile(vim.fn.getcwd() .. '/clients/neovim/tests/stage7_watch_queue.lua')(original_notify, check)
  local function flush_watches(cleanup) queue.flush(cleanup) end
  local function request(method, parameters)
    queue.check()
    local response = client:request_sync(method, parameters, 5000)
    check(response and not response.err, '7 ' .. method .. ' failed: ' .. vim.inspect(response))
    return response.result
  end
  local function status(declarations)
    return request('workspace/executeCommand', { command = 'shaderlab.referenceStatus', arguments = { params(declarations) } })
  end
  local function await_status(state, count)
    local last
    -- Each bounded condition request returns before the next event-loop turn;
    -- the interval lets the server consume idle steps instead of flooding its FIFO.
    check(vim.wait(10000, function()
      last = status(true)
      return last.state == state and last.count == count
    end, 20), '7 status did not settle: ' .. vim.inspect(last))
    check(last.scope == 'agreed', '7 wrong status scope')
    if state == 'Complete' then check(last.gaps == 'None', '7 complete with gaps') end
    return last
  end
  local function references(declarations, paths)
    local actual = request('textDocument/references', params(declarations))
    local wanted = {}
    for _, path in ipairs(paths) do wanted[vim.uri_from_fname(path)] = path == header and header_range or use_range end
    local count = 0
    for _, location in ipairs(actual) do
      check(wanted[location.uri] and vim.deep_equal(location.range, wanted[location.uri]),
        '7 wrong URI/UTF-16 range: ' .. vim.inspect(location))
      check(location.state == nil and location.gaps == nil, '7 custom fields leaked into Location')
      wanted[location.uri] = nil; count = count + 1
    end
    check(count == #paths and next(wanted) == nil, '7 missing/duplicate references: ' .. vim.inspect(actual))
  end
  local function rescan()
    -- Drain already observed real events before the explicit transaction restart.
    -- Late duplicate events stay queued through the exact status/reference assertions.
    flush_watches()
    local result = request('workspace/executeCommand', { command = 'shaderlab.rescanDependencies', arguments = {} })
    check(type(result.publishedDocuments) == 'number', '7 invalid rescan result')
  end
  local watcher_handlers, transitions = {}, 0
  for _, method in ipairs({ 'client/registerCapability', 'client/unregisterCapability' }) do
    local handler = client.handlers[method] or vim.lsp.handlers[method]
    watcher_handlers[method] = client.handlers[method]
    client.handlers[method] = function(...)
      local result = handler(...); transitions = transitions + 1; return result
    end
  end
  local function settle_watchers()
    for _ = 1, 16 do
      local before = transitions
      local response = client:request_sync('shaderlab/test-unregistered', {}, 3000)
      check(response and response.err and response.err.code == -32601, '7 watcher barrier failed')
      if transitions == before then return end
    end
    error('7 watcher reconciliation did not settle')
  end
  local before = #sent
  local ok, failure = xpcall(function()
    client.rpc.notify = queue.notify
    -- Called after Stage6 restored the smoke's known includes-disabled state.
    client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
      includes = { projectRoot = directory }, workspaceIndex = { roots = { directory } },
    } } })
    await_status('Complete', 3)
    references(true, { header, first, second }); references(false, { first, second })
    local uses = status(false)
    check(uses.state == 'Complete' and uses.count == 2, '7 includeDeclaration status count wrong')
    -- Real external save plus explicit recovery; automatic watcher may win the race.
    local changed = vim.deepcopy(lines); changed[3] = 'float use(){return 1;}'
    vim.fn.writefile(changed, second); rescan()
    await_status('Complete', 2); references(false, { first })
    vim.fn.writefile({ 'Shader "Unknown" {SubShader {Pass {HLSLPROGRAM',
      '#include "missing.hlsl"', 'float value;', 'ENDHLSL', '}}}' }, directory .. '/unknown.shader')
    rescan()
    local partial = await_status('Partial', 2)
    check(partial.gaps:find('UnknownDependency', 1, true), '7 unknown include gap missing')
    references(false, { first })
    for i = before + 1, #sent do
      local message = sent[i]
      if message.method == 'textDocument/didOpen' then
        local opened = message.params.textDocument.uri
        check(opened ~= uri and opened ~= vim.uri_from_fname(first) and opened ~= vim.uri_from_fname(second),
          '7 disk consumers unexpectedly opened')
      end
    end
    print('SHADERLAB_LS_7_OK: two unopened consumers, shared original declaration, exact emoji UTF-16 references, declaration filtering, Complete/status, same-session explicit disk rescan with queued real watch notifications, UnknownDependency partial')
  end, debug.traceback)
  local cleaned, cleanup_failure = xpcall(function()
    flush_watches(true)
    client.rpc.notify = original_notify
    -- Explicit nulls: omitted settings retain values and would leave indexing enabled.
    client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
      workspaceIndex = vim.NIL, includes = vim.NIL,
    } } })
    settle_watchers()
    check(status(true).state == 'Disabled', '7 index did not disable during cleanup')
  end, debug.traceback)
  client.rpc.notify = original_notify
  -- nil originals are absent from the table, so restore both keys explicitly.
  for _, method in ipairs({ 'client/registerCapability', 'client/unregisterCapability' }) do
    client.handlers[method] = watcher_handlers[method]
  end
  if not ok then error(failure, 0) end
  if not cleaned then error(cleanup_failure, 0) end
end
