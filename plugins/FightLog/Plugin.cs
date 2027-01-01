using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace FightLog;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Cmd { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objs { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Fw { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    const string Command = "/fightlog";

    internal static Configuration Cfg { get; private set; } = null!;
    internal static Fonts Fonts { get; private set; } = null!;
    internal static List<Rules> Venues => Cfg.Venues!;

    readonly WindowSystem ws = new("FightLog");
    readonly FightStore store;
    readonly RollCapture capture;
    readonly MainWindow win;

    public Plugin()
    {
        Cfg = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Cfg.Venues is not { Count: > 0 }) Cfg.Venues = Rules.Defaults();
        Loc.Pt = Cfg.Language == "pt-BR";
        Theme.Configure(Cfg.AccentColor, Cfg.BackgroundColor, Cfg.WindowOpacity, Cfg.UiScale);
        Fonts = new Fonts(Cfg.UiScale);

        store = new FightStore(PluginInterface.GetPluginConfigDirectory());
        var session = new Session(store);
        win = new MainWindow(session);
        capture = new RollCapture(session.OnRoll);
        ws.AddWindow(win);
        PluginInterface.UiBuilder.Draw += ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi += win.OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi += win.OpenSettings;
        Fw.Update += OnUpdate;
        Cmd.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = T("opens the window | start = records against your target with the last rules | pause = pauses or resumes | undo = removes the last roll",
                            "abre a janela | start = grava contra o seu alvo com as últimas regras | pause = pausa ou continua | undo = desfaz o último roll"),
        });
    }

    void OnUpdate(IFramework _)
    {
        store.AutoSave();
        Cfg.AutoSave();
    }

    void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start":
                if (store.Recorder != null) Say(T("A fight is already being recorded.", "Já tem uma luta sendo gravada."));
                else if (win.Record.StartOnTarget() is { } name) Say(T($"Recording against {name}.", $"Gravando contra {name}."));
                else Say(T("Target your opponent first.", "Selecione o oponente como alvo primeiro."));
                break;
            case "pause":
                if (store.Recorder is not { } rec) Say(T("No fight is being recorded.", "Nenhuma luta sendo gravada."));
                else { rec.Paused = !rec.Paused; Say(rec.Paused ? T("Paused.", "Pausado.") : T("Recording.", "Gravando.")); }
                break;
            case "undo":
                if (store.Recorder?.UndoLast() is { } e) { store.RollAdded(); Say(T($"Removed the {e.Value}.", $"Roll {e.Value} desfeito.")); }
                else Say(T("Nothing to undo.", "Nada para desfazer."));
                break;
            default: win.Toggle(); break;
        }
    }

    static void Say(string text) => Chat.Print(text, "Fight Log");

    /// <summary>Aplica a aparência escolhida e a barra do título. Depois: descartar a fonte e Theme.Pop(). O conteúdo usa PushContent.</summary>
    internal static IDisposable PushStyle()
    {
        Theme.Configure(Cfg.AccentColor, Cfg.BackgroundColor, Cfg.WindowOpacity, Cfg.UiScale);
        Fonts.EnsureScale(Cfg.UiScale);
        Theme.Push();
        var font = Fonts.Body.Push();
        Theme.PushTitleBar();
        return font;
    }

    /// <summary>Fonte e medidas do conteúdo da janela, até descartar.</summary>
    internal static IDisposable PushContent()
    {
        var font = Fonts.Body.Push();
        Theme.PushContent();
        return new ContentStyle(font);
    }

    sealed class ContentStyle(IDisposable font) : IDisposable
    {
        public void Dispose() { Dalamud.Bindings.ImGui.ImGui.PopStyleVar(3); font.Dispose(); }
    }

    public void Dispose()
    {
        Cmd.RemoveHandler(Command);
        Fw.Update -= OnUpdate;
        capture.Dispose();
        PluginInterface.UiBuilder.Draw -= ws.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= win.OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi -= win.OpenSettings;
        ws.RemoveAllWindows();
        store.Save();
        Cfg.Save();
        Fonts.Dispose();
    }
}
