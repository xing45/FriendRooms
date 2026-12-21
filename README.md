# FriendRooms

gogh 4.1.2 联机辅助 mod：**mod 好友 + 好友当前在干嘛 / 在哪个公开房间**（不依赖 Steam 好友、不需要服务器）。

- 身份 = **SteamID64**（全局唯一、跨电脑不变）；专属配对码由 SteamID64 现算，换电脑登同一 Steam 账号码不变、好友表照样有效。
- 传输 = **SteamNetworkingMessages**（Steam 中继，按 SteamID 直发；非 Steam 好友可用，实测 4.1.2 双账号互通）。
- 事件驱动：上线 `hello` → 对方回 `state_res`；状态变化发 `state`；退出 `bye`；60s 一次 `ping/pong` 做兜底活性（可关）。
- 隐私：**界面与协议里都不出现 SteamID、Steam 昵称**；展示用自己设置的名字 + 头像，未设置时显示「好友 #N」。

> **2026-12-21 兼容**：游戏更新后 `JoinMultiRoomMultiRoomCellData` 构造函数加长（`UsesFriendPass=false`、`Route=MultiRoomEntryRoute.History`），0.7.9 适配；修 `MissingMethodException at FriendRooms.NativeUi.PrefixUpdateCellData`。

> **2026-12-21 HUD 入口修复（0.7.10）**：游戏更新后克隆 `P_SwitchStatisticsUIShownButtonObject` 背景识别错位/错对象；入口改为自建 64×64 深色圆底（`SpCircle`，嵌入 PNG 失败时程序化生成白圆）+ 32×32 多用户图标，定位改为 stats 世界角点→父局部坐标（右缘 +10px，垂直居中），每 0.5s 跟随；默认输出 `[FriendRooms][hud]` 诊断。

> **2026-12-21 0.7.11**：新版 `P_SwitchStatisticsUIShownButtonObject` 的 `sizeDelta`/`rect` 为 64×0（world corners 全 0）；0.7.10 的 fallback 继承了它的 0 高度导致入口 64×0（黑底不可见、图标在顶部）。0.7.11 fallback 固定 `ew×ew` (64×64)，x 仍 = stats.x + 64 + 10（红框位置），y = stats.y。

> **2026-12-21 0.8.4（静音分享版）**：按要求关闭全部 mod 日志：`Log()` 改为空实现（不再 `MelonLogger.Msg("[FR] ...")`、不再写 `friendrooms.log`）；`TryInit` 不再读 `verbose.flag`、不创建日志文件（删 `_logFile`/`_logLock`）；`NativePanel.DiagnoseEntry` 的 `MelonLogger.Msg("[FriendRooms][hud] ...")` 移除。分享包 `FriendRooms_0.8.4`（已删 0.8.3 分享目录）。

> **2026-12-21 0.8.3（入口定位真正生效：GetWorldCorners 数组陷阱）**：0.8.2 实测位置没变——`RectTransform.GetWorldCorners` 的 interop 签名是 `Il2CppStructArray<Vector3>`，传托管 `Vector3[]` 只会填临时副本，读回全是 0（日志 `wBL=0,0 wTR=0,0` 即此因），所以 stats/房间名牌的世界角点路径一直被判无效而落到旧 fallback。0.8.3 新增 `RectWorldCorners4(rt)` 用 `rt.TransformPoint(rect.xMin/xMax/yMin/yMax)` 单点取四角，stats 路径、房间名牌路径（`P_MultiRoomFocusPartyInfoUI`）和 `DiagnoseEntry`（新增 `anchor:` 行）全部换掉 `GetWorldCorners`。

> **2026-12-21 0.8.2（多人房 HUD 入口位置修正）**：0.8.1 在 `S_FriendPassMultiRoomScene` 里入口已出现，但跑到左侧 To-Do 按钮旁边——新多人房 HUD 的旧统计按钮槽 `Body/P_SwitchStatisticsUIShownButtonObject` 是隐藏的（inactive、0×64、锚在 Body 左下角），旧 fallback 按它的 anchors 放到了左下。0.8.2 在 `PlaceEntryBeside` 中：stats 槽无有效尺寸时，改找同父下的房间信息牌 `P_MultiRoomFocusPartyInfoUI`（兜底 `MultiRoomInfoUI`），按它右缘中点 +10px、垂直居中放到顶栏房间名牌右侧（红框位置）；自家房间 `BuddyUIArea` 仍走原槽位 fallback。

