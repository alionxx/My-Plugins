using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FightLog;

/// <summary>
/// Guarda as lutas em disco. A que está sendo gravada fica em active.json, um arquivo pequeno regravado a cada roll;
/// o histórico (fights.json) só é regravado quando ele mesmo muda. Recarregar o plugin no meio não perde nada.
/// </summary>
public sealed class FightStore
{
    /// <summary>fights.json. Até a 0.4.0 as lutas em andamento também ficavam aqui: agora só são lidas, para migrar.</summary>
    sealed class HistoryFile
    {
        public Fight? Active { get; set; }
        public Fight? Announced { get; set; }
        public List<Fight> Fights { get; set; } = new();
    }

    sealed class LiveFile
    {
        public Fight? Active { get; set; }
        public Fight? Announced { get; set; }
    }

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };

    readonly string historyPath, livePath;
    readonly Dictionary<string, byte[]> written = new();   // resumo do que já está em cada arquivo
    readonly Dictionary<Fight, (FightResult, Stats)> summaries = new();
    bool dirty;
    DateTime saveAt;

    public FightStore(string dir)
    {
        Directory.CreateDirectory(dir);
        historyPath = Path.Combine(dir, "fights.json");
        livePath = Path.Combine(dir, "active.json");
        var history = Read<HistoryFile>(historyPath);
        var live = Read<LiveFile>(livePath);
        Fights = history.Fights;
        var old = history.Active != null || history.Announced != null;
        var active = old ? history.Active : live.Active;
        var announced = old ? history.Announced : live.Announced;
        // o jogo fechou entre guardar no histórico e limpar a gravação: vale a do histórico
        if (active != null && Fights.Any(f => f.Id == active.Id)) active = null;
        if (active != null) Recorder = new Recorder(active) { Paused = true };   // volta pausada: pode ter passado tempo
        if (announced != null) Announcing = new Recorder(announced) { Paused = true };
        if (old && SaveLive()) SaveHistory();
    }

    public List<Fight> Fights { get; }
    public Recorder? Recorder { get; private set; }
    /// <summary>Luta que está sendo narrada, à parte da minha. Não entra no histórico sozinha.</summary>
    public Recorder? Announcing { get; private set; }

    /// <summary>Aumenta sempre que uma luta guardada pode ter mudado; as telas só refazem as contas quando ele muda.</summary>
    public int Version { get; private set; }

    /// <summary>Resultado e números de uma luta guardada, calculados uma vez até algo mudar.</summary>
    public (FightResult Result, Stats Stats) Summary(Fight f)
    {
        if (!summaries.TryGetValue(f, out var s)) summaries[f] = s = (Engine.Compute(f), Stats.Of(f));
        return s;
    }

    void Touch() { Version++; summaries.Clear(); }

    static T Read<T>(string path) where T : new()
    {
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new(); }
        catch (Exception e)
        {
            // não apaga o que não conseguiu ler
            var copy = $"{path}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(path, copy, true);
            Plugin.Log.Error(e, $"{Path.GetFileName(path)} ilegível; cópia em {copy}");
            return new();
        }
    }

    public void Announce(Fight? f)
    {
        Announcing = f == null ? null : new Recorder(f);
        Save();
    }

    public void Start(Fight f)
    {
        Recorder = new Recorder(f);
        Save();
    }

    /// <summary>Encerra a gravação e guarda a luta no histórico.</summary>
    public Fight? Finish(BellChoice bell)
    {
        if (Recorder?.Fight is not { } f) return null;
        f.Bell = bell;
        Trim(f);
        Fights.Insert(0, f);
        Discard();
        return f;
    }

    public void Discard()
    {
        Recorder = null;
        Save();
    }

    /// <summary>Volta a gravar uma luta do histórico.</summary>
    public void Resume(Fight f)
    {
        if (Recorder != null || !Fights.Remove(f)) return;
        f.Bell = BellChoice.None;
        Recorder = new Recorder(f);
        Touch();
        // primeiro onde ela passa a ficar, depois de onde ela saiu
        if (!SaveLive() || !SaveHistory()) Later(Retry);
    }

    public static void Trim(Fight f)
    {
        while (f.Turns.Count > 0 && f.Turns[^1].Blank) f.Turns.RemoveAt(f.Turns.Count - 1);
    }

    /// <summary>Algo foi editado: salva um segundo depois da última mudança, para não escrever a cada tecla.</summary>
    public void Changed() { Touch(); Later(1); }
    void Later(double seconds) { dirty = true; saveAt = DateTime.UtcNow.AddSeconds(seconds); }
    const double Retry = 30;   // disco recusou: não insiste a cada segundo

    public void AutoSave()
    {
        if (dirty && DateTime.UtcNow >= saveAt) Save();
    }

    public void Save()
    {
        Touch();
        dirty = false;
        if (!SaveHistory() || !SaveLive()) Later(Retry);
    }

    /// <summary>Um roll entrou: grava só a luta em andamento.</summary>
    public void RollAdded() { if (!SaveLive()) Later(Retry); }

    bool SaveHistory() => Write(historyPath, new HistoryFile { Fights = Fights });
    bool SaveLive() => Write(livePath, new LiveFile { Active = Recorder?.Fight, Announced = Announcing?.Fight });

    bool Write<T>(string path, T data)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
            var hash = SHA256.HashData(bytes);
            if (written.TryGetValue(path, out var last) && last.AsSpan().SequenceEqual(hash)) return true;   // igual ao que já está lá
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
            written[path] = hash;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Não consegui salvar as lutas; tento de novo em seguida.");
            return false;
        }
    }
}
