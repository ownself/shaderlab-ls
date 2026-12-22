-- Uses only the bundled client and synthetic stubs, never personal configuration.
local real_json, null = vim.json, vim.NIL
local commands, messages, requests = {}, {}, {}
vim = {
  json = real_json, NIL = null,
  fs = { normalize = function(path) return path end },
  fn = { fnamemodify = function() return '.' end },
  api = {
    nvim_get_current_buf = function() return 7 end,
    nvim_create_user_command = function(name, callback) commands[name] = callback end,
    nvim_create_augroup = function() return 1 end,
    nvim_create_autocmd = function() end,
    nvim_list_bufs = function() return {} end,
  },
  filetype = { add = function() end },
  log = { levels = { ERROR = 1 } },
  notify = function(message) table.insert(messages, message) end,
  inspect = function() return 'synthetic status' end,
  uri_from_bufnr = function() return 'file:///synthetic.shader' end,
  lsp = {},
}
local failure = false
vim.lsp.get_clients = function() return {{ request = function(_, method, params, callback, buffer)
  assert(method == 'workspace/executeCommand' and buffer == 7)
  table.insert(requests, params)
  callback(failure and { message = 'invalid configuration' } or nil, {})
end }} end
local client = dofile('clients/neovim/lua/shaderlab_ls/init.lua')
client.setup({})
local function run(value) commands.ShaderLabVariant({ args = value }); return requests[#requests] end
assert(run('').command == 'shaderlab.environmentStatus')
assert(run('editor').arguments[1].mode == 'editor')
assert(run('symbolic').arguments[1].mode == 'symbolic')
local setting = run('{"platform":"desktop","definedMacros":{"FEATURE":0,"SHADER_TARGET":45}}').arguments[1]
assert(setting.platform == 'desktop' and setting.definedMacros.FEATURE == 0 and setting.definedMacros.SHADER_TARGET == 45)
assert(run('null').arguments[1] == null)
local count = #requests
run('{bad json')
assert(#requests == count and messages[#messages]:find('expected editor', 1, true))
failure = true
run('{"undefinedMacros":[null]}')
assert(messages[#messages]:find('invalid configuration', 1, true))
print('Neovim editor variant JSON/reset/error stubs: passed')
