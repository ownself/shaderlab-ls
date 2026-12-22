-- Pure-Lua mocks: run with nvim --headless -u NONE -l clients/neovim/tests/unity_environment.lua
local callbacks, starts, markers = {}, {}, {}
local file, ft = '/A/Assets/a.shader', 'shaderlab'
local function dirname(path) return path:match('^(.*)/[^/]+$') end
_G.vim = {
  fs = { normalize = function(p) return p end, dirname = dirname, root = function() return nil end },
  fn = { fnamemodify = function() return '.' end,
    filereadable = function(p) return markers[p] and 1 or 0 end,
    isdirectory = function(p) return markers[p] and 1 or 0 end },
  api = { nvim_buf_get_name = function() return file end,
    nvim_create_augroup = function() return 1 end,
    nvim_create_autocmd = function(event, opts) callbacks[event] = opts.callback end,
    nvim_list_bufs = function() return {} end },
  filetype = { add = function() end },
  bo = setmetatable({}, { __index = function() return { filetype = ft } end }),
  lsp = { get_clients = function() return {} end,
    start = function(config, opts) starts[#starts + 1] = { config, opts } end },
}
local plugin = dofile('clients/neovim/lua/shaderlab_ls/init.lua')
local function project(root)
  markers[root .. '/Assets'] = true
  markers[root .. '/Packages'] = true
  markers[root .. '/ProjectSettings/ProjectVersion.txt'] = true
end
project('/A'); project('/B'); project('/A/Assets/Nested')
plugin.setup({})
callbacks.FileType({ buf = 1 })
assert(starts[1][1].root_dir == '/A')
file = '/B/Assets/b.hlsl'; ft = 'hlsl'; callbacks.FileType({ buf = 2 })
assert(starts[2][1].root_dir == '/B')
assert(not starts[2][2].reuse_client({ name = 'shaderlab_ls', config = { root_dir = '/A' } }, starts[2][1]))
assert(starts[2][2].reuse_client({ name = 'shaderlab_ls', config = { root_dir = '/B' } }, starts[2][1]))
file = '/A/Assets/Nested/Assets/c.shader'; ft = 'shaderlab'; callbacks.FileType({ buf = 3 })
assert(starts[3][1].root_dir == '/A/Assets/Nested')
file = '/external/header.hlsl'; ft = 'hlsl'; callbacks.FileType({ buf = 4 })
assert(#starts == 3, 'unowned HLSL must not attach via unrelated CWD')
plugin.setup({ root_dir = '/override' }); callbacks.FileType({ buf = 4 })
assert(starts[4][1].root_dir == '/override')
assert(starts[1][1].init_options == nil, 'must not synthesize includes.projectRoot')
print('unity environment Lua mocks passed')

plugin.setup({ root_dir = function() return nil end })
file = '/A/Assets/fallback.shader'; ft = 'shaderlab'; callbacks.FileType({ buf = 5 })
assert(starts[#starts][1].root_dir == '/A', 'nil callback must use Unity fallback')
file = '/external/owned.hlsl'; ft = 'hlsl'
plugin.setup({ root_dir = function() return '/owned' end }); callbacks.FileType({ buf = 6 })
assert(starts[#starts][1].root_dir == '/owned', 'callback explicit ownership lost')
