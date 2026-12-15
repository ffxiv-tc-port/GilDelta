using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace GilDelta.Windows;

/// <summary>
/// Hard-coded sizes are written for Dalamud's stock 16 px font and scaled by the font in
/// use. <c>GetFontSize</c> already includes GlobalScale. Draw-time only (needs an ImGui frame).
/// </summary>
internal static class UiScale
{
    public static float Font => ImGui.GetFontSize() / 16f;

    /// <summary>For <c>Window.Size</c> / <c>SizeConstraints</c>, which Dalamud multiplies by GlobalScale itself.</summary>
    public static float WindowSize => ImGui.GetFontSize() / 16f / ImGuiHelpers.GlobalScale;
}
