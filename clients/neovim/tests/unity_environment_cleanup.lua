-- Shared helper cleanup: stop even partially initialized clients, and never
-- delete watcher roots until both actual exit and client-table removal agree.
return function(clients, exited, temporary, restore_directory)
  for _, client in ipairs(vim.lsp.get_clients({ name = 'shaderlab_ls' })) do clients[client.id] = client end
  for _, client in pairs(clients) do client:stop() end
  local safe = vim.wait(5000, function()
    for id in pairs(clients) do
      if not exited[id] or vim.lsp.get_client_by_id(id) ~= nil then return false end
    end
    return true
  end, 20)
  vim.cmd.cd(vim.fn.fnameescape(restore_directory))
  if not safe then return false, 'Client exit not confirmed; retaining fixture roots: ' .. temporary end
  vim.fn.delete(temporary, 'rf')
  for id, exit in pairs(exited) do
    if exit[1] ~= 0 or exit[2] ~= 0 then return false, 'Unclean client exit ' .. id .. ': ' .. vim.inspect(exit) end
  end
  return true
end
