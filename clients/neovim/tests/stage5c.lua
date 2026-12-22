-- Bounded 5C scenarios in the existing smoke client; no plugin or transport of its own.
return function(client, sent, check)
  local directory = vim.fn.tempname()
  vim.fn.mkdir(directory, 'p')
  local path, header = directory .. '/main.shader', directory .. '/calls.hlsl'
  local buffers, reports = {}, {}
  local previous = client.handlers['textDocument/publishDiagnostics'] or vim.lsp.handlers['textDocument/publishDiagnostics']
  client.handlers['textDocument/publishDiagnostics'] = function(err, params, ctx, config)
    reports[#reports + 1] = vim.deepcopy(params)
    return previous(err, params, ctx, config)
  end
  local function buffer(file)
    local buf = vim.fn.bufadd(file)
    vim.cmd('noautocmd call bufload(' .. buf .. ')')
    buffers[#buffers + 1] = buf
    -- Reuse this client even though the isolated fixture has a different root.
    vim.api.nvim_buf_call(buf, function()
      vim.cmd('noautocmd setfiletype ' .. (file:match('%.shader$') and 'shaderlab' or 'hlsl'))
    end)
    check(vim.lsp.buf_attach_client(buf, client.id), '5C buffer attach failed')
    return buf
  end
  local function barrier(buf)
    local response = client:request_sync('shaderlab/test-unregistered', {}, 3000, buf)
    check(response and response.err and response.err.code == -32601, '5C synchronization barrier failed')
  end
  local function change(buf, lines)
    local before = #sent
    vim.api.nvim_buf_set_lines(buf, 0, -1, false, lines)
    barrier(buf) -- flush pending incremental edits, then await this exact public version
    local uri, version = vim.uri_from_bufnr(buf)
    for i = before + 1, #sent do
      local message = sent[i]
      if message.method == 'textDocument/didChange' and message.params.textDocument.uri == uri then
        version = message.params.textDocument.version
      end
    end
    check(version ~= nil, '5C edit did not send a version')
    check(vim.wait(5000, function()
      for _, report in ipairs(reports) do
        if report.uri == uri and report.version == version then return true end
      end
      return false
    end, 20), '5C matching-version diagnostics timeout')
    return version
  end
  local function request(buf, method, row, byte)
    local line = vim.api.nvim_buf_get_lines(buf, row, row + 1, false)[1]
    local replies = vim.lsp.buf_request_sync(buf, method, {
      textDocument = { uri = vim.uri_from_bufnr(buf) },
      position = { line = row, character = vim.str_utfindex(line, client.offset_encoding, byte) },
    }, 3000)
    local response = replies and replies[client.id]
    check(response and not response.err and not response.error, '5C ' .. method .. ' failed')
    return response.result
  end
  local function labels(items, expected, union)
    local actual, seen = {}, {}
    for _, item in ipairs(items) do
      check(not seen[item.label], '5C duplicate completion: ' .. item.label)
      seen[item.label] = true
      actual[#actual + 1] = item.label
      if union and item.label == 'field' then check(item.detail == 'float | int', '5C conditional Detail wrong') end
    end
    table.sort(actual)
    check(vim.deep_equal(actual, expected), '5C completion labels wrong: ' .. vim.inspect(actual))
  end
  local function definitions(items, uri, ranges)
    local actual = {}
    for _, location in ipairs(items) do
      check(location.uri == uri, '5C definition URI wrong')
      actual[#actual + 1] = { location.range.start.line, location.range.start.character,
        location.range['end'].line, location.range['end'].character }
    end
    table.sort(actual, function(a, b) return a[1] < b[1] end)
    check(vim.deep_equal(actual, ranges), '5C full field ranges wrong: ' .. vim.inspect(actual))
  end
  local function is_null(result) return result == nil or result == vim.NIL end
  local ok, failure = xpcall(function()
    vim.fn.writefile({ 'Shader "5C" {}' }, path)
    local buf = buffer(path)
    client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
      includes = { projectRoot = directory },
    } } })
    local scenarios = {
      { name = 'vector', parameter = 'float2 x', declaration = 'float2 v;', argument = 'v' },
      { name = 'array', parameter = 'float x[2]', display = 'float[2] x', declaration = 'float v[2];', argument = 'v' },
      { name = 'resource', parameter = 'Texture2D<float4> x, SamplerState s', declaration = 'Texture2D<float4> t; SamplerState s;', argument = 't,s', parameters = { 'Texture2D<float4> x', 'SamplerState s' } },
      { name = 'normalize', parameter = 'float3 x', declaration = 'float3 v;', argument = 'normalize(v)' },
      { name = 'structure', parameter = 'Input x', declaration = 'Input v;', argument = 'v' },
      { name = 'arithmetic', parameter = 'float x', declaration = 'int v;', argument = 'v+1' },
      { name = 'matrix', parameter = 'float2x3 x', declaration = 'float2x3 v;', argument = 'v' },
    }
    for _, scenario in ipairs(scenarios) do
      local function fixture(unknown)
        local argument = unknown and (scenario.name == 'resource' and 'missing,s' or 'missing') or scenario.argument
        return {
          'Shader "5C" { SubShader { Pass {', 'HLSLPROGRAM',
          'struct R {', '#if FEATURE', 'float field;', '#else', 'int field;', '#endif', 'int fields; };',
          'struct Input { float value; };', 'R pick(' .. scenario.parameter .. ');',
          scenario.declaration .. ' /*😀*/ float use(){return pick(' .. argument .. ').field;}',
          'ENDHLSL', '} } }',
        }
      end
      local function query(unknown)
        local line = vim.api.nvim_buf_get_lines(buf, 11, 12, false)[1]
        local member = assert(line:find('.field', 1, true)) -- zero-based start of field
        local argument = assert(line:find('pick(', 1, true)) - 1 + #'pick('
        -- The outer argument start, not a cursor inside normalize's own parentheses.
        local help = request(buf, 'textDocument/signatureHelp', 11, argument)
        local defs = request(buf, 'textDocument/definition', 11, member + 1)
        local hover = request(buf, 'textDocument/hover', 11, member + 1)
        for _, prefix in ipairs({ 0, 2, 5 }) do
          labels(request(buf, 'textDocument/completion', 11, member + prefix), unknown and {} or { 'field', 'fields' }, not unknown)
        end
        if unknown then
          check(is_null(help) and is_null(hover) and #defs == 0, '5C Unknown leaked signature/hover/definition')
        else
          definitions(defs, vim.uri_from_bufnr(buf), { { 4, 6, 4, 11 }, { 6, 4, 6, 9 } })
          local lines = vim.split(hover.contents.value, '\n', { plain = true })
          table.sort(lines)
          check(vim.deep_equal(lines, { 'Conditional declaration analysis; variant not selected.', 'Field float field', 'Field int field' }), '5C hover text wrong')
          check(not is_null(help) and #help.signatures == 1 and help.activeSignature == nil and help.activeParameter == 0, '5C outer signature state wrong')
          local signature = help.signatures[1]
          check(signature.label == 'R pick(' .. (scenario.display or scenario.parameter) .. ') — candidate; overload/variant not selected', '5C signature label wrong: ' .. vim.inspect(signature))
          local expected = scenario.parameters or { scenario.display or scenario.parameter }
          check(#signature.parameters == #expected, '5C structured parameter count wrong')
          for i, value in ipairs(expected) do check(signature.parameters[i].label == value, '5C parameter label wrong') end
        end
        return { help, defs, hover }
      end
      local first = change(buf, fixture(false))
      local accepted = query(false)
      local unknown = change(buf, fixture(true))
      query(true)
      local restored = change(buf, fixture(false))
      check(first < unknown and unknown < restored, '5C versions not increasing')
      check(vim.deep_equal(accepted, query(false)), '5C restoration differs: ' .. scenario.name)
    end
    -- Same fixed disk header as SharedCallCompletionOverlayChangesLabelsUnknownAndRestores.
    local disk = { 'struct S {float field; int fields;};', 'S make();' }
    vim.fn.writefile(disk, header)
    local main_version = change(buf, {
      'Shader "5C overlay" {', 'HLSLINCLUDE', '#include "calls.hlsl"',
      '/*😀*/ float use(){return make().field;}', 'ENDHLSL', 'SubShader { Pass { HLSLPROGRAM',
      'float a;', 'ENDHLSL', '} Pass { HLSLPROGRAM', 'float b;', 'ENDHLSL', '} } }',
    })
    local function overlay_query(expected)
      local line = vim.api.nvim_buf_get_lines(buf, 3, 4, false)[1]
      local member = assert(line:find('.field', 1, true))
      labels(request(buf, 'textDocument/completion', 3, member + 2), expected)
    end
    overlay_query({ 'field', 'fields' })
    local function refresh(action, expected)
      local before = #reports
      action()
      barrier(buf)
      check(vim.wait(5000, function()
        for i = before + 1, #reports do
          if reports[i].uri == vim.uri_from_bufnr(buf) and reports[i].version == main_version then return true end
        end
        return false
      end, 20), '5C dependency refresh at unchanged main version timed out')
      overlay_query(expected)
      for _, message in ipairs(sent) do
        if message.method == 'textDocument/didChange' and message.params.textDocument.uri == vim.uri_from_bufnr(buf) then
          check(message.params.textDocument.version <= main_version, '5C dependency changed main version')
        end
      end
    end
    local dependency
    refresh(function()
      dependency = buffer(header)
      barrier(dependency)
    end, { 'field', 'fields' })
    refresh(function() change(dependency, { 'struct S {float field; int fieldNew;};', 'S make();' }) end, { 'field', 'fieldNew' })
    refresh(function() change(dependency, { disk[1], 'Missing make();' }) end, {})
    refresh(function() vim.api.nvim_buf_delete(dependency, { force = true }) end, { 'field', 'fields' })
    print('SHADERLAB_LS_5C_OK: seven finite groups, UTF-16 same-line queries, exact consumers, Unknown/restore, dependency overlay/close')
  end, debug.traceback)
  for _, buf in ipairs(buffers) do
    if vim.api.nvim_buf_is_valid(buf) then vim.api.nvim_buf_delete(buf, { force = true }) end
  end
  client.handlers['textDocument/publishDiagnostics'] = previous
  vim.fn.delete(directory, 'rf')
  if not ok then error(failure, 0) end
end
