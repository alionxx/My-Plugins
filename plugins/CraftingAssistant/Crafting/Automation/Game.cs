using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace CraftingAssistant.Crafting.Automation;

// Pequenas operações no jogo: janelas, menus, sino de retainer e IPC de outros plugins.
public static unsafe class Game
{
    // ---------- janelas (addons) ----------
    public static AtkUnitBase* Addon(string name)
    {
        var p = Plugin.GameGui.GetAddonByName(name, 1);
        return (AtkUnitBase*)p.Address;
    }

    public static bool IsReady(AtkUnitBase* a) => a != null && a->IsVisible && a->UldManager.LoadedState == AtkLoadState.Loaded;

    public static AtkUnitBase* ReadyAddon(string name)
    {
        var a = Addon(name);
        return IsReady(a) ? a : null;
    }

    // Callback com valores mistos (int, uint, bool): o mesmo que um clique do jogador na janela.
    public static void Fire(AtkUnitBase* addon, bool close, params object[] vals)
    {
        if (addon == null) return;
        var v = stackalloc AtkValue[vals.Length];
        NativeMemory.Clear(v, (nuint)(sizeof(AtkValue) * vals.Length));
        for (int k = 0; k < vals.Length; k++)
            switch (vals[k])
            {
                case uint u: v[k].Type = AtkValueType.UInt; v[k].UInt = u; break;
                case bool b: v[k].Type = AtkValueType.Bool; v[k].Byte = (byte)(b ? 1 : 0); break;
                default: v[k].Type = AtkValueType.Int; v[k].Int = Convert.ToInt32(vals[k]); break;
            }
        addon->FireCallback((uint)vals.Length, v, close);
    }

    // Avança uma janela de diálogo (Talk) como um clique.
    public static void ClickTalk(AtkUnitBase* talk)
    {
        if (talk == null) return;
        var stage = AtkStage.Instance();
        if (stage == null) return;
        // o jogo lê quem recebe (Listener) e o alvo (Target): com os dois zerados ele acessa o endereço 0 e fecha
        var evt = new AtkEvent
        {
            Listener = (AtkEventListener*)talk,
            Target = &stage->AtkEventTarget,
            State = new AtkEventState { StateFlags = (AtkEventStateFlags)132 },
        };
        var data = new AtkEventData();
        talk->ReceiveEvent(AtkEventType.MouseDown, 0, &evt, &data);
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        talk->ReceiveEvent(AtkEventType.MouseUp, 0, &evt, &data);
    }

    // Opções de um menu SelectString / SelectIconString.
    public static List<string> MenuEntries(AtkUnitBase* a, bool icon)
    {
        var list = new List<string>();
        if (a == null) return list;
        if (icon)
        {
            var m = &((AddonSelectIconString*)a)->PopupMenu.PopupMenu;
            for (int i = 0; i < m->EntryCount; i++) list.Add(Text(m->EntryNames[i]));
        }
        else
        {
            var m = &((AddonSelectString*)a)->PopupMenu.PopupMenu;
            for (int i = 0; i < m->EntryCount; i++) list.Add(Text(m->EntryNames[i]));
        }
        return list;
    }

    static string Text(byte* p) => p == null ? "" : Dalamud.Game.Text.SeStringHandling.SeString.Parse(MemoryHelper(p)).TextValue;

    static byte[] MemoryHelper(byte* p)
    {
        int n = 0; while (p[n] != 0) n++;
        return new ReadOnlySpan<byte>(p, n).ToArray();
    }

    // Todos os textos de uma janela, na ordem dos AtkValues.
    public static List<string> Strings(AtkUnitBase* a)
    {
        var list = new List<string>();
        if (a == null) return list;
        for (int i = 0; i < a->AtkValuesCount; i++)
        {
            var v = a->AtkValues[i];
            if (v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString && v.String.HasValue)
                list.Add(Dalamud.Game.Text.SeStringHandling.SeString.Parse(MemoryHelper(v.String.Value)).TextValue);
            else list.Add("");
        }
        return list;
    }

