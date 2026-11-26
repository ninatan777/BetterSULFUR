# SULFUR Damage Numbers

BepInEx 5 插件，会在玩家对敌人造成有效伤害时，在命中点附近显示伤害数字。它读取游戏 `Unit.onDamageRecieved` 事件中的伤害值、伤害类型、暴击标记和命中位置。若命中位置缺失，则显示在敌人上方。

补丁按 SULFUR 1.0.7（Steam build 26756522、Unity 6000.3.22f1）的 `Unit.ReceiveDamage` 和 `onDamageRecieved` 签名编写。

## 伤害类型与颜色

普通暴击沿用浅黄色数字。带类型色的伤害触发暴击时，数字保留原色，后面加一个浅黄色 `!`。一次命中如果产生多种伤害事件，每次事件各自着色。

| 游戏类型 | 伤害 | 数字颜色 |
| --- | --- | --- |
| `Normal` | 普通 | 白色 |
| `Critical` | 暴击类型 | 浅黄色 |
| `Fire` | 火焰、燃烧 | 红色 `#FF4840` |
| `Poison` | 毒 | 绿色 `#78EB4B` |
| `Bleed` | 流血 | 玫红 `#DF3066` |
| `Electric` | 电击 | 亮黄 `#FFFF29` |
| `Explosive` | 爆炸 | 橙色 `#FF9C42` |
| `Frost` | 冰霜 | 冰蓝 `#ACE9FF` |
| `Holy` | 神圣 | 象牙色 `#FFF8D0` |
| `Physics` | 物理碰撞 | 沙棕 `#D8B99A` |
| `Punish` | 惩罚 | 粉色 `#FF90C3` |
| `Shadow` | 暗影 | 淡紫 `#D5A4FF` |
| `Dark` | 黑暗 | 蓝紫 `#8D7AD9` |
| `Suffocate` | 窒息 | 灰蓝 `#9CAEB6` |
| `Water` | 水 | 蓝色 `#4CA9FF` |
| `Sacrifice` | 献祭 | 紫红 `#F05CC4` |

表中列出本机 `PerfectRandom.Sulfur.Core.dll` 的 `DamageTypes` 枚举定义。`None`、`End` 和未知值使用普通伤害的后备颜色。`Critical` 枚举值和 `isCritical` 暴击标记各自独立，类型和标记都从同一次伤害事件取值。

游戏会为不同类型的弹丸附加伤害分别调用 `ReceiveDamage`，状态的周期伤害也会通过该入口，并记录施加状态的单位。实际飘字仍取决于游戏能否把该次伤害归给玩家。已核实游戏的窒息路径和武器的献祭扣血路径以受伤或持枪单位自身为来源，常规情况下不会产生对敌人飘字。

## 构建

需要 .NET 8 SDK、Steam 版 SULFUR 和 BepInEx 5 Windows x64。编译时，`SulfurModConfig` 项目位于本项目的同级目录。在项目目录运行以下命令。

```powershell
dotnet build -c Release
```

输出为 `bin/Release/netstandard2.1/SulfurDamageNumbers.dll`。若源码移到其他目录，设置 `SulfurGameDir` 和 `BepInExCoreDir` MSBuild 属性为实际路径。

## 安装

关闭游戏后，在项目目录运行：

```powershell
New-Item -ItemType Directory -Force -Path '../BepInEx/plugins/SulfurDamageNumbers' | Out-Null
Remove-Item -LiteralPath '../BepInEx/plugins/SulfurModTemplate/SulfurModTemplate.dll' -ErrorAction SilentlyContinue
Copy-Item -LiteralPath './bin/Release/netstandard2.1/SulfurDamageNumbers.dll' -Destination '../BepInEx/plugins/SulfurDamageNumbers/'
```

若是从上一版模板升级，安装前需关闭游戏并移除旧插件文件。卸载时关闭游戏并移除 `BepInEx/plugins/SulfurDamageNumbers`。

## 验证与设置

从 Steam 启动后，在 `BepInEx/LogOutput.log` 确认出现 `Watching enemy damage events for floating damage numbers`。进战斗后可分别对敌人造成普通伤害、燃烧持续伤害、毒持续伤害和暴击，检查数字的颜色和暴击标记。

安装同级项目的 `SulfurModConfig.dll` 后，从主菜单进入「选项 → Mod 配置 → 伤害数字」，可调整数字大小、显示时长、上浮速度和命中散开距离。每次命中会在命中点周围随机选择一个位置，并优先避开屏幕上已有的伤害数字。散开距离在 0.1–3 世界单位之间，表示离命中点的最大偏移，默认值为 0.7。数字大小可在 8–160 间调节，默认值为 26。点击「保存并应用」后，本次进程中的后续命中使用新参数。也可在游戏关闭时直接编辑 `BepInEx/config/local.sulfur.damagenumbers.cfg`，下次启动会读取文件。

如果游戏更新后日志显示 `The damage event has changed`，请用 ILSpy 检查 `PerfectRandom.Sulfur.Core.Units.Unit.ReceiveDamage` 和 `onDamageRecieved` 是否已改名或签名变化。
