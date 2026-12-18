using System;
using Dalamud.Configuration;

namespace ModeloPlugin;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public bool ShowLocation { get; set; } = true;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
