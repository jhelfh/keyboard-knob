namespace KeyboardKnob;

internal static class BuildVersion
{
    // The existing tray protocol has four 16-bit slots. Use the final one for
    // preview < release candidate < stable, without changing its wire format.
    internal static Version ForHandoff(Version assemblyVersion, string? informationalVersion)
    {
        var product = informationalVersion?.Split('+', 2)[0];
        var core = $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}";
        if (product == core)
            return new(assemblyVersion.Major, assemblyVersion.Minor, assemblyVersion.Build, ushort.MaxValue);
        if (product == null || !product.StartsWith(core + "-", StringComparison.Ordinal)) return assemblyVersion;

        var suffix = product[(core.Length + 1)..].Split('.', 2);
        if (suffix.Length != 2 || !ushort.TryParse(suffix[1], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var number) || number is 0 or > 32766)
            return assemblyVersion;
        var rank = suffix[0] switch { "preview" => number, "rc" => 32768 + number, _ => -1 };
        return rank < 0 ? assemblyVersion : new(assemblyVersion.Major, assemblyVersion.Minor, assemblyVersion.Build, rank);
    }
}
