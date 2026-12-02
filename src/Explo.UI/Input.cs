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
    /// <summary>0 arrow, 1 hand, 2 text, 3 move, 4 no-drop.</summary>
    void SetCursor(int kind);
    void PickFolder(Action<string> done);
    void CopyText(string text);
    void ToggleFullscreen();

    /// <summary>Starts an operating-system drag of these files (to other apps, or back onto Explo).</summary>
    void StartDrag(IReadOnlyList<string> paths);
    /// <summary>
    /// Shows the system context menu at a point of the window. A verb Explo runs itself (delete, rename) comes
    /// back through <paramref name="intercepted"/>; false when the platform has no such menu.
    /// </summary>
    bool ShowSystemMenu(IReadOnlyList<string> paths, bool background, float x, float y, bool extended, Action<string> intercepted);
    void OpenWith(string path);
    void SystemProperties(string path);
    /// <summary>Closes the window and ends Explo (after an update was handed to its installer).</summary>
    void Quit();
    /// <summary>Opens another Explo window on a folder (Files). Hosts without windows ignore it.</summary>
    void NewWindow(string folder) { }
}

public enum InKind { Move, Down, Up, Wheel, Key, Text, Leave, DragOver, Drop, DragLeave }

/// <summary>UI-framework-neutral key codes; the window maps its own keys onto these.</summary>
public enum Keys
{
    None, Escape, Enter, Back, Delete, Tab, Space, Left, Right, Up, Down, Home, End, PageUp, PageDown,
    A, C, D, F, N, O, R, S, V, X, Y, Z, Comma, Slash, F1, F2, F5, F6, F10, F11, Apps, D1, D2, D3, D4, D5, D6, D7, D8, T, W, Backslash, B, K, P, L, E, Other,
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
    public string[]? Files;
}
