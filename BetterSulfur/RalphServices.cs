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

[HarmonyPatch(typeof(DialogController), "OnMultipleChoiceRequest")]
internal static class RalphServices
{
    private static readonly ConditionalWeakTable<DialogController, Button[]> HiddenOptions = new();
    private static readonly System.Reflection.FieldInfo SelectionIcons =
        AccessTools.Field(typeof(DialogOption), "selectionIcons");
    private static readonly AccessTools.FieldRef<DialogController, Button> Selected =
        AccessTools.FieldRefAccess<DialogController, Button>("selectedButton");
    private static Sprite? quickRepairSprite;
    private static bool attemptedLoadQuickRepairSprite;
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

    private static void ShowQuote(DialogController dialog, List<Button> buttons, Button[] mainOptions, DialogSpeaker speaker, SulfurSaveState save)
    {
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
            if (paid || !ReferenceEquals(save, SulfurSaveState.active) || dialog.CurrentSpeakable != speaker)
            {
                return;
            }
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
            CloseQuote();
            StaticInstance<SoundBankUI>.Instance.PlayClip(UISounds.UI_Repair);
            foreach (var entry in current)
            {
                StaticInstance<AnalyticsManager>.Instance.TrackItemRepair(entry.Item);
            }
        });
        RefreshQuote();
    }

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

    private static (InventoryItem Item, float Durability, int Price)[] Quote() =>
        Plugin.UI.Paperdoll.GetSlots().Select(slot => slot.itemInSlot)
            .Where(item => item != null && item.OwnedByPlayer && item.IsRepairable).Distinct()
            .Select(item => (item, item.stats.GetAttribute(ItemAttributes.Durability),
                (int)(item.PriceBase * 0.2f * (1f - item.DurabilityNormalized))))
            .ToArray();

    internal static bool CanAfford(int price) =>
        Plugin.Game != null && Plugin.Game.PlayerUnit != null && Plugin.Game.PlayerUnit.Stats.GetCoins(Plugin.Game.InSafeZone) >= price;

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
