namespace DesktopSnow;

internal enum SnowPreset
{
    Light,
    Natural,
    Heavy
}

internal sealed class SnowfallSettings
{
    public SnowfallSettings()
    {
    }

    public double Intensity { get; set; } = 1.0;
    public double FlakeSize { get; set; } = 1.0;
    public double FallingSpeed { get; set; } = 1.0;
    public double WindStrength { get; set; } = 0.45;
    public double SnowOpacity { get; set; } = 0.85;
    public double AccumulationAmount { get; set; } = 0.7;
    public double MeltingSpeed { get; set; } = 0.35;
    public bool WindowAccumulation { get; set; } = true;
    public bool BottomAccumulation { get; set; } = true;
    public bool StartWithWindows { get; set; }

    public static SnowfallSettings CreatePreset(SnowPreset preset) =>
        preset switch
        {
            SnowPreset.Light => new SnowfallSettings
            {
                Intensity = 0.45,
                FlakeSize = 0.8,
                FallingSpeed = 0.8,
                WindStrength = 0.3,
                SnowOpacity = 0.62,
                AccumulationAmount = 0.35,
                MeltingSpeed = 0.55
            },
            SnowPreset.Heavy => new SnowfallSettings
            {
                Intensity = 1.8,
                FlakeSize = 1.2,
                FallingSpeed = 1.15,
                WindStrength = 0.75,
                SnowOpacity = 1.0,
                AccumulationAmount = 1.0,
                MeltingSpeed = 0.18
            },
            _ => new SnowfallSettings()
        };

    public SnowfallSettings Copy() => (SnowfallSettings)MemberwiseClone();

    public void ClampValues()
    {
        Intensity = Math.Clamp(Intensity, 0.1, 2.5);
        FlakeSize = Math.Clamp(FlakeSize, 0.5, 1.8);
        FallingSpeed = Math.Clamp(FallingSpeed, 0.35, 2.0);
        WindStrength = Math.Clamp(WindStrength, 0, 1.5);
        SnowOpacity = Math.Clamp(SnowOpacity, 0.2, 1.0);
        AccumulationAmount = Math.Clamp(AccumulationAmount, 0, 1.0);
        MeltingSpeed = Math.Clamp(MeltingSpeed, 0, 2.0);
    }
}
