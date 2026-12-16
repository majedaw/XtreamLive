using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using XtreamLive.Services;

namespace XtreamLive.Views;

/// <summary>Phase 3 settings: multiple accounts, themes, parental PIN, backup and restore.</summary>
public partial class MainWindow
{
    private static MenuItem Sub(string header, params object[] items)
    {
        var mi = new MenuItem { Header = header };
        foreach (var i in items) mi.Items.Add(i);
        return mi;
    }

    /// <summary>Extra entries for the settings (gear) menu.</summary>
    private void AddPowerSettings(ContextMenu menu)
    {
        menu.Items.Add(new Separator());
        menu.Items.Add(AccountsMenu());
        menu.Items.Add(ThemeMenu());
        menu.Items.Add(ParentalMenu());
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Back up settings…", BackupSettings));
        menu.Items.Add(Item("Restore settings…", RestoreSettings));
        menu.Items.Add(new Separator());
        menu.Items.Add(UpdatesMenu());
    }

    // =============================================================== accounts

    private MenuItem AccountsMenu()
    {
        var s = SettingsStore.Current;
        var m = new MenuItem { Header = "Accounts" };
        foreach (var a in s.Accounts)
        {
            bool current = a.Matches(s.Server, s.Username);
            m.Items.Add(Item(a.Display, () => { if (!current) SwitchAccount(a); }, isChecked: current));
        }
        if (s.Accounts.Count > 0) m.Items.Add(new Separator());
        m.Items.Add(Item("Add account…", AddAccount));
        var others = s.Accounts.Where(a => !a.Matches(s.Server, s.Username)).ToList();
        if (others.Count > 0)
        {
            var remove = new MenuItem { Header = "Remove account" };
            foreach (var a in others) remove.Items.Add(Item(a.Display, () => RemoveAccount(a)));
            m.Items.Add(remove);
        }
        return m;
    }

    private void SwitchAccount(SavedAccount a)
    {
        SettingsStore.Save();
        SettingsStore.ActivateAccount(a);
        if (!App.TryOpenSaved()) App.ShowLogin("Enter the password for this account.");
        Close();
    }

    private void AddAccount()
    {
        SettingsStore.Save();
        App.ShowLogin(blank: true, reopenOnCancel: true);
        Close();
    }

