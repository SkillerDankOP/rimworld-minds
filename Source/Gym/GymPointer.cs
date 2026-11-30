using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using UnityEngine;
using Verse;
using Waylith;
using Waylith.Windowing;

namespace WaylithMinds.Gym;

internal static class GymPointer
{
    internal static Dictionary<string, object> Op(JsonObject args)
    {
        IWindow window = EngineApplication.Instance?.Window ?? throw new InvalidOperationException("no engine window to inject into");
        IInputInjector injector = window.Platform.InputInjector;
        string action = GymOps.OptionalStr(args, "action") ?? throw new ArgumentException("missing action");
        PointerButton button = (GymOps.OptionalStr(args, "button") ?? "left") switch
        {
            "left" => PointerButton.Left,
            "right" => PointerButton.Right,
            string other => throw new ArgumentException($"unknown button {other}"),
        };
        double scale = window.ScaleFactor;
        LogicalPosition? at = null;
        if (args["ui"] is JsonArray ui)
        {
            at = new LogicalPosition(ui[0].GetValue<double>() * Prefs.UIScale / scale, ui[1].GetValue<double>() * Prefs.UIScale / scale);
        }
        switch (action)
        {
            case "move":
                injector.MovePointer(window, at ?? throw new ArgumentException("move needs ui [x, y]"));
                break;
            case "press":
                if (at != null)
                {
                    injector.MovePointer(window, at.Value);
                }
                injector.PressButton(window, button);
                break;
            case "release":
                injector.ReleaseButton(window, button);
                break;
            case "exit":
                injector.ExitPointer(window);
                break;
            default:
                throw new ArgumentException($"unknown pointer action {action}");
        }
        Vector2 mouse = UI.MousePositionOnUIInverted;
        return new Dictionary<string, object>
        {
            ["action"] = action,
            ["logical"] = at == null ? null : new[] { at.Value.X, at.Value.Y },
            ["ui_scale"] = Prefs.UIScale,
            ["window_scale"] = scale,
            ["mouse_ui"] = new[] { mouse.x, mouse.y },
            ["pointer_over"] = window.IsPointerOver,
            ["focused"] = window.IsFocused,
        };
    }
}
