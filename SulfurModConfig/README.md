# SULFUR Mod Config

从主菜单打开「选项」，选择左侧最后一项「Mod 配置」。页面按 Mod 分组显示已注册的参数。修改后立即应用并写入各 Mod 的 BepInEx 配置。快捷键在录制完成后保存，录制中可按 `Esc` 取消。

需要 SULFUR Steam 版和 BepInEx 5。用 .NET 8 SDK 在项目目录运行 `dotnet build -c Release`。插件文件为 `bin/Release/netstandard2.1/SulfurModConfig.dll`，安装位置为游戏目录下的 `BepInEx/plugins/SulfurModConfig/`。

## 接入其他 Mod

编译时引用 `SulfurModConfig.dll`，并在插件类上声明 `[BepInDependency(ModConfigMenu.PluginGuid)]`。在 `Awake` 中绑定 BepInEx 配置后注册要显示的参数。安装时由配置菜单提供自身的 DLL，每个接入的 Mod 安装自己的插件 DLL。

```csharp
using System;
using BepInEx;
using BepInEx.Configuration;
using SulfurModConfig;

[BepInPlugin("example.sulfur.display", "Example Display", "1.0.0")]
[BepInDependency(ModConfigMenu.PluginGuid)]
public sealed class ExampleDisplay : BaseUnityPlugin
{
    private ConfigEntry<int> size = null!;
    private IDisposable? registration;
    private int activeSize;

    private void Awake()
    {
        size = Config.Bind("Display", "Size", 26);
        ReloadOptions();
        registration = ModConfigMenu.Register(this, new ModConfigLabel("Example Display", "显示示例"),
            ReloadOptions, ModConfigOption.Slider(size, new ModConfigLabel("Size", "大小"), 14, 48));
    }

    private void ReloadOptions()
    {
        activeSize = size.Value;
    }

    private void OnDestroy() => registration?.Dispose();
}
```

接口支持整数滑块、浮点滑块和布尔开关。每次注册传入一个或多个属于该插件 `Config` 的配置项。菜单更新发生变化的 `ConfigEntry.Value`，在 Unity 主线程调用对应的回调，然后写入配置文件。回调在拖动滑块时可能连续触发，应从 `ConfigEntry.Value` 更新受影响的运行时状态，避免重复注册 Harmony 补丁或事件监听。若需把配置菜单做成可选依赖，可以参考伤害数字 Mod 对软依赖的处理。