    private void RemoveAccount(SavedAccount a)
    {
        if (MessageBox.Show(this, $"Remove {a.Display} from this PC?", "Remove account",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SettingsStore.ForgetAccount(a);
        ShowToast("Account removed", 0xE74D);
    }

    // =============================================================== themes

    private MenuItem ThemeMenu()
    {
        var m = new MenuItem { Header = "Theme" };
        var theme = ThemeService.CurrentTheme;
        foreach (var t in ThemeService.Themes)
            m.Items.Add(Item(t.Name, () => ThemeService.SetTheme(t.Name), isChecked: t == theme));
        m.Items.Add(new Separator());
        var accent = ThemeService.CurrentAccent;
        foreach (var a in ThemeService.Accents)
            m.Items.Add(Item($"{a.Name} accent", () => ThemeService.SetAccent(a.Name), isChecked: a == accent));
        return m;
    }

    // =============================================================== parental PIN

    private MenuItem ParentalMenu()
    {
        var s = SettingsStore.Current;
        var m = new MenuItem { Header = ParentalService.HasPin ? (ParentalService.Unlocked ? "Parental lock (unlocked)" : "Parental lock (on)") : "Parental lock" };
        if (!ParentalService.HasPin)
        {
            m.Items.Add(Item("Set a PIN…", SetPin));
        }
        else
        {
            if (ParentalService.Unlocked) m.Items.Add(Item("Lock now", LockNow));
            else m.Items.Add(Item("Unlock locked channels…", () => RequirePin("Unlock channels")));
            m.Items.Add(Item("Change PIN…", ChangePin));
            m.Items.Add(Item("Remove PIN…", RemovePin));
        }
        m.Items.Add(new Separator());
        m.Items.Add(Item("Lock adult categories automatically", () =>
        {
            if (!RequirePin("Change parental settings", refresh: false)) return;
            s.LockAdult = !s.LockAdult;
            SettingsStore.Save();
            RebuildFiltered();
        }, isChecked: s.LockAdult));
        int n = s.LockedCategories.Count;
        m.Items.Add(Item(n == 0 ? "Lock any category: right-click it" : $"{n} categor{(n == 1 ? "y" : "ies")} locked by you", () => { }, enabled: false));
        return m;
    }

    /// <summary>True if no PIN is set, it's already unlocked, or the user enters it now (which unlocks).</summary>
    private bool RequirePin(string title, bool refresh = true)
    {
        if (!ParentalService.Active) return true;
        var pin = InputDialog.AskPin(this, title, "Enter your parental PIN.", "Unlock",
            p => ParentalService.Check(p) ? null : "Wrong PIN");
        if (pin is null) return false;
        ParentalService.Unlocked = true;
        if (refresh) RebuildFiltered();
        ShowToast("Locked channels are visible until you lock again or close the app", 0xE785);
        return true;
    }

    private void LockNow()
    {
        ParentalService.Unlocked = false;
        RebuildFiltered();
        ShowToast("Locked channels hidden", 0xE72E);
    }

    private void SetPin()
    {
        var pin = InputDialog.AskPin(this, "Set a parental PIN", "4 to 8 digits. Locked categories (adult ones and any you choose) are hidden until it's entered.",
            "Next", ParentalService.ValidateNewPin);
        if (pin is null) return;
        var again = InputDialog.AskPin(this, "Confirm PIN", "Enter the same PIN again.", "Set PIN",
            p => p == pin ? null : "The PINs don't match");
        if (again is null) return;
        ParentalService.SetPin(pin);
        ParentalService.Unlocked = false;
        RebuildFiltered();
        ShowToast("Parental PIN set: locked channels are now hidden", 0xE72E);
    }

    private void ChangePin()
    {
        var old = InputDialog.AskPin(this, "Change PIN", "Enter your current PIN.", "Next",
            p => ParentalService.Check(p) ? null : "Wrong PIN");
        if (old is null) return;
        var pin = InputDialog.AskPin(this, "Change PIN", "Enter the new PIN (4 to 8 digits).", "Next", ParentalService.ValidateNewPin);
        if (pin is null) return;
        var again = InputDialog.AskPin(this, "Change PIN", "Enter the new PIN again.", "Save",
            p => p == pin ? null : "The PINs don't match");
        if (again is null) return;
        ParentalService.SetPin(pin);
        ShowToast("PIN changed", 0xE73E);
    }

    private void RemovePin()
    {
        var old = InputDialog.AskPin(this, "Remove PIN", "Enter your PIN. Nothing will be locked any more.", "Remove",
            p => ParentalService.Check(p) ? null : "Wrong PIN");
        if (old is null) return;
        ParentalService.RemovePin();
        RebuildFiltered();
        ShowToast("Parental PIN removed", 0xE785);
    }

    /// <summary>Right-click menu entries for a provider category.</summary>
    private void AddCategoryLockItems(ContextMenu menu, CategoryItem c)
    {
        var s = SettingsStore.Current;
        if (s.LockedCategories.Contains(c.Id))
        {
            menu.Items.Add(Item("Remove PIN lock", () =>
            {
                if (!RequirePin("Remove lock", refresh: false)) return;
                s.LockedCategories.Remove(c.Id);
                SettingsStore.Save();
                RebuildFiltered();
            }));
        }
        else if (s.LockAdult && ParentalService.LooksAdult(c.Name))
        {
            menu.Items.Add(Item("Locked automatically (adult)", () => { }, enabled: false));
        }
        else
        {
            menu.Items.Add(Item("Lock with PIN…", () => LockCategory(c)));
        }
    }

    private void LockCategory(CategoryItem c)
    {
        if (!ParentalService.HasPin)
        {
            SetPin();
            if (!ParentalService.HasPin) return;
        }
        else if (!RequirePin("Lock category", refresh: false)) return;

        var s = SettingsStore.Current;
        if (!s.LockedCategories.Contains(c.Id)) s.LockedCategories.Add(c.Id);
        SettingsStore.Save();
        ParentalService.Unlocked = false;
        RebuildFiltered();
        ShowToast($"{c.Name} is locked", 0xE72E);
    }

    // =============================================================== backup / restore

    private sealed class BackupFile
    {
        public string App { get; set; } = "XtreamLive";
        public int Version { get; set; } = 1;
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public List<string> Favorites { get; set; } = new();
        public List<string> Recent { get; set; } = new();
        public List<string> HiddenCategories { get; set; } = new();
        public List<CustomGroup> CustomGroups { get; set; } = new();
        public List<string>? AllowedCountries { get; set; }
        public bool CleanNames { get; set; }
        public bool ResumeOnStart { get; set; }
        public int Volume { get; set; }
        public string? Theme { get; set; }
        public string? Accent { get; set; }
        public List<string> LockedCategories { get; set; } = new();
        public bool LockAdult { get; set; }
        public string? PinHash { get; set; }
        public string? PinSalt { get; set; }
        /// <summary>Server + username only. Passwords are never written to a backup.</summary>
        public List<SavedAccount> Accounts { get; set; } = new();
    }

    private void BackupSettings()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Back up XtreamLive settings",
            FileName = $"XtreamLive backup {DateTime.Now:yyyy-MM-dd}.json",
            Filter = "XtreamLive backup (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;

        var s = SettingsStore.Current;
        var b = new BackupFile
        {
            Favorites = s.Favorites, Recent = s.Recent, HiddenCategories = s.HiddenCategories, CustomGroups = s.CustomGroups,
            AllowedCountries = s.AllowedCountries, CleanNames = s.CleanNames, ResumeOnStart = s.ResumeOnStart, Volume = s.Volume,
            Theme = s.Theme, Accent = s.Accent, LockedCategories = s.LockedCategories, LockAdult = s.LockAdult,
            PinHash = s.PinHash, PinSalt = s.PinSalt,
            Accounts = s.Accounts.Select(a => new SavedAccount { Server = a.Server, Username = a.Username }).ToList(),
        };
        try
        {
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
            ShowToast("Settings backed up (passwords are not included)", 0xE74E);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowToast("Couldn't save the backup", 0xE783);
        }
    }

    private void RestoreSettings()
    {
        // A PIN protects the parental settings a backup would replace.
        if (!RequirePin("Restore settings", refresh: false)) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Restore XtreamLive settings",
            Filter = "XtreamLive backup (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;

        BackupFile? b;
        try { b = JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(dlg.FileName)); }
        catch { b = null; }
        if (b is null || b.App != "XtreamLive")
        {
            MessageBox.Show(this, "That file isn't an XtreamLive backup.", "Restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this,
                $"Replace your favorites, groups, hidden categories, theme and parental settings with the backup from {b.CreatedUtc.ToLocalTime():d MMM yyyy}?",
                "Restore settings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var s = SettingsStore.Current;
        s.Favorites = b.Favorites;
        s.Recent = b.Recent;
        s.HiddenCategories = b.HiddenCategories;
        s.CustomGroups = b.CustomGroups;
        s.AllowedCountries = b.AllowedCountries;
        s.CleanNames = b.CleanNames;
        s.ResumeOnStart = b.ResumeOnStart;
        s.Theme = b.Theme;
        s.Accent = b.Accent;
        s.LockedCategories = b.LockedCategories;
        s.LockAdult = b.LockAdult;
        s.PinHash = b.PinHash;
        s.PinSalt = b.PinSalt;
        foreach (var a in b.Accounts.Where(a => !s.Accounts.Any(x => x.Matches(a.Server, a.Username))))
            s.Accounts.Add(new SavedAccount { Server = a.Server, Username = a.Username });
        SettingsStore.Save();

        ParentalService.Unlocked = false;
        ThemeService.Apply();
        ChannelGroup.UseCleanNames = s.CleanNames;
        foreach (var g in _groupsAll) g.RefreshName();
        BuildCountryItems();
        RebuildFiltered();
        ShowToast("Settings restored", 0xE777);
    }
}
