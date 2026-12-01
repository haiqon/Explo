// Explo, MIT License. See LICENSE.
// The queued-input / host design follows Chop (https://github.com/whostea/chop), Stage.cs (IHost, In)
//   Copyright (c) 2026 whostea, MIT License.

namespace Explo.UI;

/// <summary>What the stage needs from the window it lives in. Calls may come from the render thread.</summary>
public interface IHost
{
    /// <summary>Request another frame.</summary>
    void Frame();
    void Title(string s);
    /// <summary>0 arrow, 1 hand, 2 text, 3 move.</summary>
    void SetCursor(int kind);
    void PickFolder(Action<string> done);
    void CopyText(string text);
    void ToggleFullscreen();
}

public enum InKind { Move, Down, Up, Wheel, Key, Text, Leave }

/// <summary>UI-framework-neutral key codes; the window maps its own keys onto these.</summary>
public enum Keys
{
    None, Escape, Enter, Back, Delete, Tab, Space, Left, Right, Up, Down, Home, End, PageUp, PageDown,
    F, O, R, S, Comma, Slash, F1, F2, F5, F11, Other,
}

public struct In
{
    public InKind Kind;
    public float X, Y, DX, DY;
    /// <summary>0 left, 1 right, 2 middle.</summary>
    public int Button, Clicks;
    public bool Ctrl, Shift, Alt;
    public Keys Key;
    public string? Text;
}
