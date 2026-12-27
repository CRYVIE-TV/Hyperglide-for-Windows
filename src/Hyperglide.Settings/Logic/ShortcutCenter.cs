namespace Hyperglide.Settings;

/// <summary>Owns the global shortcuts: registers them, and changes them so that a working one is never lost. On any
/// problem the old combination keeps working and the reason is kept for Settings. No two are ever the same.</summary>
public sealed class ShortcutCenter
{
    public static readonly ShortcutRole[] Roles = [ShortcutRole.Glide, ShortcutRole.Conversation, ShortcutRole.Mute, ShortcutRole.Halt, ShortcutRole.AstraClip];
    private readonly AppSettings settings;
    private readonly IGlobalHotKeys keys;
    private readonly Dictionary<ShortcutRole, (Action Down, Action Up)> handlers = [];
    private readonly Dictionary<ShortcutRole, HotKeyCombo> registered = [];
    private readonly Dictionary<ShortcutRole, string> problems = [];

    public ShortcutCenter(AppSettings settings, IGlobalHotKeys keys)
    {
        (this.settings, this.keys) = (settings, keys);
        AstraClipWanted = settings.HoldsAstraClipShortcut;
        settings.PropertyChanged += (_, e) =>
        {
            if (started && e.PropertyName is nameof(AppSettings.HotKeyText) or nameof(AppSettings.ConversationHotKeyText) or nameof(AppSettings.AstraClipHotKeyText) or nameof(AppSettings.HaltHotKeyText) or nameof(AppSettings.MuteHotKeyText)
                or nameof(AppSettings.AstraClipConsent) or nameof(AppSettings.Model)) Refresh();
        };
    }

    private bool started, changing;
    /// <summary>The combinations held right now.</summary>
    public IReadOnlyDictionary<ShortcutRole, HotKeyCombo> Registered => registered;
    public IReadOnlyDictionary<ShortcutRole, string> Problems => problems;
    public ShortcutRole? RecordingRole { get; private set; }
    public bool IsRecording => RecordingRole is not null;
    /// <summary>Modifiers held while a new combination is recorded.</summary>
    public KeyModifiers HeldModifiers { get; private set; }
    /// <summary>The clip shortcut is taken only while the user agreed to clips and picked Astra.</summary>
    public Func<bool> AstraClipWanted { get; set; }
    public event Action? Changed;
    /// <summary>A shortcut was registered, released or replaced: a press in progress on the old one is void.</summary>
    public event Action<ShortcutRole>? RegistrationChanged;

    /// <summary>A shortcut that works was pressed (the setup window's try-out).</summary>
    public event Action<ShortcutRole>? Pressed;

    public void SetHandlers(ShortcutRole role, Action down, Action up) => handlers[role] = (down, up);
    public HotKeyCombo? Combo(ShortcutRole role) => settings.HotKey(role);
    public bool IsWanted(ShortcutRole role) => role != ShortcutRole.AstraClip || AstraClipWanted();

    /// <summary>Call once the handlers are set: takes the shortcuts, and follows the settings from then on.</summary>
    public IReadOnlyList<ShortcutRole> Start() { started = true; return Refresh(); }

    /// <summary>Holds every wanted shortcut and releases the rest. Returns those that failed in this call.</summary>
    public IReadOnlyList<ShortcutRole> Refresh()
    {
        if (changing) return [];
        List<ShortcutRole> failed = [];
        foreach (var role in Roles)
        {
            var target = IsWanted(role) ? Combo(role) : null;
            if (Equals(registered.GetValueOrDefault(role), target)) { if (target is null) problems.Remove(role); continue; }
            if (target is null) { Release(role); problems.Remove(role); continue; }
            if (Clash(role, target) is { } other)
            {
                Release(role);
                problems[role] = L10n.Format("shortcut.error.clash", target.DisplayName, HotKeyCombo.RoleName(other));
                failed.Add(role);
            }
            else if (Register(role, target)) problems.Remove(role);
            else { Release(role); problems[role] = L10n.Format("shortcut.error.taken_pick", target.DisplayName); failed.Add(role); }
        }
        Changed?.Invoke();
        return failed;
    }

    /// <summary>Checks and takes the new combination before the old one goes. The problem, or null once it is saved.</summary>
    public string? Change(ShortcutRole role, HotKeyCombo? combo)
    {
        EndRecording();
        if (Equals(combo, Combo(role))) { problems.Remove(role); Changed?.Invoke(); return null; }
        if (combo is null)
        {
            if (!HotKeyCombo.CanBeCleared(role)) return Fail(role, L10n.Format("shortcut.error.cannot_disable", HotKeyCombo.RoleName(role)));
            Release(role);
        }
        else
        {
            if (combo.ValidationProblem is { } invalid) return Fail(role, invalid);
            if (Clash(role, combo) is { } other) return Fail(role, L10n.Format("shortcut.error.clash", combo.DisplayName, HotKeyCombo.RoleName(other)));
            // IGlobalHotKeys keeps the previous combination when the new one is taken.
            if (IsWanted(role) && !Register(role, combo))
                return Fail(role, registered.TryGetValue(role, out var kept) ? L10n.Format("shortcut.error.taken_kept", combo.DisplayName, kept.DisplayName) : L10n.Format("shortcut.error.taken_pick", combo.DisplayName));
        }
        changing = true;
        try { settings.SetHotKey(role, combo); } finally { changing = false; }
        problems.Remove(role);
        Changed?.Invoke();
        return null;
    }

    /// <summary>No shortcut fires while one is recorded, so the keys reach the recorder. One role at a time.</summary>
    public void BeginRecording(ShortcutRole role)
    {
        HeldModifiers = 0;
        RecordingRole = role;
        keys.Suspended = true;
        Changed?.Invoke();
    }
    public void EndRecording()
    {
        if (RecordingRole is null) return;
        RecordingRole = null;
        HeldModifiers = 0;
        keys.Suspended = false;
        Changed?.Invoke();
    }
    public void SetHeldModifiers(KeyModifiers held)
    {
        if (RecordingRole is null || held == HeldModifiers) return;
        HeldModifiers = held;
        Changed?.Invoke();
    }

    private ShortcutRole? Clash(ShortcutRole role, HotKeyCombo combo) => Roles.Where(r => r != role && Equals(Combo(r), combo)).Select(r => (ShortcutRole?)r).FirstOrDefault();
    private string Fail(ShortcutRole role, string problem) { problems[role] = problem; Changed?.Invoke(); return problem; }
    private bool Register(ShortcutRole role, HotKeyCombo combo)
    {
        if (keys.Set(role, combo, () => { Pressed?.Invoke(role); if (handlers.TryGetValue(role, out var h)) h.Down(); }, () => { if (handlers.TryGetValue(role, out var h)) h.Up(); }) is not null) return false;
        registered[role] = combo;
        RegistrationChanged?.Invoke(role);
        return true;
    }
    private void Release(ShortcutRole role)
    {
        if (!registered.Remove(role)) return;
        keys.Set(role, null, () => { }, () => { });
        RegistrationChanged?.Invoke(role);
    }
}
