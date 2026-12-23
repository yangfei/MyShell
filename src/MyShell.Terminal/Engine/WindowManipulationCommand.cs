#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
using System;
namespace XtermSharp.Net
{
    /// <summary>
    /// Commands send to the `windowCommand` delegate for the front-end to implement capabilities
    /// on behalf of the client.The expected return strings in some of these enumeration values is documented
    /// below.   Returns are only expected for the enum values that start with the prefix `report`
    /// </summary>
    public enum WindowManipulationCommand
    {
        /// <summary>
        /// Raised when the backend should deiconify a window, no return expected
        /// </summary>
        DeiconifyWindow,

        /// <summary>
        /// Raised when the backend should iconify  a window, no return expected
        /// </summary>
        IconifyWindow,

        /// <summary>
        /// Raised when the client would like the window to be moved to the x,y position int he screen, no return expected
        /// </summary>
        /// <remarks>(x: Int, y: Int)</remarks>
        MoveWindowTo,

        /// <summary>
        /// Raised when the client would like the window to be resized to the specified widht and heigh in pixels, no return expected
        /// </summary>
        /// <remarks>(width: Int, height: Int)</remarks>
        ResizeWindowTo,

        /// <summary>
        /// Raised to bring the terminal to the front
        /// </summary>
        BringToFront,

        /// <summary>
        /// Send the terminal to the back if possible
        /// </summary>
        SendToBack,

        /// <summary>
        /// Trigger a terminal refresh
        /// </summary>
        RefreshWindow,

        /// <summary>
        /// Request that the size of the terminal be changed to the specified cols and rows
        /// </summary>
        /// <remarks>(cols: Int, rows: Int)</remarks>
        ResizeTo,

        /// <summary>
        /// Restore the window from a maximized state (CSI 9;0 t), no return expected
        /// </summary>
        RestoreMaximizedWindow,

        /// <summary>
        /// Attempt to maximize the window
        /// </summary>
        MaximizeWindow,

        /// <summary>
        /// Attempt to maximize the window vertically
        /// </summary>
        MaximizeWindowVertically,

        /// <summary>
        /// Attempt to maximize the window horizontally
        /// </summary>
        MaximizeWindowHorizontally,

        /// <summary>
        /// Leave full-screen mode (CSI 10;2 t), no return expected
        /// </summary>
        UndoFullScreen,
        /// <summary>
        /// Enter full-screen mode (CSI 10;0/10;1 t), no return expected
        /// </summary>
        SwitchToFullScreen,
        /// <summary>
        /// Toggle full-screen mode, no return expected
        /// </summary>
        ToggleFullScreen,
        /// <summary>
        /// CSI 11 t: report whether the window is iconified (reply <c>CSI 1 t</c> or <c>CSI 2 t</c>)
        /// </summary>
        ReportTerminalState,
        /// <summary>
        /// CSI 13 t: report the window position in pixels (reply <c>CSI 3 ; x ; y t</c>)
        /// </summary>
        ReportTerminalPosition,
        /// <summary>
        /// CSI 13;2 t: report the text-area position in pixels (reply <c>CSI 3 ; x ; y t</c>)
        /// </summary>
        ReportTextAreaPosition,
        /// <summary>
        /// CSI 14 t: report the text area size in pixels (reply <c>CSI 4 ; height ; width t</c>)
        /// </summary>
        ReporttextAreaPixelDimension,
        /// <summary>
        /// CSI 15 t: report the screen size in pixels (reply <c>CSI 5 ; height ; width t</c>)
        /// </summary>
        ReportSizeOfScreenInPixels,
        /// <summary>
        /// CSI 16 t: report the cell size in pixels (reply <c>CSI 6 ; height ; width t</c>)
        /// </summary>
        ReportCellSizeInPixels,
        /// <summary>
        /// CSI 18 t: report the text-area size in characters (reply <c>CSI 8 ; rows ; cols t</c>)
        /// </summary>
        ReportTextAreaCharacters,
        /// <summary>
        /// CSI 19 t: report the screen size in characters (reply <c>CSI 9 ; rows ; cols t</c>)
        /// </summary>
        ReportScreenSizeCharacters,
        /// <summary>
        /// CSI 20 t: report the icon label (reply <c>OSC L label ST</c>)
        /// </summary>
        ReportIconLabel,
        /// <summary>
        /// CSI 21 t: report the window title (reply <c>OSC l title ST</c>)
        /// </summary>
        ReportWindowTitle,

        /// <summary>
        /// Request that the size of the terminal be changed to the specified lines
        /// </summary>
        /// <remarks>(lines: Int)</remarks>
        ResizeToLines,
    }
}
