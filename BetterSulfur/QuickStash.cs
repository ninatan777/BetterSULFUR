/*
 * ============================================================================
 * 【模块导读】背包「一键存放」按钮（对应版本：v0.12）
 * ============================================================================
 * 负责功能：
 *   打开任意允许自由存取的玩家仓库/箱子时，在玩家背包网格的右上方动态生成一个「一键存放」按钮。
 *   点击后，按画面“从上到下、同排从左到右”的顺序，尝试把背包里的每个物品放进当前打开的仓库；
 *   当前朝向放不下时会自动尝试旋转 90° 再找空位，实在放不下就留在背包原位不动。
 *
 * 切入的游戏原版点位：
 *   - InventoryUI.SetState（后置补丁 Postfix）
 *     每当玩家打开/关闭背包或切换右侧服务面板（仓库、商店、制作台等）时，原版都会调用 SetState，
 *     我们趁它刚切完状态，决定是显示还是隐藏「一键存放」按钮。
 *
 * 【常见可调参数】
 *   1. 按钮大小与位置（CreateButton 内）：
 *      `backpack.tileSize.x * 1.65f`（宽，单位：背包格子宽度倍率）、
 *      `backpack.tileSize.y * 0.60f`（高，单位：背包格子高度倍率）、
 *      `new Vector2(-1f, backpack.tileSize.y * 0.08f)`（相对背包右上角的偏移像素）。
 *   2. 按钮配色（CreateButton 内）：
 *      `new Color(0.33f, 0.24f, 0.08f, 0.9f)`（暗金棕背景色，RGBA 范围 0~1）。
 * ============================================================================
 */
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.UI.Inventory;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BetterSulfur;

// Harmony 后置补丁：在原版 InventoryUI.SetState() 切换完界面状态之后触发。
// 为什么选 Postfix：原版 SetState 刚刚更新完 CurrentServiceStation 与 IsOpened，
// 此时判断右侧是不是玩家可自由存取的仓库是最准确的。
[HarmonyPatch(typeof(InventoryUI), nameof(InventoryUI.SetState))]
internal static class QuickStash
{
    // 用 ConditionalWeakTable 把“某个背包网格实例”映射到“我们为它创建的按钮文字组件”。
    // 为什么不用普通 Dictionary：场景切换销毁旧背包 UI 时，WeakTable 不会阻止垃圾回收，避免内存泄漏。
    private static readonly ConditionalWeakTable<ItemGrid, TextMeshProUGUI> Labels = new();

    // 检查当前是否正打开着一个“允许玩家自由放东西的仓库网格”（排除商店、只读展示格、任务提交格等）。
    private static ItemGrid? OpenStash(InventoryUI ui)
    {
        var station = ui.CurrentServiceStation;
        var grid = station != null && station.PlayerCanFreelyMoveItems ? station.Grid : null;
        return ui.IsOpened && grid != null && grid.IsPlayerStash && grid.isActiveAndEnabled ? grid : null;
    }

    // 参数 ___LegendKeyboard 是原版背包底部的按键提示栏对象，我们借用它的字体和金黄色来保证按钮画风统一。
    private static void Postfix(InventoryUI __instance, GameObject ___LegendKeyboard)
    {
        var backpack = __instance.PlayerBackpackGrid;
        if (backpack == null)
        {
            return;
        }
        // 如果当前没打开玩家仓库（比如只是按 Tab 看背包、或者打开的是商店），就隐藏按钮并返回。
        if (OpenStash(__instance) == null)
        {
            if (Labels.TryGetValue(backpack, out var existing))
            {
                existing.transform.parent.gameObject.SetActive(false);
            }
            return;
        }

        // 首次打开时动态创建按钮并缓存，后续直接复用并按当前语言刷新按钮文案。
        var label = Labels.GetValue(backpack, grid => CreateButton(__instance, grid, ___LegendKeyboard));
        label.text = Plugin.Text("Stash All", "一键存放");
        label.transform.parent.gameObject.SetActive(true);
    }

