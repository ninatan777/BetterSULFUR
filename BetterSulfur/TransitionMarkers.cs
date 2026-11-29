using System.Collections.Generic;
using System.IO;
using PerfectRandom.Sulfur.Core;
using PerfectRandom.Sulfur.Core.LevelGeneration;
using PerfectRandom.Sulfur.Core.World;
using UnityEngine;

namespace BetterSulfur;

internal sealed class TransitionMarkers
{
    private const float DisplayDuration = 4f;
    private const float FadeDuration = 0.6f;
    private static readonly Color ExitColor = new Color32(255, 208, 93, 255);
    private static readonly Color DoorColor = new Color32(150, 213, 255, 255);
    private readonly List<(NextLevelTrigger Trigger, Collider Volume)> exits = new();
    private readonly List<Interactable> doors = new();
    private readonly List<Rect> drawnBounds = new();
    private GameObject? player;
    private float visibleUntil;
    private Texture2D? icon;

    internal void Update(GameManager? game, bool enabled, bool pressed)
    {
        if (!enabled || game == null || game.gameState != GameState.Running || game.PlayerUnit == null || game.PlayerObject == null)
        {
            Clear();
            return;
        }
        if (player != game.PlayerObject || Time.unscaledTime >= visibleUntil)
        {
            Clear();
        }
        if (!pressed || game.PlayerControllerLocked)
        {
            return;
        }

        Clear();
        icon ??= LoadIcon();
        player = game.PlayerObject;
        visibleUntil = Time.unscaledTime + DisplayDuration;
        foreach (var exit in Object.FindObjectsByType<NextLevelTrigger>(FindObjectsSortMode.None))
        {
            if (!exit.isActiveAndEnabled)
            {
                continue;
            }
            foreach (var volume in exit.GetComponents<Collider>())
            {
                if (IsTrigger(volume))
                {
                    exits.Add((exit, volume));
                    break;
                }
            }
        }
        foreach (var door in game.doorBlockers)
        {
            // HoldingInteractable disables its behaviour while waiting for the player to hold F.
            if (door != null && door.gameObject.activeInHierarchy)
            {
                doors.Add(door);
            }
        }
        foreach (var door in Object.FindObjectsByType<OpenableDoor>(FindObjectsSortMode.None))
        {
            if (door.isActiveAndEnabled)
            {
                doors.Add(door);
            }
        }

        var origin = game.PlayerPosition;
        exits.Sort((left, right) => (left.Volume.bounds.center - origin).sqrMagnitude.CompareTo((right.Volume.bounds.center - origin).sqrMagnitude));
        doors.Sort((left, right) => (DoorPosition(left) - origin).sqrMagnitude.CompareTo((DoorPosition(right) - origin).sqrMagnitude));
    }

    internal void Draw(GameManager? game)
    {
        var remaining = visibleUntil - Time.unscaledTime;
        if (remaining <= 0f || icon == null || player == null || game == null || game.PlayerObject != player
            || game.gameState != GameState.Running || game.PlayerUnit == null || game.currentCamera is not { } camera || camera == null)
        {
            return;
        }

        var pixelRect = camera.pixelRect;
        var center = new Vector2(pixelRect.center.x, Screen.height - pixelRect.center.y);
        var size = Mathf.Clamp(pixelRect.height * 0.034f, 22f, 46f);
        var halfExtent = new Vector2(pixelRect.width, pixelRect.height) * 0.5f - Vector2.one * (size * 1.2f);
        if (halfExtent.x <= 0f || halfExtent.y <= 0f)
        {
            return;
        }

        var opacity = Mathf.Clamp01(remaining / FadeDuration);
        var originalColor = GUI.color;
        drawnBounds.Clear();
        foreach (var (trigger, volume) in exits)
        {
            if (trigger != null && trigger.isActiveAndEnabled && volume != null && IsTrigger(volume))
            {
                DrawMarker(camera, center, halfExtent, volume.bounds.center, size, ExitColor, opacity);
            }
        }
        foreach (var door in doors)
        {
            if (door != null && door.gameObject.activeInHierarchy && !door.interactionConsumed
                && (door is DoorBlocker || door.enabled) && door.CanInteract())
            {
                DrawMarker(camera, center, halfExtent, DoorPosition(door), size, DoorColor, opacity);
            }
        }
        GUI.color = originalColor;
    }

