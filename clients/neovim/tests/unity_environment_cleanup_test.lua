local deleted, stopped = false, false
local started = { id = 42, stop = function() stopped = true end }
local exited = {}
local live = true
_G.vim = {
  lsp = { get_clients = function() return { started } end,
    get_client_by_id = function() return live and started or nil end },
  wait = function(_, predicate) return predicate() end,
  cmd = { cd = function() end },
  fn = { fnameescape = function(p) return p end, delete = function() deleted = true end },
  inspect = tostring,
}
local cleanup = dofile('clients/neovim/tests/unity_environment_cleanup.lua')
local clients = {} -- assertion failed before the startup client was recorded
local ok, reason = cleanup(clients, exited, '/fixture', '/repository')
assert(not ok and reason:find('retaining fixture roots', 1, true))
assert(stopped and clients[42] == started and not deleted)
exited[42] = { 0, 0 }
ok = cleanup(clients, exited, '/fixture', '/repository')
assert(not ok and not deleted, 'on_exit alone must not permit deletion')
live = false
ok = cleanup(clients, exited, '/fixture', '/repository')
assert(ok and deleted, 'confirmed actual exit and table removal should permit deletion')
print('unity environment startup-failure cleanup mocks passed')
