using CraftingAssistant.Crafting.Data;
using Dalamud.Plugin.Services;
namespace CraftingAssistant.Crafting.Automation;

public enum Phase { Idle, Bell, LeaveCraft, Craft, Finished }
public enum StepState { Pending, Crafting, Done, Failed }
public enum LogKind { Info, Good, Warn, Error }
public record LogLine(DateTime Time, string Text, LogKind Kind);

/// <summary>
/// Executa o plano etapa por etapa:
///   sino: guarda os produtos (e sobras) da etapa anterior e retira os materiais desta;
///   craft: manda cada receita ao Artisan na ordem e confere o que saiu;
///   no fim, uma última ida ao sino guarda tudo.
/// Pausa só em pontos seguros (entre retainers ou entre receitas) e continua de onde parou.
/// </summary>
public sealed unsafe partial class Runner : IDisposable
{
    readonly CrafterConfig cfg; readonly GameData data; readonly StockTracker stock;

    public Runner(CrafterConfig c, GameData d, StockTracker s)
    {
        cfg = c; data = d; stock = s;
        Plugin.Fw.Update += OnUpdate;
    }

    public void Dispose()
    {
        Plugin.Fw.Update -= OnUpdate;
        if (Phase is Phase.Craft && ArtisanIpc.IsBusy()) ArtisanIpc.Stop();
        RestoreQuickSynth();
    }

    // ---------- estado público (lido pela janela) ----------
    public BatchPlan? Plan { get; private set; }
    public Phase Phase { get; private set; } = Phase.Idle;
    public bool Running => Phase is not (Phase.Idle or Phase.Finished);
    /// <summary>Trabalhando de verdade agora (pausado não conta).</summary>
    public bool Active => Running && !Paused;
    public bool Paused { get; private set; }
    public bool PauseRequested { get; private set; }
    public bool DryRun { get; set; }
    public int BatchIndex { get; private set; }
    public int StepIndex { get; private set; }
    public bool FinalSession { get; private set; }
    public string CurrentLabel { get; private set; } = "";
    public readonly List<LogLine> Log = new();
    public readonly Dictionary<(int Batch, int Step), int> CraftsDone = new();
    public readonly Dictionary<(int Batch, int Step), StepState> Steps = new();
    public readonly HashSet<int> DoneBatches = new();
    public int Withdrawals { get; private set; }
    public int DepositsMade { get; private set; }
    public DateTime StartedAt { get; private set; }
    TimeSpan elapsedBefore; DateTime? pausedAt;

    public TimeSpan Elapsed => !Running ? elapsedBefore : elapsedBefore + ((pausedAt ?? DateTime.UtcNow) - StartedAt);

    public int TotalCrafts => Plan?.Batches.Sum(b => b.TotalCrafts) ?? 0;
    /// <summary>Crafts prontos, contando os do pedido em andamento no Artisan.</summary>
    public int CraftsFinished => CraftsDone.Values.Sum() + liveMade;
    int liveMade;            // feitos no pedido atual, ainda não somados em CraftsDone
    TimeSpan craftTime;      // tempo só craftando (sem retainers nem pausas)
    DateTime? lastTick;
    int bellSessions;        // idas ao sino concluídas

    public int DoneOf(int batch, int step) =>
        CraftsDone.GetValueOrDefault((batch, step)) + (Phase == Phase.Craft && batch == BatchIndex && step == StepIndex ? liveMade : 0);

    /// <summary>Já há crafts suficientes para medir o ritmo.</summary>
    public bool HasEstimate => Plan != null && BatchIndex < Plan.Batches.Count && craftTime > TimeSpan.Zero && CraftsFinished >= 3;

    double SecondsPerCraft => craftTime.TotalSeconds / Math.Max(1, CraftsFinished);

    /// <summary>Crafts que faltam no ritmo medido + uma ida ao sino por etapa restante e a final.</summary>
    public TimeSpan Remaining()
    {
        if (!HasEstimate) return TimeSpan.Zero;
        long left = 0;
        for (int b = BatchIndex; b < Plan!.Batches.Count; b++) left += CraftsLeft(b);
        var perBell = Math.Max(0, (Elapsed - craftTime).TotalSeconds) / Math.Max(1, bellSessions);
        var bells = FinalSession ? 0 : Plan.Batches.Count - BatchIndex;
        return TimeSpan.FromSeconds(SecondsPerCraft * left + perBell * bells);
    }

