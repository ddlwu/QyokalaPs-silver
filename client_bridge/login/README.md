# Native login extension

`QyokalaLogin.lua` is project-authored code for the reference 1.0.1.1 controller.
It retains the existing username/password inputs and native encrypted connection
flow, changes the connected-login caption to **Click Start**, and repurposes
the old disconnected-login button as **Tutorials: Play / Tutorials: Skip all**.
The latter selects a starting mode; it never starts a disconnected session.

The extension uses observed controller bindings:

- `Text_LoginWithConnectBtn` and `Text_LoginWithoutConnectBtn`;
- `EditableText_ID` and `EditableText_PWD`;
- `UpdateUnauthUserInfo`, `IsConectSuccess`, `UpdateLoginShow`;
- `BindEvent_Button_LoginWithConnect_OnClicked`.

The reference was read locally from `c_UMG_UserLogin_login` in the installed
build's script archive. Decompiled game code is not included here.

The project extension passes `QY1|play|username` or `QY1|skip|username` in the
existing `CS_Account_Login.userid` bytes. `passwd` is unchanged. This prefix is
our local protocol, not an official protocol claim. The Rust account parser
validates it and stores the choice only when creating a username.

**Deployment is pending.** The current bridge has no verified script-extension
loader. This module is not installed by `Build-ClientBridge.cmd` and is not
loaded by putting a loose Lua file beside the DLL. A verified integration must
load the original controller class, then call:

```lua
QyokalaLogin.install(LoginControllerClass, verifiedClientSha256)
```

No engine offset or loader entry point is invented here. Unit checks of this
module do not prove it has appeared in the game. The Rust HTTP login at
`/login` is an independent review/test surface, not a replacement already
deployed over the native screen. Do not change official game files to deploy it.
