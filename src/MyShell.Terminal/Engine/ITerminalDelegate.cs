#nullable disable // Vendored XtermSharp body: pre-nullable upstream code (see CONTRIBUTING.md).
namespace XtermSharp.Net
{

    /// <summary>
    /// Host callbacks a <see cref="Terminal"/> raises: cursor visibility, title changes,
    /// resize requests, bytes destined for the remote side and window-manipulation replies.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the upstream XtermSharp contract and mirrors a GUI host; headless hosts
    /// normally derive from <see cref="TerminalDelegate"/> and override only what they need.
    /// </para>
    /// <para>
    /// The engine calls these synchronously from the thread that feeds it
    /// (<see cref="Terminal.Feed(byte[], int)"/>) and from the UI thread for input, so
    /// implementations must not block or call back into the terminal.
    /// </para>
    /// </remarks>
    public interface ITerminalDelegate
    {
        /// <summary>
        /// Raised when the terminal wants the cursor drawn; hosts that render from a timer
        /// may ignore it.
        /// </summary>
        /// <param name="source">Terminal that raised the callback.</param>
        void ShowCursor(Terminal source);

        /// <summary>
        /// Raised when the window title changed (OSC 0/2).
        /// </summary>
        /// <param name="source">Terminal that raised the callback.</param>
        /// <param name="title">New title; never <c>null</c>.</param>
        void SetTerminalTitle(Terminal source, string title);

        /// <summary>
        /// Raised when the icon title changed (OSC 0/1).
        /// </summary>
        /// <param name="source">Terminal that raised the callback.</param>
        /// <param name="title">New icon title; never <c>null</c>.</param>
        void SetTerminalIconTitle(Terminal source, string title);

        /// <summary>
        /// Raised when the shell reports its current working directory (OSC 7).
        /// </summary>
        /// <param name="source">Terminal that raised the callback.</param>
        /// <param name="path">Absolute directory path reported by the shell.</param>
        void SetCurrentDirectory(Terminal source, string path) { }

        /// <summary>
        /// Raised when the remote program requested a window resize (CSI 8 t) and the
        /// terminal has already applied it to its own grid.
        /// </summary>
        /// <param name="source">Terminal that raised the callback.</param>
        void SizeChanged(Terminal source);

        /// <summary>
        /// Reports bytes that must be written back to the remote side (device status
        /// replies, mouse reports, answerback).
        /// </summary>
        /// <param name="data">Payload that is only valid for the duration of the call.</param>
        void Send(byte[] data);

        /// <summary>
        /// Answers a window-manipulation report (CSI 11-21 t).
        /// </summary>
        /// <param name="source">Terminal that raised the callback.</param>
        /// <param name="command">Report being requested.</param>
        /// <param name="args">Parameters sent by the remote program.</param>
        /// <returns>
        /// The parameter string to send back, or <c>null</c> to let the terminal produce a
        /// built-in answer.
        /// </returns>
        string WindowCommand(Terminal source, WindowManipulationCommand command, params int[] args);

        /// <summary>
        /// Decides whether the remote program may read the screen back (DECRQCRA checksum,
        /// rectangle reports). Return <c>false</c> to refuse untrusted programs.
        /// </summary>
        /// <returns><c>true</c> when buffer-reading operations are allowed.</returns>
        bool IsProcessTrusted();
    }

    /// <summary>
    /// No-op <see cref="ITerminalDelegate"/> for headless hosts and tests: every callback
    /// does nothing and window reports fall through to the engine's built-in answers.
    /// </summary>
    public class TerminalDelegate : ITerminalDelegate
    {
        /// <inheritdoc/>
        public virtual void Send(byte[] data)
        {
        }

        /// <inheritdoc/>
        public virtual void SetTerminalTitle(Terminal source, string title)
        {
        }

        /// <inheritdoc/>
        public virtual void SetTerminalIconTitle(Terminal source, string title)
        {
        }

        /// <inheritdoc/>
        public virtual void SetCurrentDirectory(Terminal source, string path)
        {
        }

        /// <inheritdoc/>
        public virtual void ShowCursor(Terminal source)
        {
        }

        /// <inheritdoc/>
        public virtual void SizeChanged(Terminal source)
        {
        }

        /// <inheritdoc/>
        public virtual string WindowCommand(Terminal source, WindowManipulationCommand command, int[] args)
        {
            return null;
        }

        /// <inheritdoc/>
        public virtual bool IsProcessTrusted()
        {
            return true;
        }
    }
}