    /// <summary>Estimativa do que falta craftar na etapa atual.</summary>
    public TimeSpan BatchRemaining() => HasEstimate ? TimeSpan.FromSeconds(SecondsPerCraft * CraftsLeft(BatchIndex)) : TimeSpan.Zero;

    long CraftsLeft(int batch)
    {
        long left = 0;
        var crafts = Plan!.Batches[batch].Crafts;
        for (int i = 0; i < crafts.Count; i++) left += Math.Max(0, crafts[i].Crafts - DoneOf(batch, i));
        return left;
    }

    bool guided;
    DateTime wait;
    DateTime Ms(double seconds)
    {
        var extra = cfg.UseDelays ? Random.Shared.Next(cfg.DelayMin, Math.Max(cfg.DelayMin, cfg.DelayMax) + 1) / 1000.0 : 0;
        return DateTime.UtcNow.AddSeconds(seconds + extra);
    }

    // espera curta e fixa: usada dentro do retainer, onde cada passo espera o jogo responder (como o Artisan)
    static DateTime Fast(double seconds) => DateTime.UtcNow.AddSeconds(seconds);

    public void Note(string text, LogKind kind = LogKind.Info)
    {
        Log.Add(new LogLine(DateTime.Now, text, kind));
        if (Log.Count > 300) Log.RemoveRange(0, Log.Count - 300);
        var msg = "[Crafting Assistant] " + (DryRun ? T("[SIMULATION] ", "[SIMULAÇÃO] ") : "") + text;
        if (kind == LogKind.Error) Plugin.Chat.PrintError(msg); else if (kind != LogKind.Info) Plugin.Chat.Print(msg);
        Plugin.Log.Info(text);
    }

    // ---------- controle ----------
    public void SetPlan(BatchPlan? plan)
    {
        if (Running) return;
        Plan = plan;
        CraftsDone.Clear(); Steps.Clear(); DoneBatches.Clear();
        liveMade = 0; craftTime = TimeSpan.Zero; bellSessions = 0; lastTick = null;
        Withdrawals = 0; DepositsMade = 0; elapsedBefore = TimeSpan.Zero;
        Phase = Phase.Idle; CurrentLabel = "";
    }

    /// <summary>'guided': parte do fluxo Fazer tudo. Vai sozinho ao sino (a compra pode ter terminado longe) e sempre guarda as sobras.</summary>
    public void Start(int fromBatch = 0, bool guided = false)
    {
        if (Plan == null || Plan.Batches.Count == 0 || Running || Plugin.BuyerBusy()) return;
        BatchIndex = Math.Clamp(fromBatch, 0, Plan.Batches.Count - 1);
        for (int i = 0; i < BatchIndex; i++) DoneBatches.Add(i);
        StepIndex = 0; FinalSession = false; qsWarned = false; this.guided = guided;
        Paused = false; PauseRequested = false; pausedAt = null;
        StartedAt = DateTime.UtcNow;
        Note(T($"Starting at step {BatchIndex + 1} of {Plan.Batches.Count}.", $"Começando na etapa {BatchIndex + 1} de {Plan.Batches.Count}."), LogKind.Good);
        LeaveCraftThenBell(false);
    }

    public void Pause()
    {
        if (!Running || Paused) return;
        PauseRequested = true;
        CurrentLabel = T("Pausing at the next safe point...", "Pausando no próximo ponto seguro...");
    }

    public void Resume()
    {
        if (PauseRequested && !Paused) { PauseRequested = false; return; }
        if (!Paused || Plugin.BuyerBusy()) return;
        Paused = false; PauseRequested = false;
        if (pausedAt is { } p) { StartedAt += DateTime.UtcNow - p; pausedAt = null; }
        Note(T("Resuming.", "Continuando."));
        // o sino é refeito do zero (confere de novo o que falta); o craft continua na receita em que parou
        if (Phase is Phase.Bell or Phase.LeaveCraft) LeaveCraftThenBell(FinalSession);
        else if (Phase == Phase.Craft) cs = CSub.Start;
        wait = DateTime.UtcNow;
    }

