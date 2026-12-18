using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Lumina.Excel.Sheets;

namespace ModeloPlugin.Windows;

public class MainWindow : Window
{
    private readonly Plugin plugin;

    public MainWindow(Plugin plugin) : base("Modelo Plugin###ModeloPluginMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(300, 150),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    // Chamado a cada quadro enquanto a janela está aberta.
    public override void Draw()
    {
        var player = Plugin.PlayerState;
        if (!player.IsLoaded || !player.ClassJob.IsValid)
        {
            ImGui.Text("Entre com um personagem primeiro.");
            return;
        }

        ImGui.Text($"Job: {player.ClassJob.Value.Abbreviation} (nível {player.Level})");

        if (plugin.Configuration.ShowLocation &&
            Plugin.DataManager.GetExcelSheet<TerritoryType>().TryGetRow(Plugin.ClientState.TerritoryType, out var territory))
        {
            ImGui.Text($"Local: {territory.PlaceName.Value.Name}");
        }

        ImGui.Spacing();
        if (ImGui.Button("Configurações"))
            plugin.ToggleConfig();
    }
}
