namespace GearTray.Input;

/// <summary>
/// Which shortcuts are blocked right now (the "Off" or, while gaming, the "Off in games" column of the Shortcuts
/// list), in the form the keyboard hook looks them up in. Immutable: a new one is made when anything changes.
/// </summary>
internal sealed class ShortcutRules
{
    public bool StartBlocked { get; init; }      // a tap of the Windows key opens Start
    public bool OfficeBlocked { get; init; }     // Ctrl+Alt+Shift+Win
    public bool OtherWinBlocked { get; init; }   // Windows key combinations the list doesn't name
    public bool F1HelpBlocked { get; init; }     // F1 on the desktop, the taskbar or in File Explorer
    private readonly HashSet<int> _winBlocked = [], _winListed = [], _blocked = [];
    private readonly bool[] _blockedVk = new bool[256]; // keys that appear in _blocked: only these need the modifiers looked up

    /// <summary>Key for the lookups: Alt/Ctrl/Shift as Hotkey's flags, then the key.</summary>
    public static int Key(int mods, int vk) => (mods & 7) << 8 | vk;

    /// <summary>Adds a combination of a row, blocked or not (a listed Windows key combination that isn't blocked must
    /// not fall under "any other Win+key").</summary>
    public void Add(Hotkey h, bool blocked)
    {
        if ((h.Mods & Hotkey.Win) != 0)
        {
            _winListed.Add(Key(h.Mods, h.Vk));
            if (blocked) _winBlocked.Add(Key(h.Mods, h.Vk));
        }
        else if (blocked && h.Vk is > 0 and < 256)
        {
            _blocked.Add(Key(h.Mods, h.Vk));
            _blockedVk[h.Vk] = true;
        }
    }

    public bool WinComboBlocked(int mods, int vk) =>
        _winBlocked.Contains(Key(mods, vk)) || (OtherWinBlocked && !_winListed.Contains(Key(mods, vk)));

    public bool MayBlock(int vk) => vk is > 0 and < 256 && _blockedVk[vk];
    public bool ComboBlocked(int mods, int vk) => _blocked.Contains(Key(mods, vk));
}

/// <summary>
/// Blocks shortcuts by the current ShortcutRules; the keyboard hook asks it about every real key event. Windows key
/// combinations are judged by the key pressed while the Windows key is held, with whatever Ctrl/Alt/Shift are held
/// then (those themselves always go through). A blocked key's release is blocked too. When something was blocked
/// while Win or Alt was held, an unassigned "mask" key is sent, so letting go of Win doesn't open Start and letting go
/// of Alt doesn't open the menu bar of the program in front. Win+L and Ctrl+Alt+Del are handled by Windows before any
/// hook sees them and can't be blocked. Used on the hook thread only.
/// </summary>
internal sealed class ShortcutBlocker
{
    public const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_F1 = 0x70;

    /// <summary>What the hook must send after answering.</summary>
    public enum Inject
    {
        None,
        /// <summary>The mask key (down and up).</summary>
        Mask,
        /// <summary>
        /// The mask key, then this key's release again (it was held back). For letting go of Win: the mask has to reach
        /// Windows before the release, and anything sent while answering arrives after the event being answered.
        /// </summary>
        MaskThenRelease,
    }

    /// <summary>An unassigned key: sent (down and up) so Windows sees that Win or Alt wasn't pressed on its own.</summary>
    public const int MaskKey = 0xE8;

    private static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or >= 0xA0 and <= 0xA5;

    private volatile ShortcutRules _rules;
    private int _winDown;           // bit 1: left Windows key down, bit 2: right
    private bool _winSwallowed;     // this Windows key press never reached Windows (the Office key)
    private bool _masked;           // the mask key was sent during this Windows key press
    private readonly HashSet<int> _swallowed = [];  // keys whose press was swallowed: their release is too
    private readonly HashSet<int> _passed = [];     // keys whose press went through: their release does too

    public ShortcutBlocker(ShortcutRules rules) => _rules = rules;

