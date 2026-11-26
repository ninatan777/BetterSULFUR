using System.Globalization;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.Stats;
using UnityEngine;

namespace BetterSulfur;

internal sealed class OxygenHud
{
    private static readonly Color FullColor = new Color32(64, 174, 255, 255);
    private static readonly Color EmptyColor = new Color32(255, 67, 67, 255);
    private static readonly Color FrameColor = new Color32(204, 222, 237, 255);
    private static readonly Color TrackColor = new Color32(14, 18, 25, 230);

    private readonly GUIContent secondsContent = new();
    private GUIStyle? secondsStyle;
    private int displayedTenths = -1;

    internal Rect? Draw()
    {
        var game = Plugin.Game;
        if (game == null || game.gameState != GameState.Running)
        {
            return null;
        }

        var player = game.PlayerUnit;
        if (player == null || !player.IsAlive || !player.isSubmerged || player.Stats == null)
        {
            return null;
        }

        var remaining = Mathf.Max(0f, player.Stats.GetStatus(EntityAttributes.Status_AirInLungs));
        var capacity = player.Stats.GetAttribute(EntityAttributes.Stat_LungCapacity);
        var fraction = capacity > 0f ? Mathf.Clamp01(remaining / capacity) : 0f;
        var depleted = remaining <= 0f;

        var scale = Mathf.Clamp(Screen.height / 1080f, 0.65f, 2f);
        var width = Mathf.Min(300f * scale, Screen.width * 0.8f);
        var height = 28f * scale;
        var frame = new Rect((Screen.width - width) * 0.5f, Screen.height * 0.89f - height * 0.5f, width, height);
        var border = Mathf.Max(1f, Mathf.Round(2f * scale));
        var track = new Rect(frame.x + border, frame.y + border, frame.width - 2f * border, frame.height - 2f * border);

        var originalColor = GUI.color;
        DrawRect(frame, depleted ? EmptyColor : FrameColor);
        DrawRect(track, TrackColor);

        if (depleted)
        {
            DrawRect(new Rect(frame.center.x - 2f * scale, frame.center.y - 9f * scale, 4f * scale, 12f * scale), EmptyColor);
            DrawRect(new Rect(frame.center.x - 2f * scale, frame.center.y + 5f * scale, 4f * scale, 4f * scale), EmptyColor);
        }
        else
        {
            var fill = new Rect(track.x, track.y, track.width * fraction, track.height);
            DrawRect(fill, Color.Lerp(EmptyColor, FullColor, fraction));
        }

        // Keep the last positive fraction of a second distinct from the depleted state.
        var tenths = Mathf.CeilToInt(remaining * 10f);
        if (tenths != displayedTenths)
        {
            displayedTenths = tenths;
            secondsContent.text = (tenths / 10f).ToString("F1", CultureInfo.InvariantCulture);
        }

        secondsStyle ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = UnityEngine.FontStyle.Bold,
            padding = new RectOffset(),
            normal = { textColor = Color.white }
        };
        secondsStyle.fontSize = Mathf.RoundToInt(22f * scale);
        var label = new Rect(frame.x, frame.yMin - 28f * scale, frame.width, 26f * scale);
        GUI.color = Color.black;
        GUI.Label(new Rect(label.x + scale, label.y + scale, label.width, label.height), secondsContent, secondsStyle);
        GUI.color = Color.white;
        GUI.Label(label, secondsContent, secondsStyle);
        GUI.color = originalColor;

        return Rect.MinMaxRect(frame.xMin, label.yMin, frame.xMax, frame.yMax);
    }

    private static void DrawRect(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
    }
}