> **2026-12-21 0.8.1（FriendPass 多人房 HUD 入口 + 新多人房间列表好友卡）**：① `NativePanel` 的 HUD 场景判定加入 `S_FriendPassMultiRoomScene`（12-21 新 FriendPass 多人房场景；`FriendPassMultiRoomSceneInstaller : RoomMultiSceneInstaller`，HUD 同构），修创建/进入多人房后左上角没有双人图标入口；② 新联机列表 `S_JoinMultiRoomScene` / `JoinMultiRoomBrowseView` 恢复好友公开房卡片：Harmony prefix `JoinMultiRoomMultiRoomsListBehaviour.UpdateCellData(List<JoinMultiRoomMultiRoomCellData>)`，用 `JoinMultiRoomBrowseView._multiRooms` 祖先判定只注入主「多人房间」列表（不碰收藏/专注派对），好友公开房以「★好友 名字 · 房名」插到最前（同 lobby 原生卡片替换），`Route = MultiRoomEntryRoute.List`；`NativeUi.Tick` 每 0.5s 按好友状态变化重刷。

> **2026-12-21 0.8.0**：游戏 12-21 更新换了新的「多人游戏」联机房间列表（`JoinMultiRoomBrowseView` 等；旧 UI 的 `SearchMultiRoomWindow` / `MultiRoomListLayout` / `MultiRoomsLayout_Recent` 在 12-21 bundle 里已不存在）。按要求**移除自建的「好友所在房间」列表（`MyRoomsPanel.cs`）和旧「最新」行好友卡片注入（`NativeUi` 的 Harmony prefix `PrefixUpdateCellData`、`NativeUi.Tick`）**；好友在公开房时仍可在 FriendRooms 好友面板里点「加入」。

## 当前版本 0.8.0 功能

