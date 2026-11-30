-- Loaded by CE only for a session launched from the assistant.
local session = os.getenv('GAME_HOLD_SESSION')
if not session or #session ~= 32 or not session:match('^%x+$') then return end

local main = getMainForm()
local host = tonumber(os.getenv('GAME_HOLD_HOST'))
local oldAlpha, oldBlend
if host and host ~= 0 then
  oldAlpha, oldBlend = main.AlphaBlendValue, main.AlphaBlend
  main.AlphaBlendValue = 0
  main.AlphaBlend = true
end
local status = createForm(false)
local request = createEdit(status)
request.Parent = status
request.MaxLength = 100
local reply = '-'
local bar = createPanel(main)
bar.Parent = main
bar.Align = alTop
bar.Height = math.max(38, math.floor(38 * getScreenDPI() / 96))
bar.Caption = ''

local choices = {}
for index, value in ipairs({0.5, 1, 2, 4}) do
  local button = createButton(bar)
  button.Parent = bar
  button.Caption = tostring(value) .. '×'
  button.Width = bar.Height * 2
  button.Height = bar.Height - 4
  button.Left = (index - 1) * (button.Width + 4)
  button.Top = 2
  button.Enabled = false
  button.OnClick = function()
    if getOpenedProcessID() == 0 then return end
    local ok, err = pcall(speedhack_setSpeed, value)
    if not ok then showMessage('CE 调速失败：' .. tostring(err)) end
  end
  choices[index] = button
end

local settings = createButton(bar)
settings.Parent = bar
settings.Caption = 'CE 设置（含快捷键）'
settings.Left = #choices * (bar.Height * 2 + 4)
settings.Top = 2
settings.Height = bar.Height - 4
settings.Width = bar.Height * 5
settings.OnClick = function() main.Settings1.doClick() end

local prefix = 'GHA/' .. session .. '/'
local timer = createTimer(main, false)
timer.Interval = 400
timer.OnTimer = function()
  if oldAlpha ~= nil and sendMessage(host, 0x8003, main.Handle, 0) == 1 then
    main.AlphaBlendValue = oldAlpha
    main.AlphaBlend = oldBlend
    oldAlpha = nil
  end
  local pid = getOpenedProcessID()
  local command = request.Text
  if command ~= '' then
    request.Text = ''
    local id, target, value = command:match('^(%x+):(%d+):(%w+)$')
    if id and #id == 32 and tonumber(target) == pid and pid ~= 0 then
      local ok = false
      if value == 'stop' then
        ok = pcall(function()
          local toggle = main.cbSpeedhack
          if toggle.Checked then
            speedhack_setSpeed(1)
            toggle.Checked = false
          end
          assert(not toggle.Checked)
        end)
      else
        local units = tonumber(value)
        if units and units >= 10 and units <= 1600 then
          ok = pcall(speedhack_setSpeed, units / 100)
        end
      end
      reply = id .. (ok and ':ok' or ':error')
    end
  end
  local rate = '-'
  if pid ~= 0 then
    if main.cbSpeedhack and not main.cbSpeedhack.Checked then
      rate = '1'
    else
      local ok, speed = pcall(speedhack_getSpeed)
      if ok and type(speed) == 'number' then rate = tostring(speed) end
    end
  end
  for _, button in ipairs(choices) do button.Enabled = pid ~= 0 end
  local title = prefix .. tostring(main.Handle) .. '/' .. tostring(pid) .. '/' .. rate
    .. '/' .. tostring(request.Handle) .. '/' .. reply
  if status.Caption ~= title then status.Caption = title end
  local handle = status.Handle -- Ensure the hidden status window has a native handle.
end
timer.Enabled = true
