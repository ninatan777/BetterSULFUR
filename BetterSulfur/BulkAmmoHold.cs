/*
 * ============================================================================
 * 【模块导读】大号弹药箱长按左键连续购买（对应版本：v0.19）
 * ============================================================================
 * 负责功能：
 *   在游戏的大号弹药箱界面（BulkAmmoShop），原本买大量弹药必须疯狂点鼠标左键。
 *   本模块为“单个弹药购买按钮”和“全部购买按钮”都挂上了长按连发组件：
 *   按住鼠标左键立刻买第一份，继续按住就会按 5 档加速曲线越买越快；
 *   一旦松开左键、鼠标移出按钮、切出游戏窗口、钱不够或弹药买满，立刻停下。
 *
 * 切入的游戏原版点位：
 *   - BulkAmmoShop.UIOnEnter（后置补丁 Postfix）：进入弹药箱界面时给所有购买按钮挂载连发组件
 *   - BulkAmmoShop.UIOnExit（前置补丁 Prefix）：离开界面前复位连发状态，防残留连购
 *   - Button.OnPointerClick（前置拦截 Prefix）：拦截“按下瞬间已手动买过 1 次，松手时 Unity 又补发 1 次 Click”导致的双击多买问题
 *
 * 【常见可调参数】
 *   - BulkAmmoHoldTimer.IntervalSchedule（第 39 行）：
 *     当前为 `{ 0.45f, 0.30f, 0.20f, 0.14f, 0.10f }`（单位：秒）。
 *     第 1 项 0.45f 是“按下第一下后等多久开始连发”（防误触），后面逐档缩短直到最高每秒 10 次（0.10 秒/次）。
 *     想要更快连购可以把末尾改成 `0.06f`；怕轻轻一点就触发连购可以把第一项调大到 `0.60f`。
 * ============================================================================
 */
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PerfectRandom.Sulfur.Gameplay;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BetterSulfur;

// 纯逻辑计时与防双击状态机（结构体，不依赖 MonoBehaviour，逻辑干净且易于单独测试）。
internal struct BulkAmmoHoldTimer
{
    // 5 档连购加速间隔曲线（单位：秒）：
    // 按下触发第 1 次后，依次等待 0.45s -> 0.30s -> 0.20s -> 0.14s -> 0.10s，之后稳定保持 0.10s/次。
    internal static readonly float[] IntervalSchedule = { 0.45f, 0.30f, 0.20f, 0.14f, 0.10f };

    private bool holding;           // 当前是否处于按住连发态
    private int scheduleIndex;      // 当前走到加速曲线的第几档（0 ~ IntervalSchedule.Length - 1）
    private float nextTriggerAt;    // 下一次自动触发购买的时间戳（使用 unscaledTime）
    private bool suppressNextClick; // 是否需要吞掉接下来 Unity 补发的一次 OnPointerClick
    private int suppressUntilFrame; // 允许吞掉 Click 的最晚帧号（同帧防双击窗口，见下方说明）

    internal bool IsHolding => holding;
    internal float NextTriggerAt => nextTriggerAt;
    internal bool IsClickSuppressed => suppressNextClick;

    // 第一步（按下瞬间）：武装“吞点击”保险。
    // 为什么需要同帧防双击窗口：
    //   我们在 OnPointerDown 按下时就立刻主动调了 onClick.Invoke() 买第一份；
    //   但当你松开鼠标左键时，Unity UGUI 会在同一帧依次触发 OnPointerUp -> OnPointerClick！
    //   如果不拦截这一次 OnPointerClick，你哪怕只是“轻点一下”也会瞬间买 2 份弹药！
    //   所以按下时先把窗口设为无限大（int.MaxValue），等松手（ReleasePointer）时把窗口收紧到“当前这一帧”，
    //   紧接着同帧到来的 OnPointerClick 就会被精准吃掉，而下一帧的新点击完全不受影响。
    internal void ArmClickSuppression()
    {
        suppressNextClick = true;
        suppressUntilFrame = int.MaxValue;
    }

    // 进入长按连购态，从第 0 档（0.45 秒）开始倒计时。
    internal void StartHolding(float now)
    {
        holding = true;
        scheduleIndex = 0;
        nextTriggerAt = now + IntervalSchedule[0];
    }

    // 仅停止长按连发，保留防双击标志（防止刚买完最后一份停住后，松手又多触发一次 Click）。
    internal void StopHolding()
    {
        holding = false;
        scheduleIndex = 0;
        nextTriggerAt = 0f;
    }

    // 鼠标左键松开时调用：停止连发，并把防双击窗口锁定到“当前帧”（只吃掉紧随其后的同帧 Click）。
    internal void ReleasePointer(int currentFrame)
    {
        StopHolding();
        if (suppressNextClick)
        {
            suppressUntilFrame = currentFrame;
        }
    }

    // 鼠标移出按钮区域时立即停止连发。
    internal void ExitPointer()
    {
        StopHolding();
    }

