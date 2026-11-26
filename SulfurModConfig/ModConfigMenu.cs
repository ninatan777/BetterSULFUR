using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine.InputSystem;

namespace SulfurModConfig;

public readonly struct ModConfigLabel
{
    private readonly string english;
    private readonly string? chinese;

    public ModConfigLabel(string english, string? chinese = null)
    {
        this.english = english;
        this.chinese = chinese;
    }

    internal string InLanguage(bool chineseUi) => chineseUi && chinese != null ? chinese : english;
}

public sealed class ModConfigOption
{
    internal ConfigEntryBase? Entry { get; }
    internal ModConfigLabel Label { get; }
    internal float Minimum { get; }
    internal float Maximum { get; }
    internal float Step { get; }
    internal ModConfigLabel[]? Labels { get; }
    internal int[]? Choices { get; }
    internal Func<(int Value, Action<int> Apply)?>? OpenSession { get; }
    internal BindingKind Binding { get; }

    internal enum BindingKind { None, Keyboard, ModifiedMouse }

    private ModConfigOption(ConfigEntryBase entry, ModConfigLabel label, BindingKind binding)
    {
        Entry = entry;
        Label = label;
        Binding = binding;
    }

    private ModConfigOption(ConfigEntryBase entry, ModConfigLabel label, float minimum, float maximum, float step)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        Label = label;
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        if (!float.IsFinite(minimum) || !float.IsFinite(maximum) || minimum >= maximum
            || !float.IsFinite(step) || step <= 0 || step > maximum - minimum)
        {
            throw new ArgumentOutOfRangeException(nameof(step), "A setting needs finite bounds and a positive step within its range.");
        }
    }

    private ModConfigOption(ConfigEntryBase? entry, ModConfigLabel label, (int Value, ModConfigLabel Label)[] choices,
        Func<(int Value, Action<int> Apply)?>? openSession = null)
    {
        if (choices.Length < 2 || choices.Select(choice => choice.Value).Distinct().Count() != choices.Length)
        {
            throw new ArgumentException("Provide at least two distinct choices.", nameof(choices));
        }
        Entry = entry;
        Label = label;
        Labels = choices.Select(choice => choice.Label).ToArray();
        Choices = choices.Select(choice => choice.Value).ToArray();
        Maximum = choices.Length - 1;
        Step = 1;
        OpenSession = openSession;
    }

    public static ModConfigOption Slider(ConfigEntry<int> entry, ModConfigLabel label, int minimum, int maximum, int step = 1)
        => new(entry, label, minimum, maximum, step);

    public static ModConfigOption Slider(ConfigEntry<float> entry, ModConfigLabel label, float minimum, float maximum, float step)
        => new(entry, label, minimum, maximum, step);

    public static ModConfigOption Toggle(ConfigEntry<bool> entry, ModConfigLabel label)
        => new(entry, label, 0, 1, 1);

    public static ModConfigOption Choice<T>(ConfigEntry<T> entry, ModConfigLabel label,
        params (int Value, ModConfigLabel Label)[] choices) where T : Enum
        => new(entry, label, choices);

    public static ModConfigOption KeyboardBinding(ConfigEntry<Key> entry, ModConfigLabel label)
        => new(entry, label, BindingKind.Keyboard);

    public static ModConfigOption MouseBinding(ConfigEntry<MouseShortcut> entry, ModConfigLabel label)
        => new(entry, label, BindingKind.ModifiedMouse);

    public static ModConfigOption SessionChoice(ModConfigLabel label, Func<(int Value, Action<int> Apply)?> openSession,
        params (int Value, ModConfigLabel Label)[] choices)
        => new(null, label, choices, openSession ?? throw new ArgumentNullException(nameof(openSession)));

    internal float Read() => Choices == null ? Convert.ToSingle(Entry!.BoxedValue) : ChoiceIndex(Convert.ToInt32(Entry!.BoxedValue));

    internal int ChoiceIndex(int value) => Math.Max(0, Array.IndexOf(Choices!, value));

    internal object ToValue(float value)
    {
        if (Choices != null)
        {
            return Enum.ToObject(Entry!.SettingType, Choices[(int)value]);
        }

        if (Binding != BindingKind.None)
        {
            return Enum.ToObject(Entry!.SettingType, (int)value);
        }

        if (Entry!.SettingType == typeof(bool))
        {
            return value > 0.5f;
        }

        if (Entry.SettingType == typeof(int))
        {
            return (int)Math.Round(value);
        }

        return value;
    }
}

public static class ModConfigMenu
{
    public const string PluginGuid = "local.sulfur.modconfig";

    private static readonly Dictionary<(string Guid, string Group), Registration> registrations = new();

    internal static IEnumerable<Registration> RegisteredMods => registrations.Values;

    public static IDisposable Register(BaseUnityPlugin plugin, ModConfigLabel title, Action reloadOptions, params ModConfigOption[] options)
        => RegisterGroup(plugin, "", title, reloadOptions, options);

    public static IDisposable RegisterGroup(BaseUnityPlugin plugin, string group, ModConfigLabel title,
        Action reloadOptions, params ModConfigOption[] options)
    {
        if (plugin == null)
        {
            throw new ArgumentNullException(nameof(plugin));
        }
        if (reloadOptions == null)
        {
            throw new ArgumentNullException(nameof(reloadOptions));
        }
        if (options == null || options.Length == 0
            || options.Any(option => option == null || (option.Entry != null && option.Entry.ConfigFile != plugin.Config))
            || options.Where(option => option.Entry != null).GroupBy(option => option.Entry!.Definition).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("Register at least one unique entry from the plugin's Config file.", nameof(options));
        }

        var registration = new Registration(plugin, group, title, reloadOptions, options.ToArray());
        registrations.Add((registration.Guid, group), registration);
        return registration;
    }

    internal sealed class Registration : IDisposable
    {
        internal string Guid { get; }
        internal string Group { get; }
        internal ModConfigLabel Title { get; }
        internal ConfigFile Config { get; }
        internal Action ReloadOptions { get; }
        internal ModConfigOption[] Options { get; }
        internal bool IsRegistered { get; private set; } = true;

        internal Registration(BaseUnityPlugin plugin, string group, ModConfigLabel title, Action reloadOptions, ModConfigOption[] options)
        {
            Guid = plugin.Info.Metadata.GUID;
            Group = group;
            Title = title;
            Config = plugin.Config;
            ReloadOptions = reloadOptions;
            Options = options;
        }

        public void Dispose()
        {
            if (IsRegistered)
            {
                registrations.Remove((Guid, Group));
                IsRegistered = false;
            }
        }
    }
}
