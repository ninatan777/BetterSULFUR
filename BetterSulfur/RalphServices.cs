/*
 * ============================================================================
 * 【模块导读】拉尔菲快速全部维修 & 商店交易/扣费公共工具（对应版本：基础功能 / v0.11 优化）
 * ============================================================================
 * 负责功能：
 *   1. 在教堂修理工拉尔菲（Ralphie）的对话菜单中插入「帮我快速维修装备物品耐久。」选项：
 *      排在原版维修/商店选项之后、退出对话之前，并借用原版维修图标槽换上更醒目的 `fixing.png`。
 *   2. 点击后展开二级确认菜单，自动按原版修车公式汇总身上所有已穿戴可修装备的总报价；
 *      确认支付后一次性修满全部装备并立刻存盘，若写盘失败则全额退款并把每件装备恢复原耐久。
 *   3. 为 StashExpansion.cs（仓库扩容）提供公共的拉尔菲身份判定、安全区优先扣仓库金币、
 *      失败退款与原子存盘方法（CanAfford / Charge / Refund / SaveInventoryAndCoins）。
 *
 * 切入的游戏原版点位：
 *   - DialogController.OnMultipleChoiceRequest（后置补丁 Postfix）：在拉尔菲的多选对话列表生成完毕后插入快速维修选项
 *   - DialogController.ClearDialogOptions（前置补丁 Prefix）：退出对话清理按钮前，把二级菜单临时藏起来的旧按钮还回去，防内存/对象残留
 *
 * 【常见可调参数】
 *   - 修理费倍率（Quote 方法第 295 行 `0.2f`）：
 *     当前完全遵循原版公式 `原价 * 0.2 * (1 - 当前耐久百分比)`；想给拉尔菲打折（例如半价）可改成 `0.1f`。
 * ============================================================================
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Items;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.Units;
using UnityEngine;
using UnityEngine.UI;

namespace BetterSulfur;

// Harmony 后置补丁：在原版 DialogController.OnMultipleChoiceRequest 刚生成完对话选项按钮之后，
// 判断当前说话的 NPC 是不是教堂修理工拉尔菲；如果是，就把「快速全部维修」插在倒数第二个位置（退出之前）。
[HarmonyPatch(typeof(DialogController), "OnMultipleChoiceRequest")]
internal static class RalphServices
{
    // 进入二级报价菜单时临时隐藏的一级原版按钮；用于按 ESC 或退出对话时交还给原版销毁，防止按钮残留屏幕上。
    private static readonly ConditionalWeakTable<DialogController, Button[]> HiddenOptions = new();
    private static readonly System.Reflection.FieldInfo SelectionIcons =
        AccessTools.Field(typeof(DialogOption), "selectionIcons");
    private static readonly AccessTools.FieldRef<DialogController, Button> Selected =
        AccessTools.FieldRefAccess<DialogController, Button>("selectedButton");
    private static Sprite? quickRepairSprite;
    private static bool attemptedLoadQuickRepairSprite;

    // 识别教堂修理工拉尔菲（CongregationRepairman），本文件与 StashExpansion 共用。
    internal static bool IsRalph(Unit? unit) => unit != null && unit.unitSO != null
        && unit.unitSO.id == UnitIds.CongregationRepairman;

    private static void Postfix(DialogController __instance, List<Button> ___playerDialogButtons)
    {
        var speaker = __instance.CurrentSpeakable;
        if (!Plugin.Instance.QuickRepair.Value || speaker == null || !IsRalph(speaker.unit) || ___playerDialogButtons.Count == 0)
        {
            return;
        }
        var save = SulfurSaveState.active;
        // insertAt = Count - 1：插在最后一个按钮（原版“再见/离开”）的正上方
        AddOption(__instance, ___playerDialogButtons,
            Plugin.Text("Repair all my equipped items.", "帮我快速维修装备物品耐久。"), () =>
        {
            if (!ReferenceEquals(save, SulfurSaveState.active) || __instance.CurrentSpeakable != speaker)
            {
                return;
            }
            ShowQuote(__instance, ___playerDialogButtons, ___playerDialogButtons.ToArray(), speaker, save);
        }, ___playerDialogButtons.Count - 1, showQuickRepairIcon: true);
    }

    // 展开二级确认界面：隐藏原有选项，展示「支付 XXX 金币」和「返回」两个按钮。
    private static void ShowQuote(DialogController dialog, List<Button> buttons, Button[] mainOptions, DialogSpeaker speaker, SulfurSaveState save)
    {
        // 第一步：暂时隐藏一级菜单按钮并登记进 HiddenOptions（以防玩家在这里直接按 ESC 退出对话）
        foreach (var option in mainOptions)
        {
            option.gameObject.SetActive(false);
        }
        HiddenOptions.Add(dialog, mainOptions);
        buttons.Clear();
        Selected(dialog) = null!;
        var pay = AddOption(dialog, buttons, "");
        var back = AddOption(dialog, buttons, Plugin.Text("Back", "返回"));
        var payLabel = pay.GetComponent<DialogOption>();
        var quote = Quote();
        var paid = false;

        // 刷新支付按钮的文字与可点击状态（满耐久、金币不足、正常报价三种状态）
        void RefreshQuote()
        {
            var price = quote.Sum(entry => entry.Price);
            var affordable = CanAfford(price);
            payLabel.SetDialogOption(quote.Length == 0
                ? Plugin.Text("Your equipped items are already repaired.", "已装备物品无需维修。")
                : affordable ? Plugin.Text($"Pay {price}", $"支付 {price}")
                    : Plugin.Text($"Pay {price} (not enough coins)", $"支付 {price}（金币不足）"));
            pay.interactable = quote.Length > 0 && affordable;
        }

        // 收起二级报价菜单，销毁临时按钮并恢复一级对话按钮
        void CloseQuote()
        {
            buttons.Remove(pay);
            buttons.Remove(back);
            pay.gameObject.SetActive(false);
            back.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(pay.gameObject);
            UnityEngine.Object.Destroy(back.gameObject);
            HiddenOptions.Remove(dialog);
            buttons.AddRange(mainOptions);
            Selected(dialog) = null!;
            foreach (var option in mainOptions)
            {
                option.gameObject.SetActive(true);
            }
        }

        back.onClick.AddListener(CloseQuote);
        pay.onClick.AddListener(() =>
        {
            // 防连点重复扣费 + 防存档/对话对象切换
            if (paid || !ReferenceEquals(save, SulfurSaveState.active) || dialog.CurrentSpeakable != speaker)
            {
                return;
            }
            // 重新实时核算一次报价；如果打开界面期间装备或金币变了，先刷新报价让玩家再确认，绝不按过期价格乱扣钱
            var current = Quote();
            var price = current.Sum(entry => entry.Price);
            if (!quote.SequenceEqual(current) || !CanAfford(price))
            {
                quote = current;
                RefreshQuote();
                return;
            }
            if (current.Length == 0)
            {
                return;
            }
            paid = true;
            // 第二步：扣费 -> 修满全部装备 -> 写盘；如果写盘异常，全额退款并把每件装备耐久还原到修前数值！
            var stashCoins = Charge(price, dialog);
            try
            {
                foreach (var entry in current)
                {
                    entry.Item.ModifyDurability(entry.Item.DurabilityMax);
                }
                SaveInventoryAndCoins();
            }
            catch (Exception error)
            {
                Refund(price, stashCoins, dialog);
                foreach (var entry in current)
                {
                    var prior = entry.Item.stats.GetAttribute(ItemAttributes.Durability);
                    entry.Item.stats.SetAttributeBaseValue(ItemAttributes.Durability, entry.Durability);
                    entry.Item.OnDurabilityChange(entry.Durability, prior);
                }
                paid = false;
                ReportFailedTransaction(error);
                return;
            }
            // 第三步：交易成功，返回一级菜单、播修理音效并上报原版统计
            CloseQuote();
            StaticInstance<SoundBankUI>.Instance.PlayClip(UISounds.UI_Repair);
            foreach (var entry in current)
            {
                StaticInstance<AnalyticsManager>.Instance.TrackItemRepair(entry.Item);
            }
        });
        RefreshQuote();
    }

    // Harmony 前置补丁：在原版 ClearDialogOptions 销毁所有选项按钮之前，
    // 如果玩家在二级报价界面直接按 ESC 退出了对话，把刚才隐藏的一级按钮加回列表让原版一并销毁，防孤儿物体泄漏。
    [HarmonyPatch(typeof(DialogController), "ClearDialogOptions")]
    private static class RestoreHiddenOptionsForCleanup
    {
        private static void Prefix(DialogController __instance, List<Button> ___playerDialogButtons)
        {
            if (HiddenOptions.TryGetValue(__instance, out var hidden))
            {
                ___playerDialogButtons.AddRange(hidden);
                HiddenOptions.Remove(__instance);
            }
        }
    }

    // 克隆原版对话选项预制体并插入到指定位置，保持与原版完全一致的排版、字体和选中高亮手感。
    private static Button AddOption(DialogController dialog, List<Button> buttons, string label, Action? action = null,
        int? insertAt = null, bool showQuickRepairIcon = false)
    {
        var button = UnityEngine.Object.Instantiate(dialog.optionButton, dialog.optionsGroup, false);
        button.gameObject.SetActive(true);
        var option = button.GetComponent<DialogOption>();
        option.ActiveTextColor = SulfurConstants.COLOR_SulfurYellow;
        option.SetDialogOption(label);
        if (showQuickRepairIcon)
        {
            // 先点亮原版的维修图标槽，再把槽里的贴图换成我们自定义的高辨识度快速维修图标
            option.ActivateIconType(DialogController.IconType.Repair);
            SetQuickRepairIcon(option);
        }
        if (action != null)
        {
            button.onClick.AddListener(() => action());
        }
        if (insertAt.HasValue)
        {
            buttons.Insert(insertAt.Value, button);
            button.transform.SetSiblingIndex(insertAt.Value);
        }
        else
        {
            buttons.Add(button);
        }
        return button;
    }

    // 通过反射找到原版 DialogOption.selectionIcons 里类型为 Repair 的图标槽，替换其 Image.sprite。
    private static void SetQuickRepairIcon(DialogOption option)
    {
        var sprite = GetQuickRepairSprite();
        if (sprite == null)
        {
            return;
        }

        foreach (var match in (Array)SelectionIcons.GetValue(option)!)
        {
            var iconType = match.GetType().GetField("iconType")?.GetValue(match);
            if (!Equals(iconType, DialogController.IconType.Repair))
            {
                continue;
            }

            var iconObject = match.GetType().GetField("iconObject")?.GetValue(match) as GameObject;
            var image = iconObject != null ? iconObject.GetComponent<Image>() : null;
            if (image != null)
            {
                image.sprite = sprite;
            }
            return;
        }
    }

    // 懒加载内嵌的 BetterSulfur.QuickRepair.png（对应 BetterSulfur/images/fixing.png）。
    private static Sprite? GetQuickRepairSprite()
    {
        if (quickRepairSprite != null || attemptedLoadQuickRepairSprite)
        {
            return quickRepairSprite;
        }
        attemptedLoadQuickRepairSprite = true;

        try
        {
            using var stream = typeof(RalphServices).Assembly.GetManifestResourceStream("BetterSulfur.QuickRepair.png");
            if (stream == null)
            {
                Plugin.Instance.ReportError("Could not load the quick repair icon.");
                return null;
            }

            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (texture.LoadImage(bytes.ToArray(), markNonReadable: true))
            {
                quickRepairSprite = Sprite.Create(texture,
                    new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                return quickRepairSprite;
            }

            UnityEngine.Object.Destroy(texture);
        }
        catch (Exception error)
        {
            Plugin.Instance.ReportError("Could not load the quick repair icon: " + error.Message);
        }

        return null;
    }

    // 扫描人物装备栏（Paperdoll）里所有需要维修的装备，并按原版修理费公式逐件计算报价。
    // 注意用 Distinct() 去重，避免双手/多槽位引用同一把武器时算两份钱。
    private static (InventoryItem Item, float Durability, int Price)[] Quote() =>
        Plugin.UI.Paperdoll.GetSlots().Select(slot => slot.itemInSlot)
            .Where(item => item != null && item.OwnedByPlayer && item.IsRepairable).Distinct()
            .Select(item => (item, item.stats.GetAttribute(ItemAttributes.Durability),
                (int)(item.PriceBase * 0.2f * (1f - item.DurabilityNormalized))))
            .ToArray();

    // 检查玩家是否买得起（在安全区/教堂时会自动把仓库金币和身上金币合并计算）。
    internal static bool CanAfford(int price) =>
        Plugin.Game != null && Plugin.Game.PlayerUnit != null && Plugin.Game.PlayerUnit.Stats.GetCoins(Plugin.Game.InSafeZone) >= price;

    // 扣费辅助：在安全区优先扣仓库里的钱，不够的部分再扣身上携带的钱；返回实际从仓库扣掉的金额以便失败时精确原路退还。
    internal static int Charge(int price, MonoBehaviour source)
    {
        var game = Plugin.Game;
        var stats = game.PlayerUnit.Stats;
        var stash = game.InSafeZone ? Math.Min(price, stats.GetCoinsStash()) : 0;
        if (stash > 0)
        {
            stats.ModifyCoinsStash(-stash, source);
        }
        if (price > stash)
        {
            stats.ModifyCoins(stash - price, source);
        }
        return stash;
    }

    // 原路退款：按扣费时记录的仓库/身上拆分比例一分不少退回去。
    internal static void Refund(int price, int stash, MonoBehaviour source)
    {
        var stats = Plugin.Game.PlayerUnit.Stats;
        if (stash > 0)
        {
            stats.ModifyCoinsStash(stash, source);
        }
        if (price > stash)
        {
            stats.ModifyCoins(price - stash, source);
        }
    }

    // 原子化把背包、装备栏和身上/仓库金币写入存档；若写盘抛异常，立即回滚存档对象里的旧引用再向上抛出。
    internal static void SaveInventoryAndCoins()
    {
        var save = SulfurSaveState.active;
        var stats = Plugin.Game.PlayerUnit.Stats;
        var inventory = save.INVENTORY;
        var carriedResources = save.WORLD_RESOURCES;
        var stashResources = save.WORLD_RESOURCES_STASH;
        try
        {
            save.INVENTORY = Plugin.UI.PlayerBackpackGrid.GetSerializedContents();
            save.INVENTORY.AddRange(Plugin.UI.Paperdoll.GetSerializedContents());
            save.WORLD_RESOURCES = stats.SerializedWorldResourceData();
            save.WORLD_RESOURCES_STASH = stats.SerializedWorldResourceStashData();
            Plugin.WriteSave();
        }
        catch
        {
            save.INVENTORY = inventory;
            save.WORLD_RESOURCES = carriedResources;
            save.WORLD_RESOURCES_STASH = stashResources;
            throw;
        }
    }

    internal static void ReportFailedTransaction(Exception error)
    {
        Plugin.Instance.ReportError("Could not save Ralphie's transaction: " + error);
        Plugin.Instance.Notify(Plugin.Text("Could not save transaction", "交易写入存档失败"));
    }
}
