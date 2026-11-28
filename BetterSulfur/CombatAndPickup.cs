using System.Collections.Generic;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.World;
using UnityEngine;

namespace BetterSulfur;

[HarmonyPatch(typeof(InteractionManager), nameof(InteractionManager.ManualUpdate))]
internal static class AutoPickup
{
    private delegate bool PickupAction(InteractionManager manager, Pickup pickup);
    private static readonly PickupAction Execute = AccessTools.MethodDelegate<PickupAction>(
        AccessTools.DeclaredMethod(typeof(InteractionManager), "ExecutePickup"));
    internal static bool Active;
    private static float nextScan;

    private static void Postfix(InteractionManager __instance, List<Interactable> ____activeInteractables)
    {
        var game = Plugin.Game;
        if (!Active || game == null || game.gameState != GameState.Running || Time.time < nextScan)
        {
            return;
        }
        var backpack = Plugin.UI?.PlayerBackpackGrid;
        if (backpack == null)
        {
            return;
        }
        nextScan = Time.time + 0.12f;
        var eye = game.PlayerScript.aim.position;
        var radiusSquared = __instance.interactionRadius * __instance.interactionRadius;
        var includeOwnDrops = Plugin.Instance.PickUpOwnDrops.Value;
        for (var i = ____activeInteractables.Count - 1; i >= 0; i--)
        {
            if (i >= ____activeInteractables.Count || ____activeInteractables[i] is not Pickup pickup || pickup == null
                || !pickup.gameObject.activeInHierarchy || (!includeOwnDrops && DroppedItems.IsPlayerDrop(pickup))
                || Time.time < pickup.minPickupTime || !pickup.CanInteract())
            {
                continue;
            }
            var point = pickup.aimPoint != null ? pickup.aimPoint.position : pickup.transform.position;
            if ((point - eye).sqrMagnitude > radiusSquared
                || Physics.Linecast(eye, point, game.geometryOnlyLayer, QueryTriggerInteraction.Ignore))
            {
                continue;
            }
            var item = pickup.ItemSO;
            if (item == null || !item.AllowedInGame || item.automaticPickup)
            {
                continue;
            }
            var size = item.inventorySize;
            if (!item.automaticConsume && backpack.GetPossibleSpace(size, true, true).x < 0
                && backpack.GetPossibleSpace(new Vector2Int(size.y, size.x), true, true).x < 0
                && game.PlayerScript.equipmentManager.GetFreeSlotOfType(item.slotType) == InventorySlot.None)
            {
                continue;
            }
            if (Execute(__instance, pickup))
            {
                __instance.RemoveInteractable(pickup);
            }
        }
    }
}

internal sealed class EnemyHealth
{
    private const float BarWidth = 72f;
    private const float BarHeight = 12f;
    private const float Border = 1f;
    private readonly List<(Vector2 Position, float Current, float Max)> visible = new();
    private GUIStyle? label;

    private void CollectVisible(bool enabled)
    {
        visible.Clear();
        var game = Plugin.Game;
        if (!enabled || game == null || game.gameState != GameState.Running || game.PlayerUnit == null
            || game.IsPlayerAtChurch || game.InSafeZone || EnemyHealthVisibility.IsLuciaDarknessActive())
        {
            return;
        }
        var camera = Camera.main;
        if (camera == null)
        {
            return;
        }
        var eye = camera.transform.position;
        var occluders = game.geometryOnlyLayer.value | game.enemyOcclusionLayers.value;
        foreach (var npc in game.aliveNpcs)
        {
            if (npc == null || !npc.isActiveAndEnabled || npc.Stats == null || npc.unitSO == null
                || npc.IsCivilian || npc.IsProtectedNpc || npc.isHologram
                || !npc.IsHostileTo(game.PlayerUnit) || !game.PlayerUnit.IsHostileTo(npc))
            {
                continue;
            }
            var head = npc.TopOfUnit();
            var top = head + Vector3.up * 0.17f;
            var screen = camera.WorldToScreenPoint(top);
            if ((top - eye).sqrMagnitude > 35f * 35f || !IsOnScreen(camera, screen)
                || EnemyHealthVisibility.IsConcealed(npc))
            {
                continue;
            }
            var center = npc.center != null ? npc.center.position : npc.transform.position;
            var upperBody = Vector3.Lerp(head, center, 0.15f);
            if (!CanSeePoint(camera, eye, upperBody, occluders) && !CanSeePoint(camera, eye, center, occluders))
            {
                continue;
            }
            var current = npc.Stats.GetStatus(EntityAttributes.Status_CurrentHealth);
            var max = npc.Stats.GetAttribute(EntityAttributes.Stat_MaxHealth);
            if (current > 0f && max > 0f)
            {
                visible.Add((new Vector2(screen.x, Screen.height - screen.y), current, max));
            }
        }
    }

    private static bool IsOnScreen(Camera camera, Vector3 screenPoint) =>
        screenPoint.z >= camera.nearClipPlane && screenPoint.z <= camera.farClipPlane
        && camera.pixelRect.Contains(new Vector2(screenPoint.x, screenPoint.y));

    private static bool CanSeePoint(Camera camera, Vector3 eye, Vector3 target, int occluders) =>
        IsOnScreen(camera, camera.WorldToScreenPoint(target))
        && !Physics.Linecast(eye, target, occluders, QueryTriggerInteraction.Ignore);

    internal void Draw(bool enabled)
    {
        CollectVisible(enabled);
        if (visible.Count == 0)
        {
            return;
        }
        label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 14 };
        var color = GUI.color;
        foreach (var entry in visible)
        {
            var bar = new Rect(entry.Position.x - BarWidth * 0.5f, entry.Position.y, BarWidth, BarHeight);
            GUI.color = new Color(0.08f, 0.04f, 0.03f, 0.88f);
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = new Color(0.88f, 0.21f, 0.15f);
            var fillWidth = (BarWidth - 2 * Border) * Mathf.Clamp01(entry.Current / entry.Max);
            GUI.DrawTexture(new Rect(bar.x + Border, bar.y + Border, fillWidth, BarHeight - 2 * Border), Texture2D.whiteTexture);
            var text = $"{Mathf.CeilToInt(entry.Current)} / {Mathf.CeilToInt(entry.Max)}";
            GUI.color = Color.black;
            GUI.Label(new Rect(bar.x + 1, bar.y - 17, bar.width, 17), text, label);
            GUI.color = Color.white;
            GUI.Label(new Rect(bar.x, bar.y - 18, bar.width, 17), text, label);
        }
        GUI.color = color;
    }
}
