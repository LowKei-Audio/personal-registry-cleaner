using System.Windows.Input;

namespace Hivewright.Editor;

/// <summary>Keyboard commands for the Registry Editor (bound in EditorWindow).</summary>
public static class EditorCommands
{
    public static readonly RoutedUICommand Find = new("Find", nameof(Find), typeof(EditorCommands));
    public static readonly RoutedUICommand FocusPath = new("Go to path", nameof(FocusPath), typeof(EditorCommands));
    public static readonly RoutedUICommand Refresh = new("Refresh", nameof(Refresh), typeof(EditorCommands));
    public static readonly RoutedUICommand Up = new("Up one level", nameof(Up), typeof(EditorCommands));
}
