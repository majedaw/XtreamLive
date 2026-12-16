using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace XtreamLive.Services;

/// <summary>
/// Parental PIN. With a PIN set, locked categories (chosen ones + adult-looking ones) are hidden
/// everywhere until the PIN is entered; they lock again when the app closes or on "Lock now".
/// </summary>
public static class ParentalService
{
    private static readonly Regex AdultName = new(@"(\bxxx\b|\badults?\b|18\s*\+|\+\s*18|\bporn|\bsex\b|\berotic|\bplayboy\b|\bhustler\b|\bbrazzers\b|\bvivid\b|for adults)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True after the PIN was entered in this session.</summary>
    public static bool Unlocked { get; set; }

    public static bool HasPin => !string.IsNullOrEmpty(SettingsStore.Current.PinHash);

    /// <summary>True when locked content must be hidden right now.</summary>
    public static bool Active => HasPin && !Unlocked;

    public static bool LooksAdult(string categoryName) => AdultName.IsMatch(categoryName);

    public static bool IsLockedCategory(string id, string name)
    {
        var s = SettingsStore.Current;
        return s.LockedCategories.Contains(id) || (s.LockAdult && LooksAdult(name));
    }

    public static void SetPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        SettingsStore.Current.PinSalt = Convert.ToHexString(salt);
        SettingsStore.Current.PinHash = Hash(pin, salt);
        SettingsStore.Save();
    }

    public static void RemovePin()
    {
        SettingsStore.Current.PinSalt = null;
        SettingsStore.Current.PinHash = null;
        SettingsStore.Save();
        Unlocked = false;
    }

    public static bool Check(string pin)
    {
        var s = SettingsStore.Current;
        if (string.IsNullOrEmpty(s.PinHash) || string.IsNullOrEmpty(s.PinSalt)) return true;
        var expected = Convert.FromHexString(s.PinHash);
        var actual = Convert.FromHexString(Hash(pin, Convert.FromHexString(s.PinSalt)));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static string? ValidateNewPin(string pin) =>
        pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit) ? "Use 4 to 8 digits" : null;

    private static string Hash(string pin, byte[] salt) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, 100_000, HashAlgorithmName.SHA256, 32));
}
