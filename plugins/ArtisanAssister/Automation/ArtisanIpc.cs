namespace ArtisanAssister.Automation;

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
            Plugin.Log.Error(e, "ArtisanAssister: Artisan.CraftItem falhou");
            return false;
        }
    }

    public static void Stop()
    {
        try { Plugin.PluginInterface.GetIpcSubscriber<bool, object>("Artisan.SetEnduranceStatus").InvokeAction(false); }
        catch { }
    }
}
