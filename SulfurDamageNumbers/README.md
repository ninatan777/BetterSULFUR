# SULFUR Damage Numbers

BepInEx 5 插件，会在玩家对敌人造成有效伤害时，在命中点附近显示伤害数字。它读取游戏 `Unit.onDamageRecieved` 事件中的伤害值、伤害类型、暴击标记和命中位置。若命中位置缺失，则显示在敌人上方。

补丁按 SULFUR 1.0.7（Steam build 26756522、Unity 6000.3.22f1）的 `Unit.ReceiveDamage` 和 `onDamageRecieved` 签名编写。

## 飘字颜色与字号

普通伤害为白色，使用配置中的基础字号。燃烧、毒、冰霜、爆炸等有独立配色的伤害使用基础字号的 85%。暴击使用 115%，普通暴击为浅黄色，有类型色的暴击保留原色并加浅黄色 `!`。同一次命中的多笔伤害分别显示。

字号倍率固定，配置菜单中的「数字大小」调整基础字号。完整配色表和版本记录见 [v0.11 伤害数字开发记录](V0.11-RECORD.md)。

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

从 Steam 启动后，在 `BepInEx/LogOutput.log` 确认出现 `Watching enemy damage events for floating damage numbers`。进战斗后可检查普通伤害、冰霜附伤和暴击的颜色与字号。基础字号为 26 时，三者分别为 26、22 和 30。

安装同级项目的 `SulfurModConfig.dll` 后，从主菜单进入「选项 → Mod 配置 → 伤害数字」，可调整数字大小、显示时长、上浮速度和命中散开距离。每次命中会在命中点周围随机选择一个位置，并优先避开屏幕上已有的伤害数字。散开距离在 0.1–3 世界单位之间，表示离命中点的最大偏移，默认值为 0.7。数字大小可在 8–160 间调节，默认值为 26。使用 SulfurModConfig 1.2.1 或更新版本时，修改立即保存，后续命中使用新参数。也可在游戏关闭时直接编辑 `BepInEx/config/local.sulfur.damagenumbers.cfg`，下次启动会读取文件。

如果游戏更新后日志显示 `The damage event has changed`，请用 ILSpy 检查 `PerfectRandom.Sulfur.Core.Units.Unit.ReceiveDamage` 和 `onDamageRecieved` 是否已改名或签名变化。
