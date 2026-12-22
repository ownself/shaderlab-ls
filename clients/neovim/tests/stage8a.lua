-- Finite owned HLSL Program rename gate. Proposals only: never apply workspace edits.
return function(client, sent, check, defer_directory_cleanup)
  local capability = client.server_capabilities.renameProvider
  check(type(capability) == 'table' and capability.prepareProvider, '8A prepareRename not advertised')
  local directory = vim.fn.tempname()
  vim.fn.mkdir(directory, 'p')
  defer_directory_cleanup(directory) -- Smoke owns deletion after actual client exit.
  local path = directory .. '/local.shader'
  local lines = { 'Shader "8A" {SubShader {Pass {HLSLPROGRAM',
    'float f(float value){/*😀*/ float local=value; return local+value;}', 'ENDHLSL', '}}}' }
  vim.fn.writefile(lines, path)
  local uri, opened = vim.uri_from_fname(path), false
  local function request(method, params, error_code)
    local response = client:request_sync(method, params, 5000)
    if error_code then
      check(response and response.err and response.err.code == error_code, '8A wrong refusal: ' .. vim.inspect(response))
    else
      check(response and not response.err, '8A ' .. method .. ' failed: ' .. vim.inspect(response))
    end
    return response and response.result
  end
  local function range(byte)
    local start = vim.str_utfindex(lines[2], client.offset_encoding, byte - 1)
    return { start = { line = 1, character = start }, ['end'] = { line = 1, character = start + 5 } }
  end
  local expected, at = {}, 1
  while true do
    local found = lines[2]:find('value', at, true)
    if not found then break end
    expected[#expected + 1] = range(found); at = found + 5
  end
  local function params(name)
    return { textDocument = { uri = uri }, position = expected[1].start, newName = name }
  end
  local ok, failure = xpcall(function()
    -- Manual sync keeps this fixture independent of editor buffer attachment/autocmds.
    client:notify('textDocument/didOpen', { textDocument = {
      uri = uri, languageId = 'shaderlab', version = 17, text = table.concat(lines, '\n') } })
    opened = true
    local prepared = request('textDocument/prepareRename', params())
    check(prepared.placeholder == 'value' and vim.deep_equal(prepared.range, expected[1]), '8A wrong prepare range')
    local edit = request('textDocument/rename', params('renamed'))
    check(edit.changes == nil and #edit.documentChanges == 1, '8A expected versioned documentChanges only')
    local document = edit.documentChanges[1]
    check(document.textDocument.uri == uri and document.textDocument.version == 17, '8A fake/missing open version')
    check(#document.edits == #expected, '8A wrong edit count')
    for index, item in ipairs(document.edits) do
      check(item.newText == 'renamed' and vim.deep_equal(item.range, expected[index]), '8A wrong original UTF-16 edit')
    end
    request('textDocument/rename', params('local'), -32602)
    request('textDocument/rename', params('return'), -32602)
    -- Repeat proves proposal was not applied by server or helper.
    check(vim.deep_equal(edit, request('textDocument/rename', params('renamed'))), '8A proposal mutated source')
    check(vim.deep_equal(vim.fn.readfile(path), lines), '8A fixture disk changed')
  end, debug.traceback)
  if opened then client:notify('textDocument/didClose', { textDocument = { uri = uri } }) end
  check(ok, failure)
  print('SHADERLAB_LS_8A_OK')
end
