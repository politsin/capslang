using System;
using Action = CapsLang.Action;

internal static class Tests
{
    static readonly CapsLang.CapsState State = new CapsLang.CapsState();

    static void Check(bool up, bool shiftLocked, Action expected)
    {
        Action actual = State.Handle(up, shiftLocked);
        if (actual != expected)
            throw new Exception("Expected " + expected + ", got " + actual);
    }

    static void Main()
    {
        Check(true, false, Action.Block);
        Check(false, false, Action.Switch);
        for (int i = 0; i < 30; i++) Check(false, false, Action.Block);
        Check(true, false, Action.Block);
        Check(false, false, Action.Switch);
        Check(true, false, Action.Block);
        // Windows-generated reset pair. State may change before key-up.
        Check(false, true, Action.Forward);
        Check(true, true, Action.Forward);
        Check(false, true, Action.Forward);
        Check(true, false, Action.Forward);
        // Physical key with down suppressed by KLF_SHIFTLOCK.
        Check(true, true, Action.Switch);
        Check(false, false, Action.Switch);
        Check(true, false, Action.Block);
        Console.WriteLine("CapsState tests passed");
    }
}
