using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PerfectRandom.Sulfur.Gameplay;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BetterSulfur;

internal struct BulkAmmoHoldTimer
{
    internal static readonly float[] IntervalSchedule = { 0.45f, 0.30f, 0.20f, 0.14f, 0.10f };

    private bool holding;
    private int scheduleIndex;
    private float nextTriggerAt;
    private bool suppressNextClick;
    private int suppressUntilFrame;

    internal bool IsHolding => holding;
    internal float NextTriggerAt => nextTriggerAt;
    internal bool IsClickSuppressed => suppressNextClick;

    internal void ArmClickSuppression()
    {
        suppressNextClick = true;
        suppressUntilFrame = int.MaxValue;
    }

    internal void StartHolding(float now)
    {
        holding = true;
        scheduleIndex = 0;
        nextTriggerAt = now + IntervalSchedule[0];
    }

    internal void StopHolding()
    {
        holding = false;
        scheduleIndex = 0;
        nextTriggerAt = 0f;
    }

    internal void ReleasePointer(int currentFrame)
    {
        StopHolding();
        if (suppressNextClick)
        {
            suppressUntilFrame = currentFrame;
        }
    }

    internal void ExitPointer()
    {
        StopHolding();
    }

    internal bool TryAdvance(float now)
    {
        if (!holding || now < nextTriggerAt)
        {
            return false;
        }

        if (scheduleIndex < IntervalSchedule.Length - 1)
        {
            scheduleIndex++;
        }

        nextTriggerAt = now + IntervalSchedule[scheduleIndex];
        return true;
    }

    internal bool ConsumeClickSuppression(int currentFrame)
    {
        if (!suppressNextClick)
        {
            return false;
        }

        var withinWindow = currentFrame <= suppressUntilFrame;
        suppressNextClick = false;
        suppressUntilFrame = 0;
        return withinWindow;
    }

    internal void Reset()
    {
        StopHolding();
        suppressNextClick = false;
        suppressUntilFrame = 0;
    }
}

internal sealed class BulkAmmoHoldRepeater : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    private static readonly Dictionary<Button, BulkAmmoHoldRepeater> Repeaters = new();

    private BulkAmmoButton? bulkButton;
    private Button? ammoButton;
    private BulkAmmoHoldTimer timer;

    internal static bool TryConsumeSuppressedClick(Button button, PointerEventData? eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
        {
            return false;
        }

        return Repeaters.TryGetValue(button, out var repeater)
            && repeater != null
            && repeater.timer.ConsumeClickSuppression(Time.frameCount);
    }

    internal void Bind(BulkAmmoButton owner, Button button)
    {
        if (ammoButton != null && !ReferenceEquals(ammoButton, button))
        {
            UnregisterButton(ammoButton);
        }

        bulkButton = owner;
        ammoButton = button;
        timer.Reset();
        RegisterButton();
    }

    internal void ResetState()
    {
        timer.Reset();
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left || !CanPurchase())
        {
            return;
        }

        RegisterButton();
        timer.ArmClickSuppression();
        ammoButton!.onClick.Invoke();

        if (CanPurchase())
        {
            timer.StartHolding(Time.unscaledTime);
        }
        else
        {
            timer.StopHolding();
        }
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
        {
            return;
        }

        timer.ReleasePointer(Time.frameCount);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        timer.ExitPointer();
    }

    private void Update()
    {
        if (!timer.IsHolding)
        {
            return;
        }

        if (!Application.isFocused || Mouse.current?.leftButton.isPressed != true || !CanPurchase())
        {
            timer.StopHolding();
            return;
        }

        if (!timer.TryAdvance(Time.unscaledTime))
        {
            return;
        }

        ammoButton!.onClick.Invoke();
        if (!CanPurchase())
        {
            timer.StopHolding();
        }
    }

    private void OnEnable()
    {
        RegisterButton();
    }

    private void OnDisable()
    {
        ClearAndUnregister();
    }

    private void OnDestroy()
    {
        ClearAndUnregister();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
        {
            ClearAndUnregister();
        }
    }

    private bool CanPurchase()
    {
        return Plugin.Instance != null
            && Plugin.Instance.HoldToBuyAmmo.Value
            && bulkButton != null
            && ammoButton != null
            && isActiveAndEnabled
            && ammoButton.isActiveAndEnabled
            && ammoButton.interactable
            && bulkButton.Purchaseable
            && bulkButton.CanAfford();
    }

    private void RegisterButton()
    {
        if (ammoButton != null)
        {
            Repeaters[ammoButton] = this;
        }
    }

    private void ClearAndUnregister()
    {
        timer.Reset();
        if (ammoButton != null)
        {
            UnregisterButton(ammoButton);
        }
    }

    private void UnregisterButton(Button button)
    {
        if (Repeaters.TryGetValue(button, out var current) && ReferenceEquals(current, this))
        {
            Repeaters.Remove(button);
        }
    }
}