- **全原生 UI（uGUI），无 IMGUI**：
  - 房间左上角 HUD 顶栏、统计（图表）按钮右侧内置入口按钮（克隆原生按钮 + 原生多用户图标 `T_Icon_OtherUsersAvatar`，与统计按钮同锚点，间隔 10px）；自家房间 `S_RoomScene` 与联机房间 `S_RoomMultiScene` 都有。
  - **大号双栏窗口（仿原生 MultiRoomInfoWindow）**：设计尺寸 1160×880，背景用原生 `BG_Animation`（9-slice，border 134/89/77/159，ppuMult 2，自带顶部标题栏 + ✦ 星标，标题 `好友列表 (N)` 与星标对齐）；`BG_Animation` 本身 alpha=204 在明亮未模糊场景上偏透，故上面再叠一层**同款切片 `BG_Animation`**（`WindowDim`，不是矩形，圆角保持是圆的；0.6.1 修掉了之前矩形遮罩在四角露出的深色方块）；标题栏右上 `F9 开关` 提示 + 圆形关闭按钮（`T_WhiteCircle` 深色底 + `T_CloseIcon`）。
  - 对齐：BG 标题栏分隔线在参考 y≈66，内容区从面板 y=82 开始（左 36 / 右 40 / 下 80 安全边距）；标题在面板 y 18..50，与星标中心线、F9、关闭 X 一致；好友行与「我的名字」行都在分隔线下方 16px（0.6.1 修掉「好友/名字往上了」）。添加好友输入框与「添加好友」标签间距 12px，输入框文字/占位符 `margin` 左 10 + 模板自身 16px 内边距（0.6.1 修掉「输入配对码的字太往左」）。
  - **左栏（红框）= 好友列表**：宽 628，每页 10 位，好友行 = 深色行底 628×60 + 圆形头像 48px + 加粗名字 + 小字状态 + 右侧 加入/备注/拉黑/删除 + 行底细分隔线（已按用户要求去掉橙色徽章）；翻页条在列表下方；备注编辑行也在左栏列表下方。
  - **右栏（蓝框）= 个人数据/好友码/添加好友/设置/事件**（x=676，宽 408，竖分隔线在左栏与右栏之间）：我的名字（行内改名/清空 + 编辑框）、我的头像（40px 圆形 + 自定义/游戏头像状态 + 设置头像（选择图片）/恢复游戏头像）、我的配对码（+复制配对码）、**添加好友**（原生输入框 + `添加`，输入/粘贴对方配对码后 Enter 或点添加）、三个隐私开关、好友请求/已发出请求/已拉黑/最近事件与 toast。
  - **自适应游戏窗口（FitPanel）**：每次窗口大小变化（`Screen.width/height` 变化即重算）按画布尺寸算 `k = min(0.70·画布高/880, 0.64·画布宽/1160)`（上限 1），`面板.localScale = corr·k`，所以窗口拉小/变窄时整窗等比缩小、居中、四周仍露出 HUD 与游戏界面（实测 984×621 客户端 → k=0.631；窄竖窗 500×846 → k=0.352；1484×901 → k=0.915）。
  - 入口按钮 `Body` 的 `CanvasGroup` 作为 HUD 可见度：HUD 闲置淡出时面板同步淡出；进入编辑/日记/多人列表/设置等其它场景时面板自动关闭，回房不会自己弹回。
  - **打开/关闭方式（0.7.0）**：只用房间 HUD 顶栏的多用户入口按钮；按用户要求**去掉了 F9 快捷键**和标题栏的「F9 开关」提示文字。
  - **点面板外关闭（0.7.3 起不再用全屏遮罩）**：不再有任何全屏 blocker——面板打开时游戏 HUD / 房间按钮等照常可点；用输入系统的左键按下事件被动检测，鼠标在面板矩形外按下（HUD 入口按钮除外）→ `Close("outside")`，同一次点击照常传给下面的游戏 UI（例如点「房间」既关面板又打开房间菜单，不会出现点不动/开不了房间）。关闭面板时未完成的改名/备注/配对码输入一律丢弃。
  - **编辑中点击其它按钮不再像卡死**：编辑时点开关/恢复头像等会产生新 toast 的操作 → 检测到新 toast 后自动结束本次编辑并重建面板，开关文字/头像状态/toast 立刻更新（日志 `nui edit_interrupted fb=…`）；仅文字输入变化或 toast 自然消失不会打断编辑。
  - **改名/备注的原生输入框也有深色药丸底**（`AddFieldBg` 垫在输入框后面，与「添加好友」输入框同款），不再是无边框的浮动文字。
  - **头像全圆**：`UiKit.SpriteFromBytes` 统一写入新建 RGBA32 纹理（修复 JPEG 解码为 RGB24 无 alpha 导致遮罩丢失）+ 4×4 超采样圆遮罩 + 非方形居中裁剪；头像下垫原生圆形底 `T_UserIcon_BG_Circle`。
  - 编辑行没有「粘贴」按钮：原生输入框自带 Ctrl+V 粘贴；按钮只留 保存/清空/取消。0.6.2 按用户要求删掉了名字/备注输入框下面的提示小字（Ctrl+V/Enter/Esc 提示行），备注编辑行占位高度 62→46。
- 本地档案（按 SteamID 分目录）：启动检查一次，有就加载标「已有身份」，没有就生成标「首次生成」。
- 配对码：`XXXX-XXXX-XXXX-XXXX`（16 位 Crockford Base32；= 8 字节 SteamID64 异或固定掩码 + 15 位 SHA256 校验）。
- 加好友：在面板顶部输入框输入（或 Ctrl+V 粘贴）对方配对码 → Enter /「添加」→ 发 `friend_req`；对方面板出现请求 →「同意 / 拒绝 / 拉黑」（解码不区分大小写、可省略 `-`）。
  - 拒绝/拉黑回 `friend_res`，发送方停止重试；发送方 1min / 5min / 30min 退避重试共 3 次后标无响应；同一 SteamID 去重；待处理 7 天过期；最多 20 条；可设拒收（`allowRequests=0`）。
  - 双方互加（都在 pending）自动成为好友。
- 在线状态 / 所在房间：`hello / state_res / state / bye / ping / pong`；正常退出发 `bye`；强杀/断网靠 `ping/pong` 超时 `max(120s, 2*ping+30s)`（默认 150s）。presence 带自选名字 `dn` 与头像 hash `ah`。
- 我的资料：
  - 名字：行内原生输入框（支持中文输入法、Enter 保存、Esc 取消、清空、粘贴；≤24 字）。
  - 头像：默认取**游戏头像缩略图**（`<persistentDataPath>/AvatarSlotThumbnailImage/{slot}_at.png`）；「设置头像（选择图片）」用 Win32 打开文件对话框选图（JPG/PNG，居中裁剪为正方形、128×128 JPEG q85 上传）；可「恢复游戏头像」。显示为**圆形**（圆形 alpha 遮罩）。
  - 头像协议：`avatar_req {h}` / `avatar_data {h,i,n,d}`（base64 原始分块，2400B/块），落地 `avatars/<steamid>.png` + `.hash`。
