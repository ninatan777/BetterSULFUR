using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Units;
using PerfectRandom.Sulfur.Gameplay;

namespace BetterSulfur;

internal static class EnemyHealthVisibility
{
    private static readonly AccessTools.FieldRef<Npc, float> Opacity =
        AccessTools.FieldRefAccess<Npc, float>("unitOpacity");
    private static readonly AccessTools.FieldRef<Npc, float> TargetOpacity =
        AccessTools.FieldRefAccess<Npc, float>("unitTargetOpacity");
    private static readonly AccessTools.FieldRef<BlackGuildMaiden, bool> MaidenHasSpawned =
        AccessTools.FieldRefAccess<BlackGuildMaiden, bool>("hasSpawned");

    private static readonly HashSet<BossFightHelper> DarkLuciaFights = new();

    internal static bool IsConcealed(Npc npc)
    {
        if (npc.isInvisible || npc.HiddenMode)
        {
            return true;
        }

        var id = npc.unitSO.id;
        if (id == UnitIds.GhostApparition || id == UnitIds.GhostPoltergeist || id == UnitIds.GhostWraith)
        {
            return Opacity(npc) <= 0f || TargetOpacity(npc) <= 0f;
        }
        if (id == UnitIds.HellshrewDigga && npc.TryGetComponent<HellShrewDigga>(out var digga))
        {
            return digga.InGround;
        }
        if (id == UnitIds.HellshrewSnipa && npc.TryGetComponent<HellShrewSnipa>(out var snipa))
        {
            return snipa.IsHidden;
        }
        if (id == UnitIds.Terrorbaum && npc.TryGetComponent<TerrorbaumBossFightHelper>(out var terrorbaum))
        {
            return terrorbaum.isUnderground;
        }
        return id == UnitIds.BlackGuildMaiden && npc.TryGetComponent<BlackGuildMaiden>(out var maiden)
            && !MaidenHasSpawned(maiden);
    }

    internal static bool IsLuciaDarknessActive()
    {
        DarkLuciaFights.RemoveWhere(fight => fight == null);
        foreach (var fight in DarkLuciaFights)
        {
            if (fight.isActiveAndEnabled)
            {
                return true;
            }
        }
        return false;
    }

    [HarmonyPatch]
    private static class LuciaLights
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(LuciaBossFightHelper), "ToggleDarkness", new[] { typeof(bool) });
            yield return AccessTools.DeclaredMethod(typeof(LuciaBossEndlessHelper), "ToggleDarkness", new[] { typeof(bool) });
        }

        private static void Postfix(BossFightHelper __instance, bool __0)
        {
            if (__0)
            {
                DarkLuciaFights.Add(__instance);
            }
            else
            {
                DarkLuciaFights.Remove(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(LuciaBossFightHelper), "OnBossDead")]
    private static class StoryLuciaDeath
    {
        private static void Postfix(LuciaBossFightHelper __instance) => DarkLuciaFights.Remove(__instance);
    }
}
