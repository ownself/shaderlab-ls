-- Run: nvim --headless -u NONE -l tools/test_neovim_index_progress.lua
local scheduled, messages, handler, filetype = {}, {}, nil, nil
vim = {
  fs = { normalize = function(x) return x end, dirname = function() return '/synthetic' end, root = function() return '/synthetic' end },
  fn = { fnamemodify = function() return '.' end, filereadable = function() return 0 end },
  bo = setmetatable({}, { __index = function() return { filetype = 'shaderlab' } end }),
  api = {
    nvim_list_bufs = function() return {} end,
    nvim_buf_get_name = function() return '/synthetic/main.shader' end,
    nvim_create_user_command = function() end,
    nvim_create_augroup = function() return 1 end,
    nvim_create_autocmd = function(event, opts) if event == 'FileType' then filetype = opts.callback end end,
  },
  filetype = { add = function() end },
  lsp = { start = function(config) handler = config.handlers['shaderlab/indexProgress'] end },
  schedule = function(callback) table.insert(scheduled, callback) end,
  notify = function(message) table.insert(messages, message) end,
}
local client = dofile('clients/neovim/lua/shaderlab_ls/init.lua')
client.setup({})
filetype({ buf = 1 })
local function flush()
  for _, callback in ipairs(scheduled) do callback() end
  scheduled = {}
end
handler(nil, { generation = 1, state = 'started' })
handler(nil, { generation = 2, state = 'discoveryReady' })
handler(nil, { generation = 1, state = 'finished' })
flush()
assert(#messages == 1 and messages[1]:find('discovery ready %(coverage unknown%)'))
handler(nil, { generation = 2, state = 'finished' })
flush()
assert(#messages == 2 and messages[2]:find('build finished %(coverage unknown%)'))
handler(nil, { generation = 3, state = 'cancelled' })
flush()
assert(messages[3]:find('cancelled'))
handler({ message = 'error' }, { generation = 4, state = 'started' })
handler(nil, nil)
flush()
assert(#messages == 3)
client.setup({ index_notifications = false })
handler(nil, { generation = 5, state = 'started' })
flush()
assert(#messages == 3)
print('Neovim index progress stub: passed')
-- The status helper uses negotiated position encoding and never equates unknown with empty.
vim.api.nvim_get_current_buf = function() return 7 end
vim.lsp.util = { make_position_params = function(window, encoding)
  assert(window == 0 and encoding == 'utf-16')
  return { textDocument = { uri = 'file:///synthetic.shader' }, position = { line = 1, character = 2 } }
end }
vim.inspect = function(result) return result.state end
vim.lsp.get_clients = function() return { {
  offset_encoding = 'utf-16',
  request = function(_, method, params, callback, bufnr)
    assert(method == 'workspace/executeCommand' and params.command == 'shaderlab.referenceStatus')
    assert(bufnr == 7 and params.arguments[1].context.includeDeclaration)
    callback(nil, { state = 'UnresolvedTarget' })
  end,
} } end
client.reference_status()
assert(messages[#messages]:find('partial/unknown is not no references', 1, true))
assert(messages[#messages]:find('UnresolvedTarget', 1, true))
print('Neovim reference status stub: passed')
