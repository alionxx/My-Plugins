using System.Numerics;
using CraftingAssistant.Buying;
using CraftingAssistant.Crafting.Automation;
using CraftingAssistant.Flow;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace CraftingAssistant.UI;

/// <summary>Barra fixa no rodapé enquanto algo roda: o que está acontecendo, quanto falta, pausar e parar. Aparece em todas as abas.</summary>
internal sealed class RunBar
{
    readonly FlowEngine flow; readonly AutoBuyer buyer; readonly Runner runner;

    static float S => Theme.Scale;

    public RunBar(FlowEngine flow, AutoBuyer buyer, Runner runner) { this.flow = flow; this.buyer = buyer; this.runner = runner; }

    bool Buying => buyer.State != Step.Idle;
    public bool Visible => flow.Running || Buying || runner.Running;
    public static float Height => MathF.Round(66 * S);

    /// <summary>Desenha a barra; retorna a aba a abrir quando o texto é clicado.</summary>
    public Tab? Draw()
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = Height;

        bool paused = flow.Running ? flow.Paused : Buying ? buyer.Paused : runner.Paused;
        bool pausing = !paused && (Buying ? buyer.PauseRequested : runner.PauseRequested);
        bool dry = Buying ? buyer.DryRun : runner.DryRun;
        var (fraction, left) = Buying
            ? ((float)buyer.ClicksDone / Math.Max(1, buyer.ClicksTotal), (TimeSpan?)(flow.Running ? flow.Remaining() : buyer.Remaining()))
            : (runner.TotalCrafts == 0 ? 0 : (float)runner.CraftsFinished / runner.TotalCrafts, !runner.HasEstimate ? null : flow.Running ? flow.Remaining() : runner.Remaining());

        var color = paused || pausing ? Theme.Warning : Theme.Accent;
        dl.AddRectFilled(pos, pos + new Vector2(w, h), Theme.Raised.U32(), 8 * S, ImDrawFlags.RoundCornersBottomRight);
        dl.AddRectFilled(pos, pos + new Vector2(w, 2 * S), Theme.Surface3.U32());
        dl.AddRectFilled(pos, pos + new Vector2(w * Math.Clamp(fraction, 0, 1), 2 * S), color.U32());

        // controles à direita
        var resume = paused || pausing;
        var pauseText = resume ? T("Resume", "Continuar") : T("Pause", "Pausar");
        var stopText = T("Stop", "Parar");
        var pw = MathF.Max(Widgets.ButtonWidth(null, pauseText), 110 * S);
        var sw = MathF.Max(Widgets.ButtonWidth(null, stopText), 90 * S);
        var bh = 44 * S;
        var by = (h + 2 * S - bh) / 2;
        var x = w - 16 * S - pw - 8 * S - sw;
        ImGui.SetCursorScreenPos(pos + new Vector2(x, by));
        if (Widgets.Button("rbPause", null, pauseText, resume ? ButtonKind.Primary : ButtonKind.Secondary, pw,
                resume ? T("Continues where it stopped.", "Continua de onde parou.") : T("Pauses at the next safe point.", "Pausa no próximo ponto seguro."), height: bh)) Toggle(resume);
        ImGui.SetCursorScreenPos(pos + new Vector2(x + pw + 8 * S, by));
        if (Widgets.Button("rbStop", null, stopText, ButtonKind.Danger, sw, height: bh)) Stop();

        // o que está acontecendo
        var title = pausing ? T("Pausing", "Pausando") : paused ? T("Paused", "Pausado")
            : Buying ? T("Buying", "Comprando")
            : runner.PullMode ? T("Pulling from the retainers", "Puxando dos retainers")
            : runner.Running ? T("Crafting", "Craftando") : T("Preparing", "Preparando");
        if (dry) title += T(" (simulation)", " (simulação)");
        var time = left is { } l ? T($"~{Kit.About(l)} left", $"restam ~{Kit.About(l)}") : "";
        var line = ImGui.GetTextLineHeight();
        var detail = Buying ? buyer.CurrentLabel : runner.Running ? runner.CurrentLabel : flow.Message;
        if (string.IsNullOrEmpty(detail)) detail = T("Getting ready...", "Preparando...");
        var tx = pos.X + 20 * S;
        var room = x - 36 * S;
        var ty = pos.Y + 2 * S + (h - 2 * S - line * 2 - 1 * S) / 2;
        dl.AddText(new Vector2(tx, ty), Theme.Text.U32(), Widgets.Ellipsize(title, room));
        var tw = ImGui.CalcTextSize(title).X + 12 * S;
        if (time != "" && tw + ImGui.CalcTextSize(time).X <= room) dl.AddText(new Vector2(tx + tw, ty), color.U32(), time);
        dl.AddText(new Vector2(tx, ty + line + 1 * S), Theme.TextDim.U32(), Widgets.Ellipsize(detail, room));

        ImGui.SetCursorScreenPos(pos);
        var open = ImGui.InvisibleButton("##rbOpen", new Vector2(MathF.Max(1, x - 8 * S), h));
        if (ImGui.IsItemHovered()) Widgets.Tooltip(T("Click to see the details.", "Clique para ver os detalhes."));
        return !open ? null : flow.Running ? Tab.Flow : Buying ? Tab.Buy : Tab.Craft;
    }

    void Toggle(bool resume)
    {
        if (flow.Running) { if (resume) flow.Resume(); else flow.Pause(); }
        else if (Buying) { if (resume) buyer.Resume(); else buyer.Pause(); }
        else if (resume) runner.Resume(); else runner.Pause();
    }

    void Stop()
    {
        if (flow.Running) flow.Stop();
        else if (Buying) buyer.Stop();
        else runner.Stop();
    }
}
