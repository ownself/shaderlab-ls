local M = {}
local source = debug.getinfo(1, 'S').source:sub(2)
local repository = vim.fs.normalize(vim.fn.fnamemodify(source, ':h:h:h:h:h'))
local options = {}

local function inside(root, file)
  return file == root or file:sub(1, #root + 1) == root .. '/'
end

local function unity_root(file)
  local dir = vim.fs.dirname(file)
  for _ = 1, 128 do
    if not dir then break end
    if vim.fn.filereadable(dir .. '/ProjectSettings/ProjectVersion.txt') == 1
      and vim.fn.isdirectory(dir .. '/Assets') == 1 and vim.fn.isdirectory(dir .. '/Packages') == 1 then
      return dir
    end
    local parent = vim.fs.dirname(dir)
    if parent == dir then break end
    dir = parent
  end
end

local function start(bufnr)
  local file = vim.fs.normalize(vim.api.nvim_buf_get_name(bufnr))
  if file == '' then return end
  local override = options.root_dir
  local root
  if type(override) == 'function' then root = override(bufnr) else root = override end
  root = root or unity_root(file)
  if not root then
    -- Never let an unrelated Unity CWD claim an external header or another project.
    if vim.bo[bufnr].filetype == 'hlsl' then return end
    root = vim.fs.root(bufnr, { '.git', 'ShaderLab.sln' }) or vim.fs.dirname(file)
  end
  root = vim.fs.normalize(root)
  local cmd = options.cmd or {
    'dotnet', repository .. '/src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll',
  }
  local capabilities = options.capabilities
  if not capabilities then
    capabilities = vim.lsp.protocol.make_client_capabilities()
    if vim.lsp.config and vim.lsp.config['*'] and vim.lsp.config['*'].capabilities then
      capabilities = vim.tbl_deep_extend('force', capabilities, vim.lsp.config['*'].capabilities)
    end
  end
  local latest_generation = -1
  return vim.lsp.start({
    name = 'shaderlab_ls',
    cmd = cmd,
    root_dir = root,
    capabilities = capabilities,
    on_exit = options.on_exit,
    init_options = options.init_options,
    handlers = {
      ['shaderlab/indexProgress'] = function(err, result)
        if err or not result or options.index_notifications == false then return end
        local generation = result.generation or -1
        if generation < latest_generation then return end
        latest_generation = generation
        local labels = {
          discoveryReady = 'discovery ready (coverage unknown)',
          finished = 'build finished (coverage unknown)',
        }
        local state = labels[result.state] or result.state or 'unknown'
        vim.schedule(function()
          if generation < latest_generation then return end
          vim.notify(string.format('ShaderLab index %s: %.2fs, %d sources, %.1f MiB process memory; gaps=%s',
            state, (result.elapsedMs or 0) / 1000, result.sources or 0,
            (result.workingSetBytes or 0) / 1048576, result.gaps or 'unknown'))
        end)
      end,
    },
    settings = options.settings,
    flags = { debounce_text_changes = 50 },
  }, { bufnr = bufnr, reuse_client = function(client, config)
    return client.name == config.name and client.config.root_dir == config.root_dir
  end })
end

function M.platform(profile)
  local bufnr = vim.api.nvim_get_current_buf()
  local clients = vim.lsp.get_clients({ name = 'shaderlab_ls', bufnr = bufnr })
  if #clients ~= 1 then vim.notify('ShaderLabPlatform requires exactly one ShaderLab client attached to this buffer', vim.log.levels.ERROR); return end
  local choices = { 'd3d11', 'vulkan', 'gles3', 'symbolic' }
  if profile ~= '' and not vim.tbl_contains(choices, profile) then vim.notify('Invalid ShaderLab analysis profile', vim.log.levels.ERROR); return end
  clients[1]:request('workspace/executeCommand', {
    command = profile == '' and 'shaderlab.environmentStatus' or 'shaderlab.setAnalysisProfile',
    arguments = profile == '' and { vim.uri_from_bufnr(bufnr) } or { profile },
  }, function(err, result)
    if err then vim.notify('ShaderLabPlatform: ' .. (err.message or tostring(err)), vim.log.levels.ERROR); return end
    vim.notify('ShaderLabPlatform: ' .. vim.inspect(result))
  end, bufnr)
end

function M.variant(value)
  local bufnr = vim.api.nvim_get_current_buf()
  local clients = vim.lsp.get_clients({ name = 'shaderlab_ls', bufnr = bufnr })
  if #clients ~= 1 then vim.notify('ShaderLabVariant requires exactly one ShaderLab client', vim.log.levels.ERROR); return end
  local setting
  if value == 'editor' or value == 'symbolic' then setting = { mode = value }
  elseif value ~= '' then
    local ok, parsed = pcall(vim.json.decode, value)
    if not ok then vim.notify('ShaderLabVariant: expected editor, symbolic, or JSON object/null', vim.log.levels.ERROR); return end
    setting = parsed
  end
  clients[1]:request('workspace/executeCommand', {
    command = value == '' and 'shaderlab.environmentStatus' or 'shaderlab.setAnalysisVariant',
    arguments = value == '' and { vim.uri_from_bufnr(bufnr) } or { setting },
  }, function(err, result)
    if err then vim.notify('ShaderLabVariant: ' .. (err.message or tostring(err)), vim.log.levels.ERROR); return end
    vim.notify('ShaderLab assumptions (editor: closed; symbolic: open by default; not Unity build facts): ' .. vim.inspect(result))
  end, bufnr)
end

function M.reference_status()
  local bufnr = vim.api.nvim_get_current_buf()
  local clients = vim.lsp.get_clients({ name = 'shaderlab_ls', bufnr = bufnr })
  if #clients ~= 1 then vim.notify('ShaderLabReferencesStatus requires exactly one ShaderLab client', vim.log.levels.ERROR); return end
  local client = clients[1]
  local params = vim.lsp.util.make_position_params(0, client.offset_encoding or 'utf-16')
  params.context = { includeDeclaration = true }
  client:request('workspace/executeCommand', {
    command = 'shaderlab.referenceStatus', arguments = { params },
  }, function(err, result)
    if err then vim.notify('ShaderLabReferencesStatus: unknown: ' .. (err.message or tostring(err)), vim.log.levels.ERROR); return end
    vim.notify('ShaderLab references status (partial/unknown is not no references): ' .. vim.inspect(result))
  end, bufnr)
end

function M.setup(opts)
  options = opts or {}
  vim.api.nvim_create_user_command('ShaderLabVariant', function(args) M.variant(args.args) end, {
    nargs = '*', force = true, desc = 'Show environment or replace session editor variant with editor/symbolic/JSON',
  })
  vim.api.nvim_create_user_command('ShaderLabReferencesStatus', M.reference_status, {
    force = true, desc = 'Explain References coverage and bounded rejection details at cursor',
  })
  vim.api.nvim_create_user_command('ShaderLabPlatform', function(args) M.platform(args.args) end, {
    nargs = '?', force = true, complete = function() return { 'd3d11', 'vulkan', 'gles3', 'symbolic' } end,
    desc = 'Set session analysis API assumption, or show server status',
  })
  vim.filetype.add({ extension = {
    shader = 'shaderlab', hlsl = 'hlsl', cginc = 'hlsl', cg = 'hlsl', compute = 'hlsl',
  } })
  local group = vim.api.nvim_create_augroup('ShaderLabLs', { clear = true })
  vim.api.nvim_create_autocmd('FileType', {
    group = group,
    pattern = { 'shaderlab', 'hlsl' },
    callback = function(event) start(event.buf) end,
  })
  -- Save notifications are a lightweight fallback until the server dynamically
  -- registers native LSP watchers. No recursive scans or private Neovim APIs.
  vim.api.nvim_create_autocmd('BufWritePost', {
    group = group,
    callback = function(event)
      local name = vim.api.nvim_buf_get_name(event.buf)
      if name == '' then return end
      local relevant = name:match('%.hlsl$') or name:match('%.cginc$') or name:match('%.cg$')
        or name:match('%.shader$') or name:match('%.compute$') or name:match('%.json$') or name:match('/ProjectSettings/ProjectVersion%.txt$') or name:match('/Unity%.exe$')
      if not relevant then return end
      for _, client in ipairs(vim.lsp.get_clients({ name = 'shaderlab_ls' })) do
        if client.config.root_dir and inside(vim.fs.normalize(client.config.root_dir), vim.fs.normalize(name)) then
        client:notify('workspace/didChangeWatchedFiles', {
          changes = { { uri = vim.uri_from_fname(name), type = 2 } },
        })
        end
      end
    end,
  })
  for _, bufnr in ipairs(vim.api.nvim_list_bufs()) do
    if vim.api.nvim_buf_is_loaded(bufnr) and vim.tbl_contains({ 'shaderlab', 'hlsl' }, vim.bo[bufnr].filetype) then
      start(bufnr)
    end
  end
end

return M
