using System;

namespace RobRunOverlay.Core;

/// <summary>
/// One plain key for the overlay, N as it comes. It is only looked at, never taken: the game gets it too. That is why it is no
/// Windows hotkey. Not counted in menus, with Ctrl, Shift or Alt held, or while the player writes in the chat (Enter opens and sends).
/// </summary>
public sealed class QuickKey
{
    /// <summary>A chat closed some other way must not leave the key dead.</summary>
    private static readonly TimeSpan Chat = TimeSpan.FromSeconds(30);
    private bool _was, _enterWas;
    private DateTime _typing = DateTime.MinValue;

    /// <summary>Feed the keys as they are now. True once per press that counts.</summary>
    public bool Press(bool down, bool free, bool enter, bool esc, DateTime now)
    {
        if (enter && !_enterWas) _typing = now - _typing < Chat ? DateTime.MinValue : now;
        _enterWas = enter;
        if (esc) _typing = DateTime.MinValue;
        bool pressed = down && !_was;
        _was = down;
        if (!pressed) return false;
        if (now - _typing < Chat) { _typing = now; return false; }
        return free;
    }

    /// <summary>Another window is in front: what is pressed there is not for us.</summary>
    public void Skip(bool down, bool enter) { _was = down; _enterWas = enter; _typing = DateTime.MinValue; }

    /// <summary>Letters, digits, F1 to F12 and the number pad.</summary>
    public static bool Fits(int vk) => vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x60 and <= 0x69 or >= 0x70 and <= 0x7B;

    public static string Name(int vk) => !Fits(vk) ? "Off" : vk <= 0x5A ? ((char)vk).ToString() : vk <= 0x69 ? $"Num {vk - 0x60}" : $"F{vk - 0x6F}";
}