- 好友列表：圆形头像 + 自选名/备注名/「好友 #N」+ 状态文字；「加入」（对方在公开房时）/「备注」/「拉黑」/「删除」；超过 6 位分页（上一页/下一页）。
- 备注：行内原生输入框（中文输入法可用，≤48 字，写入 `friends.tsv`）。
- 好友管理：「删除」通知 `friend_del` 互相移除；「拉黑」移除好友+写入 `blocked.tsv`+通知 `friend_res block`；「已拉黑」区可解除。
- **（0.8.0 已移除）原生房间列表好友卡片**（旧 UI；12-21 新房间列表已无「最新」行）：打开游戏原生「多人房间」界面（`S_JoinMultiRoomScene`）时，在顶部「最新」行最前插入好友公开房的原生卡片「★好友 <备注/名字> · <房名>」（原生 FancyScrollRect 单元格，带缩略图/人数/件数/大小；同 lobby 的原生普通卡片被替换避免重复）；点击走原生「房间信息 → 加入」流程；好友离开/离线自动更新。
- 状态文字：`房主 · 公开房「房名」 n/m`、`客机 · 公开房…`、`在私人房间`、`正在编辑房间`、`在自己的房间`、`在主界面`、`在线/离线`。**0.7.1 状态颜色**：`在自己的房间` / `正在编辑房间` = 绿色；联机中（`公开房` / `在私人房间`，即 in_room_public / in_room_private）= 黄色；离线 / 主界面 / 在线 = 默认灰白。

## 原生文本输入（名字 / 备注）

> 这一节记录 2026-12-18 查证后的最终实现，避免再走弯路。

- **用的就是游戏自己的 `TMP_InputField`**：进入编辑时从当前已加载场景里扫描原生 `TMP_InputField`（`Resources.FindObjectsOfTypeAll`），按「纯文本优先」打分选一个当模板（`ContentType.Standard / InputType.Standard / CharacterValidation.None` 的字段 +100；`Password/InputType.Password` 的联机码输入框 -60 只作最后备选），克隆出 `InputField (TMP)` 节点、`StripLogic` 去掉游戏逻辑，挂到面板里。
  - 实测候选（`S_RoomScene`）：`Container/Body/P_HabitTaskItem(Clone)/CommonInputField/InputField (TMP)`（ct=0 it=0 cv=0 rich=1，score 163）、`ToDoBody/Header/GroupRenameInputField/...`（inactive，161）、`P_TextChatObject/Body/P_TextChatInputFieldObject/...`（rich=0，158）、计时器数字框若干（ct=2 cv=2，48~51）。
- **为什么之前是星号 / 打一个字一串星号**：最初图省事抄的是联机场景的「多人房间 ID」输入框 `P_JoinMultiRoomLobbyIdInputFieldObject/CommonInputField/InputField (TMP)`。反汇编 `TMP_InputField.UpdateLabel`（RVA `0x7284400`）确认：
  - 它在 `[this+0x174]`（`m_InputType`）== 2（Password）时，把显示文本替换成 `new string(m_AsteriskChar, processed.Length)`（`0x72846BB`–`0x72846E7`，`m_AsteriskChar` 在 `+0x178`）。
  - 而 `processed` 在输入法组合期间会先被拼成 `前缀 + "<u>" + compositionString + "</u>" + 后缀`（`0x728452C`–`0x72846A1`）。密码掩码连 `<u>`/`</u>` 这 7 个标记字符和拼音预览一起算进星号数 → 打一个字母会多出一串 `*`。
  - 那只是模板带过来的配置；现在克隆后会调用 `ApplyPlainInputConfig` 强制重置：`contentType=Standard`、`inputType=Standard`、`characterValidation=None`、`onValidateInput=null`、`lineType=SingleLine`、`readOnly=false`、`interactable=true`、`richText=true`、`onFocusSelectAll=false`（HabitTask 模板默认聚焦全选，导致第一个字会替换掉原有名字）。长度限制由 `onValueChanged`/`onSubmit` 代码裁切（TMP 的 `characterLimit` setter 在克隆实例上回读恒为 0，原因未明，已用代码兜底）。
