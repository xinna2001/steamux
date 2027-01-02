using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Godot;

namespace STS2Mobile.GameHost;

internal static class PhoneSelectionCount
{
    private sealed class AttachedState
    {
        public required Control Screen;
        public required RichTextLabel Label;
        public required string OriginalPrompt;
        public required Func<int> ReadCount;
        public required int MaxSelect;
        public Action RefreshHandler = null!;
        public Action ExitHandler = null!;
        public bool Subscribed;
        public int LastCount = -1;
    }

    private static readonly Dictionary<ulong, AttachedState> Attached = new();

    public static void Attach(Control screen)
    {
        if (!PhoneGraphics.UsePhoneTouchOverrides || !GodotObject.IsInstanceValid(screen) || !screen.IsInsideTree())
            return;

        ulong id = screen.GetInstanceId();
        if (Attached.TryGetValue(id, out AttachedState? existing))
        {
            if (!existing.Subscribed)
            {
                existing.LastCount = -1;
                screen.GetTree().ProcessFrame += existing.RefreshHandler;
                existing.Subscribed = true;
            }
            existing.RefreshHandler();
            return;
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type type = screen.GetType();
        object? prefs = type.GetField("_prefs", flags)?.GetValue(screen);
        if (prefs?.GetType().GetProperty("MaxSelect")?.GetValue(prefs) is not int max || max <= 1 ||
            type.GetField("_cards", flags)?.GetValue(screen) is not ICollection options || max > options.Count ||
            type.GetField("_selectedCards", flags) is not { } pickedField || pickedField.GetValue(screen) is not { } picked ||
            picked.GetType().GetProperty("Count")?.GetMethod is not { } countMethod ||
            screen.GetNodeOrNull<RichTextLabel>("%BottomLabel") is not { } label) return;

        var state = new AttachedState
        {
            Screen = screen,
            Label = label,
            OriginalPrompt = label.Text,
            ReadCount = countMethod.CreateDelegate<Func<int>>(picked),
            MaxSelect = max,
        };
        state.RefreshHandler = () =>
        {
            if (!PhoneGraphics.UsePhoneTouchOverrides || !GodotObject.IsInstanceValid(state.Label)) return;
            int current = state.ReadCount();
            if (current == state.LastCount) return;
            state.LastCount = current;
            state.Label.Text = $"{state.OriginalPrompt}  ({current}/{state.MaxSelect})";
        };

        SceneTree tree = screen.GetTree();
        tree.ProcessFrame += state.RefreshHandler;
        state.Subscribed = true;
        state.ExitHandler = () =>
        {
            screen.TreeExiting -= state.ExitHandler;
            if (state.Subscribed && GodotObject.IsInstanceValid(tree))
            {
                tree.ProcessFrame -= state.RefreshHandler;
                state.Subscribed = false;
            }
            Attached.Remove(id);
        };
        screen.TreeExiting += state.ExitHandler;
        Attached[id] = state;
        state.RefreshHandler();
    }

    public static void ReleaseLandscapeState()
    {
        if (Attached.Count == 0) return;
        foreach (AttachedState state in Attached.Values)
        {
            if (GodotObject.IsInstanceValid(state.Screen))
            {
                state.Screen.TreeExiting -= state.ExitHandler;
                if (state.Subscribed && state.Screen.IsInsideTree())
                    state.Screen.GetTree().ProcessFrame -= state.RefreshHandler;
            }
            state.Subscribed = false;
            if (GodotObject.IsInstanceValid(state.Label))
                state.Label.Text = state.OriginalPrompt;
        }
        Attached.Clear();
    }
}
