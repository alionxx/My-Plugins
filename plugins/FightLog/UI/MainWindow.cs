using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace FightLog.UI;

public enum Tab { Record, History, Stats, Rules, Settings }

/// <summary>Janela única do plugin: o menu à esquerda e a tela da aba escolhida.</summary>
public sealed class MainWindow : Window
{
    readonly Session session;
    readonly HistoryPage history;
    readonly StatsPage stats;
    readonly RulesPage rules;
    readonly SettingsPage settings = new();
    internal RecordPage Record { get; }

    Tab tab = Tab.Record;
    IDisposable? titleFont;

    static float S => Theme.Scale;

    public MainWindow(Session session) : base("   Fight Log###FightLog", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.session = session;
        Record = new RecordPage(session);
        history = new HistoryPage(session, () => tab = Tab.Record);
        stats = new StatsPage(session);
        rules = new RulesPage(Record.VenuesChanged);
        Size = new Vector2(1240, 800);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(440, 400), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public void OpenMain() => IsOpen = true;
    public void OpenSettings() { tab = Tab.Settings; IsOpen = true; }

    public override void PreDraw() => titleFont = Plugin.PushStyle();

    public override void PostDraw()
    {
        titleFont?.Dispose();
        titleFont = null;
        Theme.Pop();
    }

    public override void Draw()
    {
        using var style = Plugin.PushContent();
        var origin = ImGui.GetCursorScreenPos();
        var whole = ImGui.GetContentRegionAvail();
        var narrow = whole.X < 900 * S;
        var dock = MathF.Round((narrow ? 60 : 180) * S);
        DrawDock(origin, new Vector2(dock, whole.Y), narrow);
        ImGui.SetCursorScreenPos(origin + new Vector2(dock, 0));
        // cada aba no seu quadro: rolagem e IDs não se misturam
        if (ImGui.BeginChild($"##tab{tab}", new Vector2(whole.X - dock, whole.Y), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            switch (tab)
            {
                case Tab.Record: Record.Draw(); break;
                case Tab.History: history.Draw(); break;
                case Tab.Stats: stats.Draw(); break;
                case Tab.Rules: rules.Draw(); break;
                case Tab.Settings: settings.Draw(); break;
            }
        }
        ImGui.EndChild();
    }

    void DrawDock(Vector2 start, Vector2 size, bool narrow)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(start, start + size, Theme.Raised.U32(), 8 * S, ImDrawFlags.RoundCornersBottomLeft);
        var items = new[]
        {
            (Tab.Record, FontAwesomeIcon.FistRaised, T("Fight", "Luta")),
            (Tab.History, FontAwesomeIcon.BookOpen, T("History", "Histórico")),
            (Tab.Stats, FontAwesomeIcon.ChartBar, T("Stats", "Estatísticas")),
            (Tab.Rules, FontAwesomeIcon.BalanceScale, T("Rules", "Regras")),
            (Tab.Settings, FontAwesomeIcon.Cog, T("Settings", "Ajustes")),
        };
        var pad = 8 * S;
        var step = 48 * S;
        for (var i = 0; i < items.Length; i++)
        {
            var (t, icon, label) = items[i];
            var p = start + new Vector2(pad, pad + step * i);
            var q = p + new Vector2(size.X - pad * 2, step - 6 * S);
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton($"##dock{t}", q - p)) tab = t;
            var hovered = ImGui.IsItemHovered();
            var active = tab == t;
            if (active || hovered) dl.AddRectFilled(p, q, (active ? Theme.Raised.Mix(Theme.Accent, 0.16f) : Theme.Surface2).U32(), 8 * S);
            var mid = (p.Y + q.Y) / 2;
            Widgets.DrawIconCentered(dl, new Vector2(narrow ? (p.X + q.X) / 2 : p.X + 22 * S, mid), icon, active ? Theme.Accent : hovered ? Theme.Text : Theme.TextDim);
            if (!narrow) dl.AddText(new Vector2(p.X + 44 * S, mid - ImGui.GetTextLineHeight() / 2), (active || hovered ? Theme.Text : Theme.TextDim).U32(), label);
            else if (hovered) Widgets.Tooltip(label);
            if (t == Tab.Record && session.Store.Recorder is { } rec) dl.AddCircleFilled(new Vector2(q.X - 10 * S, narrow ? p.Y + 10 * S : mid), 4 * S, (rec.Paused ? Theme.Warning : Theme.Danger).U32());
        }
    }
}