    public void Stop()
    {
        if (!Running) return;
        if (Phase == Phase.Craft && ArtisanIpc.IsBusy()) ArtisanIpc.Stop();
        RestoreQuickSynth();
        elapsedBefore = Elapsed; liveMade = 0;
        Phase = Phase.Idle; Paused = false; PauseRequested = false; pausedAt = null;
        CurrentLabel = "";
        if (PullMode) { PullMode = false; elapsedBefore = savedElapsed; }
        Note(T("Stopped.", "Parado."), LogKind.Warn);
    }

    // ---------- puxar prontos (só retirada, sem craft) ----------
    public bool PullMode { get; private set; }
    readonly Dictionary<uint, long> pullTargets = new();
    TimeSpan savedElapsed;

    /// <summary>
    /// Vai ao sino e retira dos retainers até ter no inventário 'targets[id]' de cada item
    /// (ex.: os itens do workshop já craftados, para entregar nas fases). Traz o que couber.
    /// </summary>
    public void StartPull(Dictionary<uint, long> targets)
    {
        if (Running || targets.Count == 0 || Plugin.BuyerBusy()) return;
        pullTargets.Clear();
        foreach (var (id, q) in targets) if (q > 0) pullTargets[id] = q;
        guided = false;
        PullMode = true; savedElapsed = elapsedBefore;
        Paused = false; PauseRequested = false; pausedAt = null;
        StartedAt = DateTime.UtcNow;
        LeaveCraftThenBell(false);
    }

    void EndPull()
    {
        PullMode = false;
        elapsedBefore = savedElapsed;
        Phase = Plan != null && DoneBatches.Count == Plan.Batches.Count && Plan.Batches.Count > 0 ? Phase.Finished : Phase.Idle;
        CurrentLabel = "";
        Note(T("Finished items are in your inventory.", "Itens prontos no inventário."), LogKind.Good);
    }

    void PauseNow(string why, LogKind kind = LogKind.Warn)
    {
        Paused = true; PauseRequested = false; pausedAt = DateTime.UtcNow;
        RestoreQuickSynth();   // enquanto pausado, o Artisan volta ao normal (você pode craftar à mão)
        CurrentLabel = T("Paused: ", "Pausado: ") + why;
        Note(why + T(" Fix it and click Resume.", " Resolva e clique em Continuar."), kind);
    }

    // ponto seguro: aplica a pausa pedida
    bool SafePoint()
    {
        if (!PauseRequested) return false;
        Paused = true; PauseRequested = false; pausedAt = DateTime.UtcNow;
        RestoreQuickSynth();
        CurrentLabel = T("Paused", "Pausado");
        Note(T("Paused. Click Resume to continue where it stopped.", "Pausado. Clique em Continuar para seguir de onde parou."), LogKind.Warn);
        return true;
    }

    void OnUpdate(IFramework _)
    {
        if (!Running || Paused) { lastTick = null; return; }
        var now = DateTime.UtcNow;
        if (Phase == Phase.Craft && lastTick is { } last) craftTime += now - last;
        lastTick = now;
        if (now < wait) return;
        try
        {
            switch (Phase)
            {
                case Phase.Bell: BellTick(now); break;
                case Phase.LeaveCraft: LeaveCraftTick(now); break;
                case Phase.Craft: CraftTick(now); break;
            }
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Crafting Assistant: erro na execução");
            PauseNow(T("Unexpected error: ", "Erro inesperado: ") + e.Message, LogKind.Error);
        }
    }

    Batch CurrentBatch => Plan!.Batches[BatchIndex];

    // ---------- sair da postura de craft antes de ir ao sino ----------
    DateTime leaveT0; int leaveTries;

    void LeaveCraftThenBell(bool final)
    {
        FinalSession = final;
        Phase = Phase.LeaveCraft; leaveT0 = DateTime.UtcNow; leaveTries = 0;
        CurrentLabel = T("Closing the crafting log", "Fechando o caderno de receitas");
        wait = Ms(0.8);
    }

    void LeaveCraftTick(DateTime now)
    {
        if (DryRun || (!Game.InCraftingStance && Game.ReadyAddon("RecipeNote") == null)) { BeginBell(FinalSession); return; }
        if (ArtisanIpc.IsBusy()) { wait = now.AddSeconds(1); return; }
        if (now - leaveT0 > TimeSpan.FromSeconds(4) * (leaveTries + 1))
        {
            if (++leaveTries > 4) { PauseNow(T("Could not leave crafting (close the crafting log).", "Não consegui sair do craft (feche o caderno de receitas).")); return; }
        }
        Game.CloseCraftingLog();
        wait = now.AddSeconds(1);
    }

