using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyProduct("CapsLang")]

internal static class CapsLang
{
    const int WH_KEYBOARD_LL = 13, VK_CAPITAL = 20;
    const int WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;
    const uint KEYUP = 2, EXTENDED = 1;
    static readonly HookProc Callback = OnKey;
    static IntPtr hook;
    static bool pressed;

    // INPUT contains a union whose largest member is MOUSEINPUT.
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint type;
        public Payload data;
        public Input(ushort key, uint flags)
        {
            type = 1;
            data = new Payload { keyboard = new Keyboard { key = key, flags = flags } };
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

    static IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || Marshal.ReadInt32(data) != VK_CAPITAL)
            return CallNextHookEx(hook, code, message, data);

        // Only a release can switch layouts, even after many repeated downs.
        if (message == (IntPtr)WM_KEYUP || message == (IntPtr)WM_SYSKEYUP)
        {
            bool switchNow = pressed;
            pressed = false;
            if (switchNow && !ModifierDown())
                SendInput(4, NextLayout, Marshal.SizeOf(typeof(Input)));
        }
        else
            pressed = true;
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
                tray.Text = "CapsLang 1.0 - Caps Lock / Win+Space";
                tray.ContextMenuStrip = menu;
                if (Control.IsKeyLocked(Keys.CapsLock))
                    SendInput(2, new[] { new Input(VK_CAPITAL, 0), new Input(VK_CAPITAL, KEYUP) },
                              Marshal.SizeOf(typeof(Input)));

                hook = SetWindowsHookExW(WH_KEYBOARD_LL, Callback, GetModuleHandleW(IntPtr.Zero), 0);
                if (hook == IntPtr.Zero)
                {
                    var error = new Win32Exception();
                    MessageBox.Show(error.Message, "CapsLang", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                try
                {
                    tray.Visible = true;
                    Application.Run();
                }
                finally
                {
                    UnhookWindowsHookEx(hook);
                    tray.Visible = false;
                }
            }
        }
    }
}

