# 更好的火湖体验 1.0.0 测试版

适用于本机安装的 Windows 版 SULFUR 和 BepInEx 5。发行包的三个 DLL 需一起升级。伤害数字沿用原插件的配置文件和当前字号。

## 游戏内入口

- 标题画面和暂停菜单的「选项 → Mod 配置」包含分组设置。点「保存并应用」后，已加载的插件会重新读取设置。
- 伤害数字支持开关、8–160 的字号、显示时长、上浮速度和命中位置散布。敌人血量显示当前值、最大值和血条。
- 维修套件用掉一部分时会在说明里显示剩余维修值。拉尔菲的快速维修先给已装备物品报价，再等待确认支付。
- 销毁物品默认用 Alt 加鼠标左键，适用于可出售且可丢弃的背包物品。组合键和鼠标按键可在设置页调整。
- 内置自动拾取初始关闭。启用热键后，在游戏中按设定键切换。已有「自动拾取.dll」加载时，内置功能需选 J 以外的键。
- 「当前存档 → 难度」只在进入存档后的暂停菜单显示，保存即写入当前存档。
- 在拉尔菲商店右键购买「仓库扩容」。每次花费 3000 金币，增加两行。将鼠标放在储藏箱网格上滚动查看扩展行。每个存档最多购买 100 次。

## 构建

```powershell
dotnet build .\BetterSulfur -c Release
```

在 Codex Worktree 或其他检出的目录中，把 `SulfurGameDir` 指向本机已安装 BepInEx 的 SULFUR 目录。将下面的示例路径换成实际的安装路径。

```powershell
dotnet build .\BetterSulfur -c Release "-p:SulfurGameDir=X:\SteamLibrary\steamapps\common\SULFUR"
```

这会同时构建 BetterSulfur、SulfurDamageNumbers 和 SulfurModConfig。当前交付通过编译和游戏程序集补丁签名核对，进游戏后的交互和存档回读待验证。
