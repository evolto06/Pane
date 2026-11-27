using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace SearchWin.Shell;

/// <summary>
/// The draggable edge between the column and the page card. <c>ProtectedCursor</c> is only
/// reachable from a UIElement subclass, so the cursor swap lives here.
/// </summary>
public sealed class SplitterHandle : Grid
{
    public void ShowResizeCursor(bool show, bool vertical = false) =>
        ProtectedCursor = show
            ? InputSystemCursor.Create(vertical ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast)
            : null;
}
