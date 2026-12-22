local messages, calls, clients = {}, {}, {}
_G.vim = {
  fs = { normalize = function(s) return s end },
  fn = { fnamemodify = function() return '/repository' end },
  api = { nvim_get_current_buf = function() return 17 end },
  log = { levels = { ERROR = 1 } },
  notify = function(s) messages[#messages + 1] = s end,
  inspect = function(s) return s.analysisProfile end,
  uri_from_bufnr = function(b) assert(b == 17); return 'file:///a.shader' end,
  tbl_contains = function(t, v) for _, a in ipairs(t) do if a == v then return true end end return false end,
  lsp = { get_clients = function(filter) assert(filter.name == 'shaderlab_ls' and filter.bufnr == 17); return clients end },
}
local module = dofile('clients/neovim/lua/shaderlab_ls/init.lua')
module.platform('d3d11'); assert(#calls == 0 and messages[#messages]:find('exactly one'))
local client = { config = { init_options = { unity = { analysisProfile = 'symbolic' } } } }
function client:request(method, params, callback, buf)
  assert(method == 'workspace/executeCommand' and buf == 17)
  calls[#calls + 1] = params
  assert(self.config.init_options.unity.analysisProfile == 'symbolic')
  callback(nil, { analysisProfile = params.arguments[1] })
end
clients = { client, client }; module.platform('vulkan'); assert(#calls == 0)
clients = { client }; module.platform('bad'); assert(#calls == 0)
module.platform('vulkan'); assert(calls[1].command == 'shaderlab.setAnalysisProfile' and #calls[1].arguments == 1 and calls[1].arguments[1] == 'vulkan')
assert(messages[#messages] == 'ShaderLabPlatform: vulkan')
module.platform(''); assert(calls[2].command == 'shaderlab.environmentStatus' and calls[2].arguments[1] == 'file:///a.shader')
assert(client.config.init_options.unity.analysisProfile == 'symbolic')
print('analysis profile current-buffer, ambiguity, validation and authoritative acknowledgement mocks passed')
