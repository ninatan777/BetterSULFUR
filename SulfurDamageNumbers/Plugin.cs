using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Bootstrap;
using HarmonyLib;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using PerfectRandom.Sulfur.Core.Units;
using SulfurModConfig;
using UnityEngine;

namespace SulfurDamageNumbers;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInProcess("Sulfur.exe")]
[BepInDependency(ModConfigGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "local.sulfur.damagenumbers";
    public const string PluginName = "SULFUR Damage Numbers";
    public const string PluginVersion = "1.3.2";
    private const string ModConfigGuid = "local.sulfur.modconfig";
    private const int MinimumFontSize = 8;
    private const int MaximumFontSize = 160;
    private const float MinimumHitSpread = 0.1f;
    private const float MaximumHitSpread = 3f;
    private const int PositionAttempts = 16;
    private const int NormalSizePercent = 100;
    private const int TypedDamageSizePercent = 85;
    private const int CriticalSizePercent = 115;

    private static readonly Color CriticalColor = new(1f, 0.86f, 0.38f);
    private static readonly GUIContent CriticalMarker = new("!");
    private static readonly ConditionalWeakTable<Unit, DamageReceiptListener> DamageListeners = new();
    private static readonly List<DamageNumber> ActiveNumbers = new();
    private static Plugin? instance;

    private ConfigEntry<int> fontSize = null!;
    private ConfigEntry<bool> showDamageNumbers = null!;
    private ConfigEntry<float> lifetime = null!;
    private ConfigEntry<float> riseSpeed = null!;
    private ConfigEntry<float> hitSpread = null!;
    private IDisposable? menuRegistration;
    private int activeFontSize;
    private bool activeDamageNumbers;
    private float activeLifetime;
    private float activeRiseSpeed;
    private float activeHitSpread;
    private Harmony? harmony;
    private GUIStyle? textStyle;

    private void Awake()
    {
        showDamageNumbers = Config.Bind("Damage Numbers", "Enabled", true);
        fontSize = Config.Bind("Damage Numbers", "Font Size", 26,
            new ConfigDescription("Screen-space font size for damage numbers.", new AcceptableValueRange<int>(MinimumFontSize, MaximumFontSize)));
        lifetime = Config.Bind("Damage Numbers", "Lifetime Seconds", 0.9f,
            new ConfigDescription("How long each number stays visible.", new AcceptableValueRange<float>(0.25f, 3f)));
        riseSpeed = Config.Bind("Damage Numbers", "Rise Speed", 0.75f,
            new ConfigDescription("World-space rise speed in units per second.", new AcceptableValueRange<float>(0.1f, 3f)));
        hitSpread = Config.Bind("Damage Numbers", "Hit Spread", 0.7f,
            new ConfigDescription("Maximum random distance from the hit point, in world units.", new AcceptableValueRange<float>(MinimumHitSpread, MaximumHitSpread)));

        var receiveDamage = AccessTools.Method(typeof(Unit), "ReceiveDamage", new[]
        {
            typeof(float),
            typeof(DamageSourceData),
            typeof(Hitmesh.Data),
            typeof(Vector3?)
        });
        var damageReceived = AccessTools.DeclaredField(typeof(Unit), "onDamageRecieved");
        if (receiveDamage == null || receiveDamage.ReturnType != typeof(bool)
            || damageReceived == null || damageReceived.FieldType != typeof(Unit.OnDamageRecieved))
        {
            Logger.LogWarning("The damage event has changed. Damage numbers were not enabled.");
            return;
        }

        instance = this;
        harmony = new Harmony(PluginGuid);
        harmony.Patch(receiveDamage, prefix: new HarmonyMethod(typeof(Plugin), nameof(WatchNpcDamage)));
        ReloadOptions();
        if (Chainloader.PluginInfos.ContainsKey(ModConfigGuid))
        {
            RegisterOptions();
        }
        Logger.LogInfo("Watching enemy damage events for floating damage numbers.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RegisterOptions()
    {
        menuRegistration = ModConfigMenu.Register(this, new ModConfigLabel("Damage Numbers", "伤害数字"), ReloadOptions,
            ModConfigOption.Toggle(showDamageNumbers, new ModConfigLabel("Show damage numbers", "显示伤害数字")),
            ModConfigOption.Slider(fontSize, new ModConfigLabel("Font Size", "数字大小"), MinimumFontSize, MaximumFontSize),
            ModConfigOption.Slider(lifetime, new ModConfigLabel("Lifetime (s)", "显示时长（秒）"), 0.25f, 3f, 0.05f),
            ModConfigOption.Slider(riseSpeed, new ModConfigLabel("Rise Speed", "上浮速度"), 0.1f, 3f, 0.05f),
            ModConfigOption.Slider(hitSpread, new ModConfigLabel("Hit Spread", "命中散开距离"), MinimumHitSpread, MaximumHitSpread, 0.05f));
    }

    private void ReloadOptions()
    {
        activeDamageNumbers = showDamageNumbers.Value;
        if (!activeDamageNumbers)
        {
            ActiveNumbers.Clear();
        }
        activeFontSize = fontSize.Value;
        activeLifetime = lifetime.Value;
        activeRiseSpeed = riseSpeed.Value;
        activeHitSpread = hitSpread.Value;
        Logger.LogInfo($"Damage number options applied: size={activeFontSize}, lifetime={activeLifetime}, rise speed={activeRiseSpeed}, hit spread={activeHitSpread}");
    }

    private void OnDestroy()
    {
        menuRegistration?.Dispose();
        harmony?.UnpatchSelf();
        ActiveNumbers.Clear();
        instance = null;
    }

    private void Update()
    {
        for (var i = ActiveNumbers.Count - 1; i >= 0; i--)
        {
            var number = ActiveNumbers[i];
            number.Age += Time.unscaledDeltaTime;
            if (number.Age >= activeLifetime)
            {
                ActiveNumbers.RemoveAt(i);
            }
        }
    }

    private void OnGUI()
    {
        if (ActiveNumbers.Count == 0)
        {
            return;
        }

        var camera = Camera.main;
        if (camera == null)
        {
            return;
        }

        EnsureTextStyle();
        var previousGuiColor = GUI.color;
        try
        {
            GUI.color = Color.white;
            foreach (var number in ActiveNumbers)
            {
                var worldPosition = number.Position + Vector3.up * (number.Age * activeRiseSpeed);
                var screenPosition = camera.WorldToScreenPoint(worldPosition);
                if (screenPosition.z <= 0f)
                {
                    continue;
                }

                var alpha = Mathf.Clamp01(1f - number.Age / activeLifetime);
                DrawNumber(new Vector2(screenPosition.x, Screen.height - screenPosition.y), number, alpha);
            }
        }
        finally
        {
            GUI.color = previousGuiColor;
        }
    }

    private void DrawNumber(Vector2 position, DamageNumber number, float alpha)
    {
        var style = textStyle!;
        var size = GetFontSize(number.SizePercent);
        style.fontSize = size;
        var rect = GetLabelRect(position, number.CharacterCount, size);
        if (!number.ShowCriticalMarker)
        {
            DrawLabel(rect, number.Content, number.Color, alpha);
            return;
        }

        var numberWidth = style.CalcSize(number.Content).x;
        var markerWidth = style.CalcSize(CriticalMarker).x;
        rect.x = position.x - (numberWidth + markerWidth) * 0.5f;
        rect.width = numberWidth;
        DrawLabel(rect, number.Content, number.Color, alpha);
        rect.x += numberWidth;
        rect.width = markerWidth;
        DrawLabel(rect, CriticalMarker, CriticalColor, alpha);
    }

    private void DrawLabel(Rect rect, GUIContent content, Color color, float alpha)
    {
        var style = textStyle!;
        style.normal.textColor = new Color(0f, 0f, 0f, alpha * 0.9f);
        GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), content, style);
        style.normal.textColor = new Color(color.r, color.g, color.b, alpha);
        GUI.Label(rect, content, style);
    }

    private void EnsureTextStyle()
    {
        textStyle ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = UnityEngine.FontStyle.Bold,
            wordWrap = false,
            richText = false
        };
    }

    private static void WatchNpcDamage(Unit __instance)
    {
        if (instance == null || __instance == null || !(__instance is Npc))
        {
            return;
        }

        var listener = DamageListeners.GetValue(__instance, _ => new DamageReceiptListener());
        listener.Subscribe(__instance);
    }

    private static void ShowDamage(Unit unit, float damage, DamageSourceData sourceData, Vector3? collisionPoint)
    {
        if (instance == null || !instance.activeDamageNumbers || unit == null || damage <= 0f || !(unit is Npc)
            || (!sourceData.isPlayer && !(sourceData.sourceUnit != null && sourceData.sourceUnit.isPlayer)))
        {
            return;
        }

        var hitPosition = collisionPoint ?? (unit.transform.position + Vector3.up * 1.25f);
        var (color, sizePercent, showCriticalMarker) = GetDamageAppearance(sourceData.damageType, sourceData.isCritical);
        var text = Mathf.Max(1, Mathf.RoundToInt(damage)).ToString();
        var characterCount = text.Length + (showCriticalMarker ? 1 : 0);
        var position = instance.FindDisplayPosition(hitPosition, characterCount, sizePercent);
        ActiveNumbers.Add(new DamageNumber(position, text, color, sizePercent, showCriticalMarker));
        if (ActiveNumbers.Count > 80)
        {
            ActiveNumbers.RemoveAt(0);
        }
    }

    private static (Color Color, int SizePercent, bool ShowCriticalMarker) GetDamageAppearance(DamageTypes damageType, bool isCritical)
    {
        Color typeColor = damageType switch
        {
            DamageTypes.Electric => new Color32(255, 255, 41, 255),
            DamageTypes.Explosive => new Color32(255, 156, 66, 255),
            DamageTypes.Fire => new Color32(255, 72, 64, 255),
            DamageTypes.Frost => new Color32(172, 233, 255, 255),
            DamageTypes.Holy => new Color32(255, 248, 208, 255),
            DamageTypes.Physics => new Color32(216, 185, 154, 255),
            DamageTypes.Poison => new Color32(120, 235, 75, 255),
            DamageTypes.Punish => new Color32(255, 144, 195, 255),
            DamageTypes.Shadow => new Color32(213, 164, 255, 255),
            DamageTypes.Suffocate => new Color32(156, 174, 182, 255),
            DamageTypes.Water => new Color32(76, 169, 255, 255),
            DamageTypes.Sacrifice => new Color32(240, 92, 196, 255),
            DamageTypes.Dark => new Color32(141, 122, 217, 255),
            DamageTypes.Bleed => new Color32(223, 48, 102, 255),
            _ => Color.white
        };
        var hasTypeColor = typeColor != Color.white;

        if (isCritical || damageType == DamageTypes.Critical)
        {
            return (hasTypeColor ? typeColor : CriticalColor, CriticalSizePercent, hasTypeColor);
        }

        return (typeColor, hasTypeColor ? TypedDamageSizePercent : NormalSizePercent, false);
    }

    private Vector3 FindDisplayPosition(Vector3 hitPosition, int characterCount, int sizePercent)
    {
        var camera = Camera.main;
        if (camera == null)
        {
            return hitPosition + UnityEngine.Random.insideUnitSphere * activeHitSpread;
        }

        var size = GetFontSize(sizePercent);
        var leastOverlapping = hitPosition;
        var fewestOverlaps = int.MaxValue;
        for (var attempt = 0; attempt < PositionAttempts; attempt++)
        {
            var direction = UnityEngine.Random.insideUnitCircle.normalized;
            if (direction.sqrMagnitude < 0.01f)
            {
                direction = Vector2.right;
            }

            var distance = UnityEngine.Random.Range(activeHitSpread * 0.35f, activeHitSpread);
            var candidate = hitPosition
                + camera.transform.right * (direction.x * distance)
                + camera.transform.up * (direction.y * distance);
            var candidateRect = GetScreenRect(camera, candidate, characterCount, size);
            var overlaps = 0;
            foreach (var active in ActiveNumbers)
            {
                var activePosition = active.Position + Vector3.up * (active.Age * activeRiseSpeed);
                if (candidateRect.Overlaps(GetScreenRect(camera, activePosition, active.CharacterCount, GetFontSize(active.SizePercent))))
                {
                    overlaps++;
                }
            }

            if (overlaps == 0)
            {
                return candidate;
            }

            if (overlaps < fewestOverlaps)
            {
                fewestOverlaps = overlaps;
                leastOverlapping = candidate;
            }
        }

        return leastOverlapping;
    }

    private int GetFontSize(int sizePercent) => Mathf.RoundToInt(activeFontSize * sizePercent / 100f);

    private static Rect GetScreenRect(Camera camera, Vector3 worldPosition, int characterCount, int size)
    {
        var screenPosition = camera.WorldToScreenPoint(worldPosition);
        var position = new Vector2(screenPosition.x, Screen.height - screenPosition.y);
        return GetLabelRect(position, characterCount, size);
    }

    private static Rect GetLabelRect(Vector2 position, int characterCount, int size)
    {
        var width = Mathf.Max(size * 2f, characterCount * size * 0.8f);
        return new Rect(position.x - width / 2f, position.y - size, width, size * 2f);
    }

    private sealed class DamageReceiptListener
    {
        private bool subscribed;

        internal void Subscribe(Unit unit)
        {
            if (subscribed)
            {
                return;
            }

            unit.onDamageRecieved += ShowDamage;
            subscribed = true;
        }
    }

    private sealed class DamageNumber
    {
        internal readonly Vector3 Position;
        internal readonly GUIContent Content;
        internal readonly Color Color;
        internal readonly int SizePercent;
        internal readonly bool ShowCriticalMarker;
        internal int CharacterCount => Content.text.Length + (ShowCriticalMarker ? 1 : 0);
        internal float Age;

        internal DamageNumber(Vector3 position, string text, Color color, int sizePercent, bool showCriticalMarker)
        {
            Position = position;
            Content = new GUIContent(text);
            Color = color;
            SizePercent = sizePercent;
            ShowCriticalMarker = showCriticalMarker;
        }
    }
}
