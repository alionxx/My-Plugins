using System.Text.Json;
using System.Text.Json.Serialization;

namespace FightLog;

/// <summary>Guarda as lutas em disco, inclusive a que está sendo gravada: recarregar o plugin no meio não perde nada.</summary>
public sealed class FightStore
{
    sealed class Data
    {
        public Fight? Active { get; set; }
        public Fight? Announced { get; set; }
        public List<Fight> Fights { get; set; } = new();
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    readonly string path;
    readonly Data data;
    bool dirty;
    DateTime changedAt;

    public FightStore(string dir)
    {
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, "fights.json");
        data = Load();
        if (data.Active is { } a) Recorder = new Recorder(a) { Paused = true };   // volta pausada: pode ter passado tempo
        if (data.Announced is { } n) Announcing = new Recorder(n) { Paused = true };
    }

    public List<Fight> Fights => data.Fights;
    public Recorder? Recorder { get; private set; }
    /// <summary>Luta que está sendo narrada, à parte da minha. Não entra no histórico sozinha.</summary>
    public Recorder? Announcing { get; private set; }

    public void Announce(Fight? f)
    {
        data.Announced = f;
        Announcing = f == null ? null : new Recorder(f);
        Save();
    }

    Data Load()
    {
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Json) ?? new(); }
        catch (Exception e)
        {
            // não apaga o que não conseguiu ler
            var copy = $"{path}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(path, copy, true);
            Plugin.Log.Error(e, $"fights.json ilegível; cópia em {copy}");
            return new();
        }
    }

    public void Start(Fight f)
    {
        data.Active = f;
        Recorder = new Recorder(f);
        Save();
    }

    /// <summary>Encerra a gravação e guarda a luta no histórico.</summary>
    public Fight? Finish(BellChoice bell)
    {
        if (data.Active is not { } f) return null;
        f.Bell = bell;
        Trim(f);
        data.Fights.Insert(0, f);
        Discard();
        return f;
    }

    public void Discard()
    {
        data.Active = null;
        Recorder = null;
        Save();
    }

    /// <summary>Volta a gravar uma luta do histórico.</summary>
    public void Resume(Fight f)
    {
        if (data.Active != null || !data.Fights.Remove(f)) return;
        f.Bell = BellChoice.None;
        Start(f);
    }

    public static void Trim(Fight f)
    {
        while (f.Turns.Count > 0 && f.Turns[^1].Blank) f.Turns.RemoveAt(f.Turns.Count - 1);
    }

    public void Changed() { dirty = true; changedAt = DateTime.UtcNow; }

    /// <summary>Salva um segundo depois da última mudança, para não escrever a cada tecla.</summary>
    public void AutoSave()
    {
        if (dirty && DateTime.UtcNow - changedAt > TimeSpan.FromSeconds(1)) Save();
    }

    public void Save()
    {
        dirty = false;
        try
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
            File.Move(temp, path, true);
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Não consegui salvar as lutas; tento de novo em seguida.");
            Changed();
        }
    }
}