    // ---------- personagem e objetos ----------
    public static IGameObject? Me => Plugin.Objs.LocalPlayer;
    public static uint Territory => Plugin.Client.TerritoryType;
    public static bool Busy =>
        Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51] ||
        Plugin.Condition[ConditionFlag.Casting] || Plugin.Condition[ConditionFlag.Jumping] ||
        Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent];
    public static bool InEvent => Plugin.Condition[ConditionFlag.OccupiedInEvent] || Plugin.Condition[ConditionFlag.OccupiedInQuestEvent];

    public static float Dist(Vector3 p) => Me == null ? float.MaxValue : Vector3.Distance(Me.Position, p);

    public static IGameObject? Nearest(Func<IGameObject, bool> pred) => Plugin.Objs
        .Where(pred).OrderBy(o => Dist(o.Position)).FirstOrDefault();

    public static void Interact(IGameObject o)
    {
        Plugin.Targets.Target = o;
        var ts = TargetSystem.Instance();
        if (ts != null) ts->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)o.Address, false);
    }

    // ---------- textos do jogo (no idioma do cliente) ----------
    static readonly Dictionary<uint, string> addonText = new();

    /// <summary>Texto da planilha Addon (ex.: 2378 = "Entrust or withdraw items.", 2383 = "Quit").</summary>
    public static string AddonText(uint row)
    {
        if (addonText.TryGetValue(row, out var t)) return t;
        t = Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(row)?.Text.ExtractText() ?? "";
        addonText[row] = t;
        return t;
    }

    public static int FindEntry(List<string> entries, uint addonRow, string fallback)
    {
        var text = AddonText(addonRow).TrimEnd('.');
        int idx = text.Length > 0 ? entries.FindIndex(e => e.StartsWith(text, StringComparison.OrdinalIgnoreCase)) : -1;
        if (idx < 0) idx = entries.FindIndex(e => e.Contains(fallback, StringComparison.OrdinalIgnoreCase));
        return idx;
    }

    // ---------- sino ----------
    public static bool IsBell(IGameObject o) =>
        (o.Name.TextValue.Equals("Summoning Bell", StringComparison.OrdinalIgnoreCase) || o.Name.TextValue == BellName);

    static string? bellName;
    static string BellName => bellName ??= Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.EObjName>().GetRowOrDefault(2000401)?.Singular.ExtractText() ?? "Summoning Bell";

    public static IGameObject? NearestBell() => Nearest(o => IsBell(o) && o.IsTargetable);

    // ---------- crafting ----------
    public static bool InCraftingStance =>
        Plugin.Condition[ConditionFlag.Crafting] || Plugin.Condition[ConditionFlag.PreparingToCraft] || Plugin.Condition[ConditionFlag.ExecutingCraftingAction];

    /// <summary>Fecha o caderno de receitas (sai da postura de craft), como apertar ESC.</summary>
    public static void CloseCraftingLog()
    {
        var a = ReadyAddon("RecipeNote");
        if (a != null) { a->Close(true); return; }
        var am = AgentModule.Instance();
        var agent = am == null ? null : am->GetAgentByInternalId(AgentId.RecipeNote);
        if (agent != null && agent->IsAgentActive()) agent->Hide();
    }

    // ---------- outros plugins (IPC) ----------
    static T? Ipc<T>(string name, Func<Dalamud.Plugin.Ipc.ICallGateSubscriber<T>, T> call, T? fallback)
    {
        try { return call(Plugin.PluginInterface.GetIpcSubscriber<T>(name)); }
        catch { return fallback; }
    }

    public static bool PluginLoaded(string internalName) =>
        Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == internalName && p.IsLoaded);

    public static bool LifestreamBusy => Ipc<bool>("Lifestream.IsBusy", s => s.InvokeFunc(), false);
}
