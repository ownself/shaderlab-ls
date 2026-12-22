-- Test-only FIFO for the explicit-rescan gate; never installed by the client plugin.
return function(notify, check, maximum_batches, maximum_entries)
  maximum_batches, maximum_entries = maximum_batches or 128, maximum_entries or 4096
  local batches, entries, failure = {}, 0, nil
  local queue = {}
  local function attempt(parameters)
    local ok, result = pcall(notify, 'workspace/didChangeWatchedFiles', parameters)
    if not ok or not result then
      return '7 forwarding real watched notification failed' .. (not ok and (': ' .. tostring(result)) or '')
    end
  end
  local function drain()
    local captured, forwarding_failure = batches, nil
    batches, entries = {}, 0
    for _, parameters in ipairs(captured) do
      local problem = attempt(parameters)
      forwarding_failure = forwarding_failure or problem
    end
    failure = failure or forwarding_failure
    return forwarding_failure
  end
  function queue.flush(cleanup)
    local forwarding_failure = drain()
    -- Cleanup also attempts the entire FIFO, then reports forwarding failure.
    -- It does not retry failed calls: an exception does not prove no bytes were sent.
    check(not forwarding_failure, forwarding_failure)
    if not cleanup then check(not failure, failure) end
  end
  function queue.notify(method, parameters)
    if method ~= 'workspace/didChangeWatchedFiles' then return notify(method, parameters) end
    -- Preserve entire original batches, including mixed/unrelated entries. No watch
    -- notification overtakes an earlier queued watch notification within this gate.
    local count = type(parameters) == 'table' and type(parameters.changes) == 'table' and #parameters.changes or 1
    if failure then return notify(method, parameters) end
    if #batches >= maximum_batches or entries + count > maximum_entries then
      failure = '7 watched notification buffer exceeded'
      local forwarding_failure = drain()
      local incoming_failure = attempt(parameters)
      check(not (forwarding_failure or incoming_failure), forwarding_failure or incoming_failure)
      return true
    end
    batches[#batches + 1] = vim.deepcopy(parameters)
    entries = entries + count
    return true
  end
  function queue.check() check(not failure, failure) end
  return queue
end
