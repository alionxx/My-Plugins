using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace OlaEorzea.Windows;

public class ConfigWindow : Window
{
    private readonly Configuration configuration;

    public ConfigWindow(Plugin plugin)
        : base("Configurações - Olá Eorzea###OlaEorzeaConfig", ImGuiWindowFlags.AlwaysAutoResize)
    {
        configuration = plugin.Configuration;
    }

    public override void Draw()
    {
        var showLocation = configuration.ShowLocation;
        if (ImGui.Checkbox("Mostrar local atual", ref showLocation))
        {
            configuration.ShowLocation = showLocation;
            configuration.Save();
        }
    }
}