    // 用纯代码构建一个挂在背包网格右上角外部的 UGUI 按钮（RectTransform + Image + Button + TextMeshProUGUI）。
    private static TextMeshProUGUI CreateButton(InventoryUI ui, ItemGrid backpack, GameObject legend)
    {
        var root = new GameObject("Better SULFUR Stash All", typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = (RectTransform)root.transform;
        rect.SetParent(backpack.RectTransform, false);
        // 锚点钉在背包右上角 (1,1)，自身轴心在右下角 (1,0)，这样按钮自然坐落在背包顶边正上方且右对齐。
        rect.anchorMin = rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(1f, 0f);
        rect.sizeDelta = new Vector2(backpack.tileSize.x * 1.65f, backpack.tileSize.y * 0.60f);
        rect.anchoredPosition = new Vector2(-1f, backpack.tileSize.y * 0.08f);

        var background = root.GetComponent<Image>();
        background.color = new Color(0.33f, 0.24f, 0.08f, 0.9f); // 按钮底色（暗金棕色）
        var button = root.GetComponent<Button>();
        button.targetGraphic = background;
        // 关闭手柄/方向键导航，避免玩家用方向键在背包格子里移动光标时不小心把焦点切到这个按钮上。
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        var colors = button.colors;
        colors.colorMultiplier = 1.25f; // 悬停/高亮时略微提亮
        colors.pressedColor = new Color(0.72f, 0.72f, 0.72f);
        button.colors = colors;
        button.onClick.AddListener(() => StashAll(ui, backpack));

        // 创建铺满按钮内部的文字标签，并直接拷贝原版底部按键提示栏的字体、材质、颜色与字号。
        var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        var textRect = label.rectTransform;
        textRect.SetParent(rect, false);
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(4f, 1f);
        textRect.offsetMax = new Vector2(-4f, -1f);
        var original = legend.GetComponentInChildren<TextMeshProUGUI>(true);
        if (original != null)
        {
            label.font = original.font;
            label.fontSharedMaterial = original.fontSharedMaterial;
        }
        label.color = original != null ? original.color : new Color(1f, 0.81f, 0.1f);
        var fontSize = original != null ? original.fontSize : backpack.tileSize.y * 0.26f;
        label.enableAutoSizing = true;
        label.fontSizeMin = fontSize * 0.6f;
        label.fontSizeMax = fontSize;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false; // 让鼠标点击穿透文字直接命中父级 Button
        return label;
    }

    // 核心一键存放算法：逐个把背包物品搬进当前打开的仓库。
    private static void StashAll(InventoryUI ui, ItemGrid backpack)
    {
        // 防坑：玩家手上正拖着物品时禁止一键存放，防止拖拽态和网格状态打架导致物品卡住。
        var stash = OpenStash(ui);
        if (stash == null || ui.PlayerBackpackGrid != backpack || ui.draggingItem != null)
        {
            return;
        }

        // 第一步：收集背包里的所有物品，并按视觉顺序排序（先快照为数组，避免遍历过程中修改原集合报错）。
        // 注意原版网格坐标系原点 (0,0) 在左下角，y 越大越靠上，所以用 (y + 高度) 降序排列就是“从上到下”。
        var items = backpack.AllItemsInGridOnly()
            .OrderByDescending(item => item.gridPosition.y + item.InventorySize.y)
            .ThenBy(item => item.gridPosition.x)
            .ToArray();
        InventoryItem? lastMoved = null;
        foreach (var item in items)
        {
            // 第二步：先按当前朝向找仓库空位；如果放不下且物品不是正方形（宽 != 高），再试着旋转 90° 找空位。
            var size = item.InventorySize;
            var position = stash.GetPossibleSpace(size);
            var rotate = position.x < 0 && size.x != size.y;
            if (rotate)
            {
                position = stash.GetPossibleSpace(new Vector2Int(size.y, size.x));
            }
            // 两种朝向都放不下，跳过该物品（保留原位和原朝向）。
            if (position.x < 0)
            {
                continue;
            }

            // 第三步：执行搬运。
            // 防坑要点：必须先在旧网格注销占用（UnregisterAtItemGrid），再修改旋转状态！
            // 如果先旋转再注销，会按旋转后的宽高去清空背包格子，造成背包出现“幽灵占位”或清空隔壁物品。
            item.UnregisterAtItemGrid();
            if (rotate)
            {
                item.SetRotated(!item.IsRotated);
            }
            item.SetContainingGrid(stash);
            item.SetToNewGridPosition(position);
            lastMoved = item;
        }

        // 第四步：只要至少成功存入了 1 件物品，就通知原版 UI 刷新归属/保存、更新悬停高亮并播放放下音效。
        if (lastMoved != null)
        {
            ui.ItemDragEnd(lastMoved);
            ui.UpdateNavigationItemHovered();
            lastMoved.PlayInventorySoundDown();
        }
    }
}