    // ---------- craft ----------
    enum CSub { Start, WaitStart, WaitDone, Check }
    CSub cs; int stepBefore, stepAsked, stepTries; DateTime cT0, idleSince;

    void BeginCraft()
    {
        bellSessions++;
        Phase = Phase.Craft; StepIndex = 0; cs = CSub.Start; stepTries = 0;
        Note(T($"Step {BatchIndex + 1}: materials ready, crafting {CurrentBatch.Crafts.Count} recipe(s).", $"Etapa {BatchIndex + 1}: materiais prontos, craftando {CurrentBatch.Crafts.Count} receita(s)."));
        wait = Ms(1);
    }

    void CraftTick(DateTime now)
    {
        var batch = CurrentBatch;
        if (StepIndex >= batch.Crafts.Count) { FinishBatch(); return; }
        var step = batch.Crafts[StepIndex];
        var key = (BatchIndex, StepIndex);
        var name = data.Name(step.ItemId);

        switch (cs)
        {
            case CSub.Start:
            {
                liveMade = 0;
                if (SafePoint()) return;
                var left = step.Crafts - CraftsDone.GetValueOrDefault(key);
                if (left <= 0) { Steps[key] = StepState.Done; NextStep(); return; }
                if (!DryRun && !ArtisanIpc.Available) { PauseNow(T("Artisan is not loaded.", "O Artisan não está carregado.")); return; }
                if (!DryRun && ArtisanIpc.IsBusy()) { CurrentLabel = T("Waiting for Artisan to be free", "Esperando o Artisan ficar livre"); wait = now.AddSeconds(1); return; }

                Steps[key] = StepState.Crafting;
                CurrentLabel = T($"Crafting {name}: {left}x ({StepIndex + 1}/{batch.Crafts.Count})", $"Craftando {name}: {left}x ({StepIndex + 1}/{batch.Crafts.Count})");
                if (DryRun)
                {
                    Note(T($"would send to Artisan: {left}x {name} (recipe {step.RecipeId}).", $"mandaria ao Artisan: {left}x {name} (receita {step.RecipeId})."));
                    CraftsDone[key] = step.Crafts; Steps[key] = StepState.Done;
                    NextStep(); wait = now.AddSeconds(0.4); return;
                }
                bool quick = EnsureQuickSynth();
                // o jogo faz no máximo 99 quick synths por vez: pede em partes
                var ask = quick ? Math.Min(left, MaxQuickSynth) : left;
                stepBefore = StockTracker.InInventory(step.ItemId);
                stepAsked = ask;
                if (!ArtisanIpc.Craft(step.RecipeId, ask)) { PauseNow(T($"Artisan refused the recipe for {name}.", $"O Artisan recusou a receita de {name}.")); return; }
                Note($"Artisan{(quick ? " (quick synth)" : "")}: {ask}x {name}" + (ask < left ? T($" (of {left}).", $" (de {left}).") : "."));
                cT0 = now; cs = CSub.WaitStart; wait = now.AddSeconds(1.5); return;
            }

            case CSub.WaitStart:
                if (ArtisanIpc.IsBusy()) { cs = CSub.WaitDone; idleSince = DateTime.MinValue; wait = now.AddSeconds(1); return; }
                // terminou rápido demais (ou nem começou): confere o inventário
                if (now - cT0 > TimeSpan.FromSeconds(12)) { cs = CSub.Check; return; }
                wait = now.AddSeconds(0.5); return;

            case CSub.WaitDone:
            {
                var made = Math.Max(0, StockTracker.InInventory(step.ItemId) - stepBefore) / Math.Max(1, step.Yield);
                liveMade = (int)Math.Min(made, stepAsked);
                CurrentLabel = T($"Crafting {name}: {Math.Min(made, stepAsked)}/{stepAsked} ({StepIndex + 1}/{batch.Crafts.Count})", $"Craftando {name}: {Math.Min(made, stepAsked)}/{stepAsked} ({StepIndex + 1}/{batch.Crafts.Count})");
                if (ArtisanIpc.IsBusy()) { idleSince = DateTime.MinValue; wait = now.AddSeconds(1); return; }
                // livre por 2 s seguidos = terminou
                if (idleSince == DateTime.MinValue) { idleSince = now; wait = now.AddSeconds(0.5); return; }
                if (now - idleSince < TimeSpan.FromSeconds(2)) { wait = now.AddSeconds(0.5); return; }
                cs = CSub.Check; return;
            }

            case CSub.Check:
            {
                var made = Math.Max(0, StockTracker.InInventory(step.ItemId) - stepBefore) / Math.Max(1, step.Yield);
                made = Math.Min(made, stepAsked);
                liveMade = 0;
                CraftsDone[key] = CraftsDone.GetValueOrDefault(key) + made;
                var left = step.Crafts - CraftsDone[key];
                if (left <= 0)
                {
                    Steps[key] = StepState.Done; stepTries = 0;
                    NextStep(); wait = Ms(1); return;
                }
                // saiu tudo o que foi pedido nesta parte (quick synth em lotes de 99): pede a próxima parte
                if (made >= stepAsked) { cs = CSub.Start; wait = Ms(1); return; }
                if (stepTries++ < cfg.MaxCraftRetries)
                {
                    Note(T($"{name}: got {made} of {stepAsked}. Retrying the {left} left.", $"{name}: saíram {made} de {stepAsked}. Tentando de novo os {left} que faltam."), LogKind.Warn);
                    cs = CSub.Start; wait = Ms(2); return;
                }
                Steps[key] = StepState.Failed; stepTries = 0;
                cs = CSub.Start;
                PauseNow(T($"{name}: {left} craft(s) missing. Check materials, job level and Artisan.", $"{name}: faltaram {left} craft(s). Confira materiais, nível do job e o Artisan."), LogKind.Error);
                return;
            }
        }
    }

