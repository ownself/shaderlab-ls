-- Static deterministic helper test; no LSP process, buffers, filesystem watchers or sleeps.
local function check(value, message) assert(value, message) end
local create = dofile(vim.fn.getcwd() .. '/clients/neovim/tests/stage7_watch_queue.lua')
local seen = {}
local function notify(method, params)
  seen[#seen + 1] = { method, vim.deepcopy(params) }
  return method ~= 'other'
end
local queue = create(notify, check, 2, 4)
local mixed = { changes = { { uri = 'file:///fixture/a', type = 2 }, { uri = 'file:///other/b', type = 1 } } }
local unrelated = { changes = { { uri = 'file:///other/c', type = 3 } } }
check(queue.notify('workspace/didChangeWatchedFiles', mixed))
check(queue.notify('workspace/didChangeWatchedFiles', unrelated))
check(#seen == 0)
check(queue.notify('other', { value = 1 }) == false)
check(#seen == 1 and seen[1][1] == 'other')
queue.flush()
check(#seen == 3 and vim.deep_equal(seen[2][2], mixed) and vim.deep_equal(seen[3][2], unrelated))
queue.check()
-- Batch overflow must forward the whole FIFO before forwarding the overflow batch.
seen = {}
queue = create(notify, check, 1, 10)
queue.notify('workspace/didChangeWatchedFiles', mixed)
queue.notify('workspace/didChangeWatchedFiles', unrelated)
check(#seen == 2 and vim.deep_equal(seen[1][2], mixed) and vim.deep_equal(seen[2][2], unrelated))
check(not pcall(queue.check))
queue.flush(true)
check(#seen == 2)
-- Entry overflow has the same lossless behavior.
seen = {}
queue = create(notify, check, 10, 1)
queue.notify('workspace/didChangeWatchedFiles', mixed)
check(#seen == 1 and vim.deep_equal(seen[1][2], mixed))
check(not pcall(queue.check))
-- A failed/throwing first send must not prevent attempts of later batches.
for _, throws in ipairs({ false, true }) do
  for _, overflow in ipairs({ false, true }) do
    local attempted = {}
    local original = function(_, parameters)
      attempted[#attempted + 1] = parameters.id
      if #attempted == 1 then
        if throws then error('test forwarding exception') end
        return false
      end
      return true
    end
    local rpc = { notify = original }
    local pending = create(original, check, 2, 10)
    rpc.notify = pending.notify
    rpc.notify('workspace/didChangeWatchedFiles', { id = 1, changes = {} })
    rpc.notify('workspace/didChangeWatchedFiles', { id = 2, changes = {} })
    local ok
    if overflow then
      ok = pcall(rpc.notify, 'workspace/didChangeWatchedFiles', { id = 3, changes = {} })
    else
      ok = pcall(pending.flush, true)
    end
    check(not ok, 'forwarding failure was not reported after drain')
    check(vim.deep_equal(attempted, overflow and { 1, 2, 3 } or { 1, 2 }), 'failure dropped or reordered an attempt')
    local cleaned = pcall(pending.flush, true)
    rpc.notify = original -- Same unconditional restoration used by stage7 protected cleanup.
    check(cleaned and rpc.notify == original, 'cleanup did not restore original notifier')
    check(#attempted == (overflow and 3 or 2), 'cleanup retried an already attempted batch')
    check(not pcall(pending.check), 'recorded failure disappeared')
  end
end
print('STAGE7_WATCH_QUEUE_TEST_OK')
