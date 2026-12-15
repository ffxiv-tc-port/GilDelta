using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using GilDelta.Localization;

namespace GilDelta.Windows.Widget;

public sealed class TrendRenderer : IWidgetRenderer
{
    public WidgetDensity Density => WidgetDensity.Trend;

    // RecentEvents is the scope's whole history, so the hourly buckets are rebuilt only
    // when the context or the minute changes, not every frame.
    private WidgetContext? _sparkCtx;
    private long _sparkMinute = -1;
    private float[] _spark = { 0 };

    public void Draw(WidgetContext ctx)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, ctx.Theme.TextMuted);
        ImGui.TextUnformatted(Strings.TotalWealthUpper);
        ImGui.PopStyleColor();

        ImGui.PushStyleColor(ImGuiCol.Text, ctx.Theme.TextPrimary);
        ImGui.SetWindowFontScale(1.5f);
        ImGui.TextUnformatted($"{ctx.Total:N0}");
        ImGui.SetWindowFontScale(1.0f);
        ImGui.PopStyleColor();
        TotalHotspot.Offer(ctx);

        var spark = Sparkline(ctx);
        if (spark.Length > 1)
        {
            var s = UiScale.Font;
            ImGui.PushStyleColor(ImGuiCol.PlotLines, ctx.Theme.PositiveDelta);
            ImGui.PlotLines("##spark", new ReadOnlySpan<float>(spark), spark.Length, "", float.MaxValue, float.MaxValue, new System.Numerics.Vector2(220 * s, 32 * s), sizeof(float));
            ImGui.PopStyleColor();
        }

        ImGui.PushStyleColor(ImGuiCol.Text, ctx.Theme.TextMuted);
        ImGui.TextUnformatted($"{Strings.Today}: {ctx.TodayDelta:+#,0;-#,0;0}");
        ImGui.PopStyleColor();
    }

    private float[] Sparkline(WidgetContext ctx)
    {
        // This frame's clock, not ctx.Now: the context can be up to a minute old.
        var now = DateTimeOffset.Now;
        var minute = ViewInputs.MinuteOf(now);
        if (ReferenceEquals(ctx, _sparkCtx) && minute == _sparkMinute) return _spark;

        _spark = BuildSparkline(ctx, now);
        _sparkCtx = ctx;
        _sparkMinute = minute;
        return _spark;
    }

    private static float[] BuildSparkline(WidgetContext ctx, DateTimeOffset now)
    {
        var since = now.AddHours(-24);
        var hours = ctx.RecentEvents
            .Where(e => e.Timestamp >= since)
            .GroupBy(e => (int)Math.Floor((now - e.Timestamp).TotalHours))
            .OrderBy(g => g.Key)
            .Select(g => (float)g.Sum(e => e.Amount))
            .ToArray();
        return hours.Length == 0 ? new float[] { 0 } : hours;
    }
}