- **焦点 / 选择（关键）**：
  - `TMP_InputField.ActivateInputField()` 只是把 `m_ShouldActivateNextUpdate` 置位，`LateUpdate → ActivateInputFieldInternal`（RVA `0x7275F40`）里才做 `EventSystem.current.SetSelectedGameObject(gameObject)` 并把 `m_AllowInput`（`+0x260`，就是 `isFocused` 读的字段）置 1。
  - **只 `ActivateInputField` 而没真正选中**（`EventSystem.currentSelectedGameObject == null`）时：`isFocused=1` 但 `OnUpdateSelected` 收不到键；按键落到 `RoomShortcutInputBehaviour.Update`（RVA `0xF1BDB0` 在 `0xF1C0F7` 调 `IsEditingText()`，为 true 才跳过快捷键；`IsEditingText`（`0xF1B970`）= `EventSystem.current.currentSelectedGameObject.GetComponentInParent<TMP_InputField>()` 且 `isFocused`（`+0x260`）非 0，或 `Input.compositionString` 非空，或某种带 `+0x1D0` 布尔的输入组件）。
  - 于是按键会触发房间快捷键（切场景）→ `SceneAllowsPanel()` 变 false → `Close("scene")` → `DeactivateInputField` 时在 `textinputframework.dll+0xad645` 崩（0xc0000005；3 个 dump：15:25:21 / 15:26:49 / 15:29:40，崩溃线程栈从 UnityPlayer 的 IME 路径进 textinputframework）。修复：**选中成功后才 `ActivateInputField()`**，并删掉所有 `Keyboard.current.SetIMEEnabled(true/false)` 调用（TMP 自己走 `BaseInput/OS IME`，混用 Input System 的 IME 开关也会进同一个崩溃）。
- **UnityExplorer / UniverseLib 干扰（第二个根因）**：
  - 反编译 `UserLibs\UniverseLib.MelonLoader.IL2CPP.dll` 的 `UniverseLib.Input.EventSystemHelper`：它用 Harmony prefix 补丁挂在 `EventSystem.SetSelectedGameObject(GameObject)` / `(GameObject, BaseEventData)` 上，`Prefix_EventSystem_SetSelectedGameObject` 返回 `Allow_UI_Selection_Outside_UIBase || !UniversalUI.AnyUIShowing || !UniversalUI.CanvasRoot || (目标.root == CanvasRoot)`；为 false 时**原方法整个被跳过**（不抛异常、`m_SelectionGuard` 还是 0、`currentSelectedGameObject` 保持 null、无 OnSelect）。
  - 当 `EventSystem.current` 是 `UniverseLibCanvas`（`AnyUIShowing=true`、`allowOutside=0`）时，我们调 `SetSelectedGameObject` 全部被吞，于是选中失败 → 触发上面的快捷键切场景 → 崩溃。
  - 修复：`UeState()` 通过普通反射读 `UniverseLib.UI.UniversalUI.AnyUIShowing/CanvasRoot` 与 `UniverseLib.Config.ConfigManager.Allow_UI_Selection_Outside_UIBase`；第一次选中失败时把 `Allow_UI_Selection_Outside_UIBase` 临时置 true 再试，成功后照常 `ActivateInputField`；`ReleaseNativeField()` 里 `UeRestore()` 还原原值。日志会打 `nui focus ue_unlock ... allowOutside=0 -> allowOutside=1`。
  - 正常无 UnityExplorer 干扰时 `EventSystem.current` 是游戏的 `SingletonEventSystem`，日志 `nui focus sel=1 focused=0 ... es=SingletonEventSystem@1 ... allowOutside=0`，随后 TMP 在 LateUpdate 置 `focused=1`。
