-- Opt-in real Neovim/LSP gate; not part of the pure-mock run.
-- Run from repository root after Release build:
-- nvim --headless -u NONE -l clients/neovim/tests/unity_environment_integration.lua
local repository = vim.fn.getcwd()
vim.opt.runtimepath:prepend(repository .. '/clients/neovim')
local temporary = vim.fn.tempname()
local clients, exited = {}, {}
local function check(ok, message) assert(ok, message) end
local function project(name)
  local root = temporary .. '/' .. name
  for _, dir in ipairs({ 'Assets', 'Packages', 'ProjectSettings' }) do vim.fn.mkdir(root .. '/' .. dir, 'p') end
  vim.fn.writefile({ 'm_EditorVersion: 2022.3.17f1' }, root .. '/ProjectSettings/ProjectVersion.txt')
  for _, file in ipairs({ 'a.shader', 'b.shader' }) do
    vim.fn.writefile({ 'Shader "Environment" {}' }, root .. '/Assets/' .. file)
  end
  return vim.fs.normalize(root)
end
local function run()
  local a, b = project('a'), project('b')
  -- Deliberately unrelated CWD: no private config, no includes.projectRoot.
  vim.cmd.cd(vim.fn.fnameescape(b))
  -- -u NONE disables filetype detection; enable the same public detection
  -- mechanism used by the existing smoke harness before opening test files.
  vim.cmd('filetype on')
  require('shaderlab_ls').setup({ on_exit = function(code, signal, id) exited[id] = { code, signal } end, cmd = {
    'dotnet', repository .. '/src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll',
  } })
  local function open(root, name)
    vim.cmd.edit(vim.fn.fnameescape(root .. '/Assets/' .. name))
    local buffer = vim.api.nvim_get_current_buf()
    check(vim.bo[buffer].filetype == 'shaderlab', 'ShaderLab FileType detection did not run')
    check(vim.wait(10000, function()
      for _, started in ipairs(vim.lsp.get_clients({ name = 'shaderlab_ls' })) do clients[started.id] = started end
      local attached = vim.lsp.get_clients({ bufnr = buffer, name = 'shaderlab_ls' })
      return #attached == 1 and attached[1].initialized
    end, 20), 'client did not attach exactly once')
    local client = vim.lsp.get_clients({ bufnr = buffer, name = 'shaderlab_ls' })[1]
    clients[client.id] = client
    check(vim.fs.normalize(client.config.root_dir) == root, 'wrong root_dir')
    check(client.config.init_options == nil or client.config.init_options.includes == nil, 'synthesized includes override')
    return client
  end
  local first = open(a, 'a.shader')
  local again = open(a, 'b.shader')
  check(first.id == again.id, 'same project did not reuse client')
  local second = open(b, 'a.shader')
  check(first.id ~= second.id, 'different projects reused client')
  local function request(client, command)
    local response = client:request_sync('workspace/executeCommand', { command = command, arguments = {} }, 5000)
    check(response and not response.err, 'command failed: ' .. vim.inspect(response))
    return response.result
  end
  local function status() return request(first, 'shaderlab.environmentStatus') end
  local initial = status()
  check(initial.mode == 'auto' and vim.fs.normalize(initial.projectRoot) == a, 'auto root status mismatch')
  check(initial.version == '2022.3.17f1', 'wrong project version')
  check(initial.editorPath == vim.NIL and initial.unityIncludeDirectory == vim.NIL, 'unexpected automatic editor without candidates')
  local function configure(includes)
    first:notify('workspace/didChangeConfiguration', { settings = { includes = includes } })
    return status() -- FIFO barrier after configuration
  end
  check(configure(vim.NIL).disabled, 'null did not disable includes')
  local explicit = configure({ projectRoot = a, unityIncludeDirectory = a .. '/Assets' })
  check(explicit.mode == 'explicit' and vim.fs.normalize(explicit.unityIncludeDirectory) == a .. '/Assets', 'explicit override lost')
  check(configure('auto').mode == 'auto', 'auto reset failed')
  check(request(first, 'shaderlab.rescanDependencies').publishedDocuments >= 1, 'rescan failed')
  print('real Neovim Unity root/reuse/status integration passed (no real Unity editor metadata claimed)')
end
local ok, failure = xpcall(run, debug.traceback)
local cleanup_ok, cleanup_failure = dofile(repository .. '/clients/neovim/tests/unity_environment_cleanup.lua')(
  clients, exited, temporary, repository)
if not cleanup_ok then ok = false; failure = (failure or '') .. string.char(10) .. cleanup_failure end
if not ok then error(failure) end
