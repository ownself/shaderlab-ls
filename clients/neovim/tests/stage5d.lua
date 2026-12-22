-- Two frozen diagnostic certificates; reuse smoke's client, recorder and assertions.
return function(client, sent, check, defer_directory_cleanup)
  local directory = vim.fn.tempname()
  vim.fn.mkdir(directory, 'p')
  if defer_directory_cleanup then defer_directory_cleanup(directory) end
  local path = directory .. '/main.shader'
  vim.fn.writefile({ 'Shader "5D" {}' }, path)
  local reports, buf = {}, vim.fn.bufadd(path)
  local previous = client.handlers['textDocument/publishDiagnostics'] or vim.lsp.handlers['textDocument/publishDiagnostics']
  client.handlers['textDocument/publishDiagnostics'] = function(err, params, ctx, config)
    reports[#reports + 1] = vim.deepcopy(params)
    return previous(err, params, ctx, config)
  end
  local ok, failure = xpcall(function()
    vim.cmd('noautocmd call bufload(' .. buf .. ')')
    vim.api.nvim_buf_call(buf, function() vim.cmd('noautocmd setfiletype shaderlab') end)
    check(vim.lsp.buf_attach_client(buf, client.id), '5D attach failed')
    local uri = vim.uri_from_bufnr(buf)
    local function barrier()
      local response = client:request_sync('shaderlab/test-unregistered', {}, 3000, buf)
      check(response and response.err and response.err.code == -32601, '5D barrier failed')
    end
    local function expect(version, after, expected)
      local report
      check(vim.wait(5000, function()
        for i = after + 1, #reports do
          if reports[i].uri == uri and reports[i].version == version then report = reports[i]; return true end
        end
        return false
      end, 20), '5D matching-version publication timeout')
      local actual = {}
      for _, diagnostic in ipairs(report.diagnostics) do
        actual[#actual + 1] = { diagnostic.code, diagnostic.severity,
          diagnostic.range.start.line, diagnostic.range.start.character,
          diagnostic.range['end'].line, diagnostic.range['end'].character }
      end
      table.sort(actual, function(a, b) return a[1] < b[1] end)
      check(vim.deep_equal(actual, expected), '5D exact diagnostics wrong: ' .. vim.inspect(actual))
    end
    local function configuration(enabled)
      client:notify('workspace/didChangeConfiguration', { settings = { shaderlab = {
        includes = enabled and { projectRoot = directory } or vim.NIL,
      } } })
    end
    configuration(true)
    local function fixture(field, call, unknown)
      return { 'Shader "5D" { SubShader { Pass {', 'HLSLPROGRAM',
        'struct S {float field;}; ' .. (unknown and 'Missing' or 'float') .. ' f(int a);',
        'float use(' .. (unknown and 'Missing' or 'S') .. ' value){/*😀*/ return value.' .. field .. '+' .. call .. ';}',
        'ENDHLSL', '} } }' }
    end
    local function oracle(lines, field, arity)
      local line, expected = lines[4], {}
      local function add(code, token, length)
        local byte = assert(line:find(token, 1, true)) - 1
        local character = vim.str_utfindex(line, client.offset_encoding, byte)
        expected[#expected + 1] = { code, 1, 3, character, 3, character + length }
      end
      if arity then add('HlslArgumentCount', 'f(1,2)', 1) end
      if field then add('HlslMissingField', 'fielx', 5) end
      return expected
    end
    local last = -1
    local function change(field, call, unknown, badfield, badarity)
      local before, after = #sent, #reports
      local lines = fixture(field, call, unknown)
      vim.api.nvim_buf_set_lines(buf, 0, -1, false, lines)
      barrier()
      local version
      for i = before + 1, #sent do
        local message = sent[i]
        if message.method == 'textDocument/didChange' and message.params.textDocument.uri == uri then
          version = message.params.textDocument.version
        end
      end
      check(version and version > last, '5D didChange version missing/not increasing')
      last = version
      local expected = oracle(lines, badfield, badarity)
      expect(version, after, expected)
      return expected
    end
    local original = change('fielx', 'f(1,2)', false, true, true)
    change('field', 'f(1,2)', false, false, true)
    change('field', 'f(1)', false, false, false)
    check(vim.deep_equal(original, change('fielx', 'f(1,2)', false, true, true)), '5D restore oracle differs')
    change('fielx', 'f(1,2)', true, false, false)
    change('fielx', 'f(1,2)', false, true, true)
    -- Public configuration refresh must clear/restore without a host edit.
    local after = #reports
    configuration(false); barrier(); expect(last, after, {})
    after = #reports
    configuration(true); barrier(); expect(last, after, original)
    for _, message in ipairs(sent) do
      if message.method == 'textDocument/didChange' and message.params.textDocument.uri == uri then
        check(message.params.textDocument.version <= last, '5D config refresh changed host version')
      end
    end
    print('SHADERLAB_LS_5D_OK: two exact Error codes/full UTF-16 ranges, versioned independent repairs, Unknown/restore, unchanged-version configuration clear/restore')
  end, debug.traceback)
  if vim.api.nvim_buf_is_valid(buf) then vim.api.nvim_buf_delete(buf, { force = true }) end
  client.handlers['textDocument/publishDiagnostics'] = previous
  if not defer_directory_cleanup then vim.fn.delete(directory, 'rf') end
  if not ok then error(failure, 0) end
end