- **输入法**：真实用户键盘中文 IME 实测可用——15:34:23 日志 `nui field value len=1 nonascii=1` → `len=2 nonascii=2`，Enter 后 `nui field submit len=2` → `profile name_set len=2` → `settings.tsv displayName=星茫`；之后多次 unicode 注入测试（`星`、`乙`、`粘贴`、`丙`、`备注乙`）与 `粘贴` 按钮、点击框内聚焦、Esc 取消（`canceled=1` → `name edit_cancel`）均通过，无崩溃。
- 其它行为：
  - `onSubmit`（Enter）→ 保存；`onEndEdit` 里读 `TMP_InputField.wasCanceled`（`+0x288`，Esc 时由 `KeyPressed` 置 1）→ 下一帧走 `CancelNameEdit/CancelRemark`（因为 TMP 原生 Esc 不经过我们的 `HandleKeys`）。
  - `BeginEditName/BeginEditRemark` 完成后立刻 `NativePanel.RefreshNow(this)` 重建，原生输入框同帧出现；只要存在模板（`HasTemplate`），旧的自定义 `Keyboard.onTextInput/IME` 兜底路径直接忽略/不启用，避免「输入框出现前打一个字被兜底路径再插一遍」。
  - 输入框是 `EventTrigger.PointerDown → ScheduleRefocus()`，即使被某处取消选中，点一下框也会重新走选中流程。
  - 面板顶部「输入对方配对码」是**常驻静态原生输入框**（`FR_AddField`，`EnsureAddFriendField` 在模板就绪后创建一次，不随动态内容重建而销毁；文字存 `FriendRoomsMod.AddFriendText`）；点框 → `ScheduleAddRefocus`（同样带 UE 解锁），Enter/「添加」→ `SubmitAddFriendInput`（`PairCode.TryDecode` → `AddFriendBySteamId`，成功后清空输入框）。聚焦时同样 `SetEditFlag(true)`（`TickTextInput` 把 `NativePanel.AddFieldFocused` 算作编辑中）。
  - 编辑时 `SetEditFlag(true)` 设置游戏 `IsEdittingInputFiledVariable`（`RoomCameraController` 等读取它压制相机/镜头）；再加上 `RoomShortcutInputBehaviour.IsEditingText()` 为 true，房间快捷键在编辑期间全部不触发。

## 面板操作

- 房间左上角 HUD：统计按钮右侧的「多用户」图标按钮打开/关闭面板（0.7.0 起不再有 F9 快捷键）；面板打开时左键点面板外任一位置即关闭。
- 「复制配对码」→ 16 位配对码进剪贴板；右侧输入框输入对方配对码 → Enter 或「添加」发送请求（无效/自己/已好友/已发出等都有 toast 提示，成功后输入框自动清空）。
- 「我的名字」→「改名」→ 输入框打字（中文输入法直接打，Ctrl+V 原生粘贴）/「清空」/「保存」/「取消」；Enter 保存、Esc 取消。
- 「我的头像」→「设置头像（选择图片）」打开系统文件选择框；「恢复游戏头像」清掉自定义图。
- 好友请求行：同意 / 拒绝 / 拉黑；已发出请求：等待/被拒/无响应 + 重试。
- 好友行：深色行底 + 圆头像 + 粗体名 + 彩色状态字；`加入`（对方在公开房且自己不在同一房间时）/ `备注` / `拉黑` / `删除`；备注编辑行：原生输入框（深色药丸底）+ 保存/清空/取消（中文输入法 / Ctrl+V 均可用）。
- 三个开关直接保存：好友可见公开房 / 显示在私人房间 / 接收好友请求。
- 游戏原生「多人房间」界面：`最新` 行第一张 `★好友 ...` 卡片即好友公开房，点它走原生「房间信息 → 加入」。

## 数据目录

`<Application.persistentDataPath>/FriendRooms/profiles/<SteamID64>/`（gogh 里 persistentDataPath = `%USERPROFILE%\AppData\LocalLow\gogh Japan\gogh`）

| 文件 | 内容 |
|---|---|
| `friends.tsv` | 6 列：`steamId \t name(空,旧版遗留) \t remark \t addedAt \t displayName(对方自选名) \t avatarHash`（文件存在 = 已有身份） |
| `incoming.tsv` | `steamId \t name(空) \t at` |
| `outgoing.tsv` | `steamId \t name(空) \t sentAt \t tries \t nextTryAt \t status(pending/rejected/expired)` |
| `blocked.tsv` | 每行一个 SteamID |
| `settings.tsv` | `showPublicRoom / showPrivateRoom / allowRequests / pingSeconds / displayName / avatarHash` |
| `avatar_custom.jpg` | 我自定义头像（存在则优先于游戏头像缩略图） |
| `avatars/<steamid>.png` + `.hash` | 好友头像缓存 + 收到时的 hash |
| `friendrooms.log` | 本 mod 运行日志（UTF-8） |

## 协议（SteamNetworkingMessages，channel 7，Reliable；UTF-8 flat JSON）

