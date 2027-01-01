using System.Text.RegularExpressions;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace FightLog;

public readonly record struct SeenRoll(string Name, uint World, bool Self, int Value, int Die);

/// <summary>Lê os rolls do chat em qualquer idioma do jogo.</summary>
public sealed partial class RollCapture : IDisposable
{
    // planilha LogMessage: "Random! X rolls a N." e "Random! X rolls a N (out of D)."
    const uint Random = 856, RandomOutOf = 3887;

    readonly Action<SeenRoll> rolled;

    public RollCapture(Action<SeenRoll> rolled)
    {
        this.rolled = rolled;
        Plugin.Chat.LogMessage += OnLogMessage;
        Plugin.Chat.ChatMessage += OnChatMessage;
    }

    public void Dispose()
    {
        Plugin.Chat.LogMessage -= OnLogMessage;
        Plugin.Chat.ChatMessage -= OnChatMessage;
    }

    static bool IsMe(string name, uint world) =>
        Plugin.PlayerState.IsLoaded && name == Plugin.PlayerState.CharacterName && (world == 0 || world == Plugin.PlayerState.HomeWorld.RowId);

    // /random: o jogo manda quem rolou, o valor e o dado como parâmetros
    void OnLogMessage(ILogMessage m)
    {
        if (m.LogMessageId is not (Random or RandomOutOf) || !Plugin.Cfg.ReadRandom) return;
        var die = 0;
        if (!m.TryGetIntParameter(1, out var value) || (m.LogMessageId == RandomOutOf && !m.TryGetIntParameter(2, out die)) || m.SourceEntity is not { } who)
        {
            Plugin.Log.Warning($"/random que não entendi: {m.FormatLogMessageForDebugging()}");
            return;
        }
        var name = who.Name.ExtractText();
        rolled(new SeenRoll(name, who.HomeWorldId, IsMe(name, who.HomeWorldId), value, die));
    }

    // /dice: vem como fala no canal, com um ícone de dado que não dá para digitar
    void OnChatMessage(IHandleableChatMessage m)
    {
        if (m.LogKind == XivChatType.RandomNumber || !Plugin.Cfg.ReadDice) return;
        var payloads = m.Message.Payloads;
        var at = payloads.FindIndex(p => p is IconPayload { Icon: BitmapFontIcon.Dice });
        if (at < 0) return;
        static string Text(IEnumerable<Payload> ps) => string.Concat(ps.OfType<ITextProvider>().Select(p => p.Text));
        var number = Digits().Match(Text(payloads.Skip(at + 1)));
        if (!number.Success || !int.TryParse(number.Value, out var value)) return;
        var range = Range().Match(Text(payloads.Take(at)));
        var die = range.Success && int.TryParse(range.Groups[1].Value, out var d) ? d : 0;

        // mensagens próprias vêm sem link de jogador
        var player = m.Sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
        var me = Plugin.PlayerState.CharacterName;
        if (player != null) rolled(new SeenRoll(player.PlayerName, player.World.RowId, IsMe(player.PlayerName, player.World.RowId), value, die));
        else if (Plugin.PlayerState.IsLoaded && m.Sender.TextValue.Contains(me)) rolled(new SeenRoll(me, Plugin.PlayerState.HomeWorld.RowId, true, value, die));
    }

    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    [GeneratedRegex(@"1\D{1,3}(\d+)")] private static partial Regex Range();
}
