# 《更好的火湖体验 BetterSULFUR》新手源码学习与 DIY 调参指南

> 这份指南写给**有一点 C# 基础**、想看懂整个 Mod 架构、并且想自己动手改配色、改字号、改价格、改拾取范围和连购手感的玩家/作者。
>
> 项目里的全部 **20 个 `.cs` 源码文件**都已经补上了“说人话”的中文导读注释——你可以先看本指南建立全局地图，再按第 4 节的路线打开对应文件边看边改！

---

## 目录

1. [5 分钟看懂 Mod 是怎么在游戏里跑起来的](#1-5-分钟看懂-mod-是怎么在游戏里跑起来的)
2. [项目全景地图（三插件协作 + 20 个文件速查表）](#2-项目全景地图三插件协作--20-个文件速查表)
3. [高频「自己改参数」速查手册（改完 3 步编译进游戏）](#3-高频自己改参数速查手册改完-3-步编译进游戏)
4. [由浅入深的源码阅读路线（4 阶通关）](#4-由浅入深的源码阅读路线4-阶通关)
5. [常见问题 FAQ（改代码踩坑排查）](#5-常见问题-faq改代码踩坑排查)

---

## 1. 5 分钟看懂 Mod 是怎么在游戏里跑起来的

SULFUR 是用 **Unity（Mono 运行时）** 开发的 C# 游戏。由于我们没有游戏官方源码，也绝不应该直接去改游戏自带的 DLL，Mod 的运行靠 **4 件套**协作完成：

### ① BepInEx —— “给 Mod 搭台子的管家”
- 你可以把游戏本体想象成一家剧场，`BepInEx` 就是剧场门口的新经理（靠游戏根目录下的 `winhttp.dll` 和 `doorstop_config.ini` 在游戏启动前抢先接管）。
- 游戏一启动，BepInEx 会扫描 `BepInEx\plugins\` 目录里的 `.dll` 文件，找到所有贴了 **`[BepInPlugin]`** 身份证的类，把它们逐个加载到游戏内存里。
- 身份证怎么写？看 `BetterSulfur/Plugin.cs` 顶部：
  ```csharp
  [BepInPlugin(Guid, "Better SULFUR Experience", "1.1.11")] // 唯一ID、名称、版本号
  [BepInProcess("Sulfur.exe")]                              // 只在火湖进程里生效
  [BepInDependency(ModConfigMenu.PluginGuid, "1.2.1")]      // 硬依赖：必须先加载配置总台
  [BepInDependency(SulfurDamageNumbers.Plugin.PluginGuid, "1.2.0")] // 硬依赖：先加载伤害数字
  public sealed class Plugin : BaseUnityPlugin
  ```
  - **硬依赖**（默认）：少装了被依赖的插件，本插件会拒绝加载并在日志里报错提醒。
  - **软依赖**（`SoftDependency`，见 `SulfurDamageNumbers/Plugin.cs`）：装了就联动，没装也能照常独立运行。

### ② Harmony —— “不改原版 DLL 的无痕手术刀”
- **Harmony** 可以在游戏运行到内存里之后，动态往游戏原版方法的前面、后面或结尾“插队”塞进我们自己的 C# 代码，而硬盘里的原版游戏文件纹丝不动。
- 只需要在插件初始化时调一句 `harmony.PatchAll(typeof(Plugin).Assembly);`，Harmony 就会自动激活程序集里所有带 `[HarmonyPatch]` 的补丁类。
- 你在源码里最常看到的 **3 种插队方式**：
  | 补丁方法名 | 通俗理解 | 常见用途 | 项目里的典型例子 |
  | --- | --- | --- | --- |
  | **`Prefix`**（前置） | 在原版方法**执行之前**插队 | 检查条件、提前准备数据，或直接拦掉原版行为 | `DialogueEscape.cs` 按 ESC 直接关对话 |
  | **`Postfix`**（后置） | 在原版方法**执行之后**插队 | 等原版算完再追加 UI、修改返回值 `__result` | `QuickStash.cs` 在背包右上角挂「一键存放」 |
  | **`Finalizer`**（终结） | **无论是否抛异常**都必执行 | 异常兜底清理，绝不留下脏状态 | `RepairKits.cs` 的 `DroppedItems` 计数归零 |
- **最关键的规矩：`Prefix` 返回 `bool` 时的含义**：
  - `return true;` —— **放行**：我处理完了，继续跑游戏原版代码。
  - `return false;` —— **拦截（截胡）**：原版方法这一趟别跑了，彻底跳过！（例如右键买扩容商品时返回 `false`，不让原版把它买进背包）。
- **Harmony 的“魔法参数名”**（记住这 4 个就够读懂 95% 的补丁）：
  - `__instance`：当前正在执行原版方法的那个对象本身（类似 `this`）。
  - `___某个名字`（**三个下划线**）：直接读写原版类的私有字段（比如 `___currentDialogueTree`），不用写繁琐的反射！
  - `ref __result`：在 `Postfix` 里直接篡改原版方法的返回值（比如把扩容商品买价锁死为 `3000`）。
  - `out __state` / `__state`：从 `Prefix` 传一个小纸条给同一个方法的 `Postfix`。

### ③ Unity `MonoBehaviour` 生命周期 —— “插件的作息时间表”
每个继承自 `BaseUnityPlugin`（底层就是 `MonoBehaviour`）的插件，Unity 都会按固定节奏自动回调这些方法：
1. **`Awake()`**：插件出生时立刻跑 1 次 → 绑定配置文件、向配置总台注册菜单、挂载 Harmony 补丁。
2. **`Start()`**：所有插件都 `Awake()` 完之后跑 1 次 → 检测其他插件是否存在（比如检测旧版 `自动拾取.dll` 避免 J 键冲突）。
3. **`Update()`**：游戏**每一帧**跑 1 次 → 监听键盘按键（按 `P` 标出口、按 `J` 切自动拾取）、推动长按连购计时器、更新伤害数字上浮时间。
4. **`LateUpdate()`**：每帧在所有 `Update()` 之后跑 1 次 → 配置菜单热键录制器用它等按键松开再关弹窗。
5. **`OnGUI()`**：Unity 旧版即时界面（IMGUI）每帧绘制回调 → 画敌人头顶血条、水下氧气槽、转移点图标、伤害飘字和底部提示横幅。
6. **`OnDisable()` / `OnDestroy()`**：组件隐藏或插件卸载时跑 1 次 → 退订事件、卸载 Harmony 补丁、销毁自建贴图防止内存泄漏。

### ④ `ConfigEntry<T>` —— “自动读写磁盘的记事本”
- 用 `Config.Bind("分组名", "键名", 默认值)` 声明的配置，会自动保存在游戏目录的 `BepInEx\config\<插件GUID>.cfg` 文本文件里。
- 本项目搭配 `SulfurModConfig` 实现了**修改即生效、自动写盘、写盘失败自动回滚**，所以玩家在「选项 → Mod 配置」里改完不用点保存按钮，直接按 `Esc` 退出就会跨重启记住！

---

## 2. 项目全景地图（三插件协作 + 20 个文件速查表）

### 三插件协作关系图

```mermaid
flowchart TB
    SMC["<b>SulfurModConfig</b> (v1.2.1)<br/>配置总台：向原版「选项」注入「Mod 配置」页<br/>提供滑块/开关/多选/热键录制与即时保存 API"]

    SDN["<b>SulfurDamageNumbers</b> (v1.3.2)<br/>独立伤害飘字插件：14 种属性配色 + 暴击放大<br/>(软依赖 SulfurModConfig，没装总台也能跑)"]

    BS["<b>BetterSulfur</b> (v1.1.11 / BSv0.19)<br/>核心体验包：15 个文件涵盖战斗 HUD、自动拾取、<br/>容器快捷访问、扩容、快速维修、任务自动提取、弹药箱连购"]

    SDN -- "软依赖：注册「伤害数字」滑块组" --> SMC
    BS -- "硬依赖：注册 10 个功能设置分组" --> SMC
    BS -- "硬依赖：保证全套体验包一起加载" --> SDN
```

> **提示**：由于 `BetterSulfur.csproj` 通过 `<ProjectReference>` 引用了另外两个项目，你平时只需要执行一次 `dotnet build BetterSulfur -c Release`，就会**一口气把三个插件的 DLL 全都编出来**！

### 全部 20 个 `.cs` 文件速查表

#### A. `BetterSulfur/`（核心体验包，15 个文件）

| 文件名 | 代码行数（原 → 含注释） | 负责功能与对应版本 | 切入的游戏界面 / 系统 |
| --- | :---: | --- | --- |
| `Plugin.cs` | 313 → 385 | 总入口：配置绑定、菜单注册、热键调度、HUD 总控、难度修改、Alt+左键销毁物品 | BepInEx 生命周期、`InventoryItem`、全局提示条 |
| `DialogueEscape.cs` | 61 → 102 | **v0.13** 友好 NPC 对话按 ESC 直接退出（放行 Boss 与敌对） | `DialogController.Update` 对话系统 |
| `OxygenHud.cs` | 91 → 135 | **v0.15** 潜入水下时绘制蓝→红渐变氧气槽、剩余秒数与耗尽红叹号 | `OnGUI` HUD、`PlayerUnit.Stats` 肺部空气 |
| `EnemyHealthVisibility.cs` | 89 → 131 | **v0.11** 隐藏潜地/盆栽伪装/隐形幽灵/未升起 Maiden 及露西亚黑暗阶段血条 | `LuciaBossFightHelper` / `LuciaBossEndlessHelper` |
| `CombatAndPickup.cs` | 156 → 224 | 自动拾取扫描（含防隔墙/防满包） + **v0.11** 3D 敌人头顶血条（含视线遮挡） | `InteractionManager`、`OnGUI` HUD |
| `QuickStash.cs` | 136 → 180 | **v0.12** 开箱时在背包右上角显示「一键存放」按钮（支持自动旋转 90°） | `InventoryUI.SetState`、UGUI 按钮 |
| `RepairKits.cs` | 136 → 189 | 维修工具按实际修补扣点数复用（剩余点数存进 Experience）+ 玩家丢弃物追踪 | `InventoryItem`、`ItemDescription`、`InteractionManager` |
| `TransitionMarkers.cs` | 220 → 281 | **v0.17** 按 `P` 高亮 4 秒金色出口与蓝色区域门（屏幕外带方向箭头） | `NextLevelTrigger`、`DoorBlocker`、`OpenableDoor` |
| `BulkAmmoHold.cs` | 341 → 401 | **v0.19** 大号弹药箱按住左键 5 档加速连购（含同帧防双击状态机） | `BulkAmmoShop`、`Button.OnPointerClick` |
| `BaseStorageAccess.cs` | 221 → 279 | **v0.16 / v0.161** 教堂基地与探索地图按 Tab 通过标签栏远程存取已解锁容器 | `InventoryUI`、`PlayerStash`、`UnlockableStorage` |
| `StorageTabBar.cs` | 247 → 287 | **v0.16** 左侧可滚动容器图标标签栏 UI + 全项目 13 容器权威清单 `Entries` | `InventoryPanelRight`、UGUI `ScrollRect` |
| `QuestItemRetrieval.cs` | 300 → 366 | **v0.18** 教堂基地接任务交付时自动跨容器提取道具（位图回溯装箱 + 写盘保护） | `QuestGiver`、`SulfurSaveState.WriteActiveToDisk` |
| `RalphServices.cs` | 316 → 363 | **v0.11** 拉尔菲对话「快速全部维修」图标与报价确认 + 公共扣费/退款/存盘工具 | `DialogController`、`Paperdoll`、金币系统 |
| `StashExpansion.cs` | 572 → 660 | **v0.11** 11 种容器共 13 网格独立向下扩容（3000 金币/+2 行）+ 滚轮裁剪视口 | `ShopKeeper`、`ItemGrid`、`ServiceStation`、`StashViewport` |
| `StashExpansionArtwork.cs` | 68 → 94 | **v0.11** 运行期 CPU 像素合成 128×128 容器图 + 右下角蓝色扩容箭头角标 | 内嵌 PNG 资源、`Texture2D` 混合 |

#### B. `SulfurDamageNumbers/`（独立伤害飘字插件，1 个文件）

| 文件名 | 代码行数（原 → 含注释） | 负责功能与对应版本 | 切入的游戏界面 / 系统 |
| --- | :---: | --- | --- |
| `Plugin.cs` | 377 → 447 | **v0.11** 14 种元素伤害配色、暴击 115%/属性 85% 字号、镜头平面防重叠排布 | `Unit.ReceiveDamage`、`onDamageRecieved`、`OnGUI` |

#### C. `SulfurModConfig/`（独立配置总台插件，4 个文件）

| 文件名 | 代码行数（原 → 含注释） | 负责功能与对应版本 | 切入的游戏界面 / 系统 |
| --- | :---: | --- | --- |
| `Plugin.cs` | 439 → 503 | **v0.11** 向原版「选项」注入「Mod 配置」分类页、即时自动保存与失败回滚 | `OptionsScreen`、`OptionsScreenOption` |
| `ModConfigMenu.cs` | 191 → 230 | 供其他 Mod 调用的配置注册公共 SDK（滑块/开关/多选/热键/局内会话项） | 纯 C# 公共 API |
| `BindingCapture.cs` | 184 → 221 | 复用原版重绑弹窗录制单键盘键或“修饰键 + 鼠标键”，录制期间拦截 ESC | `OptionsScreen.HandleCancel`、`InputSystem.onEvent` |
| `MouseShortcut.cs` | 63 → 85 | `[Flags]` 鼠标组合快捷键位掩码定义与中/英文文案格式化 | `UnityEngine.InputSystem`、`EventSystems` |

---

## 3. 高频「自己改参数」速查手册（改完 3 步编译进游戏）

> **小提示（颜色写法别搞混）**：
> - `new Color32(R, G, B, 255)` 使用 **0 ～ 255** 的整数（和 PS/网页取色器一样，最后一个 `255` 代表完全不透明）。
> - `new Color(r, g, b, a)` 使用 **0f ～ 1f** 的小数（把 0~255 除以 255 即可，小数末尾记得加 `f`）。

---

### 3.1 伤害数字：配色、属性/暴击字号倍率、基础字号范围
- **文件**：`SulfurDamageNumbers/Plugin.cs`

1. **改字号范围与三大字号倍率（第 60～70 行）**：
   ```csharp
   private const int MinimumFontSize = 8;           // 菜单滑块最小基础字号（像素）
   private const int MaximumFontSize = 160;         // 菜单滑块最大基础字号（像素）
   private const int NormalSizePercent = 100;       // 普通白字伤害倍率（100%）
   private const int TypedDamageSizePercent = 85;   // 属性/元素附伤倍率（默认缩小到 85%）
   private const int CriticalSizePercent = 115;     // 暴击优先倍率（默认放大到 115%）
   private static readonly Color CriticalColor = new(1f, 0.86f, 0.38f); // 暴击金黄色（RGB 0~1）
   ```
   - **怎么改示例**：希望暴击更炸裂、属性附伤不要太小？把 `TypedDamageSizePercent` 改成 `95`，`CriticalSizePercent` 改成 `135`。
   - **默认基础字号**在第 97 行：`fontSize = Config.Bind("Damage Numbers", "Font Size", 26, ...)`（注：如果游戏内已经调过滑块，配置文件会覆盖这个默认值，直接在游戏里「选项 → Mod 配置」拉滑块更快！）。

2. **改 14 种属性伤害的颜色色号（`GetDamageAppearance`，第 315～328 行）**：
   ```csharp
   DamageTypes.Electric  => new Color32(255, 255,  41, 255), // 电击：亮黄
   DamageTypes.Explosive => new Color32(255, 156,  66, 255), // 爆炸：橙黄
   DamageTypes.Fire      => new Color32(255,  72,  64, 255), // 火焰：炽红
   DamageTypes.Frost     => new Color32(172, 233, 255, 255), // 冰霜：浅冰蓝
   DamageTypes.Holy      => new Color32(255, 248, 208, 255), // 神圣：奶白
   DamageTypes.Physics   => new Color32(216, 185, 154, 255), // 物理：暖砂褐
   DamageTypes.Poison    => new Color32(120, 235,  75, 255), // 剧毒：亮绿
   DamageTypes.Punish    => new Color32(255, 144, 195, 255), // 惩戒：粉红
   DamageTypes.Shadow    => new Color32(213, 164, 255, 255), // 暗影：亮紫
   DamageTypes.Suffocate => new Color32(156, 174, 182, 255), // 窒息：灰蓝
   DamageTypes.Water     => new Color32( 76, 169, 255, 255), // 水流：蔚蓝
   DamageTypes.Sacrifice => new Color32(240,  92, 196, 255), // 献祭：洋红
   DamageTypes.Dark      => new Color32(141, 122, 217, 255), // 黑暗：深靛紫
   DamageTypes.Bleed     => new Color32(223,  48, 102, 255), // 流血：暗玫红
   ```
   - **怎么改示例**：想把冰霜伤害改成更深更明显的冰蓝色？把 `DamageTypes.Frost` 改成 `new Color32(80, 195, 255, 255)`。

---

### 3.2 自动拾取：拾取距离/检测半径、扫描频率
- **文件**：`BetterSulfur/CombatAndPickup.cs`（`AutoPickup.Postfix`）
- **当前默认值**：
  - 扫描间隔（第 66 行）：`nextScan = Time.time + 0.12f;`（每 `0.12` 秒扫一次，约每秒 8 次）
  - 拾取半径（第 70 行）：`var radiusSquared = __instance.interactionRadius * __instance.interactionRadius;`（直接沿用原版交互半径）
- **怎么改示例（把自动拾取半径扩大到原版的 1.8 倍，响应更快）**：
  ```csharp
  // 原代码：
  nextScan = Time.time + 0.12f;
  var eye = game.PlayerScript.aim.position;
  var radiusSquared = __instance.interactionRadius * __instance.interactionRadius;

  // 改成（拾取半径 1.8 倍，每 0.08 秒扫一次）：
  nextScan = Time.time + 0.08f;
  var eye = game.PlayerScript.aim.position;
  var pickupRadius = __instance.interactionRadius * 1.8f;
  var radiusSquared = pickupRadius * pickupRadius;
  ```
- **改后效果**：路过战利品不用贴得特别近就能自动吸进背包（但依然受原版 `____activeInteractables` 附近列表与墙体视线检测约束，不会隔墙乱吸）。

---

### 3.3 仓库扩容：单次价格、每次增加行数、购买上限
- **文件**：`BetterSulfur/StashExpansion.cs`（第 53～55 行）
- **当前默认值**：
  ```csharp
  private const int Price = 3000;        // 单次扩容售价（单位：金币）
  private const int RowsPerPurchase = 2; // 每次购买向下增加的行数
  private const int MaxPurchases = 100;  // 单个容器网格最多购买次数
  ```
- **怎么改示例（改成 1000 金币一次、每次加 4 行）**：
  ```csharp
  private const int Price = 1000;
  private const int RowsPerPurchase = 4;
  ```
  > **贴心提醒**：如果改了 `RowsPerPurchase`，顺手把第 212 行 `"已增加两行"` 和第 451 行 `$"为{chinese}增加两行。"` 的提示文案也改成“四行”，游戏里的描述就和实际一致了。

---

### 3.4 水下氧气槽：屏幕位置、条宽高、秒数字号与配色
- **文件**：`BetterSulfur/OxygenHud.cs`
- **当前默认值**：
  - 4 种颜色常量（第 35～38 行）：
    - `FullColor = new Color32(64, 174, 255, 255)`（满氧亮蓝）
    - `EmptyColor = new Color32(255, 67, 67, 255)`（低氧/耗尽红）
    - `FrameColor = new Color32(204, 222, 237, 255)`（外框浅灰蓝）
    - `TrackColor = new Color32(14, 18, 25, 230)`（半透明深底槽）
  - 尺寸（第 71～72 行）：宽 `300f * scale`、高 `28f * scale`（以 1080p 为基准等比缩放）
  - 垂直位置（第 74 行）：`Screen.height * 0.89f`（距离屏幕底边 **11%**）
  - 秒数字号（第 116 行）：`22f * scale`
- **怎么改示例（把氧气槽往上挪一点、做得更细长）**：
  ```csharp
  var width = Mathf.Min(360f * scale, Screen.width * 0.8f); // 加宽到 360px
  var height = 20f * scale;                                  // 变细到 20px
  var frame = new Rect((Screen.width - width) * 0.5f, Screen.height * 0.84f - height * 0.5f, width, height); // 距底边 16%
  ```
- **改后效果**：氧气槽整体上移，且 `BetterSulfur/Plugin.cs` 里的底部通知横幅会自动检测氧气槽的矩形边界并向上避让，不用担心重叠！

---

### 3.5 关卡转移点高亮：显示时长、淡出时长、标记颜色与图标尺寸
- **文件**：`BetterSulfur/TransitionMarkers.cs`
- **当前默认值**：
  ```csharp
  private const float DisplayDuration = 4f;                            // 按 P 后显示总时长（秒）
  private const float FadeDuration = 0.6f;                             // 末尾渐隐时长（秒）
  private static readonly Color ExitColor = new Color32(255, 208, 93, 255);  // 出口/传送点：金黄
  private static readonly Color DoorColor = new Color32(150, 213, 255, 255); // 可交互区域门：浅蓝
  ```
  - 图标尺寸（第 131 行）：`var size = Mathf.Clamp(pixelRect.height * 0.034f, 22f, 46f);`（占画面高度 3.4%，限制在 22~46 像素之间）
- **怎么改示例（想按一次 P 看 8 秒，图标再大一圈）**：
  - 把 `DisplayDuration` 改成 `8f`，把第 131 行改成 `Mathf.Clamp(pixelRect.height * 0.045f, 28f, 60f)`。
  - 想换标记图案？直接替换 `BetterSulfur/images/TransitionMarkers/testing.png`（透明底 PNG），重新编译即生效。

---

### 3.6 大号弹药箱长按连购（v0.19）：5 档加速曲线
- **文件**：`BetterSulfur/BulkAmmoHold.cs`（第 39 行）
- **当前默认值**：
  ```csharp
  internal static readonly float[] IntervalSchedule = { 0.45f, 0.30f, 0.20f, 0.14f, 0.10f };
  ```
  - **含义**：按下左键瞬间买第 1 次；如果一直按住，第 2 次等 `0.45 秒`（防误触缓冲），第 3 次等 `0.30 秒`，第 4 次等 `0.20 秒`，第 5 次等 `0.14 秒`，第 6 次起稳定保持 `0.10 秒/次`（每秒 10 次）。
- **怎么改示例**：
  - **爽快极速版**（很快冲到每秒 20 次）：`{ 0.35f, 0.20f, 0.12f, 0.08f, 0.05f }`
  - **稳健防误触版**（按住超过半秒才开始连购）：`{ 0.60f, 0.35f, 0.25f, 0.18f, 0.12f }`
  - （数组长度也可以自由增减，比如改成 3 档或 6 档，代码会自动适配 `IntervalSchedule.Length`！）

---

### 3.7 其他实用可调常量一览

| 想调什么 | 文件路径 | 变量名 / 代码位置 | 当前默认值 | 改后效果 |
| --- | --- | --- | --- | --- |
| 敌人血条宽高 | `BetterSulfur/CombatAndPickup.cs` | `BarWidth` / `BarHeight`（第 120～121 行） | `72f` / `12f` 像素 | 调大更醒目，调小更精致 |
| 敌人血条显示最远距离 | `BetterSulfur/CombatAndPickup.cs` | `35f * 35f`（第 161 行） | `35` 米 | 改成 `50f * 50f` 可在 50 米内看到远狙敌人血条 |
| 敌人血量数字字号 | `BetterSulfur/CombatAndPickup.cs` | `fontSize = 14`（第 203 行） | `14` 像素 | 4K 屏觉得数字小可改到 `18` 或 `20` |
| 拉尔菲快速维修费用倍率 | `BetterSulfur/RalphServices.cs` | `item.PriceBase * 0.2f * ...`（第 295 行） | `0.2f`（原版费率） | 改成 `0.1f` 相当于拉尔菲给你打 5 折 |
| 左侧容器标签栏宽度/滚轮速度 | `BetterSulfur/StorageTabBar.cs` | `TabWidth`（第 36 行）/`scrollSensitivity`（第 103 行） | `52f` 像素 / `30f` | 改宽图标更大；滚轮速度调大滑得更快 |
| 屏幕底部通知停留时长 | `BetterSulfur/Plugin.cs` | `noticeUntil = Time.unscaledTime + 2.5f;`（第 253 行） | `2.5f` 秒 | 改成 `1.5f` 提示消失更干脆 |

---

### 3.8 改完代码如何自己编译并装进 Steam 游戏（3 步复制即用）

> **操作前必做第 0 步**：先保存并**彻底退出 SULFUR**（游戏开着时 DLL 会被占用，无法覆盖）。
>
> 如果改坏了想还原回稳定版本，游戏根目录下的 `install-backup` 文件夹里保留了安装备份，把里面的 DLL 拷回 `BepInEx\plugins\` 即可恢复。

#### 第 1 步：编译 Release 版本（一次编出全部 3 个 DLL）

打开 **PowerShell**，进入源码仓库目录：

- **情况 A：源码就放在 Steam 游戏根目录里**（如 `D:\Game\Steam\steamapps\common\SULFUR`）：
  ```powershell
  dotnet build .\BetterSulfur -c Release
  ```
- **情况 B：源码放在单独的文件夹 / Git Worktree 里**（需要用 `SulfurGameDir` 指明游戏目录）：
  ```powershell
  dotnet build .\BetterSulfur -c Release "-p:SulfurGameDir=D:\Game\Steam\steamapps\common\SULFUR"
  ```
  *(把 `D:\Game\Steam\steamapps\common\SULFUR` 换成你电脑上真实的 `Sulfur.exe` 所在目录)*

看到 `0 个警告`、`0 个错误` 即编译成功！生成的 **3 个成品 DLL** 位置如下：
- `BetterSulfur\bin\Release\netstandard2.1\BetterSulfur.dll`
- `SulfurDamageNumbers\bin\Release\netstandard2.1\SulfurDamageNumbers.dll`
- `SulfurModConfig\bin\Release\netstandard2.1\SulfurModConfig.dll`

#### 第 2 步：把 3 个 DLL 复制到游戏的 `BepInEx\plugins\`

在同一个 PowerShell 窗口里直接复制运行下面 4 行（记得把 `$GameDir` 改成你的游戏路径）：

```powershell
$GameDir = "D:\Game\Steam\steamapps\common\SULFUR"
Copy-Item ".\BetterSulfur\bin\Release\netstandard2.1\BetterSulfur.dll" "$GameDir\BepInEx\plugins\BetterSulfur\BetterSulfur.dll" -Force
Copy-Item ".\SulfurDamageNumbers\bin\Release\netstandard2.1\SulfurDamageNumbers.dll" "$GameDir\BepInEx\plugins\SulfurDamageNumbers\SulfurDamageNumbers.dll" -Force
Copy-Item ".\SulfurModConfig\bin\Release\netstandard2.1\SulfurModConfig.dll" "$GameDir\BepInEx\plugins\SulfurModConfig\SulfurModConfig.dll" -Force
```

*(如果只改了 `BetterSulfur/` 下的文件，其实只复制第 1 个 `BetterSulfur.dll` 就够了；三个一起复制最省心，不会漏！)*

#### 第 3 步：启动游戏并确认生效

从 Steam 启动 SULFUR，直接进游戏测试刚才改的参数（或者打开 `BepInEx\LogOutput.log` 确认三行 `Loading [...]` 均正常加载且没有红字报错）。

---

## 4. 由浅入深的源码阅读路线（4 阶通关）

不用一上来就啃 600 行的仓库扩容！按下面 **4 个阶段**从短到长读，每读完一阶你就能解锁一类 Unity Mod 核心技能：

### 第 1 阶：新手入门（60～100 行，15 分钟通关）
目标：摸清“Harmony 前置拦截”、“OnGUI 绘制”和“私有字段读取”三大起手式。
1. **`BetterSulfur/DialogueEscape.cs`**（最纯粹的 Harmony 补丁）
   - 重点看：一个 `[HarmonyPatch]` + 一个 `Prefix` 如何用 `___私有字段` 检查状态，并在安全收尾后 `return false` 拦截原版逻辑。
2. **`BetterSulfur/OxygenHud.cs`**（纯 Unity IMGUI HUD 绘制）
   - 重点看：怎么从 `PlayerUnit.Stats` 读实时状态、怎么按 1080p 做 `scale` 自适应缩放、怎么用 `Texture2D.whiteTexture` 画出渐变条和阴影文字。
3. **`BetterSulfur/EnemyHealthVisibility.cs`**（多目标补丁与状态追踪）
   - 重点看：`AccessTools.FieldRefAccess` 如何高性能读写游戏私有字段，以及 `TargetMethods()` 如何让一个补丁同时监听剧情版和无尽版露西亚的关灯事件。

### 第 2 阶：日常交互与战斗体验（130～350 行）
目标：学会动态造 UGUI 按钮、3D 投影到 2D、防重复点击状态机与事件订阅。
4. **`BetterSulfur/QuickStash.cs`** → 看懂怎么纯代码拼出一个 UGUI `Button`，以及为什么换格子必须“先 `UnregisterAtItemGrid` 再旋转”。
5. **`BetterSulfur/CombatAndPickup.cs`** → 看懂自动拾取为什么倒序遍历列表，以及敌人血条如何用 `Physics.Linecast` 做墙体遮挡。
6. **`BetterSulfur/BulkAmmoHold.cs`** → 强烈推荐细读 `BulkAmmoHoldTimer` 的**同帧防双击窗口**设计，非常经典的事件流防坑案例！
7. **`BetterSulfur/TransitionMarkers.cs`** → 看懂 3D 目标在摄像机背后时（`screen.z <= 0`）怎么用向量点积算出准确的屏幕边缘箭头方向。
8. **`SulfurDamageNumbers/Plugin.cs`** → 看懂软依赖为什么要用 `[MethodImpl(MethodImplOptions.NoInlining)]`，以及 `FindDisplayPosition` 怎么避免霰弹枪伤害数字叠在一起。

### 第 3 阶：插件总入口与配置菜单架构
目标：打通全局视角，知道各个模块怎么被组织、配置怎么落盘。
9. **`BetterSulfur/Plugin.cs`** → 看总司令部如何一次性绑定 14 项配置、注册 10 个分组、在 `OnGUI` 里自动让提示条躲开氧气槽、以及 `WriteSave()` 的安全写盘封装。
10. **`SulfurModConfig/ModConfigMenu.cs`** + **`SulfurModConfig/Plugin.cs`** → 看配置总台如何“借壳”往原版 `OptionsScreen` 塞临时 `ScriptableObject` 行，并在 `Finalizer` 里擦干净痕迹，实现修改即自动保存与异常回滚。
    - *(顺带浏览同目录的 `BindingCapture.cs` 和 `MouseShortcut.cs`，了解底层 `InputSystem.onEvent` 热键录制与 `[Flags]` 位掩码。)*

### 第 4 阶：进阶系统与硬核工程防坑
目标：学习复杂状态机、二维装箱算法与“断电级防丢档”事务思维。
11. **`BetterSulfur/BaseStorageAccess.cs`** + **`BetterSulfur/StorageTabBar.cs`** → 看远程开箱如何靠 `get_InStashUI` 补丁复用原版全部快捷存取功能，以及多实体箱共享网格的处理。
12. **`BetterSulfur/QuestItemRetrieval.cs`** → 本项目算法含金量最高的模块之一：重点看 `PlanPositions` 的 **64 位 `ulong` 位图回溯装箱**，以及 `SaveTransfers` 的**写盘前快照保护**（防止开着交付界面关游戏丢道具）。
13. **`BetterSulfur/StashExpansion.cs`**（可配合 `RalphServices.cs`、`StashExpansionArtwork.cs`、`RepairKits.cs` 一起读）→ 看懂 13 个容器网格独立存档键、因为原版第 0 行在底部所以“向下扩容必须全员上移 `+2`”、`StashViewport` 滚轮裁剪视口，以及完整的失败回滚事务。

---

## 5. 常见问题 FAQ（改代码踩坑排查）

### Q1：运行 `dotnet build` 编译报错了怎么办？
最常见的 4 种新手小失误：
1. **小数忘写 `f` 后缀**：C# 里 `float` 常量必须写成 `0.15f`，写成 `0.15` 会被当成 `double` 报错（`CS0266`）。
2. **打出了中文标点**：比如中文分号 `；`、中文括号 `（）` 或中文引号 `“”`，改成英文半角标点即可。
3. **`Color` 和 `Color32` 混用**：`new Color32(255, 128, 0, 255)` 是 0～255 整数；`new Color(1f, 0.5f, 0f)` 是 0f～1f 小数。如果把 `255` 填进 `new Color(...)` 会直接过曝变成纯白！
4. **提示找不到 `PerfectRandom.Sulfur.Core.dll` 或 `BepInEx.dll`**：说明你当前目录不是游戏根目录，按 3.8 节的情况 B 加上 `"-p:SulfurGameDir=你的SULFUR游戏路径"` 即可。

### Q2：编译成功了也复制了，进游戏发现没变化怎么查？
按顺序排查这 4 点：
1. **检查 `BepInEx\LogOutput.log`**（位于游戏目录的 `BepInEx` 文件夹里）：
   - 先搜 `Loading [`，确认能看到以下三行：
     ```text
     Loading [SULFUR Mod Config 1.2.1]
     Loading [SULFUR Damage Numbers 1.3.2]
     Loading [Better SULFUR Experience 1.1.11]
     ```
   - 再搜 `[Error` 或 `Exception`，如果有报错信息，通常能一眼看到是哪个文件哪一行出的问题。
2. **确认没有重复放了两份 DLL**：在 `BepInEx\plugins\` 下全局搜索 `BetterSulfur.dll`，必须**只存在一份**！如果以前建了 `BetterSulfur_old` 文件夹留在 `plugins` 里，BepInEx 会加载冲突。
3. **确认复制的是 `Release` 目录而不是 `Debug` 目录**：如果你编译时写了 `-c Release`，记得别错拷了 `bin\Debug\...` 里的旧文件。
4. **改的是 `Config.Bind` 的默认值，但配置文件里已有旧值**：`Config.Bind(..., 默认值)` 只在第一次生成 `.cfg` 时生效；如果你之前运行过游戏，直接进游戏「选项 → Mod 配置」里改，或者去编辑 `BepInEx\config\local.sulfur.*.cfg`。

### Q3：把代码改乱了编译不过，怎么用 Git 一键复原？
打开 PowerShell 进入源码目录：
- **看看自己到底改了哪些地方**：
  ```powershell
  git status --short
  git diff
  ```
- **撤销单个文件的修改**（例如把改坏的 `CombatAndPickup.cs` 恢复到上次提交状态）：
  ```powershell
  git checkout -- BetterSulfur/CombatAndPickup.cs
  ```
- **想把游戏里的插件也立刻恢复成改之前的稳定版**：
  - 退出游戏，把游戏根目录 `install-backup` 里的备份 DLL 复制回 `BepInEx\plugins\` 对应子目录即可。
