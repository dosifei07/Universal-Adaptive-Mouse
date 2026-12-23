namespace UAM.Desktop.Theming;

/// <summary>
/// The surface material a palette uses. Flat is the original look; LiquidGlass
/// adds translucent layered surfaces, rims and soft shadows on the surfaces
/// that opt in with the glass style classes. It is a static material only:
/// there is no backdrop blur or refraction.
/// </summary>
public enum ThemeMaterial
{
    Flat,
    LiquidGlass
}
