# 《更好的火湖体验》v1.2.0 快速安装教程

适用于 Steam 版 SULFUR、Windows 64 位、Unity Mono。所需加载器为 BepInEx 5（Windows x64 Mono）。首次安装可使用包内的官方 BepInEx 5.4.23.6。

## 1. 打开游戏目录

1. 退出 SULFUR。
2. 在 Steam 库里右键点击 SULFUR，选择「管理 → 浏览本地文件」。
3. 找到同时包含 `Sulfur.exe` 和 `Sulfur_Data` 的文件夹。后面提到的「游戏目录」就是这一层。
4. 将整个安装 ZIP 解压到任意临时文件夹。解压后应看到本教程、`BepInEx` 文件夹，以及 `BepInEx-Optional` 文件夹。

## 2. 安装或更新 Mod

### 游戏已经能通过 BepInEx 加载 Mod

退出游戏，将三个旧 DLL 备份到 `BepInEx\plugins` 以外。将新版 `BetterSulfur.dll` 放入 `BepInEx\plugins\BetterSulfur\`，移除旧的 `SulfurModConfig.dll` 和 `SulfurDamageNumbers.dll`。保留 `BepInEx\config\local.sulfur.damagenumbers.cfg`；首次启动时，若主配置中尚无 `[Damage Numbers]` 节，插件会自动迁入五项旧设置。

早期手动安装可能把同一插件放在 `BepInEx\plugins` 的其他子目录。插件目录中只需保留一个 `BetterSulfur.dll`。要留旧版备份，请移到 `BepInEx\plugins` 之外。

### 首次安装 BepInEx

1. 打开安装包内的 `BepInEx-Optional`，解压其中的 `BepInEx_win_x64_5.4.23.6.zip`。
2. 将该 ZIP 解压出来的内容放进游戏目录。完成后，`winhttp.dll` 和 `doorstop_config.ini` 应与 `Sulfur.exe` 同级，`BepInEx\core` 应位于其下。
3. 回到《更好的火湖体验》安装包，把这里的 `BepInEx` 文件夹也拖到游戏目录，同意合并。

安装完成后，目录应包含这些文件。游戏目录的其他原有文件可以照常保留。

```text
SULFUR/
  Sulfur.exe
  Sulfur_Data/
  winhttp.dll
  doorstop_config.ini
  BepInEx/
    core/
    plugins/
      BetterSulfur/BetterSulfur.dll
```

## 3. 启动并确认

1. 从 Steam 启动游戏，到标题画面后打开「选项」。
2. 在左侧找到「Mod 配置」。进入存档后，暂停菜单的「选项」也有同一个入口。
3. 在游戏目录的 `BepInEx\LogOutput.log` 搜索以下加载记录。

```text
Loading [Better SULFUR Experience 1.2.0]
```

## 4. 游戏内设置

- 在「Mod 配置」修改参数后，设置立即生效并保存。快捷键录制在确认后保存。按 `Esc` 退出配置页。首次安装会生成默认配置，升级时会沿用已有设置。
- 自动拾取默认关闭。先在菜单里启用「启用自动拾取热键」，默认使用 `J`。游戏里每次按热键切换的状态都会保存，重启后自动恢复。已有旧版「自动拾取.dll」时，为新版录制 `J` 以外的键。「自动拾取自己丢弃的物品」默认关闭，可以单独开启。
- 销毁物品默认使用 `Alt + 左键`。在设置里点击「销毁快捷键」后，按住修饰键并点击鼠标来录制。录制时按 `Esc` 可以取消。
- 修改难度前先进入要修改的存档，再打开「暂停 → 选项 → Mod 配置 → 当前存档」。
- 在拉尔菲的商店里右键购买对应容器的扩容商品，商品图标右下角有蓝色扩容箭头。每次花费 3000 金币，给对应网格向下增加两行。各网格独立显示剩余购买次数。鼠标放在容器网格上向下滚动，每格滚轮移动一行。
- 在教堂基地或有可用玩家容器的探索地图按 `Tab` 打开背包。点击右侧面板左边的容器图标进入当前地图的已解锁容器，点击顶部图标返回任务页。鼠标放在标签栏上可滚动查看其余标签。同一地图内重新打开背包会恢复上次选中的标签，换图后首次打开背包会显示任务页。
- 在基地选择 NPC 的「你有任务给我吗？」后，若已解锁的玩家容器中有足量道具，会自动放入交付区；点击原版提交按钮后才完成任务。直接退出会把仍在交付区的自动提取道具放回原容器。可在「任务道具」分组关闭此功能。
- 探索时按 `P` 显示约 4 秒的方向标记。金色指向子关卡出口或跨关卡传送点，蓝色指向可交互区域门。可在「Mod 配置 → 关卡转移点高亮」改键或关闭。
- 在大号弹药箱界面按住鼠标左键可连续购买弹药（单个弹药按钮和全部购买按钮均支持），松手或移出按钮立即停止；可在「Mod 配置 → 弹药箱连购」关闭。

## 5. 常见安装问题

**游戏根目录里有 ZIP，但菜单里没有「Mod 配置」**  
先解压，再按第 2 节安装 DLL。检查 `BetterSulfur.dll` 的实际路径是否为 `BepInEx\plugins\BetterSulfur\BetterSulfur.dll`。留意多套了一层安装包文件夹的情况。

**没有生成 `BepInEx\LogOutput.log`**  
检查 `winhttp.dll`、`doorstop_config.ini` 是否和 `Sulfur.exe` 同级，以及 `BepInEx\core\BepInEx.Preloader.dll` 是否存在。用 Steam 重新启动后再查看日志。

**日志出现缺少依赖或找到重复插件**  
在 `BepInEx\plugins` 下搜索旧版 `SulfurModConfig.dll` 和 `SulfurDamageNumbers.dll`，移出插件目录后重启。

**覆盖 DLL 时提示文件正在使用**  
保存并退出游戏，确认 SULFUR 已完全关闭，再执行覆盖。

## BepInEx 来源

可选加载器为 BepInEx 官方 Windows x64 发行包，MIT 许可证随附在同一文件夹。

<https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6>