    private static bool IsTrigger(Collider volume) => volume.enabled && volume.isTrigger && volume.gameObject.activeInHierarchy;

    private static Vector3 DoorPosition(Interactable door) => door.aimPoint != null ? door.aimPoint.position : door.transform.position + Vector3.up;

    private void DrawMarker(Camera camera, Vector2 center, Vector2 halfExtent, Vector3 worldPosition, float size, Color tint, float opacity)
    {
        var position = Project(camera, center, halfExtent, worldPosition, out var direction);
        var bounds = CenteredRect(position, size + 4f);
        if (direction != Vector2.zero)
        {
            var arrow = position + direction * (size * 0.78f);
            bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, arrow.x - 5f), Mathf.Min(bounds.yMin, arrow.y - 5f),
                Mathf.Max(bounds.xMax, arrow.x + 5f), Mathf.Max(bounds.yMax, arrow.y + 5f));
        }
        foreach (var drawn in drawnBounds)
        {
            if (drawn.Overlaps(bounds))
            {
                return;
            }
        }
        drawnBounds.Add(bounds);

        GUI.color = new Color(0.07f, 0.06f, 0.05f, opacity * 0.94f);
        GUI.DrawTexture(CenteredRect(position, size + 2f), Texture2D.whiteTexture);
        tint.a = opacity;
        GUI.color = tint;
        GUI.DrawTexture(CenteredRect(position, size - 2f), Texture2D.whiteTexture);
        if (direction != Vector2.zero)
        {
            var arrow = position + direction * (size * 0.78f);
            var angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            var matrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, arrow);
            GUI.DrawTexture(new Rect(arrow.x - 5f, arrow.y - 4f, 6f, 8f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(arrow.x + 1f, arrow.y - 2f, 2f, 4f), Texture2D.whiteTexture);
            GUI.matrix = matrix;
        }
        GUI.color = new Color(1f, 1f, 1f, opacity);
        GUI.DrawTexture(CenteredRect(position, size * 0.86f), icon, ScaleMode.ScaleToFit);
    }

    private static Vector2 Project(Camera camera, Vector2 center, Vector2 halfExtent, Vector3 worldPosition, out Vector2 direction)
    {
        var screen = camera.WorldToScreenPoint(worldPosition);
        var offset = new Vector2(screen.x - center.x, Screen.height - screen.y - center.y);
        if (screen.z > 0f && Mathf.Abs(offset.x) <= halfExtent.x && Mathf.Abs(offset.y) <= halfExtent.y)
        {
            direction = Vector2.zero;
            return center + offset;
        }

        if (screen.z <= 0f)
        {
            // Use the lateral bearing behind the camera so the indicator stays on the correct side.
            var bearing = (worldPosition - camera.transform.position).normalized;
            offset = new Vector2(Vector3.Dot(bearing, camera.transform.right), -Vector3.Dot(bearing, camera.transform.up));
            if (offset.sqrMagnitude < 0.000001f)
            {
                offset = Vector2.up; // GUI coordinates increase toward the bottom of the screen.
            }
        }
        direction = offset.normalized;
        var edge = Mathf.Max(Mathf.Abs(offset.x) / halfExtent.x, Mathf.Abs(offset.y) / halfExtent.y);
        return center + offset / edge;
    }

    private static Rect CenteredRect(Vector2 center, float size) => new(center.x - size * 0.5f, center.y - size * 0.5f, size, size);

    private static Texture2D? LoadIcon()
    {
        using var stream = typeof(TransitionMarkers).Assembly.GetManifestResourceStream("BetterSulfur.TransitionMarkers.png");
        if (stream != null)
        {
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (texture.LoadImage(bytes.ToArray(), markNonReadable: true))
            {
                return texture;
            }
            Object.Destroy(texture);
        }
        Plugin.Instance.ReportError("Could not load the transition marker icon.");
        return null;
    }

    private void Clear()
    {
        player = null;
        visibleUntil = 0f;
        exits.Clear();
        doors.Clear();
    }

    internal void Dispose()
    {
        if (icon != null)
        {
            Object.Destroy(icon);
        }
    }
}
