using System;
using System.Runtime.InteropServices;

namespace CodeTogether.VisualStudio
{
    internal sealed class IdeActivity
    {
        private const uint IdleMilliseconds = 90000;
        private readonly uint processId = GetCurrentProcessId();
        private uint lastIdeInput;
        private bool hasIdeInput;

        internal bool IsForeground
        {
            get
            {
                IntPtr foreground = GetForegroundWindow();
                return foreground != IntPtr.Zero && GetWindowThreadProcessId(foreground, out uint owner) != 0 && owner == processId;
            }
        }

        internal string Read(bool chatFocused)
        {
            bool inIde = IsForeground;
            uint now = unchecked((uint)Environment.TickCount);
            if (inIde)
            {
                var input = new LastInput { Size = 8 };
                if (GetLastInputInfo(ref input) && unchecked(now - input.Tick) <= IdleMilliseconds)
                {
                    lastIdeInput = input.Tick;
                    hasIdeInput = true;
                }
            }
            if (hasIdeInput && unchecked(now - lastIdeInput) > IdleMilliseconds) hasIdeInput = false;
            return !inIde || !hasIdeInput ? "idle" : chatFocused ? "chat" : "ide";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { internal uint Size, Tick; }

        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetLastInputInfo(ref LastInput input);
    }
}