    void NextStep() { StepIndex++; cs = CSub.Start; stepTries = 0; }

    void FinishBatch()
    {
        DoneBatches.Add(BatchIndex);
        Note(T($"Step {BatchIndex + 1} of {Plan!.Batches.Count} done.", $"Etapa {BatchIndex + 1} de {Plan!.Batches.Count} concluída."), LogKind.Good);
        if (BatchIndex + 1 < Plan.Batches.Count)
        {
            BatchIndex++;
            LeaveCraftThenBell(false);
        }
        else LeaveCraftThenBell(true);
    }

    // ---------- quick synth ----------
    const int MaxQuickSynth = 99;
    bool? qsPrev;          // valor original do Artisan enquanto o plugin mantém o quick synth ligado
    bool qsWarned;

    /// <summary>Com a opção ligada, liga o quick synth do Artisan (guardando o valor dele). Retorna se está em quick synth.</summary>
    bool EnsureQuickSynth()
    {
        if (!cfg.QuickSynth) { RestoreQuickSynth(); return false; }
        if (qsPrev != null) return true;
        var cur = ArtisanIpc.QuickSynthMode;
        if (cur != null && ArtisanIpc.SetQuickSynthMode(true)) { qsPrev = cur; return true; }
        if (!qsWarned)
        {
            qsWarned = true;
            Note(T("Could not turn on Artisan's quick synth from here. Turn on \"Use Quick Synthesis where possible\" in Artisan (Endurance); otherwise it crafts normally.", "Não consegui ligar o quick synth do Artisan por aqui. Ligue \"Use Quick Synthesis where possible\" no Artisan (Endurance); sem isso ele crafta normal."), LogKind.Warn);
        }
        return cur == true;
    }

    /// <summary>Devolve ao Artisan o valor de quick synth que ele tinha antes.</summary>
    void RestoreQuickSynth()
    {
        if (qsPrev is not { } prev) return;
        ArtisanIpc.SetQuickSynthMode(prev);
        qsPrev = null;
    }

    void Finish()
    {
        RestoreQuickSynth();
        elapsedBefore = Elapsed;
        Phase = Phase.Finished; CurrentLabel = "";
        Note(T($"All done: {Plan!.Batches.Count} step(s), {CraftsFinished} craft(s) in {(int)Elapsed.TotalMinutes} min.", $"Tudo pronto: {Plan!.Batches.Count} etapa(s), {CraftsFinished} craft(s) em {(int)Elapsed.TotalMinutes} min."), LogKind.Good);

    }
}
