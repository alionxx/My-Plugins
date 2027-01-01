using Dalamud.Configuration;

namespace FightLog;

/// <summary>Salvo em %AppData%\XIVLauncher\pluginConfigs\FightLog.json. As lutas ficam à parte, em FightLog\fights.json.</summary>
[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // null até a primeira vez: uma lista já preenchida aqui seria somada à salva ao carregar
    public List<Rules>? Venues { get; set; }
    public string LastVenue { get; set; } = "";
    public string MyName { get; set; } = "";          // vazio = nome do personagem

    public ExtraRoll Extra { get; set; } = ExtraRoll.Ignore;
    public bool ReadRandom { get; set; } = true;
    public bool ReadDice { get; set; } = true;
    public bool Announce { get; set; } = true;

    // narrador
    public string ShoutChannel { get; set; } = "/sh";
    public string ShoutHp { get; set; } = Announcer.DefaultHp;
    public string ShoutBlocks { get; set; } = Announcer.DefaultBlocks;

    // aparência
    public uint AccentColor { get; set; } = 0xE0AE4C;
    public uint BackgroundColor { get; set; } = 0x12141A;
    public float WindowOpacity { get; set; } = 1f;
    public float UiScale { get; set; } = 1f;
    public string SidebarMode { get; set; } = "auto"; // auto | full | compact
    public string Language { get; set; } = "en";      // en | pt-BR

    bool dirty;
    DateTime changedAt;

    public void Save()
    {
        dirty = false;
        Plugin.PluginInterface.SavePluginConfig(this);
    }

    /// <summary>Para campos digitados: salva um segundo depois da última mudança, não a cada tecla.</summary>
    public void Changed() { dirty = true; changedAt = DateTime.UtcNow; }

    public void AutoSave()
    {
        if (dirty && DateTime.UtcNow - changedAt > TimeSpan.FromSeconds(1)) Save();
    }
}
