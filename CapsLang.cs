using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyProduct("CapsLang")]

internal static class CapsLang
{
    const int WH_KEYBOARD_LL = 13, VK_CAPITAL = 20;
    const int WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;
    const uint KEYUP = 2, EXTENDED = 1;
    static readonly HookProc Callback = OnKey;
    static IntPtr hook;
    internal enum Action { Block, Forward, Switch }

    internal sealed class CapsState
    {
        bool pressed;
        bool forwarding;

        internal Action Handle(bool up, bool shiftLocked)
        {
            if (up)
            {
                bool wasPressed = pressed;
                pressed = false;
                if (forwarding)
                {
                    forwarding = false;
                    return Action.Forward;
                }
                return !wasPressed && shiftLocked ? Action.Switch : Action.Block;
            }
            forwarding = shiftLocked;
            if (forwarding) return Action.Forward;
            if (pressed) return Action.Block;
            pressed = true;
            return Action.Switch;
        }
    }

    static readonly CapsState State = new CapsState();

    // INPUT contains a union whose largest member is MOUSEINPUT.
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint type;
        public Payload data;
        public Input(ushort key, uint flags, uint tag = 0)
        {
            type = 1;
            data = new Payload { keyboard = new Keyboard { key = key, flags = flags, extra = (UIntPtr)tag } };
        }
    }
    [StructLayout(LayoutKind.Explicit)]
    struct Payload
    {
        [FieldOffset(0)] public Keyboard keyboard;
        [FieldOffset(0)] public Mouse mouse;
    }
    #pragma warning disable 0649 // Win32 padding and unused input fields
    struct Keyboard
    {
        public ushort key, scan;
        public uint flags, time;
        public UIntPtr extra;
    }
    struct Mouse
    {
        public int x, y;
        public uint data, flags, time;
        public UIntPtr extra;
    }

    #pragma warning restore 0649
    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetModuleHandleW(IntPtr name);
    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr handle);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    static extern uint SendInput(uint count, Input[] inputs, int size);

    static readonly Input[] NextLayout = {
        new Input(0x5B, EXTENDED), new Input(0x20, 0),
        new Input(0x20, KEYUP), new Input(0x5B, EXTENDED | KEYUP)
    };
    static readonly int[] Modifiers = { 0x10, 0x11, 0x12, 0x5B, 0x5C };

    static bool ModifierDown()
    {
        foreach (int key in Modifiers)
            if (GetAsyncKeyState(key) < 0) return true;
        return false;
    }

    // Run only while a Caps press overlaps a modifier. In particular, let
    // Windows finish processing the physical Win key before sending Win+Space.
    static readonly System.Windows.Forms.Timer Deferred =
        new System.Windows.Forms.Timer { Interval = 20 };
    static int queuedAt;
    static int freeTicks;
    static bool waitForStart;
    static readonly int InputSize = Marshal.SizeOf(typeof(Input));

    const uint ResetTag = 0x434C4F46;
    // KLF_SHIFTLOCK: Windows drops Caps down when locked, and generates
    // an untagged Caps tap when Shift is pressed to clear the lock.
    static readonly bool ShiftLock =
        (Convert.ToInt32(Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Keyboard Layout", "Attributes", 0)) & 0x10000) != 0;
    static readonly ushort ResetKey = ShiftLock ? (ushort)0xA0 : (ushort)VK_CAPITAL;
    static readonly Input[] ResetCaps = {
        new Input(ResetKey, 0, ResetTag), new Input(ResetKey, KEYUP, ResetTag)
    };
    static readonly System.Windows.Forms.Timer Guard =
        new System.Windows.Forms.Timer { Interval = 500 };
    static int lastReset = unchecked(Environment.TickCount - 500);

    static void EnsureCapsOff()
    {
        if (!Control.IsKeyLocked(Keys.CapsLock) || ModifierDown()) return;
        // A timer tick and a switch can observe the same pending reset.
        int now = Environment.TickCount;
        if (unchecked((uint)(now - lastReset)) < 250) return;
        lastReset = now;
        if (SendInput(2, ResetCaps, InputSize) == 1)
            SendInput(1, new[] { ResetCaps[1] }, InputSize);
    }

    static void SwitchLayout()
    {
        EnsureCapsOff();
        uint sent = SendInput(4, NextLayout, InputSize);
        if (sent > 0 && sent < 4)
        {
            // A partial insertion must not leave the synthetic keys down.
            if (sent == 2)
                SendInput(2, new[] { NextLayout[2], NextLayout[3] }, InputSize);
            else
                SendInput(1, new[] { NextLayout[3] }, InputSize);
        }
    }

    static void TryDeferred(object sender, EventArgs args)
    {
        if (unchecked((uint)(Environment.TickCount - queuedAt)) > 1000)
        {
            Deferred.Stop();
            return;
        }
        if (ModifierDown())
        {
            freeTicks = 0;
            return;
        }
        if (waitForStart && ++freeTicks < 3) return;
        Deferred.Stop();
        SwitchLayout();
    }

    static IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || Marshal.ReadInt32(data) != VK_CAPITAL)
            return CallNextHookEx(hook, code, message, data);

        // KBDLLHOOKSTRUCT.flags and dwExtraInfo. Let our corrective tap
        // reach Windows without interpreting it as another layout request.
        if ((Marshal.ReadInt32(data, 8) & 0x10) != 0 &&
            Marshal.ReadIntPtr(data, 16) == (IntPtr)ResetTag)
            return CallNextHookEx(hook, code, message, data);

        bool up = message == (IntPtr)WM_KEYUP || message == (IntPtr)WM_SYSKEYUP;
        Action action = State.Handle(up, ShiftLock && Control.IsKeyLocked(Keys.CapsLock));
        if (action == Action.Forward)
            return CallNextHookEx(hook, code, message, data);
        if (action == Action.Switch)
        {
            Deferred.Stop();
            if (!ModifierDown())
                SwitchLayout();
            else
            {
                queuedAt = Environment.TickCount;
                freeTicks = 0;
                waitForStart = GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0;
                Deferred.Start();
            }
        }
        return (IntPtr)1;
    }

    [STAThread]
    static void Main()
    {
        bool first;
        using (var instance = new Mutex(false, @"Local\CapsLang-61884343", out first))
        {
            if (!first) return;
            Application.EnableVisualStyles();
            using (var menu = new ContextMenuStrip())
            using (var tray = new NotifyIcon())
            {
                menu.Items.Add("Exit CapsLang", null, delegate { Application.ExitThread(); });
                tray.Icon = SystemIcons.Information;
                tray.Text = "CapsLang 1.1 - Caps Lock / Win+Space";
                tray.ContextMenuStrip = menu;
                Guard.Tick += delegate { EnsureCapsOff(); };
                Deferred.Tick += TryDeferred;
                EnsureCapsOff();
                hook = SetWindowsHookExW(WH_KEYBOARD_LL, Callback, GetModuleHandleW(IntPtr.Zero), 0);
                if (hook == IntPtr.Zero)
                {
                    var error = new Win32Exception();
                    MessageBox.Show(error.Message, "CapsLang", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                try
                {
                    Guard.Start();
                    tray.Visible = true;
                    Application.Run();
                }
                finally
                {
                    Guard.Dispose();
                    Deferred.Dispose();
                    UnhookWindowsHookEx(hook);
                    tray.Visible = false;
                }
            }
        }
    }
}