所有消息都带 `v=1, t=<type>, id=<发送方 MeTag>`（`id = SHA256("FriendRooms|id-tag|" + SteamID) 前 16 hex`，不可逆、不是 SteamID 明文）；接收方校验 **`id == TagOf(Steam 层发送者 SteamID)`**，不符丢弃。

| t | 字段 | 说明 |
|---|---|---|
| `hello` | presence | 上线/成为好友时发；收到方记在线并回 `state_res`（不再带 Steam 昵称） |
| `state_res` / `state` | presence | 回应 / 状态变化广播 |
| `bye` | — | 正常退出 |
| `ping` / `pong` | — | 兜底活性 |
| `friend_req` | — | 好友请求 |
| `friend_res` | `res` = `accept` / `reject` / `block` | 答复；`block` 发给好友=拉黑通知 |
| `friend_del` | — | 删除好友通知 |
| `avatar_req` | `h` | 请求对方按 hash 发头像 |
| `avatar_data` | `h,i,n,d` | 头像分块（hash、序号、总数、base64 原始 2400B/块） |

presence 字段：`s`=状态（`in_room_public` / `in_room_private` / `editing` / `own_room` / `home` / `other`）、`dn`=自选名字、`ah`=头像 hash；
`s=in_room_public` 时额外带 `host`、`lobby`、`rid`、`rn`（房名）、`cur`、`max`、`items`；私人房/关闭公开房可见时只发 `s=in_room_private`（或 other），不打包房间信息。

## 游戏数据来源（4.1.2 实测）

- 在不在多人房：`Project.NetWork.SteamNetworkSessionManager.IsJoinedRoom.CurrentValue`（退出后 `GetCurrentLobbyId()` 等仍残留旧值）。
- 房间信息：`GetCurrentLobbyId().m_SteamID`、`GetCurrentMultiUserRoomId().Value`、`GetCurrentRoomOwnerId()==自己`、`GetIsPublicRoom()`、`GetRoomLobbyName(lobby)`、`GetRoomCurrentPlayerCount()`、`GetRoomMaxPlayer(lobby)`、`GetRoomItemCount(lobby)`。
- 场景：`SceneManager` 已加载集合：`S_RoomEditScene`→编辑中（active 仍是 S_RoomScene，看 loaded 集合）；`S_RoomScene`→自己房间；`S_HomeScene`→主界面；`S_RoomMultiScene`→联机房间；`S_JoinMultiRoomScene`→多人房间列表。
- 管理器查找：`Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(SteamNetworkSessionManager)))`，取 `scene.name` 非空的那个（`P_SteamNetworkSessionManager@DontDestroyOnLoad`）。

## 创建 / 加入房间（游戏原生流程，4.1.2 实测）

- **开房**：`MoveToRoomMultiSceneRequest.RequestAsOwner(lobbyName, "", 8, true, false, WhenAllPlayersLeft, 0, AnyoneOpen, 0, AnyoneOpen, 0, 空int表, 空string表, false)` → 通过 Zenject DI（`ProjectContext.Instance.Container` + 各 SceneContext.Container）`Resolve(IRequestPusher<MoveToRoomMultiSceneRequest>)` → `PushRequest`。
- **加入**：`MoveToRoomMultiSceneRequest.RequestAsJoiner(lobbyId, 0, -1)` → 同一个 DI pusher → `PushRequest`。**不要先自己调 `JoinRoomAsync`**，也不要直调 `CreateRoomAsync`（只会建空壳大厅，客机被踢回 Home）。

### （0.8.0 已移除）原生「最新」好友卡片的实现（4.1.2 实测）

- Harmony prefix 挂在 `JoinMultiRoomMultiRoomsListBehaviour.UpdateCellData(List<JoinMultiRoomMultiRoomCellData>)`（`NativeUi.cs`）；只处理祖先链带 `MultiRoomsLayout_Recent` 的列表行为。
- 先清掉过期的 `★好友` 卡片；把在线好友的公开房构造成 `new JoinMultiRoomMultiRoomCellData(Normal, lobbyId, "★好友 <who> · <房名>", cur, max, thumbnailUrl, fileSizeBytes, default(DateTime), items, false,false,false, null, FocusPartyEventState.Ended, new MultiUserRoomId(rid))` 插到最前，并移除同 lobby 的原生普通卡片；缩略图/文件大小来自 Steam 大厅数据 `PreviewImageUrl` / `FileSizeBytes`。
- 好友状态变化时（`NativeUi.Tick` 0.5s 节流比较状态 key）调 `beh.UpdateCellData(beh._cellDatas)` 刷新。

