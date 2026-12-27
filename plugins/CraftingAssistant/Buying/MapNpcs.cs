using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
namespace CraftingAssistant.Buying;

// Leitor mínimo dos arquivos de mapa (.lgb), só para saber onde cada NPC fica.
// A tabela Level cobre só parte dos NPCs, e o leitor da Lumina falha em alguns mapas.
public static class MapNpcs
{
    const int EventNpc = 8;

    // (id do NPC, posição) de cada NPC fixo do arquivo; NPCs de eventos sazonais ficam de fora.
    public static IEnumerable<(uint Id, Vector3 Pos)> Read(byte[] d)
    {
        // alguns mapas usam cabeçalhos mais largos: o bloco "LGP1" começa em 32 (e não 12) e o conteúdo, 16 bytes depois (e não 8)
        int block = d.AsSpan().IndexOf("LGP1"u8);
        if (block < 0 || d.Length < block + 32) yield break;
        int group = block + (block == 12 ? 8 : 16);
        int layers = group + I32(d, group + 8), count = I32(d, group + 12);
        for (int i = 0; i < count; i++)
        {
            int layer = layers + I32(d, layers + i * 4);
            if (BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(layer + 24)) != 0) continue;   // evento sazonal
            int objs = layer + I32(d, layer + 8), n = I32(d, layer + 12);
            for (int k = 0; k < n; k++)
            {
                int o = objs + I32(d, objs + k * 4);
                if (I32(d, o) != EventNpc) continue;
                yield return ((uint)I32(d, o + 48), MemoryMarshal.Read<Vector3>(d.AsSpan(o + 12)));
            }
        }
    }

    static int I32(byte[] d, int at) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at));
}
