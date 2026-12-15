use mlua::Lua;

#[test]
fn native_controller_extension_updates_observed_bindings() -> mlua::Result<()> {
    let lua = Lua::new();
    let extension = include_str!("../../../client_bridge/login/QyokalaLogin.lua");
    let module: mlua::Table = lua.load(extension).eval()?;
    lua.globals().set("QyokalaLogin", module)?;
    lua.load(
        r#"
        local hash = 'a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45'
        local class = {}
        function class:OnInitialize() self.original_initialized = true end
        function class:UpdateLoginShow() self.values = {} end
        function class:BindEvent_Button_LoginWithConnect_OnClicked()
            self.original_start_calls = (self.original_start_calls or 0) + 1
            return self:CheckLegitimacyOfAccount('qy', 'password')
        end
        function class:SetWidgetLuaBindingValue(key, value) self.values[key] = value end
        assert(not pcall(QyokalaLogin.install, class, 'wrong-build'))
        QyokalaLogin.install(class, hash)
        QyokalaLogin.install(class, hash)
        local sys = { connected = false, connecting = false }
        function sys:IsConectSuccess() return self.connected, 0, self.connecting end
        function sys:UpdateUnauthUserInfo(id, password) self.id = id; self.password = password end
        local object = setmetatable({ values = {}, SysLoginV1 = sys }, { __index = class })
        object:OnInitialize()
        assert(object.original_initialized)
        assert(object.values.Text_LoginWithConnectBtn == 'Click Start')
        assert(object.values.Text_LoginWithoutConnectBtn == 'Tutorials: Play')
        object:BindEvent_Button_LoginWithoutConnect_OnClicked()
        assert(object.values.Text_LoginWithoutConnectBtn == 'Tutorials: Skip all')
        assert(object:BindEvent_Button_LoginWithConnect_OnClicked())
        assert(object.original_start_calls == 1)
        assert(sys.id == 'QY1|skip|qy' and sys.password == 'password')
        object:UpdateLoginShow()
        assert(object.values.Text_LoginWithConnectBtn == 'Click Start')
        assert(object.values.Text_LoginWithoutConnectBtn == 'Tutorials: Skip all')
        sys.connecting = true
        object:BindEvent_Button_LoginWithoutConnect_OnClicked()
        assert(object.QyokalaTutorialMode == 'skip')
        assert(not object:CheckLegitimacyOfAccount('../../bad', 'password'))
        assert(not object:CheckLegitimacyOfAccount('qy', ''))
        assert(sys.id == 'QY1|skip|qy')
    "#,
    )
    .exec()
}
