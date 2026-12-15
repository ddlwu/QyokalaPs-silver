-- Project-authored extension for the recovered 1.0.1.1 login controller.
-- Call install(controllerClass, clientSha256) from a verified private-session
-- script extension loader after the original class has been loaded.
-- This file does not install or hook a Lua loader itself.
local Login = {}
local Build = "a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45"

function Login.install(class, clientSha256)
  assert(type(clientSha256) == "string" and string.lower(clientSha256) == Build, "Qyokala login: unsupported client build")
  assert(type(class) == "table" and type(class.OnInitialize) == "function"
    and type(class.UpdateLoginShow) == "function"
    and type(class.BindEvent_Button_LoginWithConnect_OnClicked) == "function", "Qyokala login: controller contract differs")
  if class.QyokalaLoginInstalled then return end

  local initialize = class.OnInitialize
  local refresh = class.UpdateLoginShow
  local start = class.BindEvent_Button_LoginWithConnect_OnClicked

  local function update(self)
    self:SetWidgetLuaBindingValue("Text_LoginWithConnectBtn", "Click Start")
    self:SetWidgetLuaBindingValue("Text_LoginWithoutConnectBtn",
      self.QyokalaTutorialMode == "skip" and "Tutorials: Skip all" or "Tutorials: Play")
  end

  function class:OnInitialize(...)
    initialize(self, ...)
    self.QyokalaTutorialMode = "play"
    update(self)
  end

  function class:UpdateLoginShow(...)
    refresh(self, ...)
    update(self)
  end

  function class:BindEvent_Button_LoginWithoutConnect_OnClicked()
    local connected, _, connecting = self.SysLoginV1:IsConectSuccess()
    if connected or connecting then return end
    self.QyokalaTutorialMode = self.QyokalaTutorialMode == "skip" and "play" or "skip"
    update(self)
  end

  function class:CheckLegitimacyOfAccount(username, password)
    if type(username) ~= "string" or type(password) ~= "string" then return false end
    username = username:match("^%s*(.-)%s*$")
    if #username < 1 or #username > 32 or username:find("[^%w_.%-]")
      or #password < 1 or #password > 128 then
      self:SetWidgetLuaBindingValue("Text_LoginPrompt", "Enter a username (1-32 letters, numbers, dot, underscore or hyphen) and password.")
      return false
    end
    -- userid/passwd already exist in CS_Account_Login. The encrypted native
    -- transport carries this explicit local extension; no new field is guessed.
    local mode = self.QyokalaTutorialMode == "skip" and "skip" or "play"
    self.SysLoginV1:UpdateUnauthUserInfo("QY1|" .. mode .. "|" .. username, password)
    return true
  end

  function class:SyncUnauthLoginInfo()
    local username = self.WidgetBP.EditableText_ID:GetText()
    local password = self.WidgetBP.EditableText_PWD:GetText()
    if username ~= "" and password ~= "" then self:CheckLegitimacyOfAccount(username, password) end
  end

  function class:BindEvent_Button_LoginWithConnect_OnClicked(...)
    return start(self, ...)
  end

  class.QyokalaLoginInstalled = true
end

return Login
