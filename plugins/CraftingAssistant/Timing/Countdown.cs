namespace CraftingAssistant.Timing;

/// <summary>
/// O tempo restante mostrado na tela. Desce junto com o relógio e só se corrige quando a previsão nova se afasta de verdade,
/// aos poucos: assim o número não pula a cada craft ou compra.
/// </summary>
public sealed class Countdown
{
    double shown, raw; DateTime last, computed; object? token;

    /// <param name="run">Identifica a execução: quando muda, o contador recomeça do valor novo.</param>
    public TimeSpan Get(object run, bool paused, Func<double> estimate) => Get(run, paused, estimate, DateTime.UtcNow);

    public TimeSpan Get(object run, bool paused, Func<double> estimate, DateTime now)
    {
        var dt = (now - last).TotalSeconds;
        if (!run.Equals(token) || dt > 30 || dt < 0)
        {
            token = run; raw = shown = Math.Max(1, estimate()); last = computed = now;
            return TimeSpan.FromSeconds(shown);
        }
        last = now;
        if (paused) { computed = now; return TimeSpan.FromSeconds(shown); }
        shown -= dt;
        // o cálculo olha o inventário: uma vez por segundo basta
        if ((now - computed).TotalSeconds >= 1) { raw = Math.Max(1, estimate()); computed = now; }
        else raw = Math.Max(1, raw - dt);

        var off = raw - shown;
        var slack = Math.Clamp(raw * 0.03, 2, 240);
        if (Math.Abs(off) > slack)
        {
            // desvio grande (rota refeita, etapa pulada) corrige em segundos; pequeno, em cerca de um minuto
            var pull = Math.Abs(off) > raw * 0.35 ? 4 : Math.Clamp(raw / 10, 3, 45);
            shown += (off - Math.Sign(off) * slack) * (1 - Math.Exp(-dt / pull));
        }
        shown = Math.Max(1, shown);
        return TimeSpan.FromSeconds(shown);
    }
}
