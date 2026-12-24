using System.Runtime.InteropServices;

namespace Yomi.Core;

/// <summary>
/// Message-only window that owns the global hotkeys (F9 record, F8 save replay).
/// RegisterHotKey is a plain user-mode API - no keyboard hook, no driver.
/// </summary>
public sealed class HotkeyWindow : NativeWindow, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int HotkeyIdRecord = 1;
    private const int HotkeyIdReplay = 2;
    private const uint ModNoRepeat = 0x4000;
    private static readonly IntPtr HwndMessage = new(-3);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private bool _recordRegistered;
    private bool _replayRegistered;

    public event Action? HotkeyPressed;
    public event Action? SaveReplayPressed;

    public HotkeyWindow()
    {
        CreateHandle(new CreateParams
        {
            Caption = "YomiHotkeyWindow",
            Parent = HwndMessage,
        });
    }

    public bool Register(HotkeyBinding record, HotkeyBinding replay)
    {
        Unregister();
        var ok = true;
        // An empty binding means "disabled on purpose" - not a failure.
        if (!record.IsEmpty)
        {
            _recordRegistered = RegisterHotKey(Handle, HotkeyIdRecord, record.Modifiers | ModNoRepeat, record.VirtualKey);
            ok &= _recordRegistered;
        }
        if (!replay.IsEmpty)
        {
            _replayRegistered = RegisterHotKey(Handle, HotkeyIdReplay, replay.Modifiers | ModNoRepeat, replay.VirtualKey);
            ok &= _replayRegistered;
        }
        return ok;
    }

    public void Unregister()
    {
        if (_recordRegistered)
        {
            UnregisterHotKey(Handle, HotkeyIdRecord);
            _recordRegistered = false;
        }
        if (_replayRegistered)
        {
            UnregisterHotKey(Handle, HotkeyIdReplay);
            _replayRegistered = false;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            switch (m.WParam.ToInt32())
            {
                case HotkeyIdRecord:
                    HotkeyPressed?.Invoke();
                    return;
                case HotkeyIdReplay:
                    SaveReplayPressed?.Invoke();
                    return;
            }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}