internal static class BulkAmmoHoldPatches
{
    private static readonly FieldInfo? AmmoButtonsField = AccessTools.Field(typeof(BulkAmmoShop), "ammoButtons");
    private static readonly FieldInfo? PurchaseAllButtonField = AccessTools.Field(typeof(BulkAmmoShop), "purchaseAllButton");

    private static void AttachRepeater(BulkAmmoButton? bulkButton)
    {
        if (bulkButton == null)
        {
            return;
        }

        var ammoButton = bulkButton.AmmoButton;
        if (ammoButton == null)
        {
            return;
        }

        if (!ammoButton.gameObject.TryGetComponent<BulkAmmoHoldRepeater>(out var repeater))
        {
            repeater = ammoButton.gameObject.AddComponent<BulkAmmoHoldRepeater>();
        }

        repeater.Bind(bulkButton, ammoButton);
    }

    private static void ResetRepeater(BulkAmmoButton? bulkButton)
    {
        var ammoButton = bulkButton != null ? bulkButton.AmmoButton : null;
        if (ammoButton != null && ammoButton.gameObject.TryGetComponent<BulkAmmoHoldRepeater>(out var repeater))
        {
            repeater.ResetState();
        }
    }

    [HarmonyPatch(typeof(BulkAmmoShop), "UIOnEnter")]
    private static class OnEnterShop
    {
        private static void Postfix(BulkAmmoShop __instance)
        {
            if (AmmoButtonsField?.GetValue(__instance) is List<BulkAmmoButton> ammoButtons)
            {
                for (var i = 0; i < ammoButtons.Count; i++)
                {
                    AttachRepeater(ammoButtons[i]);
                }
            }

            if (PurchaseAllButtonField?.GetValue(__instance) is BulkAmmoButton purchaseAllButton)
            {
                AttachRepeater(purchaseAllButton);
            }
        }
    }

    [HarmonyPatch(typeof(BulkAmmoShop), "UIOnExit")]
    private static class OnExitShop
    {
        private static void Prefix(BulkAmmoShop __instance)
        {
            if (AmmoButtonsField?.GetValue(__instance) is List<BulkAmmoButton> ammoButtons)
            {
                for (var i = 0; i < ammoButtons.Count; i++)
                {
                    ResetRepeater(ammoButtons[i]);
                }
            }

            if (PurchaseAllButtonField?.GetValue(__instance) is BulkAmmoButton purchaseAllButton)
            {
                ResetRepeater(purchaseAllButton);
            }
        }
    }

    [HarmonyPatch(typeof(Button), nameof(Button.OnPointerClick))]
    private static class SuppressDuplicateClick
    {
        private static bool Prefix(Button __instance, PointerEventData eventData)
        {
            return !BulkAmmoHoldRepeater.TryConsumeSuppressedClick(__instance, eventData);
        }
    }
}