    // 每帧推进计时器：如果到了下一次触发时间，则升级一档加速曲线并预约下次时间，返回 true 通知外部买一次。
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

    // 消费一次防双击标记：仅当处于有效帧窗口内返回 true（告诉补丁拦掉这次重复点击），且用完立刻复位。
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

    // 彻底清空状态（切界面、失焦、重新绑定按钮时调用）。
    internal void Reset()
    {
        StopHolding();
        suppressNextClick = false;
        suppressUntilFrame = 0;
    }
}

// 挂载到原版 UGUI Button 上的连发器组件，通过 Unity EventSystem 接口接收鼠标按下/松开/移出事件。
internal sealed class BulkAmmoHoldRepeater : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    // 静态索引表：让全局的 Button.OnPointerClick 补丁能以 O(1) 速度查到某个 Button 有没有挂载本连发器。
    private static readonly Dictionary<Button, BulkAmmoHoldRepeater> Repeaters = new();

    private BulkAmmoButton? bulkButton; // 游戏原版弹药按钮业务组件（提供 Purchaseable、CanAfford 等判断）
    private Button? ammoButton;         // 底层 Unity UGUI Button（提供 onClick 事件）
    private BulkAmmoHoldTimer timer;

    // 供下方 Harmony 补丁 SuppressDuplicateClick 调用：判断这次左键 Click 是否需要被拦截。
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

    // 把连发器与对应的游戏按钮绑定起来（进入弹药箱 UI 时调用）。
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

    // 鼠标左键刚按下按钮：立刻执行第 1 次购买，然后启动长按倒计时。
    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left || !CanPurchase())
        {
            return;
        }

        RegisterButton();
        // 先武装防双击，再手动触发一次原版 onClick，确保哪怕点击回调里马上关闭按钮也能正确拦截后续 Click。
        timer.ArmClickSuppression();
        ammoButton!.onClick.Invoke();

        // 买完第一份后如果还能继续买（还有钱、没满仓），就正式开始长按连购倒计时。
        if (CanPurchase())
        {
            timer.StartHolding(Time.unscaledTime);
        }
        else
        {
            timer.StopHolding();
        }
    }

    // 鼠标左键松开：立刻停止连发并收紧同帧防双击窗口。
    public void OnPointerUp(PointerEventData eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
        {
            return;
        }

        timer.ReleasePointer(Time.frameCount);
    }

    // 鼠标指针移出按钮边界：立刻停止连发，避免划出按钮还继续扣钱。
    public void OnPointerExit(PointerEventData eventData)
    {
        timer.ExitPointer();
    }

    // 每帧检查长按状态：多重安全守卫 + 驱动计时器连续调用 onClick。
    private void Update()
    {
        if (!timer.IsHolding)
        {
            return;
        }

        // 防坑三重保险：只要窗口失焦、硬件左键已松开、或者买不起/买满了，立刻中止连发。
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

    // Unity 生命周期钩子：组件启用时注册，禁用/销毁/切出游戏窗口时立刻清空状态并注销，防止卡死或内存泄漏。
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

    // 综合校验是否允许继续购买：配置开关开启、按钮可用且可交互、原版业务允许购买且玩家金钱足够。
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

// Harmony 补丁集合：负责在弹药箱界面开关时自动挂载/重置连发器，并拦截重复点击。
internal static class BulkAmmoHoldPatches
{
    // 原版 BulkAmmoShop 用来存放单种弹药按钮列表与“全部购买”按钮的私有字段。
    private static readonly FieldInfo? AmmoButtonsField = AccessTools.Field(typeof(BulkAmmoShop), "ammoButtons");
    private static readonly FieldInfo? PurchaseAllButtonField = AccessTools.Field(typeof(BulkAmmoShop), "purchaseAllButton");

    // 给单个弹药按钮挂上（或复用已有的）BulkAmmoHoldRepeater 组件并绑定。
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

    // Harmony 后置补丁：在原版 BulkAmmoShop.UIOnEnter() 初始化完所有按钮后，逐一挂上长按连发器。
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

    // Harmony 前置补丁：在原版 BulkAmmoShop.UIOnExit() 关闭弹药箱前，先把所有按钮的连发状态清零。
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

    // Harmony 前置拦截补丁：插队在 Unity UGUI Button.OnPointerClick 之前。
    // 为什么拦在这里：因为 OnPointerDown 已经替你买完第一份了，松手时 Unity 原生会再派发一次 OnPointerClick；
    // TryConsumeSuppressedClick 返回 true 时，本 Prefix 返回 false 拦掉这次重复点击，非弹药箱按钮则直接放行（返回 true）。
    [HarmonyPatch(typeof(Button), nameof(Button.OnPointerClick))]
    private static class SuppressDuplicateClick
    {
        private static bool Prefix(Button __instance, PointerEventData eventData)
        {
            return !BulkAmmoHoldRepeater.TryConsumeSuppressedClick(__instance, eventData);
        }
    }
}
