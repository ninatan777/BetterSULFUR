using System;
using HarmonyLib;
using NodeCanvas.DialogueTrees;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Units;
using UnityEngine.InputSystem;

namespace BetterSulfur;

[HarmonyPatch(typeof(DialogController), "Update")]
internal static class DialogueEscape
{
    private static readonly Action<DialogController, bool> ToggleWaitIcon =
        AccessTools.MethodDelegate<Action<DialogController, bool>>(
            AccessTools.Method(typeof(DialogController), "ToggleWaitForInputIcon"));

    private static bool Prefix(DialogController __instance, DialogueTree ___currentDialogueTree, ref bool ___InChoices)
    {
        if (Keyboard.current?.escapeKey.wasPressedThisFrame != true || ___currentDialogueTree == null
            || !___currentDialogueTree.isRunning || ___currentDialogueTree.isPaused
            || DialogueTree.currentDialogue != ___currentDialogueTree)
        {
            return true;
        }

        var game = Plugin.Game;
        var ui = Plugin.UI;
        if (game == null || game.PlayerScript == null || game.PlayerScript.dialogController != __instance
            || game.gameState != GameState.Paused || !game.IsGamePausedByState(LockStatePadlock.Dialog)
            || game.IsGamePausedByState(LockStatePadlock.Paused) || ui == null
            || ui.InventoryUI.IsOpened || ui.informationDialogsActive.Count != 0
            || game.PlayerActions.Inventory.CloseInventoryAlternative.WasPerformedThisFrame()
            || game.PlayerActions.Inventory.CloseInventory.WasPerformedThisFrame())
        {
            return true;
        }

        var speaker = __instance.CurrentSpeakable;
        var player = game.PlayerUnit;
        if (speaker == null || !speaker.InDialog || !(speaker.unit is Npc npc) || npc == null
            || npc.unitSO == null || npc.IsBoss || npc.dialog == null || npc.dialog.graph != ___currentDialogueTree
            || player == null || player.unitSO == null)
        {
            return true;
        }

        // Civilian and protected NPCs can use factions with one-way hostility.
        if (!npc.IsProtectedNpc && !npc.unitSO.isCivilian && npc.IsHostileTo(player) && player.IsHostileTo(npc))
        {
            return true;
        }

        // Finishing the tree clears the buttons, so stop choice navigation first.
        ___InChoices = false;
        __instance.NavigateDialogOptions(0);
        ToggleWaitIcon(__instance, false);
        speaker.ToggleTalkingAnimation(false);
        ___currentDialogueTree.Stop(success: false);
        return false;
    }
}