    /// <summary>New rules (from any thread); a key already held keeps what was decided for it.</summary>
    public ShortcutRules Rules { get => _rules; set => _rules = value; }

    /// <summary>
    /// Which Windows keys are really down now (bit 1: left, bit 2: right). Asked only while a Windows key is believed
    /// held, so a release this blocker never saw (Win+L, then let go on the lock screen) doesn't leave every later key
    /// judged as Win+key. Null: no check (the offline tests).
    /// </summary>
    public Func<int>? WinKeysDown { get; set; }

    /// <summary>Forgets every key believed held (the hook was put back and may have missed releases).</summary>
    public void Reset()
    {
        _winDown = 0;
        _winSwallowed = false;
        _masked = false;
        _swallowed.Clear();
        _passed.Clear();
    }

    /// <summary>
    /// True when the event must not reach Windows (as it is). <paramref name="modifiers"/>: Alt/Ctrl/Shift held, as
    /// Hotkey's flags (asked only when needed). <paramref name="explorerInFront"/>: the desktop, the taskbar or a File
    /// Explorer window is in front (asked only for F1). <paramref name="inject"/>: what to send afterwards.
    /// </summary>
    public bool Block(int vk, bool up, Func<int> modifiers, Func<bool> explorerInFront, out Inject inject)
    {
        inject = Inject.None;
        var rules = _rules;
        if (vk is VK_LWIN or VK_RWIN)
        {
            int bit = vk == VK_LWIN ? 1 : 2;
            if (!up)
            {
                if (_winDown == 0)
                {
                    _masked = false;
                    // Ctrl+Shift+Alt first and Win last is the Office key: Windows acts on it when Win is let go, so
                    // the whole press is kept from it. Whatever is pressed with it then goes on as a normal combination.
                    _winSwallowed = rules.OfficeBlocked && modifiers() == 7;
                }
                _winDown |= bit;
                return _winSwallowed;
            }
            _winDown &= ~bit;
            bool swallowed = _winSwallowed;
            if (_winDown == 0)
            {
                _winSwallowed = false;
                // A tap opens Start (or, with Ctrl+Alt+Shift held, Office) when it's let go, unless another key came in
                // between: hold the release back and send the mask key ahead of it.
                if (!swallowed && !_masked && (rules.StartBlocked || (rules.OfficeBlocked && modifiers() == 7)))
                {
                    inject = Inject.MaskThenRelease;
                    return true;
                }
            }
            return swallowed;
        }

        // A Windows key release that never came here: believe Windows about it. Not for a press GearTray swallowed
        // itself (the Office key): that one never reached Windows, so Windows thinks it is up.
        if (_winDown != 0 && !_winSwallowed && WinKeysDown is { } winKeysDown)
        {
            _winDown &= winKeysDown();
            if (_winDown == 0) _masked = false;
        }

        if (up)
        {
            _passed.Remove(vk);
            return _swallowed.Remove(vk);
        }
        if (IsModifier(vk)) return false;

        bool blocked;
        bool winCombo = _winDown != 0 && !_winSwallowed;
        if (winCombo) blocked = rules.WinComboBlocked(modifiers(), vk);
        else blocked = (rules.MayBlock(vk) && rules.ComboBlocked(modifiers(), vk))
                       || (vk == VK_F1 && rules.F1HelpBlocked && explorerInFront());
        if (!blocked)
        {
            _swallowed.Remove(vk); // its release was missed (hook removed for a moment): this press goes through, so must its release
            _passed.Add(vk);
            return false;
        }
        // A key held from before (W while walking) only has its repeats swallowed; its release must go through.
        if (!_passed.Contains(vk)) _swallowed.Add(vk);
        // Swallowed, so the mask sent now still reaches Windows before Win or Alt is let go.
        if (winCombo) { if (!_masked) { _masked = true; inject = Inject.Mask; } }
        else if ((modifiers() & Hotkey.Alt) != 0) inject = Inject.Mask;
        return true;
    }
}
