namespace CraftingAssistant.Crafting.Automation;

/// <summary>Chamadas IPC do Artisan (PunishXIV). Ele mesmo troca de job, usa comida/poção e resolve o craft.</summary>
public static class ArtisanIpc
{
    public static bool Available => Game.PluginLoaded("Artisan");

    public static bool IsBusy()
    {
        try { return Plugin.PluginInterface.GetIpcSubscriber<bool>("Artisan.IsBusy").InvokeFunc(); }
        catch { return false; }
    }

    /// <summary>Crafta a receita 'amount' vezes (modo "Craft X" do Artisan).</summary>
    public static bool Craft(uint recipeId, int amount)
    {
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<ushort, int, object>("Artisan.CraftItem").InvokeAction((ushort)recipeId, amount);
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Crafting Assistant: Artisan.CraftItem falhou");
            return false;
        }
    }

    public static void Stop()
    {
        try { Plugin.PluginInterface.GetIpcSubscriber<bool, object>("Artisan.SetEnduranceStatus").InvokeAction(false); }
        catch { }
    }

    // ---------- quick synth ----------
    // O "Craft X" do IPC usa quick synth quando a opção "Use Quick Synthesis where possible" do Artisan está ligada
    // (Artisan.P.Config.QuickSynthMode). Não há IPC para ela, então o campo é lido/alterado por reflexão,
    // só em memória: o plugin liga durante a execução e devolve o valor original no fim.

    static System.Reflection.FieldInfo? cfgField, qsField;
    static System.Reflection.Assembly? cachedAsm;

    static object? ArtisanConfig()
    {
        try
        {
            var loaded = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == "Artisan" && p.IsLoaded);
            if (loaded == null) return null;
            // o assembly carregado agora (depois de atualizar/recarregar podem existir cópias antigas na memória)
            var all = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name == "Artisan" && a.GetType("Artisan.Artisan") != null).ToList();
            var asm = all.LastOrDefault(a => a.GetName().Version == loaded.Version) ?? all.LastOrDefault();
            if (asm == null) return null;
            if (asm != cachedAsm)
            {
                cachedAsm = asm; cfgField = qsField = null;
            }
            var type = asm.GetType("Artisan.Artisan")!;
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var instance = type.GetField("P", any | System.Reflection.BindingFlags.Static)?.GetValue(null);
            if (instance == null) return null;
            cfgField ??= type.GetField("Config", any | System.Reflection.BindingFlags.Instance);
            var config = cfgField?.GetValue(instance);
            if (config == null) return null;
            qsField ??= config.GetType().GetField("QuickSynthMode", any | System.Reflection.BindingFlags.Instance);
            return qsField == null ? null : config;
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "Crafting Assistant: não consegui ler a configuração do Artisan");
            return null;
        }
    }

    /// <summary>Estado atual do quick synth no Artisan (null = não deu para ler).</summary>
    public static bool? QuickSynthMode
    {
        get
        {
            var c = ArtisanConfig();
            return c == null ? null : (bool?)qsField!.GetValue(c);
        }
    }

    /// <summary>Liga/desliga o quick synth do Artisan. Retorna false se não deu.</summary>
    public static bool SetQuickSynthMode(bool on)
    {
        try
        {
            var c = ArtisanConfig();
            if (c == null) return false;
            qsField!.SetValue(c, on);
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "Crafting Assistant: não consegui mudar o quick synth do Artisan");
            return false;
        }
    }
}