## 原生 UI 资源与结构

- `UiKit.cs`：内嵌贴图资源（`Assets\*.png` → `FriendRooms.Assets.<名>.png`）：`ShapeEditorBG`、`T_Button_Primary/Secondary`、`T_AmbientMenu_Outside_3Button`、`T_Button_Simple`、`T_CloseButton_Normal`、`T_CloseIcon`、`T_Icon_OtherUsersAvatar`、`T_WhiteCircle`、`T_UserIcon_BG_Circle`、`T_UserIcon_Dummy`；运行时生成白色 9-slice 药丸 `SpWhitePill`（无星星端帽）；`FindOn<T>`（FindObjectsOfTypeAll+指针匹配，绕开 IL2CPP `GetComponent` 偶尔返回 null）、`StripLogic`、`CloneInactive`、`StyleTmp`。
- `NativePanel.cs`：入口按钮（克隆 `P_SwitchStatisticsUIShownButtonObject` → `StripLogic` → `LayoutElement.ignoreLayout=true` → `PlaceEntryBeside()` 放到统计按钮右侧 10px，64×64，`_entryActivateAt` 延后 0.2s 激活）；面板画布挂 `CommonCanvas`（scaleF 0.758 校正）；`BuildSig` 变更才重建动态行；场景门 `SceneAllowsPanel()`；HUD 淡出同步。
- `MyAvatar.cs`：游戏头像缩略图（`AvatarSlotThumbnailImage/{slot}_at.png`）+ 居中裁剪 + 圆形 alpha 遮罩 + JPEG 压缩。
- `WinDialog.cs`：`GetOpenFileNameW` 系统选图对话框。
- `NativeUi.cs`：原生好友卡片。

## 已知限制 / 待做

- 不结合 Steam 好友（按需求先不做）。
- 防骚扰按设计最小实现（去重/上限/7 天过期/退避）；伪造包只能冒充自己 SteamID（Steam 层已认证）。
- `SteamNetworkingMessagesSessionFailed_t`（非 blittable）未接；活性靠 ping/pong + 超时。
- 直接推 `RequestAsJoiner` 跳过 `CloseAndJoinMultiRoomProcessProvider` 的房内拉黑人确认弹窗（其余人数/关闭/版本校验仍走原流程）。
- 克隆的 TMP 输入框 `characterLimit` 属性写入回读为 0（未查明），长度限制由 `onValueChanged`/`onSubmit`/`AppendName`/`AppendRemark`/`SaveName`/`SaveRemark` 代码裁切保证。

## 构建

```
dotnet build -c Release -p:GameDir="<gogh 安装目录>"
```
依赖：MelonLoader 0.7.x (net6)、Il2CppInterop.Runtime、game 的 Il2Cpp 程序集（Il2CppSystem / Il2CppR3 / Il2Cppcom.rlabrecque.steamworks.net / Il2CppDomainAssemblyDefinition / Il2CppBehaviourAssemblyDefinition / Il2CppZenject / Il2CppFancyScrollView / Il2CppStateVariable / UnityProcessManager / UnityEngine* / UnityEngine.UI / UnityEngine.UIModule / UnityEngine.ImageConversionModule / Unity.TextMeshPro / Unity.InputSystem）、0Harmony。

## 文件

- `FriendRooms.csproj`
- `FriendRoomsMod.cs` — MelonMod 生命周期、Steam 初始化、收发泵、协议派发、好友请求状态机、presence、名字/头像、编辑输入状态、日志
- `SteamInterop.cs` — steam_api64.dll flat P/Invoke
- `Presence.cs` — 游戏状态采集
- `FriendStore.cs` — 档案/好友/请求/屏蔽/设置 TSV
- `PairCode.cs` — 配对码编解码 + 自检
- `JFlat.cs` — flat JSON
- `NativePanel.cs` — 原生入口按钮与「好友房间」面板（含原生 TMP 输入框模板扫描/配置/聚焦/IME/UnityExplorer 兼容）
- `NativeUi.cs` — 原生房间列表好友卡片
- `UiKit.cs` — 内嵌原生贴图、找组件/剥逻辑/克隆/按钮与文字样式
- `MyAvatar.cs` — 游戏头像缩略图/裁剪/圆形遮罩/JPEG
- `WinDialog.cs` — 系统选图对话框
- `Assets\*.png` — 原生 UI 贴图
